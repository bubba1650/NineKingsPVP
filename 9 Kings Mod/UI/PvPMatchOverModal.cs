using System;
using _9_Kings_Mod.Gameplay;
using _9_Kings_Mod.Networking;
using UnityEngine;

namespace _9_Kings_Mod.UI
{
    /// <summary>
    /// Renders the centered 1v1 Match Over &amp; Rematch modal with Clash-by-Clash history.
    /// </summary>
    internal sealed class PvPMatchOverModal
    {
        public void Draw(ImGuiTheme ui, PvPMatchController match, ref bool dismissed)
        {
            if (!match.IsMatchActive || match.TurnPhase != PvPTurnPhase.MatchOver || dismissed)
                return;

            ImGuiTheme.DrawFilledRect(new Rect(0f, 0f, Screen.width, Screen.height), new Color(0.02f, 0.03f, 0.05f, 0.62f));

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

            ImGuiTheme.DrawFilledRectWithBorder(new Rect(modalX, modalY, modalW, modalH), ui.BgColor, accentBorder);
            ImGuiTheme.DrawFilledRect(new Rect(modalX + 1f, modalY + 1f, modalW - 2f, 44f), headerBg);
            ImGuiTheme.DrawLabel(new Rect(innerX, modalY + 12f, innerW, 24f), headline);

            float y = modalY + 56f;
            string oppName = !string.IsNullOrEmpty(PvPTransportHost.Active?.OpponentName)
                ? PvPTransportHost.Active.OpponentName
                : "Opponent";

            if (!string.IsNullOrEmpty(match.MatchOverReason))
            {
                ImGuiTheme.DrawLabel(new Rect(innerX, y, innerW, 22f), match.MatchOverReason);
                y += 24f;
            }

            ImGuiTheme.DrawLabel(new Rect(innerX, y, innerW, 22f),
                $"Final Hearts: You {match.LocalHearts}  -  {match.OpponentHearts} {oppName}   |   Clashes: {match.ClashesCompleted}   |   Year {match.CurrentWaveNumber}");
            y += 26f;

            if (match.OpponentWantsRematch)
            {
                ImGuiTheme.DrawFilledRectWithBorder(
                    new Rect(innerX, y, innerW, 24f),
                    new Color(0.12f, 0.32f, 0.20f, 0.95f),
                    new Color(0.35f, 0.85f, 0.45f, 0.95f));
                ImGuiTheme.DrawLabel(new Rect(innerX + 10f, y + 3f, innerW - 20f, 20f), $"{oppName} is ready for a Rematch!");
                y += 30f;
            }

            ImGuiTheme.DrawLabel(new Rect(innerX, y, innerW, 20f), "Clash History:");
            y += 20f;

            float buttonsAreaH = 82f;
            float historyH = Math.Max(60f, (modalY + modalH - pad - buttonsAreaH) - y);
            ImGuiTheme.DrawFilledRectWithBorder(new Rect(innerX, y, innerW, historyH), ui.LogBgColor, ui.BorderColor);

            var history = match.ClashHistory;
            if (history.Count == 0)
            {
                ImGuiTheme.DrawLabel(new Rect(innerX + 10f, y + 8f, innerW - 20f, 20f), "No clashes completed before match ended.");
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
                    ImGuiTheme.DrawLabel(new Rect(innerX + 8f, ry, innerW - 16f, rowH), line);
                    ry += rowH;
                }
            }

            float btnY = modalY + modalH - pad - 68f;
            float halfW = (innerW - 10f) * 0.5f;

            if (ui.DrawButton(new Rect(innerX, btnY, halfW, 32f), "Rematch (Keep Lobby)"))
            {
                match.RequestRematchAndGoToKingSelection();
                return;
            }

            if (ui.DrawButton(new Rect(innerX + halfW + 10f, btnY, halfW, 32f), "Return to Main Menu"))
            {
                match.ReturnToMainMenuFromMatchOver();
                return;
            }

            btnY += 38f;
            if (ui.DrawButton(new Rect(innerX, btnY, innerW, 24f), "Hide Modal (Inspect Final Board)"))
            {
                dismissed = true;
            }
        }
    }
}

