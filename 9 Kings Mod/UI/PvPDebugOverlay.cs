using System;
using _9_Kings_Mod.Gameplay;
using _9_Kings_Mod.Networking;
using UnityEngine;
using UnityEngine.InputSystem;

namespace _9_Kings_Mod.UI
{
    /// <summary>
    /// Persistent Unity MonoBehaviour that pumps SteamPvPManager each frame
    /// and renders a toggleable (F9) 1v1 PvP lobby/test panel using ONLY
    /// verified-unstripped IMGUI calls (GUI.DrawTexture, GUI.Label, GUI.color,
    /// Texture2D.whiteTexture, GUIUtility.systemCopyBuffer) + InputSystem Mouse/Keyboard.
    /// </summary>
    public class PvPDebugOverlay : MonoBehaviour
    {
        public PvPDebugOverlay(IntPtr ptr) : base(ptr) { }

        private bool _visible = true;
        private bool _matchOverModalDismissed;
        private Vector2 _mouseGuiPos;
        private bool _clickPending;
        private Vector2 _clickGuiPos;

        private static readonly Color BgColor = new(0.08f, 0.09f, 0.12f, 0.92f);
        private static readonly Color HeaderColor = new(0.14f, 0.17f, 0.24f, 0.98f);
        private static readonly Color BorderColor = new(0.42f, 0.52f, 0.70f, 0.90f);
        private static readonly Color BtnNormalColor = new(0.18f, 0.24f, 0.34f, 0.95f);
        private static readonly Color BtnHoverColor = new(0.28f, 0.38f, 0.54f, 0.98f);
        private static readonly Color BtnDangerColor = new(0.42f, 0.16f, 0.16f, 0.95f);
        private static readonly Color BtnDangerHoverColor = new(0.58f, 0.22f, 0.22f, 0.98f);
        private static readonly Color LogBgColor = new(0.04f, 0.05f, 0.07f, 0.90f);

        private void Awake()
        {
            SteamPvPManager.Instance.Initialize();
            PvPMatchController.Instance.Initialize();
            Plugin.Log?.LogInfo("PvPDebugOverlay active. Press F9 to toggle the 1v1 PvP lobby panel.");
        }

        private void Update()
        {
            SteamPvPManager.Instance.Update();
            PvPMatchController.Instance.Update();

            try
            {
                var kb = Keyboard.current;
                if (kb != null && kb.f9Key != null && kb.f9Key.wasPressedThisFrame)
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
                // Ignore if InputSystem devices are temporarily unavailable during scene transitions
            }
        }

        private void OnApplicationQuit()
        {
            SteamPvPManager.Instance.LeaveLobby();
        }

        private void OnGUI()
        {
            try
            {
                DrawMatchHudBanner();
                DrawMatchOverModal();

                if (!_visible)
                {
                    var pillRect = new Rect(14f, 14f, 128f, 26f);
                    if (DrawButton(pillRect, "PvP Lobby [F9]"))
                        _visible = true;
                    _clickPending = false;
                    return;
                }

                DrawMainPanel();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[PvPDebugOverlay] OnGUI error: {ex}");
            }
            finally
            {
                // Always clear click after one GUI pass so a single click never double-fires
                _clickPending = false;
            }
        }

