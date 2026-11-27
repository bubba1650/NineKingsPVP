#if ENABLE_SOLO_TEST_SUITE
using System;
using System.IO;
using _9_Kings_Mod.Gameplay;
using _9_Kings_Mod.Networking;

namespace _9_Kings_Mod.Testing
{
    /// <summary>
    /// Moddable simulated 1v1 opponent for solo testing.
    /// Responds to Handshake, Ping, ReadyState, KingSelected, and KingdomSnapshot packets
    /// over SoloLoopbackTransport using configurable strategies (MirrorSelf, DelayedMirror, FromDiskFile).
    /// </summary>
    public sealed class SoloBotOpponent
    {
        private readonly SoloLoopbackTransport _transport;
        private readonly SoloTestConfig _config;

        private string _previousPlayerSnapshotJson;
        private int _lastCapturedYear;
        private bool _pendingReadyReply;
        private DateTime _readyReplyDueUtc;
        private string _pendingReadyContext = "ready";

        /// <summary>
        /// Optional hook for custom one-off debugging scenarios.
        /// Return true to mark the packet handled and skip default bot behavior.
        /// </summary>
        public Func<PvPPacket, bool> CustomPacketInterceptor { get; set; }

        public bool IsWaitingForManualReady => _pendingReadyReply && _config.ReadyMode == BotReadyMode.Manual;

        public SoloBotOpponent(SoloLoopbackTransport transport, SoloTestConfig config)
        {
            _transport = transport;
            _config = config;
        }

        public void Reset()
        {
            _previousPlayerSnapshotJson = null;
            _lastCapturedYear = 0;
            _pendingReadyReply = false;
        }

        public void Update()
        {
            if (!_pendingReadyReply) return;
            if (_config.ReadyMode == BotReadyMode.Manual) return;

            if (DateTime.UtcNow >= _readyReplyDueUtc)
            {
                SendBotReadyNow();
            }
        }

        public void ForceBotReady()
        {
            if (!_pendingReadyReply)
            {
                _pendingReadyContext = $"manual_year_{Math.Max(1, _lastCapturedYear)}";
            }
            SendBotReadyNow();
        }

        internal void HandleIncomingFromLocal(PvPPacket packet)
        {
            if (CustomPacketInterceptor != null && CustomPacketInterceptor(packet))
                return;

            switch (packet.Type)
            {
                case PvPPacketType.Ping:
                    _transport.SendFromBot(PvPPacketType.Pong, packet.Payload);
                    break;

                case PvPPacketType.Handshake:
                    _transport.SendTextFromBot(PvPPacketType.Handshake, $"{MyPluginInfo.PLUGIN_GUID}|{MyPluginInfo.PLUGIN_VERSION}|{_config.BotName}");
                    if (!_config.LocalIsHost)
                    {
                        var botRules = new PvPMatchRules
                        {
                            SharedSeed = new Random().Next(100000, 999999999)
                        };
                        _transport.SendTextFromBot(PvPPacketType.MatchConfig, botRules.Serialize(armed: true));
                    }
                    break;

                case PvPPacketType.MatchConfig:
                    _transport.AddLog($"Bot synced MatchConfig: {packet.GetPayloadAsUtf8()}");
                    break;

                case PvPPacketType.ChatMessage:
                    if (packet.Payload.Length > 256)
                        _transport.SendTextFromBot(PvPPacketType.ChatMessage, $"Received {packet.Payload.Length}B chunked test payload OK!");
                    else
                        _transport.SendTextFromBot(PvPPacketType.ChatMessage, $"Echo: {packet.GetPayloadAsUtf8()}");
                    break;

                case PvPPacketType.KingSelected:
                    // Mirror the king selection by default so 1v1 king sync is easy to verify
                    _transport.SendTextFromBot(PvPPacketType.KingSelected, packet.GetPayloadAsUtf8());
                    break;

                case PvPPacketType.ReadyState:
                    HandlePlayerReady(packet.GetPayloadAsUtf8());
                    break;

                case PvPPacketType.KingdomSnapshot:
                    HandlePlayerSnapshot(packet);
                    break;

                case PvPPacketType.BattleResult:
                    HandleLocalBattleResult(packet.GetPayloadAsUtf8());
                    break;

                case PvPPacketType.MatchForfeit:
                    _transport.AddLog($"Bot noted local forfeit: {packet.GetPayloadAsUtf8()}");
                    break;

                case PvPPacketType.RematchReady:
                    _transport.AddLog("Bot accepted Rematch! Ready at King Selection.");
                    _transport.SendTextFromBot(PvPPacketType.RematchReady, "bot_rematch_ok");
                    break;
            }
        }

