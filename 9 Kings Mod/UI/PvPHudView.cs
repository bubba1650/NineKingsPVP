using _9_Kings_Mod.Gameplay;
using UnityEngine;

namespace _9_Kings_Mod.UI
{
    /// <summary>
    /// Renders the top-center 1v1 PvP HUD status banner (with Force Start / Match Results buttons)
    /// and the non-blocking Clash Result Toast directly below it.
    /// </summary>
    internal sealed class PvPHudView
    {
        public void Draw(ImGuiTheme ui, PvPMatchController match, ref bool matchOverModalDismissed)
        {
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
                fill = ui.HeaderColor;
            }

            ImGuiTheme.DrawFilledRectWithBorder(rect, fill, ui.BorderColor);

            bool showResultsReopen = matchOver && matchOverModalDismissed;
            if (!matchOver)
                matchOverModalDismissed = false;

            float textW = (waiting || showResultsReopen) ? bannerW - 140f : bannerW - 20f;
            ImGuiTheme.DrawLabel(new Rect(bannerX + 10f, bannerY + 6f, textW, 22f), match.StatusBanner);

            if (waiting)
            {
                if (ui.DrawButton(new Rect(bannerX + bannerW - 102f, bannerY + 4f, 94f, 24f), "Force Start", danger: true))
                {
                    match.ForceStartBattleNow();
                }
            }
            else if (showResultsReopen)
            {
                if (ui.DrawButton(new Rect(bannerX + bannerW - 130f, bannerY + 4f, 122f, 24f), "Match Results"))
                {
                    matchOverModalDismissed = false;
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
                    _ => ui.BorderColor
                };

                ImGuiTheme.DrawFilledRectWithBorder(new Rect(toastX, toastY, toastW, toastH), toastBg, toastBorder);
                ImGuiTheme.DrawLabel(new Rect(toastX + 14f, toastY + 6f, toastW - 28f, 22f), match.ClashToastTitle);
                if (!string.IsNullOrEmpty(match.ClashToastSubtitle))
                {
                    ImGuiTheme.DrawLabel(new Rect(toastX + 14f, toastY + 28f, toastW - 28f, 20f), match.ClashToastSubtitle);
                }
            }
        }
    }
}