        private void DrawMatchHudBanner()
        {
            var match = PvPMatchController.Instance;
            if (string.IsNullOrEmpty(match.StatusBanner)) return;

            bool waiting = match.IsMatchActive && match.TurnPhase == PvPTurnPhase.ClashWaitingForOpponent;
            bool clashLive = match.IsMatchActive && (match.TurnPhase == PvPTurnPhase.ClashInBattle || match.TurnPhase == PvPTurnPhase.ClashReadyToStart);
            bool matchOver = match.IsMatchActive && match.TurnPhase == PvPTurnPhase.MatchOver;

            float bannerW = waiting ? 700f : 640f;
            float bannerH = 32f;
            float bannerX = (Screen.width - bannerW) * 0.5f;
            float bannerY = 12f;

            var rect = new Rect(bannerX, bannerY, bannerW, bannerH);
            Color fill;
            if (matchOver)
            {
                fill = match.MatchOutcome == PvPMatchOutcome.Victory
                    ? new Color(0.10f, 0.36f, 0.16f, 0.96f)
                    : new Color(0.42f, 0.12f, 0.12f, 0.96f);
            }
            else if (waiting)
            {
                fill = new Color(0.32f, 0.22f, 0.06f, 0.95f);
            }
            else if (clashLive)
            {
                fill = new Color(0.38f, 0.12f, 0.20f, 0.95f);
            }
            else
            {
                fill = HeaderColor;
            }

            DrawFilledRectWithBorder(rect, fill, BorderColor);

            bool showResultsReopen = matchOver && _matchOverModalDismissed;
            if (!matchOver)
                _matchOverModalDismissed = false;

            float textW = (waiting || showResultsReopen) ? bannerW - 140f : bannerW - 20f;
            DrawLabel(new Rect(bannerX + 10f, bannerY + 6f, textW, 22f), match.StatusBanner);

            if (waiting)
            {
                if (DrawButton(new Rect(bannerX + bannerW - 102f, bannerY + 4f, 94f, 24f), "Force Start", danger: true))
                {
                    match.ForceStartBattleNow();
                }
            }
            else if (showResultsReopen)
            {
                if (DrawButton(new Rect(bannerX + bannerW - 130f, bannerY + 4f, 122f, 24f), "Match Results"))
                {
                    _matchOverModalDismissed = false;
                }
            }

            // Prominent non-blocking Clash Result Toast directly below the top HUD banner
            if (match.HasActiveClashToast && !matchOver)
            {
                float toastW = 680f;
                float toastH = 54f;
                float toastX = (Screen.width - toastW) * 0.5f;
                float toastY = bannerY + bannerH + 8f;

                Color toastBg = match.ClashToastTone switch
                {
                    1 => new Color(0.08f, 0.34f, 0.14f, 0.96f),   // Win (Green)
                    -1 => new Color(0.44f, 0.10f, 0.10f, 0.96f),  // Loss (Red)
                    2 => new Color(0.36f, 0.27f, 0.06f, 0.96f),   // Draw (Gold)
                    _ => new Color(0.14f, 0.22f, 0.36f, 0.96f)    // Waiting
                };

                Color toastBorder = match.ClashToastTone switch
                {
                    1 => new Color(0.35f, 0.85f, 0.45f, 0.98f),
                    -1 => new Color(0.92f, 0.35f, 0.35f, 0.98f),
                    2 => new Color(0.95f, 0.78f, 0.30f, 0.98f),
                    _ => BorderColor
                };

                DrawFilledRectWithBorder(new Rect(toastX, toastY, toastW, toastH), toastBg, toastBorder);
                DrawLabel(new Rect(toastX + 14f, toastY + 6f, toastW - 28f, 22f), match.ClashToastTitle);
                if (!string.IsNullOrEmpty(match.ClashToastSubtitle))
                {
                    DrawLabel(new Rect(toastX + 14f, toastY + 28f, toastW - 28f, 20f), match.ClashToastSubtitle);
                }
            }
        }

