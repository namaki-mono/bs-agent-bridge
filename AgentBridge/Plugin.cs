using AgentBridge.Core;
using HarmonyLib;
using IPA;
using UnityEngine;
using IPALogger = IPA.Logging.Logger;

namespace AgentBridge
{
    /// <summary>
    /// A developer tool that lets an automated agent drive the game through a file queue
    /// (UserData/AgentBridge/cmd → out). Does nothing unless UserData/AgentBridge.json has "Enabled": true.
    /// </summary>
    [Plugin(RuntimeOptions.SingleStartInit)]
    public class Plugin
    {
        internal static IPALogger Log { get; private set; }
        private Harmony _harmony;

        [Init]
        public Plugin(IPALogger logger)
        {
            Log = logger;
        }

        [OnStart]
        public void OnStart()
        {
            var config = BridgeConfig.Load();
            if (!config.Enabled) return;
            BridgeConfig.Disable(); // one launch only

            Log.Info("Enabled: listening on " + Paths.Root);
            _harmony = new Harmony("namaki.AgentBridge");
            InputPatches.Apply(_harmony);

            var go = new GameObject("AgentBridge");
            Object.DontDestroyOnLoad(go);
            go.AddComponent<Bridge>();
        }

        [OnExit]
        public void OnExit()
        {
            _harmony?.UnpatchSelf();
        }
    }
}
