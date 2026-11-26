#if ENABLE_SOLO_TEST_SUITE
using System;
using BepInEx.Unity.IL2CPP;
using _9_Kings_Mod.Networking;
using UnityEngine;
using UnityEngine.InputSystem;

namespace _9_Kings_Mod.Testing
{
    /// <summary>
    /// Single clean bootstrap entry point for the Solo Test Suite.
    /// To remove the test suite completely, delete the Testing/ folder and
    /// remove ENABLE_SOLO_TEST_SUITE from the .csproj.
    /// </summary>
    public static class SoloTestBootstrap
    {
        public static void Attach(BasePlugin plugin)
        {
            plugin.AddComponent<SoloTestSuitePanel>();
        }
    }

    /// <summary>
    /// Self-contained top-right IMGUI panel (hotkey F10) for debugging solo matches
    /// as if playing live against another Steam user. Uses only verified-unstripped
    /// IMGUI methods (GUI.DrawTexture, GUI.Label, GUI.color, Texture2D.whiteTexture).
    /// </summary>
    public class SoloTestSuitePanel : MonoBehaviour
    {
        public SoloTestSuitePanel(IntPtr ptr) : base(ptr) { }

        private static readonly int[] LatencyPresets = { 0, 60, 250, 1200 };

        private SoloTestConfig _config;
        private SoloLoopbackTransport _transport;
        private bool _visible = false; // Starts collapsed as a top-right [Solo Test F10] pill
        private Vector2 _mouseGuiPos;
        private bool _clickPending;
        private Vector2 _clickGuiPos;

        private static readonly Color BgColor = new(0.10f, 0.08f, 0.13f, 0.92f);
        private static readonly Color HeaderColor = new(0.22f, 0.14f, 0.30f, 0.98f);
        private static readonly Color BorderColor = new(0.62f, 0.45f, 0.82f, 0.90f);
        private static readonly Color BtnNormalColor = new(0.24f, 0.18f, 0.34f, 0.95f);
        private static readonly Color BtnHoverColor = new(0.36f, 0.26f, 0.50f, 0.98f);
        private static readonly Color BtnActiveColor = new(0.16f, 0.42f, 0.28f, 0.96f);
        private static readonly Color BtnActiveHoverColor = new(0.22f, 0.56f, 0.36f, 0.98f);
        private static readonly Color BtnWarnColor = new(0.48f, 0.20f, 0.16f, 0.95f);
        private static readonly Color BtnWarnHoverColor = new(0.64f, 0.26f, 0.20f, 0.98f);
        private static readonly Color LogBgColor = new(0.05f, 0.04f, 0.07f, 0.90f);

        private void Awake()
        {
            _config = new SoloTestConfig();
            _transport = new SoloLoopbackTransport(_config);
            Plugin.Log?.LogInfo("SoloTestSuitePanel loaded. Press F10 (or click top-right pill) to open Solo Test Suite.");
        }

        private void Update()
        {
            _transport?.Update();

            try
            {
                var kb = Keyboard.current;
                if (kb != null && kb.f10Key != null && kb.f10Key.wasPressedThisFrame)
                {
                    _visible = !_visible;
                }

                var mouse = Mouse.current;
                if (mouse != null)
                {
                    Vector2 raw = mouse.position.ReadValue();
                    _mouseGuiPos = new Vector2(raw.x, Screen.height - raw.y);

                    if (mouse.leftButton != null && mouse.leftButton.wasPressedThisFrame)
                    {
                        _clickPending = true;
                        _clickGuiPos = _mouseGuiPos;
                    }
                }
            }
            catch
            {
                // Ignore transient InputSystem null states during scene loads
            }
        }

        private void OnApplicationQuit()
        {
            StopSoloSimulation();
        }

        private void OnGUI()
        {
            try
            {
                if (!_visible)
                {
                    bool simActive = PvPTransportHost.IsOverridden;
                    string pillText = simActive ? "Solo Sim: ON [F10]" : "Solo Test [F10]";
                    var pillRect = new Rect(Screen.width - 156f, 14f, 142f, 26f);
                    if (DrawButton(pillRect, pillText, accent: simActive))
                        _visible = true;
                    _clickPending = false;
                    return;
                }

                DrawPanel();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[SoloTestSuitePanel] OnGUI error: {ex}");
            }
            finally
            {
                _clickPending = false;
            }
        }

