using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace AgentBridge.Core
{
    /// <summary>
    /// OR the agent's synthetic keys into the legacy UnityEngine.Input, without needing window focus.
    /// Patches the native GetKeyInt / GetKeyDownInt / GetKeyUpInt (so callers that inlined the small public
    /// GetKey wrapper are still covered) and GetMouseButton*, falling back to the public wrappers if a
    /// native method can't be patched. Mods reading the new Input System directly aren't covered.
    /// </summary>
    internal static class InputPatches
    {
        public static void Apply(Harmony harmony)
        {
            var input = typeof(Input);
            Patch(harmony, input, "GetKeyInt", "GetKey", typeof(KeyCode), nameof(KeyHeld));
            Patch(harmony, input, "GetKeyDownInt", "GetKeyDown", typeof(KeyCode), nameof(KeyDown));
            Patch(harmony, input, "GetKeyUpInt", "GetKeyUp", typeof(KeyCode), nameof(KeyUp));
            Patch(harmony, input, "GetMouseButton", null, typeof(int), nameof(MouseHeld));
            Patch(harmony, input, "GetMouseButtonDown", null, typeof(int), nameof(MouseDown));
            Patch(harmony, input, "GetMouseButtonUp", null, typeof(int), nameof(MouseUp));
        }

        private static void Patch(Harmony harmony, Type type, string native, string wrapper, Type arg, string postfix)
        {
            var post = new HarmonyMethod(typeof(InputPatches).GetMethod(postfix, BindingFlags.Static | BindingFlags.NonPublic));
            var target = AccessTools.Method(type, native, new[] { arg });
            try
            {
                if (target == null) throw new MissingMethodException(type.Name, native);
                harmony.Patch(target, postfix: post);
                return;
            }
            catch (Exception e)
            {
                if (wrapper == null)
                {
                    Plugin.Log.Warn($"Could not patch Input.{native}: {e.Message}");
                    return;
                }
                Plugin.Log.Info($"Input.{native} not patchable ({e.Message}); patching Input.{wrapper} instead.");
            }
            try
            {
                harmony.Patch(AccessTools.Method(type, wrapper, new[] { arg }), postfix: post);
            }
            catch (Exception e)
            {
                Plugin.Log.Warn($"Could not patch Input.{wrapper}: {e.Message}");
            }
        }

        private static void KeyHeld(KeyCode __0, ref bool __result) { if (!__result) __result = SyntheticInput.Held(__0); }
        private static void KeyDown(KeyCode __0, ref bool __result) { if (!__result) __result = SyntheticInput.PressedThisFrame(__0); }
        private static void KeyUp(KeyCode __0, ref bool __result) { if (!__result) __result = SyntheticInput.ReleasedThisFrame(__0); }
        private static void MouseHeld(int __0, ref bool __result) { if (!__result) __result = SyntheticInput.Held(SyntheticInput.MouseKey(__0)); }
        private static void MouseDown(int __0, ref bool __result) { if (!__result) __result = SyntheticInput.PressedThisFrame(SyntheticInput.MouseKey(__0)); }
        private static void MouseUp(int __0, ref bool __result) { if (!__result) __result = SyntheticInput.ReleasedThisFrame(SyntheticInput.MouseKey(__0)); }
    }
}
