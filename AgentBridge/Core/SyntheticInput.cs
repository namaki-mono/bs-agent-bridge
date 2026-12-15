using System.Collections.Generic;
using UnityEngine;

namespace AgentBridge.Core
{
    /// <summary>
    /// Keys and mouse buttons the agent holds, OR-ed into UnityEngine.Input by <see cref="InputPatches"/>.
    /// A press starts on the next frame, so every script sees its GetKeyDown frame whatever its update order.
    /// Mouse buttons are KeyCode.Mouse0..6, as Unity numbers them.
    /// </summary>
    internal static class SyntheticInput
    {
        private struct Press
        {
            public int DownFrame;
            public int UpFrame; // int.MaxValue while held
        }

        private static readonly Dictionary<KeyCode, Press> Presses = new Dictionary<KeyCode, Press>();

        public static void Down(KeyCode key)
        {
            int next = Time.frameCount + 1;
            if (Presses.TryGetValue(key, out var p) && p.UpFrame == int.MaxValue) return; // already held
            Presses[key] = new Press { DownFrame = next, UpFrame = int.MaxValue };
        }

        public static void Up(KeyCode key)
        {
            if (!Presses.TryGetValue(key, out var p) || p.UpFrame != int.MaxValue) return;
            // Held for at least one frame, even when released right after pressing
            p.UpFrame = Mathf.Max(Time.frameCount + 1, p.DownFrame + 1);
            Presses[key] = p;
        }

        public static void ReleaseAll()
        {
            foreach (var key in new List<KeyCode>(Presses.Keys)) Up(key);
        }

        public static IEnumerable<KeyCode> HeldKeys()
        {
            foreach (var pair in Presses)
                if (pair.Value.UpFrame == int.MaxValue) yield return pair.Key;
        }

        public static bool Held(KeyCode key)
        {
            if (Presses.Count == 0 || !Presses.TryGetValue(key, out var p)) return false;
            int f = Time.frameCount;
            return f >= p.DownFrame && f < p.UpFrame;
        }

        public static bool PressedThisFrame(KeyCode key) =>
            Presses.Count != 0 && Presses.TryGetValue(key, out var p) && p.DownFrame == Time.frameCount;

        public static bool ReleasedThisFrame(KeyCode key) =>
            Presses.Count != 0 && Presses.TryGetValue(key, out var p) && p.UpFrame == Time.frameCount;

        /// <summary>Forget releases that have played out.</summary>
        public static void Tick()
        {
            if (Presses.Count == 0) return;
            List<KeyCode> done = null;
            foreach (var pair in Presses)
                if (pair.Value.UpFrame < Time.frameCount - 1) (done ??= new List<KeyCode>()).Add(pair.Key);
            if (done != null) foreach (var key in done) Presses.Remove(key);
        }

        public static KeyCode MouseKey(int button) => KeyCode.Mouse0 + button;
    }
}