        private void DrawMatchOverModal()
        {
            var match = PvPMatchController.Instance;
            if (!match.IsMatchActive || match.TurnPhase != PvPTurnPhase.MatchOver || _matchOverModalDismissed)
                return;

            // Subtle translucent backdrop
            DrawFilledRect(new Rect(0f, 0f, Screen.width, Screen.height), new Color(0.02f, 0.03f, 0.05f, 0.62f));

            const float modalW = 540f;
            const float modalH = 400f;
            float modalX = (Screen.width - modalW) * 0.5f;
            float modalY = (Screen.height - modalH) * 0.5f;
            const float pad = 16f;
            float innerX = modalX + pad;
            float innerW = modalW - pad * 2f;

            Color accentBorder;
            Color headerBg;
            string headline;

            switch (match.MatchOutcome)
            {
                case PvPMatchOutcome.Victory:
                    accentBorder = new Color(0.32f, 0.88f, 0.46f, 0.98f);
                    headerBg = new Color(0.10f, 0.38f, 0.18f, 0.98f);
                    headline = "=== 1v1 VICTORY! ===";
                    break;
                case PvPMatchOutcome.Defeat:
                    accentBorder = new Color(0.92f, 0.34f, 0.34f, 0.98f);
                    headerBg = new Color(0.44f, 0.12f, 0.12f, 0.98f);
                    headline = "=== 1v1 DEFEAT ===";
                    break;
                default:
                    accentBorder = new Color(0.95f, 0.78f, 0.30f, 0.98f);
                    headerBg = new Color(0.38f, 0.28f, 0.08f, 0.98f);
                    headline = "=== 1v1 MATCH DRAW ===";
                    break;
            }

            DrawFilledRectWithBorder(new Rect(modalX, modalY, modalW, modalH), BgColor, accentBorder);
            DrawFilledRect(new Rect(modalX + 1f, modalY + 1f, modalW - 2f, 44f), headerBg);
            DrawLabel(new Rect(innerX, modalY + 12f, innerW, 24f), headline);

            float y = modalY + 56f;
            string oppName = !string.IsNullOrEmpty(PvPTransportHost.Active?.OpponentName)
                ? PvPTransportHost.Active.OpponentName
                : "Opponent";

            if (!string.IsNullOrEmpty(match.MatchOverReason))
            {
                DrawLabel(new Rect(innerX, y, innerW, 22f), match.MatchOverReason);
                y += 24f;
            }

            DrawLabel(new Rect(innerX, y, innerW, 22f),
                $"Final Hearts: You {match.LocalHearts}  -  {match.OpponentHearts} {oppName}   |   Clashes: {match.ClashesCompleted}   |   Year {match.CurrentWaveNumber}");
            y += 26f;

            if (match.OpponentWantsRematch)
            {
                DrawFilledRectWithBorder(
                    new Rect(innerX, y, innerW, 24f),
                    new Color(0.12f, 0.32f, 0.20f, 0.95f),
                    new Color(0.35f, 0.85f, 0.45f, 0.95f));
                DrawLabel(new Rect(innerX + 10f, y + 3f, innerW - 20f, 20f), $"{oppName} is ready for a Rematch!");
                y += 30f;
            }

            // Clash-by-Clash history box
            DrawLabel(new Rect(innerX, y, innerW, 20f), "Clash History:");
            y += 20f;

            float buttonsAreaH = 82f;
            float historyH = Math.Max(60f, (modalY + modalH - pad - buttonsAreaH) - y);
            DrawFilledRectWithBorder(new Rect(innerX, y, innerW, historyH), LogBgColor, BorderColor);

            var history = match.ClashHistory;
            if (history.Count == 0)
            {
                DrawLabel(new Rect(innerX + 10f, y + 8f, innerW - 20f, 20f), "No clashes completed before match ended.");
            }
            else
            {
                const float rowH = 19f;
                int maxRows = Math.Max(1, (int)((historyH - 8f) / rowH));
                int start = Math.Max(0, history.Count - maxRows);
                float ry = y + 4f;
                for (int i = start; i < history.Count; i++)
                {
                    var h = history[i];
                    string youRes = h.LocalWon ? "Defended" : "Fell";
                    string oppRes = h.OpponentWon ? "Defended" : "Fell";
                    string line = $"Y{h.Wave}: {h.Summary}  [{youRes} vs {oppRes}] -> {h.LocalHeartsAfter}-{h.OpponentHeartsAfter}";
                    DrawLabel(new Rect(innerX + 8f, ry, innerW - 16f, rowH), line);
                    ry += rowH;
                }
            }

            // Bottom action buttons
            float btnY = modalY + modalH - pad - 68f;
            float halfW = (innerW - 10f) * 0.5f;

            if (DrawButton(new Rect(innerX, btnY, halfW, 32f), "Rematch (Keep Lobby)"))
            {
                match.RequestRematchAndGoToKingSelection();
                return;
            }

            if (DrawButton(new Rect(innerX + halfW + 10f, btnY, halfW, 32f), "Return to Main Menu"))
            {
                match.ReturnToMainMenuFromMatchOver();
                return;
            }

            btnY += 38f;
            if (DrawButton(new Rect(innerX, btnY, innerW, 24f), "Hide Modal (Inspect Final Board)"))
            {
                _matchOverModalDismissed = true;
            }
        }

