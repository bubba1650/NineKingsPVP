using System;
using Core;
using Gameplay;
using GameplayInterface;

namespace _9_Kings_Mod.Gameplay
{
    /// <summary>Local QoL preference for automatic Clash playback speed.</summary>
    public enum ClashAutoSpeedMode
    {
        Off = 0,
        Normal1x = 1,
        Fast2x = 2
    }

    /// <summary>
    /// Manages temporary per-Clash gameplay control overrides:
    /// 1. Forces Auto-Attack ON symmetrically on both Castles during Clashes and restores after.
    /// 2. Optionally switches game speed to 1x or 2x when a Clash begins (updating both Time.timeScale
    ///    and the native SpeedControlButton selected highlight, while still allowing manual clicks mid-Clash)
    ///    and restores the player's saved PvE speed + preferred speed when the Clash finishes.
    /// </summary>
    internal sealed class ClashControlOverrides
    {
        public ClashAutoSpeedMode AutoSpeedMode { get; set; } = ClashAutoSpeedMode.Normal1x;

        public bool AutoSlowClashTo1x
        {
            get => AutoSpeedMode != ClashAutoSpeedMode.Off;
            set => AutoSpeedMode = value ? ClashAutoSpeedMode.Normal1x : ClashAutoSpeedMode.Off;
        }

        public string AutoSpeedDisplayLabel => AutoSpeedMode switch
        {
            ClashAutoSpeedMode.Normal1x => "1x",
            ClashAutoSpeedMode.Fast2x => "2x",
            _ => "OFF"
        };

        public void CycleAutoSpeedMode()
        {
            AutoSpeedMode = AutoSpeedMode switch
            {
                ClashAutoSpeedMode.Normal1x => ClashAutoSpeedMode.Fast2x,
                ClashAutoSpeedMode.Fast2x => ClashAutoSpeedMode.Off,
                _ => ClashAutoSpeedMode.Normal1x
            };
        }

        private bool _savedPrevAutoAttack;
        private bool _restorableAutoAttack;
        private bool _hasSavedPreClashSpeed;
        private bool _appliedClash1xThisWave;
        private GameplayUI_ChangeSpeedView.Speed _savedPreClashSpeed;
        private GameplayUI_ChangeSpeedView.Speed _savedPreferredSpeed;

        public void ResetState()
        {
            _restorableAutoAttack = false;
            _hasSavedPreClashSpeed = false;
            _appliedClash1xThisWave = false;
        }

        public void ResetForNewWave()
        {
            _appliedClash1xThisWave = false;
        }

        public void EnforceAutoAttackForClash(bool forceAutoAttack)
        {
            if (!forceAutoAttack) return;

            try
            {
                if (!_restorableAutoAttack && Wave.PlayerBase != null)
                {
                    _savedPrevAutoAttack = Wave.PlayerBase.forceAutoAttack;
                    _restorableAutoAttack = true;
                }

                GameplayManager.SetAutoAttack(true);
                if (Wave.PlayerBase != null)
                {
                    Wave.PlayerBase.forceAutoAttack = true;
                }
                if (Wave.MultiplayerEnemyBase != null)
                {
                    Wave.MultiplayerEnemyBase.forceAutoAttack = true;
                }
                Plugin.Log?.LogInfo("[PvPMatch] Auto-Attack forced ON symmetrically for both castles in PvP Clash.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] EnforceAutoAttackForClash warning: {ex.Message}");
            }
        }

        public void RestoreAutoAttackAfterClash()
        {
            if (!_restorableAutoAttack) return;
            _restorableAutoAttack = false;

            try
            {
                if (Wave.PlayerBase != null)
                {
                    Wave.PlayerBase.forceAutoAttack = _savedPrevAutoAttack;
                }
            }
            catch
            {
                // Ignore if leaving scene
            }
        }