        private void DrawPanel()
        {
            const float panelW = 410f;
            const float panelH = 540f;
            const float pad = 10f;
            float panelX = Math.Max(16f, Screen.width - panelW - 16f);
            const float panelY = 16f;
            float innerX = panelX + pad;
            float innerW = panelW - pad * 2f;

            var panelRect = new Rect(panelX, panelY, panelW, panelH);
            DrawFilledRectWithBorder(panelRect, BgColor, BorderColor);

            // Header
            DrawFilledRect(new Rect(panelX, panelY, panelW, 30f), HeaderColor);
            DrawLabel(new Rect(innerX, panelY + 5f, innerW - 76f, 22f), "Solo PvP Test Suite (Isolated)");
            if (DrawButton(new Rect(panelX + panelW - 72f, panelY + 4f, 64f, 22f), "Hide [F10]"))
            {
                _visible = false;
                return;
            }

            float y = panelY + 38f;
            bool simRunning = _transport.State == PvPConnectionState.Connected && PvPTransportHost.IsOverridden;

            // Active Transport Status
            DrawLabel(new Rect(innerX, y, innerW, 20f),
                $"Active Transport: {PvPTransportHost.Active.TransportName}");
            y += 20f;

            string pingStr = _transport.LastPingMs >= 0 ? $"{_transport.LastPingMs} ms" : "--";
            DrawLabel(new Rect(innerX, y, innerW, 20f),
                $"Sim State: {_transport.State}  |  RTT: {pingStr}  |  TX/RX: {_transport.TotalPacketsSent}/{_transport.TotalPacketsReceived}");
            y += 22f;

            // Start / Stop Solo Simulation
            if (!simRunning)
            {
                if (DrawButton(new Rect(innerX, y, innerW, 28f), "Start Solo Match Simulation (Override Transport)", accent: true))
                    StartSoloSimulation();
            }
            else
            {
                if (DrawButton(new Rect(innerX, y, innerW, 28f), "Stop Solo Simulation (Restore Steam P2P)", warn: true))
                    StopSoloSimulation();
            }
            y += 34f;

            // Moddable Configuration Controls
            float halfW = (innerW - 8f) * 0.5f;

            if (DrawButton(new Rect(innerX, y, halfW, 24f), $"Role: {(_config.LocalIsHost ? "Host" : "Guest")}"))
            {
                _config.LocalIsHost = !_config.LocalIsHost;
                _transport.AddLog($"Switched local role -> {(_config.LocalIsHost ? "Host" : "Guest")}");
            }

            if (DrawButton(new Rect(innerX + halfW + 8f, y, halfW, 24f), $"Latency: {_config.SimulatedLatencyMs}ms (1-way)"))
            {
                CycleLatency();
            }
            y += 28f;

            if (DrawButton(new Rect(innerX, y, halfW, 24f), $"Ready: {_config.ReadyMode}"))
            {
                CycleReadyMode();
            }

            if (DrawButton(new Rect(innerX + halfW + 8f, y, halfW, 24f), $"Bot: {_config.SnapshotStrategy}"))
            {
                CycleSnapshotStrategy();
            }
            y += 28f;

            if (DrawButton(new Rect(innerX, y, innerW, 24f),
                $"Save Captured Snapshots to Disk: {(_config.CaptureSnapshotsToDisk ? "ON" : "OFF")}"))
            {
                _config.CaptureSnapshotsToDisk = !_config.CaptureSnapshotsToDisk;
            }
            y += 30f;

            // Simulation Test Actions
            DrawLabel(new Rect(innerX, y, innerW, 20f), "--- Simulated Opponent Actions ---");
            y += 22f;

            float thirdW = (innerW - 12f) / 3f;

            if (DrawButton(new Rect(innerX, y, thirdW, 25f), "Ping Bot"))
            {
                if (EnsureSimRunning()) _transport.SendPing();
            }

            if (DrawButton(new Rect(innerX + thirdW + 6f, y, thirdW, 25f), "Send Ready"))
            {
                if (EnsureSimRunning()) _transport.SendText(PvPPacketType.ReadyState, "local_ready");
            }

            bool waitingManual = _transport.Bot.IsWaitingForManualReady;
            if (DrawButton(new Rect(innerX + (thirdW + 6f) * 2f, y, thirdW, 25f), "Force Bot Ready", accent: waitingManual))
            {
                if (EnsureSimRunning()) _transport.Bot.ForceBotReady();
            }
            y += 30f;

            if (DrawButton(new Rect(innerX, y, halfW, 26f), "Snap Round-Trip Test"))
            {
                RunSnapshotRoundTripTest();
            }

            if (DrawButton(new Rect(innerX + halfW + 8f, y, halfW, 26f), "Save Board JSON"))
            {
                SoloBotOpponent.SaveCurrentBoardAsOpponentFile(out _, out string status);
                _transport.AddLog(status);
            }
            y += 30f;

            if (DrawButton(new Rect(innerX, y, halfW, 25f), "100KB Chunk Test"))
            {
                if (EnsureSimRunning())
                {
                    byte[] raw = new byte[100 * 1024];
                    new System.Random(1337).NextBytes(raw);
                    _transport.SendPacket(PvPPacketType.ChatMessage, raw, compress: true);
                }
            }

            if (DrawButton(new Rect(innerX + halfW + 8f, y, halfW, 25f), "Sim Bot Disconnect", warn: true))
            {
                if (simRunning) _transport.SimulateOpponentDisconnect();
            }
            y += 32f;

            // Telemetry + Log
            DrawLabel(new Rect(innerX, y, innerW, 20f),
                $"Last TX: {_transport.LastOutboundRawBytes}B raw -> {_transport.LastOutboundWireBytes}B wire ({_transport.LastOutboundChunks} ch)");
            y += 20f;

            float logHeight = (panelY + panelH - pad) - y;
            if (logHeight > 40f)
            {
                var logRect = new Rect(innerX, y, innerW, logHeight);
                DrawFilledRectWithBorder(logRect, LogBgColor, BorderColor);

                var logs = _transport.RecentLogs;
                const float lineH = 18f;
                int maxLines = Math.Max(1, (int)((logHeight - 8f) / lineH));
                int startIdx = Math.Max(0, logs.Count - maxLines);

                float ly = y + 4f;
                for (int i = startIdx; i < logs.Count; i++)
                {
                    DrawLabel(new Rect(innerX + 6f, ly, innerW - 12f, lineH), logs[i]);
                    ly += lineH;
                }
            }
        }

