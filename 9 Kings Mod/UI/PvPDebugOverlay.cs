using System;
using _9_Kings_Mod.Gameplay;
using _9_Kings_Mod.Networking;
using UnityEngine;
using UnityEngine.InputSystem;

namespace _9_Kings_Mod.UI
{
    /// <summary>
    /// Persistent Unity MonoBehaviour that pumps SteamPvPManager and PvPMatchController each frame,
    /// handles the F9 hotkey, and manages our native Unity uGUI (Canvas + TextMeshPro) views:
    /// - PvPHudView (top status banner + Clash result toast)
    /// - PvPMatchOverModal (Match Over &amp; Rematch modal)
    /// - PvPLobbyPanel (F9 Steam lobby, invite, rules &amp; collapsible diagnostics panel)
    /// </summary>
    public class PvPDebugOverlay : MonoBehaviour
    {
        public PvPDebugOverlay(IntPtr ptr) : base(ptr) { }

        private PvPUiTheme _theme;
        private Canvas _canvas;
        private PvPLobbyPanel _lobbyPanel;
        private PvPHudView _hudView;
        private PvPMatchOverModal _matchOverModal;

        private bool _visible = false;
        private bool _wasMatchActive;
        private bool _matchOverModalDismissed;
        private bool _uiBuilt;
        private bool _uiBuildFailed;

        private void Awake()
        {
            SteamPvPManager.Instance.Initialize();
            PvPMatchController.Instance.Initialize();
            Plugin.Log?.LogInfo("PvPDebugOverlay active (Native Main Menu + In-Match uGUI). Press F9 to toggle in-match overlay.");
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
            }
            catch
            {
                // Ignore if InputSystem is temporarily unavailable during scene transitions
            }

            if (!_uiBuilt && !_uiBuildFailed)
            {
                TryBuildNativeUI();
            }

            if (_uiBuilt && _canvas != null)
            {
                try
                {
                    _theme.TickFontResolution();
                    PvPNativeMainMenu.Instance.Update();

                    var match = PvPMatchController.Instance;
                    bool matchActive = match.IsMatchActive;

                    // When transitioning into or out of a match, keep the floating Lobby panel neatly tucked away
                    if (matchActive != _wasMatchActive)
                    {
                        _wasMatchActive = matchActive;
                        _visible = false;
                    }

                    // In-match HUD, Clash Toast, Match Over Modal, and docked [F9] drawer only pop up once a match starts
                    _hudView.Refresh(match, ref _matchOverModalDismissed);
                    _matchOverModal.Refresh(match, _matchOverModalDismissed);
                    _lobbyPanel.Refresh(_visible);
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogError($"[PvPDebugOverlay] uGUI Refresh error: {ex}");
                }
            }
        }

        private void TryBuildNativeUI()
        {
            try
            {
                _theme = new PvPUiTheme();
                _theme.EnsureResources();
                PvPNativeMainMenu.Instance.SetTheme(_theme);

                _canvas = PvPUiFactory.CreateRootCanvas("NineKingsPvP_UICanvas", sortingOrder: 5000);
                Transform root = _canvas.transform;

                // Layer order: HUD -> Lobby Drawer -> MatchOverModal (modal scrim sits on top of everything)
                _hudView = new PvPHudView(
                    root,
                    _theme,
                    onReopenMatchOverModal: () => _matchOverModalDismissed = false,
                    onToggleInMatchDrawer: () => _visible = !_visible);
                _lobbyPanel = new PvPLobbyPanel(root, _theme, () => _visible = !_visible);
                _matchOverModal = new PvPMatchOverModal(root, _theme, () => _matchOverModalDismissed = true);

                // Start hidden on launch; Root Main Menu hosts the native "1v1 PvP" screen
                _lobbyPanel.Refresh(visible: false);

                _uiBuilt = true;
                Plugin.Log?.LogInfo("[PvPUI] Native uGUI Canvas + In-Match views initialized (hidden until match starts).");
            }
            catch (Exception ex)
            {
                _uiBuildFailed = true;
                Plugin.Log?.LogError($"[PvPUI] Failed to build native uGUI Canvas: {ex}");
            }
        }

        private void OnApplicationQuit()
        {
            SteamPvPManager.Instance.LeaveLobby();
        }
    }
}
