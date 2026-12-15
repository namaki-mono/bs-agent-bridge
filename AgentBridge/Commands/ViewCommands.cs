using System.Collections;
using System.Collections.Generic;
using System.IO;
using AgentBridge.Core;
using IPA.Utilities;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AgentBridge.Commands
{
    /// <summary>status: scenes, FPS, FPFC, camera pose, game version, held synthetic keys.</summary>
    internal class StatusCommand : ICommand
    {
        public string Name => "status";

        public static IEnumerable<string> LoadedScenes()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var s = SceneManager.GetSceneAt(i);
                if (s.isLoaded) yield return s.name;
            }
        }

        public IEnumerator Run(JObject args, JObject result)
        {
            result["gameVersion"] = UnityGame.GameVersion.ToString();
            result["unity"] = Application.unityVersion;
            result["scenes"] = new JArray(LoadedScenes());
            result["fps"] = SceneQuery.Round(1f / Mathf.Max(Time.smoothDeltaTime, 1e-4f));
            result["screen"] = new JArray(Screen.width, Screen.height);
            result["heldKeys"] = new JArray(new List<KeyCode>(SyntheticInput.HeldKeys()).ConvertAll(k => k.ToString()));
            var fpfc = FpfcCamera.Find();
            result["fpfc"] = fpfc != null;
            var cam = Camera.main;
            if (cam != null) result["camera"] = LookCommand.Pose(cam.transform, fpfc);
            yield break;
        }
    }

    /// <summary>
    /// shot {width?: 1280, scale?}: the desktop view at the end of the frame (bloom included) as out/&lt;id&gt;.png.
    /// Downscaled to at most `width` pixels wide by default, to keep images cheap to read.
    /// </summary>
    internal class ShotCommand : ICommand
    {
        public string Name => "shot";

        public IEnumerator Run(JObject args, JObject result)
        {
            yield return new WaitForEndOfFrame();
            var full = ScreenCapture.CaptureScreenshotAsTexture();
            RenderTexture rt = null;
            Texture2D small = null;
            var prev = RenderTexture.active;
            try
            {
                float scale = (float?)args["scale"] ?? ((int?)args["width"] ?? 1280) / (float)full.width;
                scale = Mathf.Clamp(scale, 0.05f, 1f);
                int w = Mathf.Max(16, Mathf.RoundToInt(full.width * scale));
                int h = Mathf.Max(16, Mathf.RoundToInt(full.height * scale));

                // Blit to RGB: drops the bloom alpha, which would otherwise make the PNG see-through
                rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(full, rt);
                RenderTexture.active = rt;
                small = new Texture2D(w, h, TextureFormat.RGB24, false);
                small.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                small.Apply();

                string path = Path.Combine(Paths.Output, result["id"] + ".png");
                File.WriteAllBytes(path, small.EncodeToPNG());
                result["png"] = path;
                result["size"] = new JArray(w, h);
                result["scale"] = SceneQuery.Round(w / (float)full.width);
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (small != null) Object.Destroy(small);
                Object.Destroy(full);
            }
        }
    }

    /// <summary>
    /// look: point the FPFC camera. Any of: pos [x,y,z] (world), yaw/pitch (degrees, absolute),
    /// turn [dYaw, dPitch], at [x,y,z] (world point), or target by path / text (an object's drawn center).
    /// The menu laser follows the camera in FPFC, so this also aims the pointer.
    /// </summary>
    internal class LookCommand : ICommand
    {
        public string Name => "look";

        public static JObject Pose(Transform cam, FpfcCamera fpfc)
        {
            var o = new JObject
            {
                ["pos"] = SceneQuery.Vec(cam.position),
                ["forward"] = SceneQuery.Vec(cam.forward),
            };
            if (fpfc != null)
            {
                o["yaw"] = SceneQuery.Round(fpfc.Yaw);
                o["pitch"] = SceneQuery.Round(fpfc.Pitch);
            }
            else
            {
                o["euler"] = SceneQuery.Vec(cam.eulerAngles);
            }
            return o;
        }

        public static FpfcCamera Require() =>
            FpfcCamera.Find() ?? throw new BridgeException("No FPFC camera: start the game with the fpfc argument (needs SiraUtil).");

        public IEnumerator Run(JObject args, JObject result)
        {
            var cam = Require();
            // Check everything before moving anything, so a bad argument leaves the camera where it was
            bool hasTarget = args["path"] != null || args["text"] != null;
            if (args["distance"] != null && !hasTarget) throw new BridgeException("distance needs a target: path or text.");
            Transform target = null;
            if (hasTarget)
                target = args["path"] != null
                    ? SceneQuery.Resolve((string)args["path"]) ?? throw new BridgeException($"Nothing at path '{args["path"]}'.")
                    : SceneQuery.FindText((string)args["text"]) ?? throw new BridgeException($"No active object with text '{args["text"]}'.");

            if ((bool?)args["home"] ?? false)
            {
                if (!cam.GoHome()) throw new BridgeException("No home pose recorded yet (it is taken when the menu becomes ready).");
            }
            var pos = SceneQuery.ReadVec(args["pos"]);
            if (pos != null) cam.MoveTo(pos.Value);
            if (args["yaw"] != null) cam.Yaw = (float)args["yaw"];
            if (args["pitch"] != null) cam.Pitch = (float)args["pitch"];
            if (args["turn"] is JArray turn && turn.Count == 2)
            {
                cam.Yaw += (float)turn[0];
                cam.Pitch += (float)turn[1];
            }
            var at = SceneQuery.ReadVec(args["at"]);
            if (at != null) cam.LookAt(at.Value);
            if (target != null)
            {
                var point = SceneQuery.Surface(target, out var viewDir);
                if (args["distance"] != null)
                {
                    // Step back from the target: square on for UI, else along the current line of sight
                    float distance = Mathf.Clamp((float)args["distance"], 0.05f, 100f);
                    var camPos = cam.WorldPosition;
                    var dir = viewDir ?? (point - camPos);
                    if (dir.sqrMagnitude < 1e-8f) dir = cam.Transform.forward;
                    cam.MoveTo(point - dir.normalized * distance);
                }
                cam.LookAt(point);
                result["target"] = SceneQuery.PathOf(target);
            }
            // The controller applies the pose on its next Input System update
            yield return null;
            yield return null;
            result["camera"] = Pose(cam.Transform, cam);
        }
    }
}