        private void StartSoloSimulation()
        {
            PvPTransportHost.SetOverride(_transport);
            _transport.StartSimulation();
        }

        private void StopSoloSimulation()
        {
            if (_transport != null && _transport.State != PvPConnectionState.Disconnected)
                _transport.Disconnect();

            if (ReferenceEquals(PvPTransportHost.Active, _transport))
                PvPTransportHost.ClearOverride();
        }

        private bool EnsureSimRunning()
        {
            if (_transport.State == PvPConnectionState.Connected && PvPTransportHost.IsOverridden)
                return true;

            StartSoloSimulation();
            return true;
        }

        private void RunSnapshotRoundTripTest()
        {
            EnsureSimRunning();

            if (!SnapshotSerializer.TryCaptureAndSerialize(out var snap, out string json, out string error))
            {
                _transport.AddLog($"Snapshot capture skipped: {error}");
                return;
            }

            _transport.AddLog($"Captured local board: {SnapshotSerializer.DescribeSnapshot(snap)} ({json.Length} chars)");
            _transport.SendText(PvPPacketType.KingdomSnapshot, json, compress: true);
        }

        private void CycleLatency()
        {
            int idx = Array.IndexOf(LatencyPresets, _config.SimulatedLatencyMs);
            _config.SimulatedLatencyMs = LatencyPresets[(idx + 1) % LatencyPresets.Length];
            _transport.AddLog($"Simulated one-way latency -> {_config.SimulatedLatencyMs} ms");
        }

        private void CycleReadyMode()
        {
            _config.ReadyMode = _config.ReadyMode switch
            {
                BotReadyMode.AutoDelay => BotReadyMode.Instant,
                BotReadyMode.Instant => BotReadyMode.Manual,
                _ => BotReadyMode.AutoDelay
            };
            _transport.AddLog($"Bot ReadyMode -> {_config.ReadyMode}");
        }

        private void CycleSnapshotStrategy()
        {
            _config.SnapshotStrategy = _config.SnapshotStrategy switch
            {
                BotSnapshotStrategy.MirrorSelf => BotSnapshotStrategy.DelayedMirror,
                BotSnapshotStrategy.DelayedMirror => BotSnapshotStrategy.FromDiskFile,
                _ => BotSnapshotStrategy.MirrorSelf
            };
            _transport.AddLog($"Bot SnapshotStrategy -> {_config.SnapshotStrategy}");
        }

        private bool DrawButton(Rect rect, string label, bool accent = false, bool warn = false)
        {
            bool hovered = RectContains(rect, _mouseGuiPos);
            Color fill;
            if (warn)
                fill = hovered ? BtnWarnHoverColor : BtnWarnColor;
            else if (accent)
                fill = hovered ? BtnActiveHoverColor : BtnActiveColor;
            else
                fill = hovered ? BtnHoverColor : BtnNormalColor;

            DrawFilledRectWithBorder(rect, fill, BorderColor);
            DrawLabel(new Rect(rect.x + 7f, rect.y + Math.Max(1f, (rect.height - 20f) * 0.5f), rect.width - 14f, 20f), label);

            if (_clickPending && RectContains(rect, _clickGuiPos))
            {
                _clickPending = false;
                return true;
            }

            return false;
        }

        private static bool RectContains(Rect r, Vector2 p) =>
            p.x >= r.x && p.x <= r.x + r.width && p.y >= r.y && p.y <= r.y + r.height;

        private static void DrawLabel(Rect rect, string text)
        {
            Color prev = GUI.color;
            GUI.color = Color.white;
            GUI.Label(rect, text);
            GUI.color = prev;
        }

        private static void DrawFilledRect(Rect rect, Color color)
        {
            Color prev = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = prev;
        }

        private static void DrawFilledRectWithBorder(Rect rect, Color fill, Color border)
        {
            DrawFilledRect(rect, fill);
            DrawFilledRect(new Rect(rect.x, rect.y, rect.width, 1f), border);
            DrawFilledRect(new Rect(rect.x, rect.y + rect.height - 1f, rect.width, 1f), border);
            DrawFilledRect(new Rect(rect.x, rect.y, 1f, rect.height), border);
            DrawFilledRect(new Rect(rect.x + rect.width - 1f, rect.y, 1f, rect.height), border);
        }
    }
}
#endif

