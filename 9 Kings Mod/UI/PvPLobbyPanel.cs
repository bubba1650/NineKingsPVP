using System;
using _9_Kings_Mod.Gameplay;
using _9_Kings_Mod.Networking;
using UnityEngine;

namespace _9_Kings_Mod.UI
{
    /// <summary>
    /// Renders the toggleable (F9) 1v1 Steam P2P lobby, friend invite, synced match rules,
    /// P2P diagnostics, and live event log panel.
    /// </summary>
    internal sealed class PvPLobbyPanel
    {
        public void Draw(ImGuiTheme ui, ref bool visible)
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
            ImGuiTheme.DrawFilledRectWithBorder(panelRect, ui.BgColor, ui.BorderColor);

            // Header bar
            var headerRect = new Rect(panelX, panelY, panelW, 30f);
            ImGuiTheme.DrawFilledRect(headerRect, ui.HeaderColor);
            ImGuiTheme.DrawLabel(new Rect(innerX, panelY + 5f, innerW - 76f, 22f),
                $"Nine Kings 1v1 PvP v{MyPluginInfo.PLUGIN_VERSION}");
            if (ui.DrawButton(new Rect(panelX + panelW - 72f, panelY + 4f, 64f, 22f), "Hide [F9]"))
            {
                visible = false;
                return;
            }

            float y = panelY + 38f;

            // Status info
            string localText = mgr.LocalSteamId != 0
                ? $"{mgr.LocalName} ({mgr.LocalSteamId})"
                : "Waiting for Steam...";
            ImGuiTheme.DrawLabel(new Rect(innerX, y, innerW, 20f), $"You: {localText}");
            y += 20f;

            ImGuiTheme.DrawLabel(new Rect(innerX, y, innerW, 20f), $"State: {mgr.State}");
            y += 20f;

            if (mgr.CurrentLobbyId != 0)
            {
                ImGuiTheme.DrawLabel(new Rect(innerX, y, innerW - 68f, 22f),
                    $"Lobby: {mgr.CurrentLobbyId} ({(mgr.IsHost ? "Host" : "Guest")})");
                if (ui.DrawButton(new Rect(innerX + innerW - 62f, y, 62f, 22f), "Copy ID"))
                {
                    GUIUtility.systemCopyBuffer = mgr.CurrentLobbyId.ToString();
                }
                y += 24f;
            }

            if (mgr.OpponentSteamId != 0)
            {
                string pingStr = mgr.LastPingMs >= 0 ? $"{mgr.LastPingMs} ms" : "...";
                ImGuiTheme.DrawLabel(new Rect(innerX, y, innerW, 20f),
                    $"Opponent: {mgr.OpponentName}  |  Ping: {pingStr}");
                y += 22f;
            }

            y += 6f;