        private void HandleLocalBattleResult(string payload)
        {
            _transport.AddLog($"Bot noted BattleResult: {payload}");
            if (!PvPBattleReport.TryParse(payload, out var localReport))
                return;

            // Simulate a realistic opponent Clash report so PvPRoundArbiter runs end-to-end in solo mode
            var rng = new Random(localReport.Wave * 97 + (int)(localReport.DurationSeconds * 10));
            bool botWon;
            float botDur;

            if (_config.SnapshotStrategy == BotSnapshotStrategy.DelayedMirror)
            {
                // Older build usually loses to your upgraded build
                botWon = !localReport.Won;
                botDur = localReport.DurationSeconds + 2.5f;
            }
            else
            {
                // In MirrorSelf / FromDiskFile, simulate close back-and-forth fights with slight duration variance
                botWon = localReport.Won ? (rng.Next(100) < 55) : true;
                float delta = (float)(rng.NextDouble() * 3.0 - 1.5);
                botDur = Math.Max(1.0f, localReport.DurationSeconds + delta);
            }

            var botReport = new PvPBattleReport(
                localReport.Wave,
                botWon,
                botDur,
                botWon ? Math.Max(1, localReport.AlliesAlive) : 0,
                localReport.TotalAllies);

            _transport.SendTextFromBot(PvPPacketType.BattleResult, botReport.Serialize());
        }

        private void HandlePlayerReady(string payload)
        {
            _pendingReadyContext = string.IsNullOrEmpty(payload) ? "ready" : payload;

            switch (_config.ReadyMode)
            {
                case BotReadyMode.Instant:
                    SendBotReadyNow();
                    break;

                case BotReadyMode.AutoDelay:
                    _pendingReadyReply = true;
                    _readyReplyDueUtc = DateTime.UtcNow.AddSeconds(Math.Max(0f, _config.AutoReadyDelaySeconds));
                    _transport.AddLog($"Bot will Ready in {_config.AutoReadyDelaySeconds:0.0}s...");
                    break;

                case BotReadyMode.Manual:
                    _pendingReadyReply = true;
                    _transport.AddLog("Bot Ready Mode is MANUAL — click 'Force Bot Ready' to proceed.");
                    break;
            }
        }

        private void SendBotReadyNow()
        {
            _pendingReadyReply = false;
            _transport.SendTextFromBot(PvPPacketType.ReadyState, _pendingReadyContext);
        }

        private void HandlePlayerSnapshot(PvPPacket packet)
        {
            string playerJson = packet.GetPayloadAsUtf8();
            int year = 0;

            if (SnapshotSerializer.TryDeserializeAndValidate(playerJson, out var parsed, out _))
            {
                year = parsed.WaveData?.WaveNumber ?? 0;
                _lastCapturedYear = year;
            }

            if (_config.CaptureSnapshotsToDisk && !string.IsNullOrWhiteSpace(playerJson))
            {
                SaveDebugSnapshot(playerJson, $"sent_year_{year}_{DateTime.Now:HHmmss}.json");
            }

            string replyJson = ResolveBotSnapshotJson(playerJson, year);
            _previousPlayerSnapshotJson = playerJson;

            _transport.SendTextFromBot(PvPPacketType.KingdomSnapshot, replyJson, compress: true);
        }

        private string ResolveBotSnapshotJson(string playerJson, int year)
        {
            switch (_config.SnapshotStrategy)
            {
                case BotSnapshotStrategy.DelayedMirror:
                    if (!string.IsNullOrEmpty(_previousPlayerSnapshotJson))
                    {
                        _transport.AddLog("Bot strategy DelayedMirror: replying with previous year's snapshot.");
                        return _previousPlayerSnapshotJson;
                    }
                    _transport.AddLog("Bot strategy DelayedMirror: no prior snapshot yet, falling back to MirrorSelf.");
                    return playerJson;

                case BotSnapshotStrategy.FromDiskFile:
                    string yearPath = SoloTestConfig.GetYearOpponentSnapshotPath(year);
                    if (year > 0 && File.Exists(yearPath))
                    {
                        _transport.AddLog($"Bot strategy FromDiskFile: loaded {Path.GetFileName(yearPath)}");
                        return File.ReadAllText(yearPath);
                    }
                    if (File.Exists(SoloTestConfig.DefaultOpponentSnapshotPath))
                    {
                        _transport.AddLog("Bot strategy FromDiskFile: loaded solo_opponent.json");
                        return File.ReadAllText(SoloTestConfig.DefaultOpponentSnapshotPath);
                    }
                    _transport.AddLog("Bot strategy FromDiskFile: no saved JSON found, falling back to MirrorSelf.");
                    return playerJson;

                case BotSnapshotStrategy.MirrorSelf:
                default:
                    return playerJson;
            }
        }

        public static bool SaveCurrentBoardAsOpponentFile(out string savedPath, out string status)
        {
            savedPath = SoloTestConfig.DefaultOpponentSnapshotPath;
            if (!SnapshotSerializer.TryCaptureAndSerialize(out var snap, out string json, out string err))
            {
                status = err;
                return false;
            }

            try
            {
                Directory.CreateDirectory(SoloTestConfig.SnapshotsDirectory);
                File.WriteAllText(savedPath, json);

                int year = snap.WaveData?.WaveNumber ?? 0;
                if (year > 0)
                {
                    File.WriteAllText(SoloTestConfig.GetYearOpponentSnapshotPath(year), json);
                }

                status = $"Saved opponent snapshot ({SnapshotSerializer.DescribeSnapshot(snap)})";
                return true;
            }
            catch (Exception ex)
            {
                status = $"Failed writing snapshot file: {ex.Message}";
                return false;
            }
        }

        private static void SaveDebugSnapshot(string json, string fileName)
        {
            try
            {
                string dir = Path.Combine(SoloTestConfig.SnapshotsDirectory, "captures");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, fileName), json);
            }
            catch
            {
                // Non-fatal debug capture failure
            }
        }
    }
}
#endif
