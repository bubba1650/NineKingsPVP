using AfterGameInterface;
using Core;
using Core.Entities;
using Gameplay;
using GameplayInterface;
using HarmonyLib;
using MainMenuUI;
using MultiplayerSystems;
using _9_Kings_Mod.Gameplay;
using _9_Kings_Mod.UI;
using UnityEngine;

namespace _9_Kings_Mod.Patches
{
    /// <summary>
    /// Harmony patches for Clash combat controls, Castle auto-aim, stalemate gating,
    /// Build-phase PvE defeat shop penalty, Clash Auto-1x speed, clean Pause Menu exit,
    /// and suppression of 9 Kings' built-in 8-player async multiplayer UI panels.
    /// </summary>
    internal static class PvPCombatAndUIPatches
    {
        // ---- Post-Wave Cleanup & Build View Hooks ----

        [HarmonyPatch(typeof(GameplayUI), nameof(GameplayUI.CallEndWaveUIs))]
        private static class FlushBoardCleanupOnEndWaveUIsPatch
        {
            private static bool Prefix()
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive && ctrl.TurnPhase == PvPTurnPhase.MatchOver)
                {
                    Plugin.Log?.LogInfo("[PvPPatches] Suppressed GameplayUI.CallEndWaveUIs() because 1v1 Match Over is active.");
                    return false;
                }
                return true;
            }

