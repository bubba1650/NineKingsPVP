using System;
using _9_Kings_Mod.Gameplay;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace _9_Kings_Mod.UI
{
    /// <summary>
    /// Native Unity uGUI top-center 1v1 PvP HUD status ribbon (with Force Start / Match Results buttons)
    /// and non-blocking Clash Result Toast directly below it.
    /// </summary>
    internal sealed class PvPHudView
    {
        private readonly PvPUiTheme _theme;

        // Top HUD Banner
        private PvPPanelFrame _bannerFrame;
        private TextMeshProUGUI _bannerText;
        private PvPButton _forceStartBtn;
        private PvPButton _reopenModalBtn;
        private PvPButton _menuToggleBtn;

        // Clash Result Toast
        private PvPPanelFrame _toastFrame;
        private TextMeshProUGUI _toastTitle;
        private TextMeshProUGUI _toastSubtitle;

        private readonly Action _onReopenMatchOverModal;
        private readonly Action _onToggleInMatchDrawer;

        public PvPHudView(
            Transform canvasRoot,
            PvPUiTheme theme,
            Action onReopenMatchOverModal,
            Action onToggleInMatchDrawer)
        {
            _theme = theme;
            _onReopenMatchOverModal = onReopenMatchOverModal;
            _onToggleInMatchDrawer = onToggleInMatchDrawer;

            BuildBanner(canvasRoot);
            BuildToast(canvasRoot);
        }

        private void BuildBanner(Transform canvasRoot)
        {
            var p = _theme.Palette;
            _bannerFrame = PvPUiFactory.CreateFramedPanel(
                canvasRoot, "PvPHudBanner",
                _theme.PanelFillSprite, _theme.PanelFrameSprite,
                p.HeaderBg, p.PanelBorder, blockRaycasts: true);

            // Place cleanly in the open top gap between the Gold display (left) and Match Timeline (center)
            var r = _bannerFrame.Rect;
            r.anchorMin = new Vector2(0f, 1f);
            r.anchorMax = new Vector2(0f, 1f);
            r.pivot = new Vector2(0f, 1f);
            r.anchoredPosition = new Vector2(248f, -14f);
            r.sizeDelta = new Vector2(380f, 38f);

            var hlg = _bannerFrame.Root.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(12, 8, 4, 4);
            hlg.spacing = 8f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;

            _bannerText = PvPUiFactory.CreateText(
                _bannerFrame.Root.transform, _theme, "BannerText", "",
                15f, p.TextPrimary, TextAlignmentOptions.MidlineLeft, bold: true);
            _bannerText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            _forceStartBtn = PvPUiFactory.CreateButton(
                _bannerFrame.Root.transform, _theme, "ForceStartBtn", "Force Start",
                PvPButtonVariant.Danger, () => PvPMatchController.Instance.ForceStartBattleNow(),
                fontSize: 13f, height: 28f, preferredWidth: 98f, flexibleWidth: false);

            _reopenModalBtn = PvPUiFactory.CreateButton(
                _bannerFrame.Root.transform, _theme, "ReopenResultsBtn", "Results",
                PvPButtonVariant.Gold, () => _onReopenMatchOverModal?.Invoke(),
                fontSize: 13f, height: 28f, preferredWidth: 82f, flexibleWidth: false);

            _menuToggleBtn = PvPUiFactory.CreateButton(
                _bannerFrame.Root.transform, _theme, "MenuToggleBtn", "F9",
                PvPButtonVariant.Secondary, () => _onToggleInMatchDrawer?.Invoke(),
                fontSize: 12f, height: 28f, preferredWidth: 40f, flexibleWidth: false);

            _bannerFrame.Root.SetActive(false);
        }

        private void BuildToast(Transform canvasRoot)
        {
            var p = _theme.Palette;
            _toastFrame = PvPUiFactory.CreateFramedPanel(
                canvasRoot, "PvPClashToast",
                _theme.PanelFillSprite, _theme.PanelFrameSprite,
                p.InfoFill, p.InfoBorder, blockRaycasts: false);

            // Sit cleanly below 9 Kings' native top-center Match Timeline so the timeline stays readable
            var r = _toastFrame.Rect;
            r.anchorMin = new Vector2(0.5f, 1f);
            r.anchorMax = new Vector2(0.5f, 1f);
            r.pivot = new Vector2(0.5f, 1f);
            r.anchoredPosition = new Vector2(0f, -104f);
            r.sizeDelta = new Vector2(620f, 66f);

            var vlg = _toastFrame.Root.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(18, 18, 9, 9);
            vlg.spacing = 4f;
            vlg.childAlignment = TextAnchor.MiddleCenter;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            _toastTitle = PvPUiFactory.CreateText(
                _toastFrame.Root.transform, _theme, "ToastTitle", "",
                22f, p.TextPrimary, TextAlignmentOptions.Center, bold: true);

            _toastSubtitle = PvPUiFactory.CreateText(
                _toastFrame.Root.transform, _theme, "ToastSubtitle", "",
                16f, p.TextSecondary, TextAlignmentOptions.Center, bold: false);

            _toastFrame.Root.SetActive(false);
        }

        public void Refresh(PvPMatchController match, ref bool matchOverModalDismissed)
        {
            // Keep HUD strictly scoped to active 1v1 matches (nothing pops up on Main Menu / King Selection)
            bool hasBanner = match.IsMatchActive && !string.IsNullOrEmpty(match.StatusBanner);
            if (_bannerFrame.Root.activeSelf != hasBanner)
                _bannerFrame.Root.SetActive(hasBanner);

            if (!hasBanner)
            {
                if (_toastFrame.Root.activeSelf)
                    _toastFrame.Root.SetActive(false);
                return;
            }

            var p = _theme.Palette;
            bool waiting = match.IsMatchActive && match.TurnPhase == PvPTurnPhase.ClashWaitingForOpponent;
            bool clashLive = match.IsMatchActive && (match.TurnPhase == PvPTurnPhase.ClashInBattle || match.TurnPhase == PvPTurnPhase.ClashReadyToStart);
            bool matchOver = match.IsMatchActive && match.TurnPhase == PvPTurnPhase.MatchOver;

            if (!matchOver)
                matchOverModalDismissed = false;

            bool showReopen = matchOver && matchOverModalDismissed;

            Color fill;
            Color border;
            if (matchOver)
            {
                if (match.MatchOutcome == PvPMatchOutcome.Victory)
                {
                    fill = p.SuccessFill;
                    border = p.SuccessBorder;
                }
                else if (match.MatchOutcome == PvPMatchOutcome.Defeat)
                {
                    fill = p.DangerFill;
                    border = p.DangerBorder;
                }
                else
                {
                    fill = p.WarningFill;
                    border = p.WarningBorder;
                }
            }
            else if (waiting)
            {
                fill = p.WarningFill;
                border = p.WarningBorder;
            }
            else if (clashLive)
            {
                fill = p.DangerFill;
                border = p.GoldAccent;
            }
            else
            {
                fill = p.HeaderBg;
                border = p.PanelBorder;
            }

            _bannerFrame.SetColors(fill, border);
            _bannerText.color = p.TextPrimary;
            PvPUiFactory.SetTextIfChanged(_bannerText, match.StatusBanner);

            _forceStartBtn.SetVisible(waiting);
            _reopenModalBtn.SetVisible(showReopen);
            _menuToggleBtn.SetVisible(!matchOver);

            // Slightly widen only while Force Start button is shown; otherwise stay compact between Gold & Timeline
            float targetW = waiting ? 430f : 380f;
            if (Mathf.Abs(_bannerFrame.Rect.sizeDelta.x - targetW) > 1f)
                _bannerFrame.Rect.sizeDelta = new Vector2(targetW, 38f);

            // Keep status text cleanly left-aligned when docked with the right-hand [F9] / action buttons
            _bannerText.alignment = TextAlignmentOptions.MidlineLeft;

            // Clash Result Toast
            bool showToast = match.HasActiveClashToast && !matchOver;
            if (_toastFrame.Root.activeSelf != showToast)
                _toastFrame.Root.SetActive(showToast);

            if (showToast)
            {
                Color toastBg;
                Color toastBorder;
                switch (match.ClashToastTone)
                {
                    case 1:
                        toastBg = p.SuccessFill;
                        toastBorder = p.SuccessBorder;
                        break;
                    case -1:
                        toastBg = p.DangerFill;
                        toastBorder = p.DangerBorder;
                        break;
                    case 2:
                        toastBg = p.WarningFill;
                        toastBorder = p.WarningBorder;
                        break;
                    default:
                        toastBg = p.InfoFill;
                        toastBorder = p.InfoBorder;
                        break;
                }

                _toastFrame.SetColors(toastBg, toastBorder);
                _toastTitle.color = p.TextPrimary;
                _toastSubtitle.color = p.TextSecondary;
                PvPUiFactory.SetTextIfChanged(_toastTitle, match.ClashToastTitle);

                bool hasSub = !string.IsNullOrEmpty(match.ClashToastSubtitle);
                if (_toastSubtitle.gameObject.activeSelf != hasSub)
                    _toastSubtitle.gameObject.SetActive(hasSub);
                if (hasSub)
                    PvPUiFactory.SetTextIfChanged(_toastSubtitle, match.ClashToastSubtitle);
            }
        }
    }
}
