using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentBridge.Commands;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AgentBridge.Core
{
    /// <summary>A command: reads its arguments, writes its payload into <c>result</c>, and may span frames by yielding.</summary>
    internal interface ICommand
    {
        string Name { get; }
        IEnumerator Run(JObject args, JObject result);
    }

    /// <summary>
    /// Polls cmd/*.json, runs the commands one at a time in file-name order on the main thread, and writes out/&lt;id&gt;.json.
    /// A command's exceptions are caught and returned as its error; they never reach the game.
    /// </summary>
    internal class Bridge : MonoBehaviour
    {
        private const float PollInterval = 0.1f;

        private static readonly Dictionary<string, ICommand> Commands = new ICommand[]
        {
            new StatusCommand(), new ShotCommand(), new LookCommand(), new FindCommand(), new TreeCommand(),
            new ClickCommand(), new PressCommand(), new KeyCommand(), new MouseCommand(), new LogCommand(),
            new WaitCommand(), new QuitCommand(),
        }.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);

        private float _nextPoll;
        private bool _busy;
        private bool _ready;
        private float _menuSince = -1f;
        private readonly HashSet<string> _stuck = new HashSet<string>(); // command files that couldn't be deleted

        public static Bridge Instance { get; private set; }

        private void Awake()
        {
            Instance = this;
            Directory.CreateDirectory(Paths.Commands);
            Directory.CreateDirectory(Paths.Output);
        }

        private void Update()
        {
            SyntheticInput.Tick();
            if (!_ready) CheckReady();
            if (_busy || Time.unscaledTime < _nextPoll) return;
            _nextPoll = Time.unscaledTime + PollInterval;

            string next;
            try
            {
                next = Directory.GetFiles(Paths.Commands, "*.json").Where(f => !_stuck.Contains(f)).OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault();
            }
            catch (Exception e)
            {
                Plugin.Log.Warn("Command folder: " + e.Message);
                return;
            }
            if (next != null) StartCoroutine(Execute(next));
        }

        /// <summary>The main menu is up: tell the script the game is ready for commands.</summary>
        private void CheckReady()
        {
            if (!SceneManager.GetSceneByName("MainMenu").isLoaded || Camera.main == null) return;
            // Started with fpfc: also wait (up to 15 s) for SiraUtil's FPFC camera, so look / press work at once
            if (_menuSince < 0f) _menuSince = Time.realtimeSinceStartup;
            bool wantsFpfc = Environment.GetCommandLineArgs().Any(a => a.Equals("fpfc", StringComparison.OrdinalIgnoreCase));
            if (wantsFpfc && FpfcCamera.Find() == null && Time.realtimeSinceStartup - _menuSince < 15f) return;
            _ready = true;
            FpfcCamera.Find()?.RecordHome();
            var ready = new JObject
            {
                ["ok"] = true,
                ["frame"] = Time.frameCount,
                ["scenes"] = new JArray(StatusCommand.LoadedScenes()),
                ["fpfc"] = FpfcCamera.Find() != null,
            };
            try { WriteJson(Path.Combine(Paths.Output, "ready.json"), ready); }
            catch (Exception e) { Plugin.Log.Warn("Could not write ready.json: " + e.Message); }
        }

        private IEnumerator Execute(string file)
        {
            _busy = true;
            string id = Path.GetFileNameWithoutExtension(file);
            var result = new JObject { ["id"] = id };
            IEnumerator inner = null;
            try
            {
                var args = JObject.Parse(File.ReadAllText(file));
                File.Delete(file);
                string name = (string)args["cmd"];
                result["cmd"] = name;
                if (name == null || !Commands.TryGetValue(name, out var command))
                    throw new BridgeException($"Unknown command '{name}'. Known: {string.Join(", ", Commands.Keys)}");
                inner = command.Run(args, result);
            }
            catch (Exception e)
            {
                Fail(result, e);
                if (!TryDelete(file)) _stuck.Add(file);
            }

            // Step the command by hand so its exceptions are caught; pass its yield instructions on to Unity
            while (inner != null)
            {
                object current;
                try
                {
                    if (!inner.MoveNext()) break;
                    current = inner.Current;
                }
                catch (Exception e)
                {
                    Fail(result, e);
                    break;
                }
                yield return current;
            }

            if (result["ok"] == null) result["ok"] = true;
            result["frame"] = Time.frameCount;
            try { WriteJson(Path.Combine(Paths.Output, id + ".json"), result); }
            catch (Exception e) { Plugin.Log.Warn($"Could not write the result of {id}: {e.Message}"); }
            finally { _busy = false; }
        }

        private static void Fail(JObject result, Exception e)
        {
            result["ok"] = false;
            result["error"] = e is BridgeException ? e.Message : e.ToString();
            if (!(e is BridgeException)) Plugin.Log.Warn($"Command {result["cmd"]} failed: {e}");
        }

        /// <summary>Write to a temp file and move it, so the script never reads half a result.</summary>
        public static void WriteJson(string path, JObject data)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, data.ToString(Formatting.Indented));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        private static bool TryDelete(string file)
        {
            try { File.Delete(file); return true; } catch { return !File.Exists(file); }
        }
    }

    /// <summary>An expected failure (bad arguments, nothing found): reported as its message alone, without a stack trace.</summary>
    internal class BridgeException : Exception
    {
        public BridgeException(string message) : base(message) { }
    }
}