            private static void Postfix()
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.OnAfterCallEndWaveUIs();
                }
            }
        }

        [HarmonyPatch(typeof(GameplayUI_PlacingView), nameof(GameplayUI_PlacingView.Show))]
        private static class FlushBoardCleanupOnPlacingShowPatch
        {
            private static void Postfix()
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.OnPlacingViewShown();
                }
            }
        }

        // ---- Balanced PvE Defeat Penalty (1 Random Card, No Rerolls) ----

        [HarmonyPatch(typeof(GameplayUI_ShopView), nameof(GameplayUI_ShopView.CreateStoreCards))]
        private static class RestrictShopCardsOnPvELossPatch
        {
            private static void Postfix(GameplayUI_ShopView __instance)
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.OnShopCreateStoreCards(__instance);
                }
            }
        }

        [HarmonyPatch(typeof(GameplayUI_ShopView), nameof(GameplayUI_ShopView.Show))]
        private static class RestrictShopShowOnPvELossPatch
        {
            private static void Postfix(GameplayUI_ShopView __instance)
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.OnShopShown(__instance);
                }
            }
        }

        [HarmonyPatch(typeof(GameplayUI_ShopView), nameof(GameplayUI_ShopView.Reroll))]
        private static class BlockShopRerollOnPvELossPatch
        {
            private static bool Prefix(GameplayUI_ShopView __instance)
            {
                return !PvPMatchController.Instance.ShouldBlockShopReroll(__instance);
            }
        }

        [HarmonyPatch(typeof(GameplayUI_ShopView), nameof(GameplayUI_ShopView.Hide))]
        private static class RestoreShopOnHidePatch
        {
            private static void Postfix(GameplayUI_ShopView __instance)
            {
                PvPMatchController.Instance.OnShopHidden(__instance);
            }
        }

        // ---- Clash Auto-1x Speed & Auto-Attack Enforcement ----

        [HarmonyPatch(typeof(GameplayUI_ChangeSpeedView), nameof(GameplayUI_ChangeSpeedView.Show))]
        private static class ClashAuto1xOnSpeedShowPatch
        {
            private static void Postfix(GameplayUI_ChangeSpeedView __instance)
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.OnChangeSpeedViewShown(__instance, "ChangeSpeedView.Show");
                }
            }
        }

        [HarmonyPatch(typeof(GameplayUI_ChangeSpeedView), nameof(GameplayUI_ChangeSpeedView.ApplyInitialState))]
        private static class ClashAuto1xOnSpeedInitPatch
        {
            private static void Postfix(GameplayUI_ChangeSpeedView __instance)
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.OnChangeSpeedViewShown(__instance, "ChangeSpeedView.ApplyInitialState");
                }
            }
        }

        [HarmonyPatch(typeof(GameplayManager), nameof(GameplayManager.SetAutoAttack))]
        private static class ForceAutoAttackOnClashPatch
        {
            private static void Prefix(ref bool enable)
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive &&
                    ctrl.Rules.ForceAutoAttackOnClash &&
                    (ctrl.TurnPhase == PvPTurnPhase.ClashInBattle || ctrl.TurnPhase == PvPTurnPhase.ClashReadyToStart))
                {
                    enable = true;
                }
            }
        }

        // ---- Stalemate Protection & Castle Auto-Aim / Diagnostics ----

        [HarmonyPatch(typeof(StalemateSystem.StalemateManager), nameof(StalemateSystem.StalemateManager.Update))]
        private static class GuardEarlyStalemateUpdatePatch
        {
            private static bool Prefix()
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive)
                    return true;

                return ctrl.ShouldAllowStalemateUpdate();
            }
        }

        [HarmonyPatch(typeof(StalemateSystem.StalemateManager), nameof(StalemateSystem.StalemateManager.OnEnableStalemate))]
        private static class GuardEarlyStalematePatch
        {
            private static bool Prefix(StalemateSystem.StalemateManager __instance)
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive)
                    return true;

                return ctrl.ShouldAllowStalemateActivation(__instance);
            }
        }

        [HarmonyPatch(typeof(GameplayUI_Stalemate), nameof(GameplayUI_Stalemate.Show))]
        private static class GuardEarlyStalemateUIPatch
        {
            private static bool Prefix()
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive)
                    return true;

                return ctrl.ShouldAllowStalemateUI();
            }
        }

        [HarmonyPatch(typeof(Core.Entities.CastleBase), nameof(Core.Entities.CastleBase.StartCastleAttack))]
        private static class CastleAttackDiagnosticsPatch
        {
            private static void Postfix(Core.Entities.CastleBase __instance)
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.LogCastleAttackEvent(__instance);
                }
            }
        }

        [HarmonyPatch(typeof(Core.Kingdoms.PlayerBase), nameof(Core.Kingdoms.PlayerBase.ExposeTarget))]
        private static class BaseTargetExposedDiagnosticsPatch
        {
            private static void Postfix(Core.Kingdoms.PlayerBase __instance)
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.LogBaseTargetExposed(__instance);
                }
            }
        }

        [HarmonyPatch(typeof(Core.Kingdoms.PlayerBase), nameof(Core.Kingdoms.PlayerBase.CombatOn_Change))]
        private static class ClashCastleAutoAimPatch
        {
            private static void Postfix(Core.Kingdoms.PlayerBase __instance, bool combatOn)
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.OnPlayerBaseCombatOnChanged(__instance, combatOn);
                }
            }
        }

        // ---- Clean Early Exit to Main Menu (Forfeit + Never Hang on MultiplayerHub) ----

        [HarmonyPatch(typeof(GameplayUI_PauseMenu_Quit_AreYouSure), nameof(GameplayUI_PauseMenu_Quit_AreYouSure.YesBtn_Click))]
        private static class CleanExitOnQuitAreYouSurePatch
        {
            private static void Prefix()
            {
                PvPMatchController.Instance.PrepareForEarlyExitToMenu("PauseMenu_Quit_AreYouSure.YesBtn_Click");
            }
        }

        [HarmonyPatch(typeof(GameplayUI_PauseMenu), nameof(GameplayUI_PauseMenu.OnReallyQuitBtn))]
        private static class CleanExitOnReallyQuitPatch
        {
            private static void Prefix()
            {
                PvPMatchController.Instance.PrepareForEarlyExitToMenu("PauseMenu.OnReallyQuitBtn");
            }
        }

        [HarmonyPatch(typeof(GameplayUI_PauseMenu_Quit), nameof(GameplayUI_PauseMenu_Quit.SaveAndQuitBtn_Click))]
        private static class CleanExitOnSaveAndQuitPatch
        {
            private static void Prefix()
            {
                PvPMatchController.Instance.PrepareForEarlyExitToMenu("PauseMenu_Quit.SaveAndQuitBtn_Click");
            }
        }

        // ---- Clean 1v1 Quick Restart & Post-Run Restart Interception (Never Skip Reset or Hit Official Hub) ----

        [HarmonyPatch(typeof(GameplayUI_PauseMenu_QuickRestart_AreYouSure), nameof(GameplayUI_PauseMenu_QuickRestart_AreYouSure.YesBtn_Click))]
        private static class CleanQuickRestartOnPauseMenuPatch
        {
            private static bool Prefix()
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive)
                    return true;

                ctrl.HandleQuickRestartRequested("PauseMenu_QuickRestart_AreYouSure.YesBtn_Click");
                return false;
            }
        }

        [HarmonyPatch(typeof(GameplayUI_EndUI), nameof(GameplayUI_EndUI.NewRunBtn_Click))]
        private static class CleanNewRunOnEndUIPatch
        {
            private static bool Prefix()
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive && !ctrl.ShouldInterceptNewGame())
                    return true;

                ctrl.HandleQuickRestartRequested("GameplayUI_EndUI.NewRunBtn_Click");
                return false;
            }
        }

        [HarmonyPatch(typeof(AfterGameUI), nameof(AfterGameUI.QuickRestartBtn_Click))]
        private static class CleanQuickRestartOnAfterGamePatch
        {
            private static bool Prefix()
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive && !ctrl.ShouldInterceptNewGame())
                    return true;

                ctrl.HandleQuickRestartRequested("AfterGameUI.QuickRestartBtn_Click");
                return false;
            }
        }

        [HarmonyPatch(typeof(NextUpButtonsUI_Main), nameof(NextUpButtonsUI_Main.QuickRestartBtn_Click))]
        private static class CleanQuickRestartOnNextUpPatch
        {
            private static bool Prefix()
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive && !ctrl.ShouldInterceptNewGame())
                    return true;

                ctrl.HandleQuickRestartRequested("NextUpButtonsUI_Main.QuickRestartBtn_Click");
                return false;
            }
        }

        // ---- Suppress 9 Kings' Built-In 8-Player Async Multiplayer UI & Diplomacy ----

        [HarmonyPatch(typeof(GameplayUI), nameof(GameplayUI.RegisterMultiplayerEnemyDeathDiplomacy))]
        private static class BlockMultiplayerEnemyDeathDiplomacyPatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        [HarmonyPatch(typeof(GameplayUI_DiplomatView), nameof(GameplayUI_DiplomatView.TryJumpToMultiplayerVictoryWave))]
        private static class BlockJumpToMultiplayerVictoryWavePatch
        {
            private static bool Prefix()
            {
                if (PvPMatchController.Instance.IsMatchActive)
                {
                    Plugin.Log?.LogInfo("[PvPPatches] Suppressed TryJumpToMultiplayerVictoryWave during 1v1 PvP.");
                    return false;
                }
                return true;
            }
        }

        [HarmonyPatch(typeof(GameplayUI_MultiplayerScreen), nameof(GameplayUI_MultiplayerScreen.Show))]
        private static class SuppressMultiplayerScreenShowPatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        [HarmonyPatch(typeof(GameplayUI_MultiplayerScreen), nameof(GameplayUI_MultiplayerScreen.PopulateEnemyFaces))]
        private static class SuppressMultiplayerScreenPopulatePatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        [HarmonyPatch(typeof(GameplayUI_MultiplayerScreen), nameof(GameplayUI_MultiplayerScreen.UpdateFaces))]
        private static class SuppressMultiplayerScreenUpdateFacesPatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        [HarmonyPatch(typeof(GameplayUI_MultiplayerScreen), nameof(GameplayUI_MultiplayerScreen.ShowResults))]
        private static class SuppressMultiplayerScreenResultsPatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        [HarmonyPatch(typeof(GameplayUI_PlacingView), nameof(GameplayUI_PlacingView.SyncMultiplayerScreenLayout))]
        private static class SuppressPlacingViewMultiplayerLayoutSyncPatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        [HarmonyPatch(typeof(GameplayMultiplayerManager), nameof(GameplayMultiplayerManager.CanToggleEnemyMapPreview))]
        private static class SuppressAsyncMapPreviewTogglePatch
        {
            private static bool Prefix(ref bool __result)
            {
                if (PvPMatchController.Instance.IsMatchActive)
                {
                    __result = false;
                    return false;
                }
                return true;
            }
        }

        [HarmonyPatch(typeof(GameplayMultiplayerManager), nameof(GameplayMultiplayerManager.CanInteractWithEnemyMapPreview))]
        private static class SuppressAsyncMapPreviewInteractPatch
        {
            private static bool Prefix(ref bool __result)
            {
                if (PvPMatchController.Instance.IsMatchActive)
                {
                    __result = false;
                    return false;
                }
                return true;
            }
        }

        [HarmonyPatch(typeof(GameplayUI_MultiplayerEnemyDeathScreen), nameof(GameplayUI_MultiplayerEnemyDeathScreen.Show))]
        private static class SuppressMultiplayerEnemyDeathScreenPatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        [HarmonyPatch(typeof(GameplayUI_GauntletWonScreen), nameof(GameplayUI_GauntletWonScreen.Show))]
        private static class SuppressGauntletWonScreenPatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        [HarmonyPatch(typeof(GameplayUI_MultiplayerLeaderboard), nameof(GameplayUI_MultiplayerLeaderboard.Show))]
        private static class SuppressMultiplayerLeaderboardPatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        // ---- Native Root Main Menu Integration ("1v1 PvP" Button & Screen) ----

        [HarmonyPatch(typeof(MainMenuUI_Main), nameof(MainMenuUI_Main.Initialize))]
        private static class InjectNativeMainMenuInitPatch
        {
            private static void Postfix(MainMenuUI_Main __instance)
            {
                PvPNativeMainMenu.Instance.AttachToMainMenu(__instance);
            }
        }

        [HarmonyPatch(typeof(MainMenuUI_Main), nameof(MainMenuUI_Main.OnEnable))]
        private static class InjectNativeMainMenuEnablePatch
        {
            private static void Postfix(MainMenuUI_Main __instance)
            {
                PvPNativeMainMenu.Instance.AttachToMainMenu(__instance);
            }
        }

        // ---- Clash Enemy Troop Highlight (Crisp Hollow Crimson Foot Ring) ----

        [HarmonyPatch(typeof(Troop), nameof(Troop.Start))]
        private static class HighlightEnemyTroopOnStartPatch
        {
            private static void Postfix(Troop __instance)
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsClashHighlightPhase)
                {
                    ctrl.OnClashTroopStarted(__instance);
                }
            }
        }
    }
}

