using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using _9_Kings_Mod.UI;
#if ENABLE_SOLO_TEST_SUITE
using _9_Kings_Mod.Testing;
#endif

namespace _9_Kings_Mod
{
    // This attribute tells BepInEx how to identify and load our mod.
    // Format: (Unique Mod ID, Human-Readable Name, Version)
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    public class Plugin : BasePlugin
    {
        // A shared logger so any file in our mod can print messages to the BepInEx console.
        internal static new ManualLogSource Log;

        // Harmony is the tool we will use to hook into 9 Kings' methods later.
        private Harmony _harmony;

        // Load() runs automatically as soon as 9 Kings starts up.
        public override void Load()
        {
            Log = base.Log;
            Log.LogInfo($"=========================================");
            Log.LogInfo($"{MyPluginInfo.PLUGIN_NAME} v{MyPluginInfo.PLUGIN_VERSION} is loaded!");
            Log.LogInfo($"=========================================");

            // Initialize Harmony with our unique Mod ID.
            // PatchAll() will automatically apply our Steam callback bridge & future game hooks.
            _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
            _harmony.PatchAll();

            // Register and attach our persistent IL2CPP MonoBehaviour for Steam P2P polling & F9 debug UI.
            AddComponent<PvPDebugOverlay>();

#if ENABLE_SOLO_TEST_SUITE
            // Isolated solo test suite (F10). Delete Testing/ + define constant to remove completely.
            SoloTestBootstrap.Attach(this);
#endif

            Log.LogInfo("Harmony patches and PvPDebugOverlay initialized successfully.");
        }
    }

    // Keeping mod metadata in one place makes it easy to update later.
    public static class MyPluginInfo
    {
        public const string PLUGIN_GUID = "com.bubba1650.ninekings.pvp";
        public const string PLUGIN_NAME = "Nine Kings 1v1 PvP";
        public const string PLUGIN_VERSION = "0.2.2";
    }
}