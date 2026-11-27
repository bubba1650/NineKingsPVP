using System;
using Core;
using Gameplay;
using GameplayInterface;

namespace _9_Kings_Mod.Gameplay
{
    /// <summary>
    /// Manages temporary per-Clash gameplay control overrides:
    /// 1. Forces Auto-Attack ON symmetrically on both Castles during Clashes and restores after.
    /// 2. Optionally drops game speed to 1x when a Clash begins (allowing manual speed-up mid-Clash)
    ///    and restores the player's saved PvE speed + preferred speed when the Clash finishes.
    /// </summary>
    internal sealed class ClashControlOverrides
    {
        public bool AutoSlowClashTo1x { get; set; } = true;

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
            if (!isMatchActive || !AutoSlowClashTo1x) return;
            if (phase != PvPTurnPhase.ClashInBattle && phase != PvPTurnPhase.ClashReadyToStart) return;

            ApplyClashAuto1xSpeed(speedView, source);
        }

        public void ApplyClashAuto1xSpeed(GameplayUI_ChangeSpeedView speedView, string source)
        {
            if (!AutoSlowClashTo1x || _appliedClash1xThisWave) return;

            try
            {
                speedView ??= GameplayUI.ChangeSpeedView;
                if (speedView == null) return;

                float beforeScale = UnityEngine.Time.timeScale;
                if (!_hasSavedPreClashSpeed)
                {
                    _savedPreClashSpeed = GameplayUI_ChangeSpeedView.FastingForward;
                    _savedPreferredSpeed = speedView.m_PreferredFastingForward;
                    _hasSavedPreClashSpeed = true;
                }

                speedView.SetNormalSpeed();
                if (UnityEngine.Time.timeScale > 1.01f)
                {
                    UnityEngine.Time.timeScale = 1f;
                }

                _appliedClash1xThisWave = true;
                Plugin.Log?.LogInfo(
                    $"[PvPMatch] Clash Auto-1x ({source}): speed -> {GameplayUI_ChangeSpeedView.FastingForward}, " +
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

        public void RestoreAll()
        {
            RestoreAutoAttackAfterClash();
            RestoreSpeedAfterClash();
        }
    }
}
