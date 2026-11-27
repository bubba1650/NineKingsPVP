using System;
using System.Collections.Generic;
using _9_Kings_Mod.Gameplay;
using _9_Kings_Mod.Networking;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace _9_Kings_Mod.UI
{
    /// <summary>
    /// Native Unity uGUI centered 1v1 Match Over &amp; Rematch modal with color-coded Clash history.
    /// </summary>
    internal sealed class PvPMatchOverModal
    {
        private const int MaxHistoryRows = 10;

        private readonly PvPUiTheme _theme;
        private readonly Action _onDismiss;

        private GameObject _root;
        private Image _scrim;
        private PvPPanelFrame _modalFrame;
        private Image _headerBg;
        private TextMeshProUGUI _headlineText;
        private TextMeshProUGUI _reasonText;

        private PvPPanelFrame _scoreCard;
        private TextMeshProUGUI _scoreText;

        private PvPPanelFrame _rematchBanner;
        private TextMeshProUGUI _rematchBannerText;

        private TextMeshProUGUI _historyHeaderText;
        private PvPPanelFrame _historyInset;
        private TextMeshProUGUI _emptyHistoryText;
        private readonly List<TextMeshProUGUI> _historyRowTexts = new();

        private PvPButton _rematchBtn;
        private PvPButton _mainMenuBtn;
        private PvPButton _hideBtn;

        private int _lastHistoryCount = -1;

        public PvPMatchOverModal(Transform canvasRoot, PvPUiTheme theme, Action onDismiss)
        {
            _theme = theme;
            _onDismiss = onDismiss;

            BuildModal(canvasRoot);
        }

        private void BuildModal(Transform canvasRoot)
        {
            var p = _theme.Palette;

            // Full-screen raycast-blocking scrim
            _scrim = PvPUiFactory.CreateSolidRect(canvasRoot, "PvPMatchOverModal", p.ScrimBg, blockRaycasts: true);
            _root = _scrim.gameObject;
            PvPUiFactory.StretchFull(_scrim.rectTransform);

            // Centered modal card
            _modalFrame = PvPUiFactory.CreateFramedPanel(
                _root.transform, "ModalCard",
                _theme.PanelFillSprite, _theme.PanelFrameSprite,
                p.PanelBg, p.PanelBorder, blockRaycasts: true);

            var mr = _modalFrame.Rect;
            mr.anchorMin = new Vector2(0.5f, 0.5f);
            mr.anchorMax = new Vector2(0.5f, 0.5f);
            mr.pivot = new Vector2(0.5f, 0.5f);
            mr.anchoredPosition = Vector2.zero;
            mr.sizeDelta = new Vector2(580f, 0f);

            var rootVlg = _modalFrame.Root.AddComponent<VerticalLayoutGroup>();
            rootVlg.padding = new RectOffset(5, 5, 5, 16);
            rootVlg.spacing = 12f;
            rootVlg.childAlignment = TextAnchor.UpperCenter;
            rootVlg.childControlWidth = true;
            rootVlg.childControlHeight = true;
            rootVlg.childForceExpandWidth = true;
            rootVlg.childForceExpandHeight = false;

            var csf = _modalFrame.Root.AddComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Header bar
            _headerBg = PvPUiFactory.CreateSolidRect(_modalFrame.Root.transform, "HeaderBar", p.HeaderBg, blockRaycasts: false);
            var hdrLe = _headerBg.gameObject.AddComponent<LayoutElement>();
            hdrLe.minHeight = 60f;
            hdrLe.preferredHeight = 60f;

            _headlineText = PvPUiFactory.CreateText(
                _headerBg.transform, _theme, "Headline", "1v1 VICTORY!",
                28f, p.TextPrimary, TextAlignmentOptions.Center, bold: true);
            PvPUiFactory.StretchFull(_headlineText.rectTransform, left: 16f, right: 16f);

            // Inner body
            var body = PvPUiFactory.CreateVerticalStack(
                _modalFrame.Root.transform, "Body",
                spacing: 10f, padding: new RectOffset(18, 18, 2, 2));

            _reasonText = PvPUiFactory.CreateText(
                body.transform, _theme, "ReasonText", "",
                18f, p.TextSecondary, TextAlignmentOptions.Center, wrap: true);

            // Score highlight card
            _scoreCard = PvPUiFactory.CreateFramedPanel(
                body.transform, "ScoreCard",
                _theme.CardFillSprite, _theme.CardFrameSprite,
                p.CardBg, p.CardBorder, blockRaycasts: false);
            var scoreHlg = _scoreCard.Root.AddComponent<HorizontalLayoutGroup>();
            scoreHlg.padding = new RectOffset(14, 14, 10, 10);
            scoreHlg.childControlWidth = true;
            scoreHlg.childControlHeight = true;
            _scoreText = PvPUiFactory.CreateText(
                _scoreCard.Root.transform, _theme, "ScoreText",
                "Final Hearts: You 5 - 0 Opponent",
                19f, p.TextGold, TextAlignmentOptions.Center, bold: true);

            // Opponent rematch callout
            _rematchBanner = PvPUiFactory.CreateFramedPanel(
                body.transform, "RematchBanner",
                _theme.BadgeFillSprite, _theme.BadgeFrameSprite,
                p.SuccessFill, p.SuccessBorder, blockRaycasts: false);
            var remHlg = _rematchBanner.Root.AddComponent<HorizontalLayoutGroup>();
            remHlg.padding = new RectOffset(12, 12, 7, 7);
            remHlg.childControlWidth = true;
            remHlg.childControlHeight = true;
            _rematchBannerText = PvPUiFactory.CreateText(
                _rematchBanner.Root.transform, _theme, "RematchText",
                "Opponent is ready for a Rematch!",
                16f, p.TextPrimary, TextAlignmentOptions.Center, bold: true);
            _rematchBanner.Root.SetActive(false);

            // Clash history section
            _historyHeaderText = PvPUiFactory.CreateText(
                body.transform, _theme, "HistoryHeader", "CLASH HISTORY",
                15f, p.TextGold, TextAlignmentOptions.MidlineLeft, bold: true);

            _historyInset = PvPUiFactory.CreateFramedPanel(
                body.transform, "HistoryInset",
                _theme.CardFillSprite, _theme.BadgeFrameSprite,
                p.InsetBg, p.CardBorder, blockRaycasts: false);
            var histVlg = _historyInset.Root.AddComponent<VerticalLayoutGroup>();
            histVlg.padding = new RectOffset(12, 12, 10, 10);
            histVlg.spacing = 4f;
            histVlg.childAlignment = TextAnchor.UpperLeft;
            histVlg.childControlWidth = true;
            histVlg.childControlHeight = true;
            histVlg.childForceExpandWidth = true;
            histVlg.childForceExpandHeight = false;
            var histLe = _historyInset.Root.AddComponent<LayoutElement>();
            histLe.minHeight = 140f;

            _emptyHistoryText = PvPUiFactory.CreateText(
                _historyInset.Root.transform, _theme, "EmptyHistory",
                "No clashes completed before match ended.",
                15f, p.TextMuted, TextAlignmentOptions.MidlineLeft, addShadow: false);

            for (int i = 0; i < MaxHistoryRows; i++)
            {
                var rowTxt = PvPUiFactory.CreateText(
                    _historyInset.Root.transform, _theme, $"HistoryRow_{i}", "",
                    15f, p.TextPrimary, TextAlignmentOptions.MidlineLeft, addShadow: false);
                rowTxt.gameObject.SetActive(false);
                _historyRowTexts.Add(rowTxt);
            }

            // Action buttons
            var btnRow = PvPUiFactory.CreateHorizontalRow(body.transform, "PrimaryActions", spacing: 10f);
            _rematchBtn = PvPUiFactory.CreateButton(
                btnRow.transform, _theme, "RematchBtn", "Rematch",
                PvPButtonVariant.Gold, () => PvPMatchController.Instance.RequestRematchAndGoToKingSelection(),
                fontSize: 17f, height: 42f);
            _mainMenuBtn = PvPUiFactory.CreateButton(
                btnRow.transform, _theme, "MainMenuBtn", "Main Menu",
                PvPButtonVariant.Secondary, () => PvPMatchController.Instance.ReturnToMainMenuFromMatchOver(),
                fontSize: 17f, height: 42f);

            _hideBtn = PvPUiFactory.CreateButton(
                body.transform, _theme, "HideModalBtn", "Inspect Board",
                PvPButtonVariant.Ghost, () => _onDismiss?.Invoke(),
                fontSize: 14f, height: 32f);

            _root.SetActive(false);
        }

        public void Refresh(PvPMatchController match, bool dismissed)
        {
            bool show = match.IsMatchActive && match.TurnPhase == PvPTurnPhase.MatchOver && !dismissed;
            if (_root.activeSelf != show)
            {
                _root.SetActive(show);
                if (show) _lastHistoryCount = -1; // force history refresh on open
            }

            if (!show) return;

            var p = _theme.Palette;
            Color accentBorder;
            Color headerFill;
            string headline;

            switch (match.MatchOutcome)
            {
                case PvPMatchOutcome.Victory:
                    accentBorder = p.SuccessBorder;
                    headerFill = p.SuccessFill;
                    headline = "1v1 VICTORY!";
                    break;
                case PvPMatchOutcome.Defeat:
                    accentBorder = p.DangerBorder;
                    headerFill = p.DangerFill;
                    headline = "1v1 DEFEAT";
                    break;
                default:
                    accentBorder = p.WarningBorder;
                    headerFill = p.WarningFill;
                    headline = "1v1 MATCH DRAW";
                    break;
            }

            _modalFrame.SetColors(p.PanelBg, accentBorder);
            _headerBg.color = headerFill;
            PvPUiFactory.SetTextIfChanged(_headlineText, headline);

            bool hasReason = !string.IsNullOrEmpty(match.MatchOverReason);
            if (_reasonText.gameObject.activeSelf != hasReason)
                _reasonText.gameObject.SetActive(hasReason);
            if (hasReason)
                PvPUiFactory.SetTextIfChanged(_reasonText, match.MatchOverReason);

            string oppName = !string.IsNullOrEmpty(PvPTransportHost.Active?.OpponentName)
                ? PvPTransportHost.Active.OpponentName
                : "Opponent";

            PvPUiFactory.SetTextIfChanged(_scoreText,
                $"You {match.LocalHearts}  -  {match.OpponentHearts} {oppName}   |   {match.ClashesCompleted} Clashes   |   Year {match.CurrentWaveNumber}");

            bool oppRematch = match.OpponentWantsRematch;
            if (_rematchBanner.Root.activeSelf != oppRematch)
                _rematchBanner.Root.SetActive(oppRematch);
            if (oppRematch)
                PvPUiFactory.SetTextIfChanged(_rematchBannerText, $"{oppName} is ready for a Rematch!");

            var history = match.ClashHistory;
            if (history.Count != _lastHistoryCount)
            {
                _lastHistoryCount = history.Count;
                bool isEmpty = history.Count == 0;
                _emptyHistoryText.gameObject.SetActive(isEmpty);

                int start = Math.Max(0, history.Count - MaxHistoryRows);
                int count = history.Count - start;

                for (int i = 0; i < MaxHistoryRows; i++)
                {
                    var row = _historyRowTexts[i];
                    bool active = !isEmpty && i < count;
                    row.gameObject.SetActive(active);
                    if (!active) continue;

                    var h = history[start + i];
                    string youRes = h.LocalWon ? "Defended" : "Fell";
                    string oppRes = h.OpponentWon ? "Defended" : "Fell";
                    string line = $"Y{h.Wave}: {h.Summary}  [{youRes} vs {oppRes}]  ->  {h.LocalHeartsAfter}-{h.OpponentHeartsAfter}";
                    PvPUiFactory.SetTextIfChanged(row, line);

                    // Color-code rows for instant scanability
                    string upper = (h.Summary ?? string.Empty).ToUpperInvariant();
                    if (upper.Contains("WON") || (h.LocalWon && !h.OpponentWon))
                        row.color = p.SuccessBorder;
                    else if (upper.Contains("LOST") || (!h.LocalWon && h.OpponentWon))
                        row.color = p.DangerBorder;
                    else
                        row.color = p.WarningBorder;
                }
            }
        }
    }
}
