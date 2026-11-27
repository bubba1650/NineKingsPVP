using System;
using System.Text;
using _9_Kings_Mod.Gameplay;
using _9_Kings_Mod.Networking;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace _9_Kings_Mod.UI
{
    /// <summary>
    /// Compact in-match 1v1 PvP quick drawer docked cleanly centered beneath the Top HUD Banner
    /// (toggled via the [F9] button on the Top HUD Banner or F9 hotkey; never blocks top-left Gold).
    /// </summary>
    internal sealed class PvPLobbyPanel
    {
        private const int MaxLogLines = 6;

        private readonly PvPUiTheme _theme;

        private PvPPanelFrame _panelFrame;
        private TextMeshProUGUI _matchupText;
        private PvPBadge _pingBadge;
        private TextMeshProUGUI _rulesSummaryText;
        private PvPButton _clashSpeedBtn;
        private PvPButton _leaveBtn;

        private PvPButton _advToggleBtn;
        private PvPPanelFrame _advCard;
        private GameObject _p2pTestRow;
        private TextMeshProUGUI _logText;

        private bool _advancedExpanded;
        private int _lastLogCount = -1;
        private string _lastLogTail;
        private bool _lastVisible = true;

        public PvPLobbyPanel(Transform canvasRoot, PvPUiTheme theme, Action onToggleVisible)
        {
            _theme = theme;
            BuildQuickDrawer(canvasRoot, onToggleVisible);
        }

        private void BuildQuickDrawer(Transform canvasRoot, Action onToggleVisible)
        {
            var p = _theme.Palette;

            _panelFrame = PvPUiFactory.CreateFramedPanel(
                canvasRoot, "PvPInMatchPanel",
                _theme.PanelFillSprite, _theme.PanelFrameSprite,
                p.PanelBg, p.PanelBorder, blockRaycasts: true);

            // Drop down flush beneath the compact 1v1 HUD bar (clear of both Gold display and Match Timeline)
            var pr = _panelFrame.Rect;
            pr.anchorMin = new Vector2(0f, 1f);
            pr.anchorMax = new Vector2(0f, 1f);
            pr.pivot = new Vector2(0f, 1f);
            pr.anchoredPosition = new Vector2(248f, -58f);
            pr.sizeDelta = new Vector2(380f, 0f);

            var rootVlg = _panelFrame.Root.AddComponent<VerticalLayoutGroup>();
            rootVlg.padding = new RectOffset(5, 5, 5, 10);
            rootVlg.spacing = 8f;
            rootVlg.childAlignment = TextAnchor.UpperCenter;
            rootVlg.childControlWidth = true;
            rootVlg.childControlHeight = true;
            rootVlg.childForceExpandWidth = true;
            rootVlg.childForceExpandHeight = false;

            var csf = _panelFrame.Root.AddComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Header bar
            var headerBg = PvPUiFactory.CreateSolidRect(_panelFrame.Root.transform, "HeaderBar", p.HeaderBg, blockRaycasts: false);
            var hdrLe = headerBg.gameObject.AddComponent<LayoutElement>();
            hdrLe.minHeight = 40f;
            hdrLe.preferredHeight = 40f;

            var hdrHlg = headerBg.gameObject.AddComponent<HorizontalLayoutGroup>();
            hdrHlg.padding = new RectOffset(12, 8, 5, 5);
            hdrHlg.spacing = 6f;
            hdrHlg.childAlignment = TextAnchor.MiddleLeft;
            hdrHlg.childControlWidth = true;
            hdrHlg.childControlHeight = true;
            hdrHlg.childForceExpandWidth = false;
            hdrHlg.childForceExpandHeight = false;

            var title = PvPUiFactory.CreateText(headerBg.transform, _theme, "Title", "1v1 PvP", 18f, p.TextGold, bold: true);
            title.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            _pingBadge = PvPUiFactory.CreateBadge(headerBg.transform, _theme, "PingBadge", "... ms", 12f, 22f, 56f);

            PvPUiFactory.CreateButton(
                headerBg.transform, _theme, "HideBtn", "Hide [F9]",
                PvPButtonVariant.Secondary, onToggleVisible,
                fontSize: 12f, height: 26f, preferredWidth: 74f, flexibleWidth: false);

            // Body
            var body = PvPUiFactory.CreateVerticalStack(
                _panelFrame.Root.transform, "Body",
                spacing: 8f, padding: new RectOffset(10, 10, 2, 2));

            // Match summary card
            var card = PvPUiFactory.CreateFramedPanel(
                body.transform, "MatchCard",
                _theme.CardFillSprite, _theme.CardFrameSprite,
                p.CardBg, p.CardBorder, blockRaycasts: false);
            var cardVlg = card.Root.AddComponent<VerticalLayoutGroup>();
            cardVlg.padding = new RectOffset(10, 10, 8, 10);
            cardVlg.spacing = 6f;
            cardVlg.childControlWidth = true;
            cardVlg.childControlHeight = true;
            cardVlg.childForceExpandWidth = true;
            cardVlg.childForceExpandHeight = false;

            _matchupText = PvPUiFactory.CreateText(card.Root.transform, _theme, "Matchup", "Not connected", 15f, p.TextPrimary, bold: true);
            _rulesSummaryText = PvPUiFactory.CreateText(card.Root.transform, _theme, "RulesSummary", "", 13f, p.TextSecondary, wrap: true);

            _clashSpeedBtn = PvPUiFactory.CreateButton(
                card.Root.transform, _theme, "ClashSpeedBtn", "Clash Speed: Auto 1x",
                PvPButtonVariant.Primary, () => PvPMatchController.Instance.CycleClashAutoSpeedMode(),
                fontSize: 14f, height: 32f);

            _leaveBtn = PvPUiFactory.CreateButton(
                card.Root.transform, _theme, "LeaveLobbyBtn", "Leave Lobby",
                PvPButtonVariant.Danger, () => SteamPvPManager.Instance.LeaveLobby(),
                fontSize: 13f, height: 28f);

            // Collapsible Advanced
            _advToggleBtn = PvPUiFactory.CreateButton(
                body.transform, _theme, "AdvToggleBtn", "> Advanced",
                PvPButtonVariant.Ghost, () =>
                {
                    _advancedExpanded = !_advancedExpanded;
                    _advCard.Root.SetActive(_advancedExpanded);
                    _advToggleBtn.SetText(_advancedExpanded ? "v Advanced" : "> Advanced");
                },
                fontSize: 12f, height: 24f);

            _advCard = PvPUiFactory.CreateFramedPanel(
                body.transform, "AdvCard",
                _theme.CardFillSprite, _theme.CardFrameSprite,
                p.CardBg, p.CardBorder, blockRaycasts: false);
            var advVlg = _advCard.Root.AddComponent<VerticalLayoutGroup>();
            advVlg.padding = new RectOffset(8, 8, 6, 8);
            advVlg.spacing = 6f;
            advVlg.childControlWidth = true;
            advVlg.childControlHeight = true;
            advVlg.childForceExpandWidth = true;
            advVlg.childForceExpandHeight = false;

            var testRow = PvPUiFactory.CreateHorizontalRow(_advCard.Root.transform, "Tests", spacing: 6f);
            _p2pTestRow = testRow.gameObject;
            PvPUiFactory.CreateButton(
                testRow.transform, _theme, "PingBtn", "Ping",
                PvPButtonVariant.Secondary, () => SteamPvPManager.Instance.SendPing(),
                fontSize: 12f, height: 24f);
            PvPUiFactory.CreateButton(
                testRow.transform, _theme, "HelloBtn", "Test Chat",
                PvPButtonVariant.Secondary, () =>
                {
                    var mgr = SteamPvPManager.Instance;
                    mgr.SendText(PvPPacketType.ChatMessage, $"Hello from {mgr.LocalName}!");
                },
                fontSize: 12f, height: 24f);

            var logInset = PvPUiFactory.CreateFramedPanel(
                _advCard.Root.transform, "LogInset",
                _theme.CardFillSprite, _theme.BadgeFrameSprite,
                p.InsetBg, p.Divider, blockRaycasts: false);
            var logVlg = logInset.Root.AddComponent<VerticalLayoutGroup>();
            logVlg.padding = new RectOffset(6, 6, 4, 4);
            logVlg.childControlWidth = true;
            logVlg.childControlHeight = true;
            logInset.Root.AddComponent<LayoutElement>().minHeight = 90f;

            _logText = PvPUiFactory.CreateText(
                logInset.Root.transform, _theme, "LogText", "No events yet.",
                12f, p.TextSecondary, TextAlignmentOptions.TopLeft, wrap: true, addShadow: false);

            _advCard.Root.SetActive(false);
        }

        public void Refresh(bool visible)
        {
            if (_lastVisible != visible)
            {
                _lastVisible = visible;
                _panelFrame.Root.SetActive(visible);
            }

            if (!visible) return;

            var mgr = SteamPvPManager.Instance;
            var match = PvPMatchController.Instance;
            var activeTransport = PvPTransportHost.Active;
            var p = _theme.Palette;

            bool isConnected = activeTransport.State == PvPConnectionState.Connected;
            _pingBadge.SetVisible(isConnected);
            if (isConnected)
            {
                int ping = activeTransport.LastPingMs;
                if (ping < 0)
                    _pingBadge.Set("... ms", p.InsetBg, p.CardBorder, p.TextMuted);
                else if (ping < 90)
                    _pingBadge.Set($"{ping} ms", p.SuccessFill, p.SuccessBorder, p.TextPrimary);
                else if (ping < 180)
                    _pingBadge.Set($"{ping} ms", p.WarningFill, p.WarningBorder, p.TextPrimary);
                else
                    _pingBadge.Set($"{ping} ms", p.DangerFill, p.DangerBorder, p.TextPrimary);
            }

            string opp = isConnected && !string.IsNullOrEmpty(activeTransport.OpponentName)
                ? activeTransport.OpponentName
                : null;
            PvPUiFactory.SetTextIfChanged(_matchupText, opp != null ? $"vs {opp}" : "Not in a 1v1 lobby");

            string formatShort = match.Rules.Mode == PvPGameMode.EveryYearDuel
                ? "Every Year"
                : $"Every {match.Rules.EffectiveClashInterval}y";
            string tieShort = match.Rules.TieBreaker == PvPTieBreakerMode.DrawOnDoubleWin ? "Draw" : "Faster Wins";
            PvPUiFactory.SetTextIfChanged(_rulesSummaryText,
                $"Clash: {formatShort}  |  {match.GetSyncedDifficultyDisplayName()}  |  {tieShort}");

            string speedLabel = match.ClashAutoSpeedMode switch
            {
                ClashAutoSpeedMode.Normal1x => "Auto 1x",
                ClashAutoSpeedMode.Fast2x => "Auto 2x",
                _ => "Manual"
            };
            _clashSpeedBtn.SetText($"Clash Speed: {speedLabel}");

            _leaveBtn.SetVisible(mgr.CurrentLobbyId != 0);

            if (_advancedExpanded)
            {
                bool steamConn = mgr.State == PvPConnectionState.Connected;
                if (_p2pTestRow.activeSelf != steamConn) _p2pTestRow.SetActive(steamConn);

                var logs = mgr.RecentLogs;
                string tail = logs.Count > 0 ? logs[logs.Count - 1] : string.Empty;
                if (logs.Count != _lastLogCount || tail != _lastLogTail)
                {
                    _lastLogCount = logs.Count;
                    _lastLogTail = tail;
                    if (logs.Count == 0)
                    {
                        PvPUiFactory.SetTextIfChanged(_logText, "No events yet.");
                    }
                    else
                    {
                        var sb = new StringBuilder();
                        int start = Math.Max(0, logs.Count - MaxLogLines);
                        for (int i = start; i < logs.Count; i++)
                        {
                            if (i > start) sb.Append('\n');
                            sb.Append(PvPUiTheme.SanitizeText(logs[i]));
                        }
                        PvPUiFactory.SetTextIfChanged(_logText, sb.ToString());
                    }
                }
            }
        }
    }
}
