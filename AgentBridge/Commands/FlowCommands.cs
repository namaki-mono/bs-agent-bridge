using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using AgentBridge.Core;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AgentBridge.Commands
{
    /// <summary>log {grep?, lines?: 50}: the last lines of Logs/_latest.log, optionally only those matching a regex.</summary>
    internal class LogCommand : ICommand
    {
        public string Name => "log";

        public IEnumerator Run(JObject args, JObject result)
        {
            int count = Mathf.Clamp((int?)args["lines"] ?? 50, 1, 2000);
            string grep = (string)args["grep"];
            var regex = grep != null ? new Regex(grep, RegexOptions.IgnoreCase) : null;

            var lines = new List<string>();
            using (var stream = new FileStream(Paths.LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (regex != null && !regex.IsMatch(line)) continue;
                    lines.Add(line);
                    if (lines.Count > count * 2) lines.RemoveRange(0, lines.Count - count);
                }
            }
            if (lines.Count > count) lines.RemoveRange(0, lines.Count - count);
            result["lines"] = new JArray(lines);
            yield break;
        }
    }

    /// <summary>
    /// wait {seconds? | frames? | text? / path? (until an active object shows up, or with gone: true until none),
    /// timeout?: 10}. Fails on timeout.
    /// </summary>
    internal class WaitCommand : ICommand
    {
        public string Name => "wait";

        /// <summary>Longest wait, so one command can't hold up the queue forever.</summary>
        public const int MaxSeconds = 300;

        public IEnumerator Run(JObject args, JObject result)
        {
            if (args["frames"] != null)
            {
                int frames = Mathf.Clamp((int)args["frames"], 0, MaxSeconds * 60);
                for (int i = 0; i < frames; i++) yield return null;
                yield break;
            }
            if (args["seconds"] != null)
            {
                yield return new WaitForSecondsRealtime(Mathf.Clamp((float)args["seconds"], 0f, MaxSeconds));
                yield break;
            }

            string text = (string)args["text"];
            string path = (string)args["path"];
            if (text == null && path == null) throw new BridgeException("Give seconds, frames, text or path.");
            bool gone = (bool?)args["gone"] ?? false;
            float deadline = Time.realtimeSinceStartup + Mathf.Clamp((float?)args["timeout"] ?? 10f, 0f, MaxSeconds);
            while (true)
            {
                Transform found = path != null ? SceneQuery.Resolve(path) : SceneQuery.FindText(text);
                bool present = found != null && found.gameObject.activeInHierarchy;
                if (present != gone)
                {
                    if (found != null) result["found"] = SceneQuery.PathOf(found);
                    yield break;
                }
                if (Time.realtimeSinceStartup > deadline)
                    throw new BridgeException($"Timed out waiting for {(gone ? "no " : "")}{(path != null ? "path '" + path : "text '" + text)}'.");
                yield return new WaitForSecondsRealtime(0.1f);
            }
        }

    }

    /// <summary>quit: release every synthetic key and close the game once this result is written.</summary>
    internal class QuitCommand : ICommand
    {
        public string Name => "quit";

        public IEnumerator Run(JObject args, JObject result)
        {
            SyntheticInput.ReleaseAll();
            Bridge.Instance.StartCoroutine(QuitSoon());
            yield break;
        }

        private static IEnumerator QuitSoon()
        {
            yield return new WaitForSecondsRealtime(0.3f);
            Plugin.Log.Info("Quit requested by the agent.");
            Application.Quit();
        }
    }
}