        private void DrawMainPanel()
        {
            var mgr = SteamPvPManager.Instance;

            const float panelX = 16f;
            const float panelY = 16f;
            const float panelW = 390f;
            const float panelH = 540f;
            const float pad = 10f;
            float innerX = panelX + pad;
            float innerW = panelW - pad * 2f;

            var panelRect = new Rect(panelX, panelY, panelW, panelH);
            DrawFilledRectWithBorder(panelRect, BgColor, BorderColor);

            // Header bar
            var headerRect = new Rect(panelX, panelY, panelW, 30f);
            DrawFilledRect(headerRect, HeaderColor);
            DrawLabel(new Rect(innerX, panelY + 5f, innerW - 76f, 22f),
                $"Nine Kings 1v1 PvP v{MyPluginInfo.PLUGIN_VERSION}");
            if (DrawButton(new Rect(panelX + panelW - 72f, panelY + 4f, 64f, 22f), "Hide [F9]"))
            {
                _visible = false;
                return;
            }

            float y = panelY + 38f;

            // Status info
            string localText = mgr.LocalSteamId != 0
                ? $"{mgr.LocalName} ({mgr.LocalSteamId})"
                : "Waiting for Steam...";
            DrawLabel(new Rect(innerX, y, innerW, 20f), $"You: {localText}");
            y += 20f;

            DrawLabel(new Rect(innerX, y, innerW, 20f), $"State: {mgr.State}");
            y += 20f;

            if (mgr.CurrentLobbyId != 0)
            {
                DrawLabel(new Rect(innerX, y, innerW - 68f, 22f),
                    $"Lobby: {mgr.CurrentLobbyId} ({(mgr.IsHost ? "Host" : "Guest")})");
                if (DrawButton(new Rect(innerX + innerW - 62f, y, 62f, 22f), "Copy ID"))
                {
                    GUIUtility.systemCopyBuffer = mgr.CurrentLobbyId.ToString();
                }
                y += 24f;
            }

            if (mgr.OpponentSteamId != 0)
            {
                string pingStr = mgr.LastPingMs >= 0 ? $"{mgr.LastPingMs} ms" : "...";
                DrawLabel(new Rect(innerX, y, innerW, 20f),
                    $"Opponent: {mgr.OpponentName}  |  Ping: {pingStr}");
                y += 22f;
            }

            y += 6f;

            // Primary Lobby Buttons
            if (mgr.CurrentLobbyId == 0)
            {
                float halfW = (innerW - 8f) * 0.5f;
                if (DrawButton(new Rect(innerX, y, halfW, 28f), "Host 1v1 Lobby"))
                    mgr.HostLobby(friendsOnly: true);

                if (DrawButton(new Rect(innerX + halfW + 8f, y, halfW, 28f), "Join Clipboard ID"))
                {
                    string clip = (GUIUtility.systemCopyBuffer ?? string.Empty).Trim();
                    if (ulong.TryParse(clip, out ulong parsedId) && parsedId != 0)
                        mgr.JoinLobby(parsedId);
                    else
                        Plugin.Log?.LogWarning($"[PvP] Clipboard does not contain a valid Lobby ID: '{clip}'");
                }
                y += 34f;

                if (DrawButton(new Rect(innerX, y, innerW, 26f), "Scan Friends' Lobbies"))
                    mgr.RefreshFriendLobbies();
                y += 32f;

                // Friends currently in a lobby (up to 4 shown)
                var friends = mgr.FriendLobbies;
                int shown = Math.Min(friends.Count, 4);
                for (int i = 0; i < shown; i++)
                {
                    var f = friends[i];
                    DrawLabel(new Rect(innerX, y + 2f, innerW - 68f, 22f), $"{f.FriendName} ({f.LobbyId})");
                    if (DrawButton(new Rect(innerX + innerW - 62f, y, 62f, 22f), "Join"))
                        mgr.JoinLobby(f.LobbyId);
                    y += 25f;
                }
            }
            else
            {
                float halfW = (innerW - 8f) * 0.5f;
                if (DrawButton(new Rect(innerX, y, halfW, 28f), "Invite Friend"))
                    mgr.OpenInviteOverlay();

                if (DrawButton(new Rect(innerX + halfW + 8f, y, halfW, 28f), "Leave Lobby", danger: true))
                    mgr.LeaveLobby();
                y += 34f;
            }

            // 1v1 Match, Mode & Seed Controls (Host configures; Guest sees read-only synced rules)
            var match = PvPMatchController.Instance;
            var activeTransport = PvPTransportHost.Active;
            if (activeTransport.State == PvPConnectionState.Connected)
            {
                bool isHost = activeTransport.IsHost;
                y += 4f;
                string seedInfo = match.Rules.UseSharedSeed ? $"Seed: {match.SharedSeed}" : "Seeds: Independent";
                DrawLabel(new Rect(innerX, y, innerW, 20f),
                    $"1v1 ({activeTransport.TransportName}) | {seedInfo} | {match.Rules.StartingHearts} HP");
                y += 22f;

                if (isHost)
                {
                    float halfBtn = (innerW - 8f) * 0.5f;
                    if (DrawButton(new Rect(innerX, y, halfBtn, 24f),
                        match.IsPvPModeArmed ? "1v1 Mode: ARMED" : "1v1 Mode: OFF"))
                    {
                        match.SetPvPModeArmed(!match.IsPvPModeArmed);
                    }

                    if (DrawButton(new Rect(innerX + halfBtn + 8f, y, halfBtn, 24f),
                        match.Rules.UseSharedSeed ? "Shared Seed: ON" : "Shared Seed: OFF"))
                    {
                        match.ToggleSharedSeed();
                    }
                    y += 28f;

                    if (match.Rules.UseSharedSeed)
                    {
                        if (DrawButton(new Rect(innerX, y, halfBtn, 24f), $"Rules: {match.Rules.ModeDisplayName}"))
                            match.CycleGameMode();

                        if (DrawButton(new Rect(innerX + halfBtn + 8f, y, halfBtn, 24f), "Reroll Seed"))
                            match.RerollSharedSeed();
                    }
                    else
                    {
                        if (DrawButton(new Rect(innerX, y, innerW, 24f), $"Rules: {match.Rules.ModeDisplayName}"))
                            match.CycleGameMode();
                    }
                    y += 28f;

                    string tieLabel = match.Rules.TieBreaker == PvPTieBreakerMode.DrawOnDoubleWin
                        ? "Double-Win: Draw"
                        : "Double-Win: Faster";
                    if (DrawButton(new Rect(innerX, y, halfBtn, 24f), tieLabel))
                        match.ToggleTieBreaker();

                    if (DrawButton(new Rect(innerX + halfBtn + 8f, y, halfBtn, 24f), $"PvE Diff: {match.GetSyncedDifficultyDisplayName()}"))
                        match.CyclePvEDifficulty();
                    y += 28f;
                }
                else
                {
                    string tieLabel = match.Rules.TieBreaker == PvPTieBreakerMode.DrawOnDoubleWin ? "Draw" : "Faster Wins";
                    string armedLabel = match.IsPvPModeArmed ? "ARMED" : "OFF";
                    DrawLabel(new Rect(innerX, y, innerW, 20f),
                        $"Host Rules ({armedLabel}): {match.Rules.ModeDisplayName}");
                    y += 20f;
                    DrawLabel(new Rect(innerX, y, innerW, 20f),
                        $"PvE Diff: {match.GetSyncedDifficultyDisplayName()}  |  Double-Win: {tieLabel}");
                    y += 22f;
                }

                if (DrawButton(new Rect(innerX, y, innerW, 22f),
                    match.AutoSlowClashTo1x ? "Clash Auto-1x Speed: ON (local)" : "Clash Auto-1x Speed: OFF (local)"))
                {
                    match.AutoSlowClashTo1x = !match.AutoSlowClashTo1x;
                }
                y += 26f;

                if (!match.IsMatchActive && match.IsPvPModeArmed)
                {
                    DrawLabel(new Rect(innerX, y, innerW, 18f), "Ready! Both players: Play -> Pick King -> Start");
                    y += 20f;
                }
            }

            // P2P Messaging Tests (when Steam connected)
            if (mgr.State == PvPConnectionState.Connected)
            {
                y += 4f;
                DrawLabel(new Rect(innerX, y, innerW, 20f), "--- P2P Messaging Tests ---");
                y += 22f;

                float thirdW = (innerW - 12f) / 3f;
                if (DrawButton(new Rect(innerX, y, thirdW, 26f), "Send Ping"))
                    mgr.SendPing();

                if (DrawButton(new Rect(innerX + thirdW + 6f, y, thirdW, 26f), "Send Hello"))
                    mgr.SendText(PvPPacketType.ChatMessage, $"Hello from {mgr.LocalName}!");

                if (DrawButton(new Rect(innerX + (thirdW + 6f) * 2f, y, thirdW, 26f), "100KB Test"))
                {
                    byte[] raw = new byte[100 * 1024];
                    new System.Random(42).NextBytes(raw);
                    bool sent = mgr.SendPacket(PvPPacketType.KingdomSnapshot, raw, compress: true);
                    Plugin.Log?.LogInfo($"[PvP] Sent 100KB chunked test packet: {sent}");
                }
                y += 32f;
            }

            // Event Log box
            y += 6f;
            DrawLabel(new Rect(innerX, y, innerW, 20f), "Event Log:");
            y += 20f;

            float logHeight = (panelY + panelH - pad) - y;
            if (logHeight > 40f)
            {
                var logRect = new Rect(innerX, y, innerW, logHeight);
                DrawFilledRectWithBorder(logRect, LogBgColor, BorderColor);

                var logs = mgr.RecentLogs;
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

        private bool DrawButton(Rect rect, string label, bool danger = false)
        {
            bool hovered = RectContains(rect, _mouseGuiPos);
            Color fill = danger
                ? (hovered ? BtnDangerHoverColor : BtnDangerColor)
                : (hovered ? BtnHoverColor : BtnNormalColor);

            DrawFilledRectWithBorder(rect, fill, BorderColor);

            // Centered-ish padding for unstripped GUI.Label(Rect, string)
            DrawLabel(new Rect(rect.x + 8f, rect.y + Math.Max(1f, (rect.height - 20f) * 0.5f), rect.width - 16f, 20f), label);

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
            // 1px border
            DrawFilledRect(new Rect(rect.x, rect.y, rect.width, 1f), border);
            DrawFilledRect(new Rect(rect.x, rect.y + rect.height - 1f, rect.width, 1f), border);
            DrawFilledRect(new Rect(rect.x, rect.y, 1f, rect.height), border);
            DrawFilledRect(new Rect(rect.x + rect.width - 1f, rect.y, 1f, rect.height), border);
        }
    }
}
