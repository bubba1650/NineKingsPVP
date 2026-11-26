#if ENABLE_SOLO_TEST_SUITE
using System.IO;
using BepInEx;

namespace _9_Kings_Mod.Testing
{
    public enum BotReadyMode
    {
        AutoDelay,
        Instant,
        Manual
    }

    public enum BotSnapshotStrategy
    {
        /// <summary>Echoes your own current snapshot back so you can test fighting your exact build.</summary>
        MirrorSelf,

        /// <summary>Replies with your snapshot from the previous year (falls back to current on Year 1).</summary>
        DelayedMirror,

        /// <summary>Loads year_N.json or solo_opponent.json from SoloTestSnapshots folder.</summary>
        FromDiskFile
    }

    /// <summary>
    /// Easily moddable runtime settings for the isolated Solo Test Suite.
    /// </summary>
    public sealed class SoloTestConfig
    {
        public string BotName { get; set; } = "SoloBot_Opponent";
        public ulong BotSteamId { get; set; } = 90000000000000001UL;
        public bool LocalIsHost { get; set; } = true;

        /// <summary>One-way simulated network latency in milliseconds (RTT is ~2x this).</summary>
        public int SimulatedLatencyMs { get; set; } = 60;

        public BotReadyMode ReadyMode { get; set; } = BotReadyMode.AutoDelay;
        public float AutoReadyDelaySeconds { get; set; } = 1.5f;

        public BotSnapshotStrategy SnapshotStrategy { get; set; } = BotSnapshotStrategy.MirrorSelf;

        /// <summary>When enabled, saves every sent/received GameSnapshot JSON to disk for inspection.</summary>
        public bool CaptureSnapshotsToDisk { get; set; } = true;

        public static string SnapshotsDirectory =>
            Path.Combine(Paths.PluginPath, "NineKingsPvP", "SoloTestSnapshots");

        public static string DefaultOpponentSnapshotPath =>
            Path.Combine(SnapshotsDirectory, "solo_opponent.json");

        public static string GetYearOpponentSnapshotPath(int year) =>
            Path.Combine(SnapshotsDirectory, $"year_{year}.json");
    }
}
#endif