        public void OnChangeSpeedViewShown(bool isMatchActive, PvPTurnPhase phase, GameplayUI_ChangeSpeedView speedView, string source)
        {
            if (!isMatchActive || AutoSpeedMode == ClashAutoSpeedMode.Off) return;
            if (phase != PvPTurnPhase.ClashInBattle && phase != PvPTurnPhase.ClashReadyToStart) return;

            ApplyClashAuto1xSpeed(speedView, source);
        }

        public void ApplyClashAuto1xSpeed(GameplayUI_ChangeSpeedView speedView, string source)
        {
            if (AutoSpeedMode == ClashAutoSpeedMode.Off || _appliedClash1xThisWave) return;

            try
            {
                speedView ??= GameplayUI.ChangeSpeedView;
                if (speedView == null) return;

                var targetSpeed = AutoSpeedMode == ClashAutoSpeedMode.Fast2x
                    ? GameplayUI_ChangeSpeedView.Speed.Fast
                    : GameplayUI_ChangeSpeedView.Speed.Normal;

                float beforeScale = UnityEngine.Time.timeScale;
                if (!_hasSavedPreClashSpeed)
                {
                    _savedPreClashSpeed = GameplayUI_ChangeSpeedView.FastingForward;
                    _savedPreferredSpeed = speedView.m_PreferredFastingForward;
                    _hasSavedPreClashSpeed = true;
                }

                // Drive speed through 9 Kings' native EnableFastingForward + SetSelected button visuals
                // so Time.timeScale matches 9 Kings' exact speed value AND the active button highlights properly.
                speedView.EnableFastingForward(targetSpeed);
                SyncSpeedButtonSelection(speedView, targetSpeed);

                _appliedClash1xThisWave = true;
                Plugin.Log?.LogInfo(
                    $"[PvPMatch] Clash Auto-Speed ({source}): speed -> {GameplayUI_ChangeSpeedView.FastingForward} (target={targetSpeed}), " +
                    $"timeScale {beforeScale:0.00} -> {UnityEngine.Time.timeScale:0.00} " +
                    $"(saved PvE={_savedPreClashSpeed}, pref={_savedPreferredSpeed}).");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] ApplyClashAuto1xSpeed({source}) warning: {ex.Message}");
            }
        }

        public void RestoreSpeedAfterClash()
        {
            _appliedClash1xThisWave = false;
            if (!_hasSavedPreClashSpeed) return;
            _hasSavedPreClashSpeed = false;

            try
            {
                var speedView = GameplayUI.ChangeSpeedView;
                if (speedView != null)
                {
                    speedView.m_PreferredFastingForward = _savedPreferredSpeed;
                    speedView.SetPreferred(_savedPreferredSpeed);
                    speedView.EnableFastingForward(_savedPreClashSpeed);
                    SyncSpeedButtonSelection(speedView, _savedPreClashSpeed);
                    Plugin.Log?.LogInfo(
                        $"[PvPMatch] Clash ended: restored PvE speed -> {_savedPreClashSpeed} " +
                        $"(pref={_savedPreferredSpeed}, timeScale={UnityEngine.Time.timeScale:0.00}).");
                }
            }
            catch
            {
                // Ignore if leaving scene
            }
        }

        private static void SyncSpeedButtonSelection(GameplayUI_ChangeSpeedView speedView, GameplayUI_ChangeSpeedView.Speed activeSpeed)
        {
            if (speedView == null) return;
            try
            {
                speedView.m_PauseGameControl?.SetSelected(activeSpeed == GameplayUI_ChangeSpeedView.Speed.Paused);
                speedView.m_NormalControl?.SetSelected(activeSpeed == GameplayUI_ChangeSpeedView.Speed.Normal);
                speedView.m_FastControl?.SetSelected(activeSpeed == GameplayUI_ChangeSpeedView.Speed.Fast);
                speedView.m_SuperFastControl?.SetSelected(activeSpeed == GameplayUI_ChangeSpeedView.Speed.SuperFast);
            }
            catch
            {
                // Ignore if UI controls are tearing down
            }
        }

        public void RestoreAll()
        {
            RestoreAutoAttackAfterClash();
            RestoreSpeedAfterClash();
        }
    }
}

