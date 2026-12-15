using System;
using System.IO;
using IPA.Utilities;
using Newtonsoft.Json;

namespace AgentBridge.Core
{
    internal static class Paths
    {
        public static string Root => Path.Combine(UnityGame.UserDataPath, "AgentBridge");
        public static string Commands => Path.Combine(Root, "cmd");
        public static string Output => Path.Combine(Root, "out");
        public static string ConfigFile => Path.Combine(UnityGame.UserDataPath, "AgentBridge.json");
        public static string LogFile => Path.Combine(UnityGame.InstallPath, "Logs", "_latest.log");
    }

    /// <summary>
    /// UserData/AgentBridge.json. The bridge script enables it right before launching the game, and the plugin turns it
    /// back off as soon as it has read it: an enable lasts one launch, so a session that never quits can't leave the
    /// bridge on for the player's next normal launch.
    /// </summary>
    internal class BridgeConfig
    {
        public bool Enabled { get; set; }

        public static BridgeConfig Load()
        {
            try
            {
                if (File.Exists(Paths.ConfigFile))
                    return JsonConvert.DeserializeObject<BridgeConfig>(File.ReadAllText(Paths.ConfigFile)) ?? new BridgeConfig();
            }
            catch (Exception e)
            {
                Plugin.Log.Warn("Could not read AgentBridge.json: " + e.Message);
            }
            return new BridgeConfig();
        }

        public static void Disable()
        {
            try { File.WriteAllText(Paths.ConfigFile, JsonConvert.SerializeObject(new BridgeConfig { Enabled = false })); }
            catch (Exception e) { Plugin.Log.Warn("Could not reset AgentBridge.json: " + e.Message); }
        }
    }
}
