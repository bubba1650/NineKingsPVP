using System;
using _9_Kings_Mod.Gameplay;
using _9_Kings_Mod.Networking;
using UnityEngine;
using UnityEngine.InputSystem;

namespace _9_Kings_Mod.UI
{
    /// <summary>
    /// Persistent Unity MonoBehaviour that pumps SteamPvPManager and PvPMatchController each frame,
    /// captures InputSystem keyboard/mouse input, and delegates rendering to focused IMGUI views:
    /// - PvPHudView (top status banner + Clash result toast)
    /// - PvPMatchOverModal (Match Over &amp; Rematch modal)
    /// - PvPLobbyPanel (F9 Steam lobby, invite, rules &amp; log panel)
    /// </summary>
    public class PvPDebugOverlay : MonoBehaviour
    {
        public PvPDebugOverlay(IntPtr ptr) : base(ptr) { }

        private readonly ImGuiTheme _ui = new();
        private readonly PvPHudView _hudView = new();
        private readonly PvPMatchOverModal _matchOverModal = new();
        private readonly PvPLobbyPanel _lobbyPanel = new();

        private bool _visible = true;
        private bool _matchOverModalDismissed;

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
                    _ui.MouseGuiPos = new Vector2(raw.x, Screen.height - raw.y);

                    if (mouse.leftButton != null && mouse.leftButton.wasPressedThisFrame)
                    {
                        _ui.ClickPending = true;
                        _ui.ClickGuiPos = _ui.MouseGuiPos;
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
                var match = PvPMatchController.Instance;
                _hudView.Draw(_ui, match, ref _matchOverModalDismissed);
                _matchOverModal.Draw(_ui, match, ref _matchOverModalDismissed);

                if (!_visible)
                {
                    var pillRect = new Rect(14f, 14f, 128f, 26f);
                    if (_ui.DrawButton(pillRect, "PvP Lobby [F9]"))
                        _visible = true;
                    _ui.ClickPending = false;
                    return;
                }

                _lobbyPanel.Draw(_ui, ref _visible);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[PvPDebugOverlay] OnGUI error: {ex}");
            }
            finally
            {
                // Always clear click after one GUI pass so a single click never double-fires
                _ui.ClickPending = false;
            }
        }
    }
}