            // Primary Lobby Buttons
            if (mgr.CurrentLobbyId == 0)
            {
                float halfW = (innerW - 8f) * 0.5f;
                if (ui.DrawButton(new Rect(innerX, y, halfW, 28f), "Host 1v1 Lobby"))
                    mgr.HostLobby(friendsOnly: true);

                if (ui.DrawButton(new Rect(innerX + halfW + 8f, y, halfW, 28f), "Join Clipboard ID"))
                {
                    string clip = (GUIUtility.systemCopyBuffer ?? string.Empty).Trim();
                    if (ulong.TryParse(clip, out ulong parsedId) && parsedId != 0)
                        mgr.JoinLobby(parsedId);
                    else
                        Plugin.Log?.LogWarning($"[PvP] Clipboard does not contain a valid Lobby ID: '{clip}'");
                }
                y += 34f;

                if (ui.DrawButton(new Rect(innerX, y, innerW, 26f), "Scan Friends' Lobbies"))
                    mgr.RefreshFriendLobbies();
                y += 32f;

                var friends = mgr.FriendLobbies;
                int shown = Math.Min(friends.Count, 4);
                for (int i = 0; i < shown; i++)
                {
                    var f = friends[i];
                    ImGuiTheme.DrawLabel(new Rect(innerX, y + 2f, innerW - 68f, 22f), $"{f.FriendName} ({f.LobbyId})");
                    if (ui.DrawButton(new Rect(innerX + innerW - 62f, y, 62f, 22f), "Join"))
                        mgr.JoinLobby(f.LobbyId);
                    y += 25f;
                }
            }
            else
            {
                float halfW = (innerW - 8f) * 0.5f;
                if (ui.DrawButton(new Rect(innerX, y, halfW, 28f), "Invite Friend"))
                    mgr.OpenInviteOverlay();

                if (ui.DrawButton(new Rect(innerX + halfW + 8f, y, halfW, 28f), "Leave Lobby", danger: true))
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
                ImGuiTheme.DrawLabel(new Rect(innerX, y, innerW, 20f),
                    $"1v1 ({activeTransport.TransportName}) | {seedInfo} | {match.Rules.StartingHearts} HP");
                y += 22f;

                if (isHost)
                {
                    float halfBtn = (innerW - 8f) * 0.5f;
                    if (ui.DrawButton(new Rect(innerX, y, halfBtn, 24f),
                        match.IsPvPModeArmed ? "1v1 Mode: ARMED" : "1v1 Mode: OFF"))
                    {
                        match.SetPvPModeArmed(!match.IsPvPModeArmed);
                    }

                    if (ui.DrawButton(new Rect(innerX + halfBtn + 8f, y, halfBtn, 24f),
                        match.Rules.UseSharedSeed ? "Shared Seed: ON" : "Shared Seed: OFF"))
                    {
                        match.ToggleSharedSeed();
                    }
                    y += 28f;

                    if (match.Rules.UseSharedSeed)
                    {
                        if (ui.DrawButton(new Rect(innerX, y, halfBtn, 24f), $"Rules: {match.Rules.ModeDisplayName}"))
                            match.CycleGameMode();

                        if (ui.DrawButton(new Rect(innerX + halfBtn + 8f, y, halfBtn, 24f), "Reroll Seed"))
                            match.RerollSharedSeed();
                    }
                    else
                    {
                        if (ui.DrawButton(new Rect(innerX, y, innerW, 24f), $"Rules: {match.Rules.ModeDisplayName}"))
                            match.CycleGameMode();
                    }
                    y += 28f;

                    string tieLabel = match.Rules.TieBreaker == PvPTieBreakerMode.DrawOnDoubleWin
                        ? "Double-Win: Draw"
                        : "Double-Win: Faster";
                    if (ui.DrawButton(new Rect(innerX, y, halfBtn, 24f), tieLabel))
                        match.ToggleTieBreaker();

                    if (ui.DrawButton(new Rect(innerX + halfBtn + 8f, y, halfBtn, 24f), $"PvE Diff: {match.GetSyncedDifficultyDisplayName()}"))
                        match.CyclePvEDifficulty();
                    y += 28f;
                }
                else
                {
                    string tieLabel = match.Rules.TieBreaker == PvPTieBreakerMode.DrawOnDoubleWin ? "Draw" : "Faster Wins";
                    string armedLabel = match.IsPvPModeArmed ? "ARMED" : "OFF";
                    ImGuiTheme.DrawLabel(new Rect(innerX, y, innerW, 20f),
                        $"Host Rules ({armedLabel}): {match.Rules.ModeDisplayName}");
                    y += 20f;
                    ImGuiTheme.DrawLabel(new Rect(innerX, y, innerW, 20f),
                        $"PvE Diff: {match.GetSyncedDifficultyDisplayName()}  |  Double-Win: {tieLabel}");
                    y += 22f;
                }

                if (ui.DrawButton(new Rect(innerX, y, innerW, 22f),
                    match.AutoSlowClashTo1x ? "Clash Auto-1x Speed: ON (local)" : "Clash Auto-1x Speed: OFF (local)"))
                {
                    match.AutoSlowClashTo1x = !match.AutoSlowClashTo1x;
                }
                y += 26f;

                if (!match.IsMatchActive && match.IsPvPModeArmed)
                {
                    ImGuiTheme.DrawLabel(new Rect(innerX, y, innerW, 18f), "Ready! Both players: Play -> Pick King -> Start");
                    y += 20f;
                }
            }

            // P2P Messaging Tests (when Steam connected)
            if (mgr.State == PvPConnectionState.Connected)
            {
                y += 4f;
                ImGuiTheme.DrawLabel(new Rect(innerX, y, innerW, 20f), "--- P2P Messaging Tests ---");
                y += 22f;

                float thirdW = (innerW - 12f) / 3f;
                if (ui.DrawButton(new Rect(innerX, y, thirdW, 26f), "Send Ping"))
                    mgr.SendPing();

                if (ui.DrawButton(new Rect(innerX + thirdW + 6f, y, thirdW, 26f), "Send Hello"))
                    mgr.SendText(PvPPacketType.ChatMessage, $"Hello from {mgr.LocalName}!");

                if (ui.DrawButton(new Rect(innerX + (thirdW + 6f) * 2f, y, thirdW, 26f), "100KB Test"))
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
            ImGuiTheme.DrawLabel(new Rect(innerX, y, innerW, 20f), "Event Log:");
            y += 20f;

            float logHeight = (panelY + panelH - pad) - y;
            if (logHeight > 40f)
            {
                var logRect = new Rect(innerX, y, innerW, logHeight);
                ImGuiTheme.DrawFilledRectWithBorder(logRect, ui.LogBgColor, ui.BorderColor);

                var logs = mgr.RecentLogs;
                const float lineH = 18f;
                int maxLines = Math.Max(1, (int)((logHeight - 8f) / lineH));
                int startIdx = Math.Max(0, logs.Count - maxLines);

                float ly = y + 4f;
                for (int i = startIdx; i < logs.Count; i++)
                {
                    ImGuiTheme.DrawLabel(new Rect(innerX + 6f, ly, innerW - 12f, lineH), logs[i]);
                    ly += lineH;
                }
            }
        }
    }
}
