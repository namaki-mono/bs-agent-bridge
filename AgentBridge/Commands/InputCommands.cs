using System;
using System.Collections;
using System.Collections.Generic;
using AgentBridge.Core;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace AgentBridge.Commands
{
    /// <summary>
    /// click {path | text, index?, force?}: send pointer enter/down/up/click/exit straight to the clickable object
    /// (no aiming). Quick and exact; use press to go through the real laser pointer instead.
    /// </summary>
    internal class ClickCommand : ICommand
    {
        public string Name => "click";

        public IEnumerator Run(JObject args, JObject result)
        {
            var target = SceneQuery.FindClickable(args);
            result["target"] = SceneQuery.Describe(target.transform, withComponents: false);
            RequireActive(target);
            var sel = target.GetComponent<Selectable>();
            if (sel != null && !sel.IsInteractable() && !((bool?)args["force"] ?? false))
                throw new BridgeException($"{SceneQuery.PathOf(target.transform)} is not interactable (pass force: true to click anyway).");

            var data = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left };
            ExecuteEvents.Execute(target, data, ExecuteEvents.pointerEnterHandler);
            bool down = ExecuteEvents.Execute(target, data, ExecuteEvents.pointerDownHandler);
            yield return null;
            bool up = ExecuteEvents.Execute(target, data, ExecuteEvents.pointerUpHandler);
            bool click = ExecuteEvents.Execute(target, data, ExecuteEvents.pointerClickHandler);
            ExecuteEvents.Execute(target, data, ExecuteEvents.pointerExitHandler);
            result["handled"] = down || up || click;
            if (!(down || up || click))
                throw new BridgeException($"No pointer handler on {SceneQuery.PathOf(target.transform)} took the click.");
            yield return null;
            yield return null;
        }

        /// <summary>
        /// Hidden objects can't be clicked, by the laser or by events: fail instead of reporting a click that did nothing.
        /// Hidden means inactive, faded out by CanvasGroups (alpha 0), or in a group that blocks interaction or raycasts.
        /// </summary>
        public static void RequireActive(GameObject target)
        {
            string path = SceneQuery.PathOf(target.transform);
            if (!target.activeInHierarchy)
                throw new BridgeException($"{path} is inactive (hidden), so it can't be clicked.");
            SceneQuery.GroupState(target, out float alpha, out bool interactable, out bool raycasts);
            if (alpha < 0.01f)
                throw new BridgeException($"{path} is faded out (CanvasGroup alpha {alpha:0.##}), so it can't be clicked.");
            if (!interactable || !raycasts)
                throw new BridgeException($"{path} is in a CanvasGroup that blocks {(interactable ? "raycasts" : "interaction")}, so it can't be clicked.");
        }
    }

    /// <summary>
    /// press {path | text, index?, hold?: 3 frames, restore?: true}: aim the FPFC camera (and so the laser) at the
    /// object and click mouse button 0, which is the trigger in FPFC. Exercises hover and the real pointer path.
    /// </summary>
    internal class PressCommand : ICommand
    {
        public string Name => "press";

        public IEnumerator Run(JObject args, JObject result)
        {
            var cam = LookCommand.Require();
            var target = SceneQuery.FindClickable(args);
            int hold = (int?)args["hold"] ?? 3;
            bool restore = (bool?)args["restore"] ?? true;
            result["target"] = SceneQuery.Describe(target.transform, withComponents: false);
            ClickCommand.RequireActive(target);

            float yaw = cam.Yaw, pitch = cam.Pitch;
            cam.LookAt(SceneQuery.AimPoint(target.transform));
            for (int i = 0; i < 3; i++) yield return null;

            var mouse = SyntheticInput.MouseKey(0);
            SyntheticInput.Down(mouse);
            for (int i = 0; i < hold; i++) yield return null; // Down takes effect next frame: held for `hold` frames
            SyntheticInput.Up(mouse);
            for (int i = 0; i < 3; i++) yield return null;

            if (restore)
            {
                cam.Yaw = yaw;
                cam.Pitch = pitch;
                yield return null;
            }
        }
    }

    /// <summary>
    /// key {key: "R" | ["LeftShift","C"], action?: tap|down|up|releaseAll, seconds?: 0}: synthetic keys seen by
    /// UnityEngine.Input. tap holds for `seconds` (at least one frame) and returns after the release; down and up
    /// return at once, so a key can stay held across other commands.
    /// </summary>
    internal class KeyCommand : ICommand
    {
        public virtual string Name => "key";

        protected virtual List<KeyCode> Keys(JObject args)
        {
            var token = args["key"] ?? throw new BridgeException("Give 'key' (a KeyCode name such as R, Space, LeftShift, Alpha1, Mouse0).");
            var keys = new List<KeyCode>();
            foreach (var t in token is JArray a ? (IEnumerable<JToken>)a : new[] { token })
            {
                string s = (string)t;
                // Enum.TryParse also takes numbers and comma lists: only accept a single name ("1" is Alpha1)
                if (string.IsNullOrEmpty(s) || char.IsDigit(s[0]) || s.Contains(",") || !Enum.TryParse(s, true, out KeyCode key))
                    throw new BridgeException($"Unknown KeyCode '{t}' (names like R, Space, Alpha1, Keypad1, LeftShift).");
                keys.Add(key);
            }
            return keys;
        }

        public IEnumerator Run(JObject args, JObject result)
        {
            string action = ((string)args["action"] ?? "tap").ToLowerInvariant();
            if (action == "releaseall")
            {
                SyntheticInput.ReleaseAll();
                yield return null;
                yield break;
            }

            var keys = Keys(args);
            result["keys"] = new JArray(keys.ConvertAll(k => k.ToString()));
            switch (action)
            {
                case "down":
                    foreach (var k in keys) SyntheticInput.Down(k);
                    yield return null;
                    break;
                case "up":
                    foreach (var k in keys) SyntheticInput.Up(k);
                    yield return null;
                    yield return null;
                    break;
                case "tap":
                    foreach (var k in keys) SyntheticInput.Down(k);
                    yield return null; // the press frame
                    float seconds = (float?)args["seconds"] ?? 0f;
                    if (seconds > 0f) yield return new WaitForSecondsRealtime(seconds);
                    else yield return null;
                    foreach (var k in keys) SyntheticInput.Up(k);
                    yield return null;
                    yield return null;
                    break;
                default:
                    throw new BridgeException($"Unknown action '{action}' (tap, down, up, releaseAll).");
            }
        }
    }

    /// <summary>mouse {button?: 0, action?, seconds?}: like key, for mouse buttons. Button 0 is the trigger in FPFC.</summary>
    internal class MouseCommand : KeyCommand
    {
        public override string Name => "mouse";

        protected override List<KeyCode> Keys(JObject args)
        {
            int button = (int?)args["button"] ?? 0;
            if (button < 0 || button > 6) throw new BridgeException("Mouse button is 0 to 6.");
            return new List<KeyCode> { SyntheticInput.MouseKey(button) };
        }
    }
}
