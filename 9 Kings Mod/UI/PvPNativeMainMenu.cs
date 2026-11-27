using System;
using System.Collections.Generic;
using System.Text;
using _9_Kings_Mod.Gameplay;
using _9_Kings_Mod.Networking;
using Core;
using I2.Loc;
using MainMenuUI;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace _9_Kings_Mod.UI
{
    /// <summary>
    /// Integrates 1v1 PvP natively into 9 Kings' Root Main Menu using the Royal Obsidian &amp; Gold theme.
    /// Clones a native MainMenuPanel GButton ("1v1 PvP") and opens a compact, plain-English 1v1 lobby
    /// &amp; match setup screen inside MainMenuUI's Canvas.
    /// </summary>
    internal sealed class PvPNativeMainMenu
    {
        private const int MaxFriendRows = 4;
        private const int MaxLogLines = 6;

        public static PvPNativeMainMenu Instance { get; } = new();

        private PvPUiTheme _theme;
        private MainMenuUI_Main _mainMenu;
        private GameObject _menuBtnGo;
        private GameObject _screenRoot;
        private bool _isOpen;

        private AudioClip _nativeClickSfx;
        private AudioClip _nativeStartSfx;

        // Header badges
        private PvPBadge _stateBadge;
        private PvPBadge _pingBadge;

        // Lobby card
        private TextMeshProUGUI _matchupText;
        private PvPPanelFrame _rejectBanner;
        private TextMeshProUGUI _rejectBannerText;
        private GameObject _lobbyCodeRow;
        private TextMeshProUGUI _lobbyCodeText;
        private PvPButton _copyCodeBtn;

        private GameObject _noLobbyGroup;
        private GameObject _friendsListRoot;
        private readonly List<FriendRow> _friendRows = new();
        private TextMeshProUGUI _clipboardErrorText;
        private float _clipboardErrorUntil;

        private GameObject _inLobbyGroup;

        // Match Settings card (compact 2-column grid)
        private PvPBadge _heartsBadge;
        private PvPBadge _roleBadge;
        private GameObject _hostSettingsGrid;
        private PvPButton _formatBtn;
        private PvPButton _diffBtn;
        private PvPButton _tieBtn;
        private PvPButton _seedBtn;
        private PvPButton _newSeedBtn;
        private GameObject _guestSettingsBox;
        private TextMeshProUGUI _guestSettingsText;
        private PvPButton _clashSpeedBtn;

        // Collapsible Advanced drawer
        private PvPButton _advToggleBtn;
        private PvPPanelFrame _advCard;
        private GameObject _p2pTestRow;
        private PvPButton _pvpActiveToggleBtn;
        private TextMeshProUGUI _logText;

        // Footer
        private TextMeshProUGUI _footerHintText;
        private PvPButton _startMatchBtn;

        private bool _advancedExpanded;
        private float _copiedUntilTime;
        private int _lastLogCount = -1;
        private string _lastLogTail;

        public bool IsOpen => _isOpen && _screenRoot != null && _screenRoot.activeInHierarchy;

        private sealed class FriendRow
        {
            public GameObject Root;
            public TextMeshProUGUI NameText;
            public ulong LobbyId;
        }

        public void SetTheme(PvPUiTheme theme)
        {
            _theme = theme;
        }

        public void AttachToMainMenu(MainMenuUI_Main mainMenu)
        {
            if (mainMenu == null) return;

            if (_mainMenu != null && _mainMenu.Pointer == mainMenu.Pointer && _menuBtnGo != null && _screenRoot != null)
                return;

            try
            {
                if (_theme == null) _theme = new PvPUiTheme();
                _theme.EnsureResources();

                _mainMenu = mainMenu;
                _isOpen = false;
                _nativeClickSfx = mainMenu.m_ButtonClickSFX;
                _nativeStartSfx = mainMenu.m_PlayButtonSFX;

                InjectRootMenuButton(mainMenu);
                BuildNativePvPScreen(mainMenu);

                Plugin.Log?.LogInfo("[PvPUI] Injected native '1v1 PvP' button & screen into Root Main Menu.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[PvPUI] Failed to attach native Root Main Menu integration: {ex}");
            }
        }

        private void InjectRootMenuButton(MainMenuUI_Main mainMenu)
        {
            var panel = mainMenu._mainMenuPanel;
            if (panel == null || panel.optionsBtn == null || panel.startBtn == null)
            {
                Plugin.Log?.LogWarning("[PvPUI] MainMenuPanel buttons unavailable; skipping Root Menu button injection.");
                return;
            }

            Transform parent = panel.optionsBtn.transform.parent;
            if (parent == null) return;

            var existing = parent.Find("PvP1v1MenuButton");
            if (existing != null)
            {
                _menuBtnGo = existing.gameObject;
                return;
            }

            _menuBtnGo = UnityEngine.Object.Instantiate(panel.optionsBtn.gameObject, parent, false);
            _menuBtnGo.name = "PvP1v1MenuButton";

            int startIdx = panel.startBtn.transform.GetSiblingIndex();
            _menuBtnGo.transform.SetSiblingIndex(startIdx + 1);

            StripLocalization(_menuBtnGo);

            var tmps = _menuBtnGo.GetComponentsInChildren<TMP_Text>(true);
            if (tmps != null)
            {
                for (int i = 0; i < tmps.Length; i++)
                {
                    if (tmps[i] != null)
                        tmps[i].text = "1v1 PvP";
                }
            }

            var btn = _menuBtnGo.GetComponent<Button>();
            if (btn != null)
            {
                btn.onClick = new Button.ButtonClickedEvent();
                btn.onClick.AddListener((UnityAction)(() =>
                {
                    PlayClickSfx();
                    OpenScreen();
                }));

                try
                {
                    var playNav = panel.startBtn.navigation;
                    var optNav = panel.optionsBtn.navigation;
                    var pvpNav = btn.navigation;

                    if (playNav.mode == Navigation.Mode.Explicit)
                    {
                        playNav.m_SelectOnDown = btn;
                        panel.startBtn.navigation = playNav;

                        pvpNav.mode = Navigation.Mode.Explicit;
                        pvpNav.m_SelectOnUp = panel.startBtn;
                        pvpNav.m_SelectOnDown = panel.optionsBtn;
                        btn.navigation = pvpNav;

                        if (optNav.mode == Navigation.Mode.Explicit)
                        {
                            optNav.m_SelectOnUp = btn;
                            panel.optionsBtn.navigation = optNav;
                        }
                    }
                }
                catch { }
            }

            _menuBtnGo.SetActive(true);
        }

        private void BuildNativePvPScreen(MainMenuUI_Main mainMenu)
        {
            // Clear stale references from any previous MainMenu scene load before rebuilding
            _friendRows.Clear();
            _lastLogCount = -1;
            _lastLogTail = null;
            _advancedExpanded = false;

            Transform hostParent = mainMenu.transform.parent != null ? mainMenu.transform.parent : mainMenu.transform;

            var existing = hostParent.Find("NineKingsPvP_NativeMenuScreen");
            if (existing != null)
                UnityEngine.Object.Destroy(existing.gameObject);

            Color backdropColor = new(0.05f, 0.04f, 0.08f, 0.80f);
            try
            {
                var opts = mainMenu.Controller?.GetSubController<MainMenuUI_Options>();
                if (opts != null && opts._background != null && opts._background.color.a > 0.2f)
                    backdropColor = opts._background.color;
            }
            catch { }

            var p = _theme.Palette;

            var backdrop = PvPUiFactory.CreateSolidRect(hostParent, "NineKingsPvP_NativeMenuScreen", backdropColor, blockRaycasts: true);
            _screenRoot = backdrop.gameObject;
            PvPUiFactory.StretchFull(backdrop.rectTransform);
            _screenRoot.transform.SetAsLastSibling();

            // Compact, auto-fitting Royal window (660px wide; fits cleanly with zero scroll unless Advanced is opened)
            var windowFrame = PvPUiFactory.CreateFramedPanel(
                _screenRoot.transform, "PvPWindow",
                _theme.PanelFillSprite, _theme.PanelFrameSprite,
                p.PanelBg, p.PanelBorder, blockRaycasts: true);

            var wr = windowFrame.Rect;
            wr.anchorMin = new Vector2(0.5f, 0.5f);
            wr.anchorMax = new Vector2(0.5f, 0.5f);
            wr.pivot = new Vector2(0.5f, 0.5f);
            wr.anchoredPosition = Vector2.zero;
            wr.sizeDelta = new Vector2(660f, 0f);

            var winVlg = windowFrame.Root.AddComponent<VerticalLayoutGroup>();
            winVlg.padding = new RectOffset(5, 5, 5, 5);
            winVlg.spacing = 0f;
            winVlg.childAlignment = TextAnchor.UpperCenter;
            winVlg.childControlWidth = true;
            winVlg.childControlHeight = true;
            winVlg.childForceExpandWidth = true;
            winVlg.childForceExpandHeight = false;

            var winCsf = windowFrame.Root.AddComponent<ContentSizeFitter>();
            winCsf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            winCsf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // --- HEADER ---
            var headerBar = PvPUiFactory.CreateSolidRect(windowFrame.Root.transform, "HeaderBar", p.HeaderBg, blockRaycasts: false);
            var hdrLe = headerBar.gameObject.AddComponent<LayoutElement>();
            hdrLe.minHeight = 56f;
            hdrLe.preferredHeight = 56f;

            var hdrHlg = headerBar.gameObject.AddComponent<HorizontalLayoutGroup>();
            hdrHlg.padding = new RectOffset(18, 16, 8, 8);
            hdrHlg.spacing = 8f;
            hdrHlg.childAlignment = TextAnchor.MiddleLeft;
            hdrHlg.childControlWidth = true;
            hdrHlg.childControlHeight = true;
            hdrHlg.childForceExpandWidth = false;
            hdrHlg.childForceExpandHeight = false;

            var title = PvPUiFactory.CreateText(
                headerBar.transform, _theme, "Title",
                $"1v1 PvP  v{MyPluginInfo.PLUGIN_VERSION}", 24f, p.TextGold, TextAlignmentOptions.MidlineLeft, bold: true);
            title.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            _pingBadge = PvPUiFactory.CreateBadge(headerBar.transform, _theme, "PingBadge", "... ms", 13f, 26f, 64f);
            _stateBadge = PvPUiFactory.CreateBadge(headerBar.transform, _theme, "StateBadge", "READY", 13f, 26f, 92f);

            // --- BODY ---
            var body = PvPUiFactory.CreateVerticalStack(
                windowFrame.Root.transform, "Body",
                spacing: 10f, padding: new RectOffset(16, 16, 12, 12));

            BuildLobbyCard(body.transform);
            BuildSettingsCard(body.transform);
            BuildAdvancedDrawer(body.transform);

            // --- FOOTER ---
            var footerBar = PvPUiFactory.CreateSolidRect(windowFrame.Root.transform, "FooterBar", p.HeaderBg, blockRaycasts: false);
            var ftrLe = footerBar.gameObject.AddComponent<LayoutElement>();
            ftrLe.minHeight = 60f;
            ftrLe.preferredHeight = 60f;

            var ftrHlg = footerBar.gameObject.AddComponent<HorizontalLayoutGroup>();
            ftrHlg.padding = new RectOffset(16, 16, 10, 10);
            ftrHlg.spacing = 10f;
            ftrHlg.childAlignment = TextAnchor.MiddleLeft;
            ftrHlg.childControlWidth = true;
            ftrHlg.childControlHeight = true;
            ftrHlg.childForceExpandWidth = false;
            ftrHlg.childForceExpandHeight = false;

            PvPUiFactory.CreateButton(
                footerBar.transform, _theme, "BackBtn", "Back",
                PvPButtonVariant.Secondary, () => { PlayClickSfx(); CloseScreen(); },
                fontSize: 17f, height: 40f, preferredWidth: 112f, flexibleWidth: false);

            _footerHintText = PvPUiFactory.CreateText(
                footerBar.transform, _theme, "FooterHint",
                "Host or join a friend to play.",
                14f, p.TextSecondary, TextAlignmentOptions.Center);
            _footerHintText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            _startMatchBtn = PvPUiFactory.CreateButton(
                footerBar.transform, _theme, "StartMatchBtn", "Start 1v1",
                PvPButtonVariant.Ghost, OnStartMatchClicked,
                fontSize: 18f, height: 40f, preferredWidth: 186f, flexibleWidth: false);

            _screenRoot.SetActive(false);
        }

        private void BuildLobbyCard(Transform parent)
        {
            var p = _theme.Palette;
            var card = PvPUiFactory.CreateFramedPanel(
                parent, "LobbyCard",
                _theme.CardFillSprite, _theme.CardFrameSprite,
                p.CardBg, p.CardBorder, blockRaycasts: false);

            var vlg = card.Root.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(14, 14, 10, 12);
            vlg.spacing = 8f;
            vlg.childAlignment = TextAnchor.UpperLeft;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            _matchupText = PvPUiFactory.CreateText(
                card.Root.transform, _theme, "MatchupText", "Waiting for Steam...",
                17f, p.TextPrimary, bold: true);

            // Prominent crimson warning banner shown when a lobby join / peer fails mod version check
            _rejectBanner = PvPUiFactory.CreateFramedPanel(
                card.Root.transform, "VersionRejectBanner",
                _theme.BadgeFillSprite, _theme.BadgeFrameSprite,
                p.DangerFill, p.DangerBorder, blockRaycasts: false);
            var rejHlg = _rejectBanner.Root.AddComponent<HorizontalLayoutGroup>();
            rejHlg.padding = new RectOffset(10, 10, 6, 6);
            rejHlg.childControlWidth = true;
            rejHlg.childControlHeight = true;
            _rejectBannerText = PvPUiFactory.CreateText(
                _rejectBanner.Root.transform, _theme, "RejectText", "",
                14f, p.TextPrimary, TextAlignmentOptions.MidlineLeft, bold: true, wrap: true);
            _rejectBanner.Root.SetActive(false);

            // Lobby Code row
            var codeRow = PvPUiFactory.CreateHorizontalRow(card.Root.transform, "LobbyCodeRow", spacing: 8f, forceExpandWidth: false);
            _lobbyCodeRow = codeRow.gameObject;
            _lobbyCodeText = PvPUiFactory.CreateText(codeRow.transform, _theme, "CodeText", "Lobby ID: ...", 14f, p.TextSecondary);
            _lobbyCodeText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
            _copyCodeBtn = PvPUiFactory.CreateButton(
                codeRow.transform, _theme, "CopyBtn", "Copy ID",
                PvPButtonVariant.Secondary, () =>
                {
                    PlayClickSfx();
                    ulong id = SteamPvPManager.Instance.CurrentLobbyId;
                    if (id != 0)
                    {
                        GUIUtility.systemCopyBuffer = id.ToString();
                        _copiedUntilTime = Time.unscaledTime + 1.8f;
                    }
                },
                fontSize: 14f, height: 28f, preferredWidth: 96f, flexibleWidth: false);

            // Not in lobby buttons
            var noLobby = PvPUiFactory.CreateVerticalStack(card.Root.transform, "NoLobbyGroup", spacing: 6f);
            _noLobbyGroup = noLobby.gameObject;

            var actionRow = PvPUiFactory.CreateHorizontalRow(noLobby.transform, "ActionRow", spacing: 8f);
            PvPUiFactory.CreateButton(
                actionRow.transform, _theme, "HostBtn", "Host Lobby",
                PvPButtonVariant.Gold, () => { PlayClickSfx(); SteamPvPManager.Instance.HostLobby(friendsOnly: true); },
                fontSize: 16f, height: 38f);
            PvPUiFactory.CreateButton(
                actionRow.transform, _theme, "JoinIdBtn", "Join by ID",
                PvPButtonVariant.Primary, () => { PlayClickSfx(); OnJoinClipboard(); },
                fontSize: 16f, height: 38f);
            PvPUiFactory.CreateButton(
                actionRow.transform, _theme, "FindFriendsBtn", "Find Friends",
                PvPButtonVariant.Secondary, () => { PlayClickSfx(); SteamPvPManager.Instance.RefreshFriendLobbies(); },
                fontSize: 16f, height: 38f);

            _clipboardErrorText = PvPUiFactory.CreateText(
                noLobby.transform, _theme, "ClipboardHint",
                "Copy a friend's Lobby ID first, then click Join by ID.",
                13f, p.WarningBorder, TextAlignmentOptions.MidlineLeft, addShadow: false);
            _clipboardErrorText.gameObject.SetActive(false);

            var friendsStack = PvPUiFactory.CreateVerticalStack(noLobby.transform, "FriendsList", spacing: 5f);
            _friendsListRoot = friendsStack.gameObject;
            for (int i = 0; i < MaxFriendRows; i++)
            {
                var fRow = PvPUiFactory.CreateHorizontalRow(friendsStack.transform, $"Friend_{i}", spacing: 8f, forceExpandWidth: false);
                var fName = PvPUiFactory.CreateText(fRow.transform, _theme, "Name", "", 15f, p.TextSecondary);
                fName.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
                int captured = i;
                PvPUiFactory.CreateButton(
                    fRow.transform, _theme, "JoinBtn", "Join",
                    PvPButtonVariant.Success, () =>
                    {
                        PlayClickSfx();
                        if (captured >= 0 && captured < _friendRows.Count && _friendRows[captured].LobbyId != 0)
                            SteamPvPManager.Instance.JoinLobby(_friendRows[captured].LobbyId);
                    },
                    fontSize: 14f, height: 28f, preferredWidth: 82f, flexibleWidth: false);

                fRow.gameObject.SetActive(false);
                _friendRows.Add(new FriendRow { Root = fRow.gameObject, NameText = fName });
            }

            // In lobby buttons
            var inLobby = PvPUiFactory.CreateHorizontalRow(card.Root.transform, "InLobbyGroup", spacing: 8f);
            _inLobbyGroup = inLobby.gameObject;
            PvPUiFactory.CreateButton(
                inLobby.transform, _theme, "InviteBtn", "Invite Friend",
                PvPButtonVariant.Gold, () => { PlayClickSfx(); SteamPvPManager.Instance.OpenInviteOverlay(); },
                fontSize: 16f, height: 38f);
            PvPUiFactory.CreateButton(
                inLobby.transform, _theme, "LeaveBtn", "Leave Lobby",
                PvPButtonVariant.Danger, () => { PlayClickSfx(); SteamPvPManager.Instance.LeaveLobby(); },
                fontSize: 16f, height: 38f);
        }

        private void BuildSettingsCard(Transform parent)
        {
            var p = _theme.Palette;
            var card = PvPUiFactory.CreateFramedPanel(
                parent, "SettingsCard",
                _theme.CardFillSprite, _theme.CardFrameSprite,
                p.CardBg, p.CardBorder, blockRaycasts: false);

            var vlg = card.Root.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(14, 14, 10, 12);
            vlg.spacing = 8f;
            vlg.childAlignment = TextAnchor.UpperLeft;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            // Header row
            var hdrRow = PvPUiFactory.CreateHorizontalRow(card.Root.transform, "SettingsHdr", spacing: 6f, forceExpandWidth: false);
            var hdr = PvPUiFactory.CreateText(hdrRow.transform, _theme, "Title", "MATCH SETTINGS", 15f, p.TextGold, bold: true);
            hdr.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
            _heartsBadge = PvPUiFactory.CreateBadge(hdrRow.transform, _theme, "HeartsBadge", "5 Hearts", 12f, 22f, 68f);
            _roleBadge = PvPUiFactory.CreateBadge(hdrRow.transform, _theme, "RoleBadge", "HOST", 12f, 22f, 58f);

            // Host compact 2x2 grid
            var hostGrid = PvPUiFactory.CreateVerticalStack(card.Root.transform, "HostSettingsGrid", spacing: 7f);
            _hostSettingsGrid = hostGrid.gameObject;

            var row1 = PvPUiFactory.CreateHorizontalRow(hostGrid.transform, "Row1", spacing: 8f);
            _formatBtn = PvPUiFactory.CreateButton(
                row1.transform, _theme, "FormatBtn", "Clash: Every 3 Years",
                PvPButtonVariant.Primary, () => { PlayClickSfx(); PvPMatchController.Instance.CycleGameMode(); },
                fontSize: 15f, height: 34f);
            _diffBtn = PvPUiFactory.CreateButton(
                row1.transform, _theme, "DiffBtn", "Difficulty: Knight",
                PvPButtonVariant.Primary, () => { PlayClickSfx(); PvPMatchController.Instance.CyclePvEDifficulty(); },
                fontSize: 15f, height: 34f);

            var row2 = PvPUiFactory.CreateHorizontalRow(hostGrid.transform, "Row2", spacing: 8f);
            _tieBtn = PvPUiFactory.CreateButton(
                row2.transform, _theme, "TieBtn", "Tiebreaker: Draw",
                PvPButtonVariant.Secondary, () => { PlayClickSfx(); PvPMatchController.Instance.ToggleTieBreaker(); },
                fontSize: 15f, height: 34f);
            _seedBtn = PvPUiFactory.CreateButton(
                row2.transform, _theme, "SeedBtn", "Shop Seed: Random",
                PvPButtonVariant.Secondary, () => { PlayClickSfx(); PvPMatchController.Instance.ToggleSharedSeed(); },
                fontSize: 15f, height: 34f);
            _newSeedBtn = PvPUiFactory.CreateButton(
                row2.transform, _theme, "NewSeedBtn", "New",
                PvPButtonVariant.Secondary, () => { PlayClickSfx(); PvPMatchController.Instance.RerollSharedSeed(); },
                fontSize: 14f, height: 34f, preferredWidth: 64f, flexibleWidth: false);

            // Guest compact synced summary
            var guestInset = PvPUiFactory.CreateFramedPanel(
                card.Root.transform, "GuestSummary",
                _theme.CardFillSprite, _theme.BadgeFrameSprite,
                p.InsetBg, p.Divider, blockRaycasts: false);
            _guestSettingsBox = guestInset.Root;
            var guestVlg = guestInset.Root.AddComponent<VerticalLayoutGroup>();
            guestVlg.padding = new RectOffset(10, 10, 8, 8);
            guestVlg.childControlWidth = true;
            guestVlg.childControlHeight = true;
            _guestSettingsText = PvPUiFactory.CreateText(
                guestInset.Root.transform, _theme, "SummaryText", "",
                15f, p.TextSecondary, TextAlignmentOptions.Center, wrap: true, addShadow: false);

            // Local Clash Speed (editable by both Host & Guest)
            _clashSpeedBtn = PvPUiFactory.CreateButton(
                card.Root.transform, _theme, "ClashSpeedBtn", "Clash Speed: Auto 1x",
                PvPButtonVariant.Ghost, () => { PlayClickSfx(); PvPMatchController.Instance.CycleClashAutoSpeedMode(); },
                fontSize: 14f, height: 30f);
        }

        private void BuildAdvancedDrawer(Transform parent)
        {
            var p = _theme.Palette;

            _advToggleBtn = PvPUiFactory.CreateButton(
                parent, _theme, "AdvToggleBtn", "> Advanced",
                PvPButtonVariant.Ghost, () =>
                {
                    PlayClickSfx();
                    _advancedExpanded = !_advancedExpanded;
                    _advCard.Root.SetActive(_advancedExpanded);
                    _advToggleBtn.SetText(_advancedExpanded ? "v Advanced" : "> Advanced");
                },
                fontSize: 13f, height: 26f);

            _advCard = PvPUiFactory.CreateFramedPanel(
                parent, "AdvancedCard",
                _theme.CardFillSprite, _theme.CardFrameSprite,
                p.CardBg, p.CardBorder, blockRaycasts: false);

            var vlg = _advCard.Root.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(12, 12, 8, 10);
            vlg.spacing = 6f;
            vlg.childAlignment = TextAnchor.UpperLeft;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var topAdvRow = PvPUiFactory.CreateHorizontalRow(_advCard.Root.transform, "TopAdvRow", spacing: 6f);
            _pvpActiveToggleBtn = PvPUiFactory.CreateButton(
                topAdvRow.transform, _theme, "PvPActiveBtn", "1v1 Enabled: ON",
                PvPButtonVariant.Success, () =>
                {
                    PlayClickSfx();
                    var m = PvPMatchController.Instance;
                    m.SetPvPModeArmed(!m.IsPvPModeArmed);
                },
                fontSize: 13f, height: 28f);

            var testRow = PvPUiFactory.CreateHorizontalRow(_advCard.Root.transform, "P2PTests", spacing: 6f);
            _p2pTestRow = testRow.gameObject;
            PvPUiFactory.CreateButton(
                testRow.transform, _theme, "PingBtn", "Ping",
                PvPButtonVariant.Secondary, () => { PlayClickSfx(); SteamPvPManager.Instance.SendPing(); },
                fontSize: 13f, height: 28f);
            PvPUiFactory.CreateButton(
                testRow.transform, _theme, "HelloBtn", "Test Chat",
                PvPButtonVariant.Secondary, () =>
                {
                    PlayClickSfx();
                    var mgr = SteamPvPManager.Instance;
                    mgr.SendText(PvPPacketType.ChatMessage, $"Hello from {mgr.LocalName}!");
                },
                fontSize: 13f, height: 28f);
            PvPUiFactory.CreateButton(
                testRow.transform, _theme, "ChunkTestBtn", "100KB Test",
                PvPButtonVariant.Secondary, () =>
                {
                    PlayClickSfx();
                    byte[] raw = new byte[100 * 1024];
                    new System.Random(42).NextBytes(raw);
                    bool sent = SteamPvPManager.Instance.SendPacket(PvPPacketType.KingdomSnapshot, raw, compress: true);
                    Plugin.Log?.LogInfo($"[PvP] Sent 100KB chunked test packet: {sent}");
                },
                fontSize: 13f, height: 28f);

            var logInset = PvPUiFactory.CreateFramedPanel(
                _advCard.Root.transform, "LogInset",
                _theme.CardFillSprite, _theme.BadgeFrameSprite,
                p.InsetBg, p.Divider, blockRaycasts: false);
            var insetVlg = logInset.Root.AddComponent<VerticalLayoutGroup>();
            insetVlg.padding = new RectOffset(8, 8, 6, 6);
            insetVlg.childControlWidth = true;
            insetVlg.childControlHeight = true;
            logInset.Root.AddComponent<LayoutElement>().minHeight = 96f;

            _logText = PvPUiFactory.CreateText(
                logInset.Root.transform, _theme, "LogText", "No events yet.",
                13f, p.TextSecondary, TextAlignmentOptions.TopLeft, wrap: true, addShadow: false);

            _advCard.Root.SetActive(false);
        }

        public void OpenScreen()
        {
            if (_screenRoot == null) return;
            try { _mainMenu?._mainMenuPanel?.HidePanel(); }
            catch { }

            _isOpen = true;
            _screenRoot.SetActive(true);
            _screenRoot.transform.SetAsLastSibling();
            Refresh();
        }

        public void CloseScreen()
        {
            _isOpen = false;
            if (_screenRoot != null)
                _screenRoot.SetActive(false);

            try { _mainMenu?._mainMenuPanel?.ShowPanel(); }
            catch { }
        }

        public void Update()
        {
            if (!_isOpen || _screenRoot == null || !_screenRoot.activeInHierarchy)
                return;

            try
            {
                var kb = Keyboard.current;
                if (kb != null && kb.escapeKey != null && kb.escapeKey.wasPressedThisFrame)
                {
                    PlayClickSfx();
                    CloseScreen();
                    return;
                }
            }
            catch { }

            Refresh();
        }

        private void Refresh()
        {
            if (_screenRoot == null || !_screenRoot.activeSelf) return;

            var mgr = SteamPvPManager.Instance;
            var match = PvPMatchController.Instance;
            var activeTransport = PvPTransportHost.Active;
            var p = _theme.Palette;

            bool isConnected = activeTransport.State == PvPConnectionState.Connected;
            bool isSteamActive = !PvPTransportHost.IsOverridden;
            bool isVerified = !isSteamActive || mgr.IsVersionVerified;
            bool inSteamLobby = mgr.CurrentLobbyId != 0;

            // Header status + ping badges
            switch (mgr.State)
            {
                case PvPConnectionState.Connected:
                    if (mgr.IsVersionVerified)
                        _stateBadge.Set("CONNECTED", p.SuccessFill, p.SuccessBorder, p.TextPrimary);
                    else
                        _stateBadge.Set("VERIFYING", p.WarningFill, p.WarningBorder, p.TextPrimary);
                    break;
                case PvPConnectionState.CreatingLobby:
                case PvPConnectionState.JoiningLobby:
                    _stateBadge.Set("JOINING...", p.WarningFill, p.WarningBorder, p.TextPrimary);
                    break;
                case PvPConnectionState.InLobbyWaitingForOpponent:
                    _stateBadge.Set("IN LOBBY", p.WarningFill, p.WarningBorder, p.TextPrimary);
                    break;
                default:
                    if (isConnected)
                        _stateBadge.Set("CONNECTED", p.InfoFill, p.InfoBorder, p.TextPrimary);
                    else
                        _stateBadge.Set("READY", p.InsetBg, p.CardBorder, p.TextMuted);
                    break;
            }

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

            // Lobby matchup line
            string localName = mgr.LocalSteamId != 0 ? mgr.LocalName : "You";
            string matchup = isConnected && !string.IsNullOrEmpty(activeTransport.OpponentName)
                ? $"{localName}   vs   {activeTransport.OpponentName}"
                : (mgr.LocalSteamId != 0 ? $"Player: {localName}" : "Connecting to Steam...");
            PvPUiFactory.SetTextIfChanged(_matchupText, matchup);

            // Version / mod rejection banner
            bool hasReject = !string.IsNullOrEmpty(mgr.LastRejectReason);
            if (_rejectBanner.Root.activeSelf != hasReject)
                _rejectBanner.Root.SetActive(hasReject);
            if (hasReject)
                PvPUiFactory.SetTextIfChanged(_rejectBannerText, mgr.LastRejectReason);

            // Lobby code row
            if (_lobbyCodeRow.activeSelf != inSteamLobby) _lobbyCodeRow.SetActive(inSteamLobby);
            if (inSteamLobby)
            {
                PvPUiFactory.SetTextIfChanged(_lobbyCodeText, $"Lobby ID: {mgr.CurrentLobbyId}");
                _copyCodeBtn.SetText(Time.unscaledTime < _copiedUntilTime ? "Copied!" : "Copy ID");
            }

            if (_noLobbyGroup.activeSelf != !inSteamLobby) _noLobbyGroup.SetActive(!inSteamLobby);
            if (_inLobbyGroup.activeSelf != inSteamLobby) _inLobbyGroup.SetActive(inSteamLobby);

            if (!inSteamLobby)
            {
                bool showClipErr = Time.unscaledTime < _clipboardErrorUntil;
                if (_clipboardErrorText.gameObject.activeSelf != showClipErr)
                    _clipboardErrorText.gameObject.SetActive(showClipErr);

                var friends = mgr.FriendLobbies;
                int shown = Math.Min(friends.Count, MaxFriendRows);
                if (_friendsListRoot.activeSelf != (shown > 0))
                    _friendsListRoot.SetActive(shown > 0);
                for (int i = 0; i < _friendRows.Count; i++)
                {
                    var row = _friendRows[i];
                    if (row.Root == null) continue;
                    bool active = i < shown;
                    if (row.Root.activeSelf != active) row.Root.SetActive(active);
                    if (active)
                    {
                        var f = friends[i];
                        row.LobbyId = f.LobbyId;
                        string label = f.FriendName;
                        if (!string.IsNullOrEmpty(f.ModVersion) && f.ModVersion != MyPluginInfo.PLUGIN_VERSION)
                            label = $"{f.FriendName}  (v{f.ModVersion} - mismatch)";
                        PvPUiFactory.SetTextIfChanged(row.NameText, label);
                    }
                }
            }

            // Settings card
            bool canEdit = isConnected ? activeTransport.IsHost : (!inSteamLobby || mgr.IsHost);
            _heartsBadge.Set($"{match.Rules.StartingHearts} Hearts", p.DangerFill, p.DangerBorder, p.TextPrimary);
            _roleBadge.Set(
                canEdit ? "HOST" : "GUEST",
                canEdit ? p.BtnGoldFill : p.InfoFill,
                canEdit ? p.BtnGoldBorder : p.InfoBorder,
                p.TextPrimary);

            if (_hostSettingsGrid.activeSelf != canEdit) _hostSettingsGrid.SetActive(canEdit);
            if (_guestSettingsBox.activeSelf != !canEdit) _guestSettingsBox.SetActive(!canEdit);

            string formatShort = match.Rules.Mode == PvPGameMode.EveryYearDuel
                ? "Every Year"
                : $"Every {match.Rules.EffectiveClashInterval} Years";
            string diffName = match.GetSyncedDifficultyDisplayName();
            string tieShort = match.Rules.TieBreaker == PvPTieBreakerMode.DrawOnDoubleWin ? "Draw" : "Faster Wins";
            string seedShort = match.Rules.UseSharedSeed ? $"Shared ({match.SharedSeed % 10000:D4})" : "Random";

            if (canEdit)
            {
                _formatBtn.SetText($"Clash: {formatShort}");
                _diffBtn.SetText($"Difficulty: {diffName}");
                _tieBtn.SetText($"Tiebreaker: {tieShort}");
                _seedBtn.SetText($"Shop Seed: {seedShort}");
                _newSeedBtn.SetVisible(match.Rules.UseSharedSeed);
            }
            else
            {
                PvPUiFactory.SetTextIfChanged(_guestSettingsText,
                    $"Clash: {formatShort}  |  Difficulty: {diffName}\nTiebreaker: {tieShort}  |  Shop Seed: {seedShort}");
            }

            string speedLabel = match.ClashAutoSpeedMode switch
            {
                ClashAutoSpeedMode.Normal1x => "Auto 1x",
                ClashAutoSpeedMode.Fast2x => "Auto 2x",
                _ => "Manual"
            };
            _clashSpeedBtn.SetText($"Clash Speed: {speedLabel}");

            // Footer
            bool canLaunch = isConnected && isVerified;
            if (_startMatchBtn.Button != null)
                _startMatchBtn.Button.interactable = canLaunch;

            if (canLaunch)
            {
                _startMatchBtn.SetText("Start 1v1");
                if (_startMatchBtn.Variant != PvPButtonVariant.Success)
                    _startMatchBtn.ApplyVariant(_theme, PvPButtonVariant.Success);
                PvPUiFactory.SetTextIfChanged(_footerHintText, "Ready! Pick your King to begin.");
            }
            else if (isConnected && !isVerified)
            {
                _startMatchBtn.SetText("Verifying...");
                if (_startMatchBtn.Variant != PvPButtonVariant.Ghost)
                    _startMatchBtn.ApplyVariant(_theme, PvPButtonVariant.Ghost);
                PvPUiFactory.SetTextIfChanged(_footerHintText, "Verifying mod version with opponent...");
            }
            else if (inSteamLobby)
            {
                _startMatchBtn.SetText("Waiting...");
                if (_startMatchBtn.Variant != PvPButtonVariant.Ghost)
                    _startMatchBtn.ApplyVariant(_theme, PvPButtonVariant.Ghost);
                PvPUiFactory.SetTextIfChanged(_footerHintText, "Invite a friend or share your Lobby ID.");
            }
            else
            {
                _startMatchBtn.SetText("Start 1v1");
                if (_startMatchBtn.Variant != PvPButtonVariant.Ghost)
                    _startMatchBtn.ApplyVariant(_theme, PvPButtonVariant.Ghost);
                PvPUiFactory.SetTextIfChanged(_footerHintText, "Host or join a friend to play.");
            }

            // Advanced drawer
            if (_advancedExpanded)
            {
                _pvpActiveToggleBtn.SetVisible(canEdit);
                if (canEdit)
                {
                    _pvpActiveToggleBtn.SetText(match.IsPvPModeArmed ? "1v1 Enabled: ON" : "1v1 Enabled: OFF");
                    var v = match.IsPvPModeArmed ? PvPButtonVariant.Success : PvPButtonVariant.Danger;
                    if (_pvpActiveToggleBtn.Variant != v) _pvpActiveToggleBtn.ApplyVariant(_theme, v);
                }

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

        private void OnStartMatchClicked()
        {
            var match = PvPMatchController.Instance;
            if (PvPTransportHost.Active.State != PvPConnectionState.Connected)
                return;
            if (!PvPTransportHost.IsOverridden && !SteamPvPManager.Instance.IsVersionVerified)
                return;

            // Ensure 1v1 mode is armed when clicking Start 1v1
            if (!match.IsPvPModeArmed && PvPTransportHost.Active.IsHost)
                match.SetPvPModeArmed(true);

            PlayStartSfx();
            _isOpen = false;
            if (_screenRoot != null) _screenRoot.SetActive(false);

            try
            {
                if (_mainMenu != null)
                {
                    Plugin.Log?.LogInfo("[PvPUI] Launching directly into King Selection from Native 1v1 PvP Screen...");
                    _mainMenu.OnStartBtn();
                    return;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPUI] Direct OnStartBtn transition failed ({ex.Message}); showing MainMenuPanel.");
            }

            CloseScreen();
        }

        private void OnJoinClipboard()
        {
            string clip = (GUIUtility.systemCopyBuffer ?? string.Empty).Trim();
            if (ulong.TryParse(clip, out ulong parsedId) && parsedId != 0)
            {
                _clipboardErrorUntil = 0f;
                SteamPvPManager.Instance.JoinLobby(parsedId);
            }
            else
            {
                _clipboardErrorUntil = Time.unscaledTime + 3.5f;
                Plugin.Log?.LogWarning($"[PvP] Clipboard does not contain a valid Lobby ID: '{clip}'");
            }
        }

        private static void StripLocalization(GameObject go)
        {
            try
            {
                var locs = go.GetComponentsInChildren<Localize>(true);
                if (locs != null)
                {
                    for (int i = 0; i < locs.Length; i++)
                    {
                        if (locs[i] != null)
                            UnityEngine.Object.DestroyImmediate(locs[i]);
                    }
                }
            }
            catch { }
        }

        private void PlayClickSfx()
        {
            try
            {
                if (_nativeClickSfx != null)
                    Audio.Play(Audio.UI(_nativeClickSfx));
            }
            catch { }
        }

        private void PlayStartSfx()
        {
            try
            {
                if (_nativeStartSfx != null)
                    Audio.Play(Audio.UI(_nativeStartSfx));
                else
                    PlayClickSfx();
            }
            catch { }
        }
    }
}
