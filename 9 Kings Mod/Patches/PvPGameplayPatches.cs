using System;
using Core;
using Difficulty;
using Gameplay;
using HarmonyLib;
using Il2CppSystem.Collections.Generic;
using KingSelectionUI;
using MultiplayerSystems;
using UnityEngine.Networking;
using _9_Kings_Mod.Gameplay;

namespace _9_Kings_Mod.Patches
{
    /// <summary>
    /// Harmony patches hooking 9 Kings' run startup, Gameplay scene init,
    /// Build & Clash wave gating, Auto-Attack enforcement, opponent snapshot injection,
    /// PvE heart protection, and ranked-server safety guards.
    /// </summary>
    internal static class PvPGameplayPatches
    {
        /// <summary>
        /// Intercepts KingSelection_KingPreview.StartGame (zero Nullable&lt;T&gt; parameters)
        /// and calls Core.Wave.StartNewGame directly with SharedSeed and isMultiplayer = true
        /// so both MultiplayerEnemyBase and normal EnemyKings initialize cleanly.
        /// </summary>
        [HarmonyPatch(typeof(KingSelection_KingPreview), nameof(KingSelection_KingPreview.StartGame))]
        private static class KingSelectionStartGamePatch
        {
            private static bool Prefix(
                KingSelection_KingPreview __instance,
                bool insta,
                List<string> disabledKings,
                string forceScene)
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.ShouldInterceptNewGame())
                    return true;

                try
                {
                    var selectedKing = __instance?.m_SelectedKing;
                    string kingName = selectedKing != null
                        ? ((UnityEngine.Object)selectedKing).name
                        : null;
                    if (string.IsNullOrEmpty(kingName))
                    {
                        Plugin.Log?.LogWarning("[PvPPatches] m_SelectedKing was null; falling back to default StartGame.");
                        return true;
                    }

                    __instance.m_StartingGame = true;
                    ctrl.PrepareSyntheticMultiplayerSession(kingName);

                    var difficulty = ctrl.ResolveSyncedDifficulty();
                    string sceneName = !string.IsNullOrEmpty(forceScene) ? forceScene : "Gameplay";

                    IReadOnlyList<string> disabledReadOnly = disabledKings != null
                        ? disabledKings.Cast<IReadOnlyList<string>>()
                        : null;

                    var seedArg = ctrl.Rules.UseSharedSeed
                        ? new Il2CppSystem.Nullable<int>(ctrl.SharedSeed)
                        : new Il2CppSystem.Nullable<int>();

                    Plugin.Log?.LogInfo(
                        $"[PvPPatches] Launching 1v1 {ctrl.Rules.ModeDisplayName}: " +
                        $"king={kingName}, difficulty={difficulty?.Name ?? "null"}, scene={sceneName}, " +
                        $"UseSharedSeed={ctrl.Rules.UseSharedSeed}{(ctrl.Rules.UseSharedSeed ? $" ({ctrl.SharedSeed})" : " (random)")}");

                    Wave.StartNewGame(
                        kingName,
                        difficulty,
                        sceneName,
                        null,
                        seedArg,
                        insta,
                        disabledReadOnly,
                        true,   // isMultiplayer (ensures MultiplayerEnemyBase & enemy plots exist in scene)
                        false,  // registerRunStart
                        null,
                        false);

                    ctrl.OnStartNewGameFinished();
                    return false;
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogError($"[PvPPatches] KingSelectionStartGamePatch failed: {ex}");
                    return true;
                }
            }
        }

        /// <summary>
        /// Safely enforces SharedSeed whenever 9 Kings assigns GameplayData.Seed during a 1v1 PvP match
        /// (ONLY when Rules.UseSharedSeed is toggled ON).
        /// </summary>
        [HarmonyPatch(typeof(GameplayData), nameof(GameplayData.Seed), MethodType.Setter)]
        private static class GameplayDataSeedPatch
        {
            private static void Prefix(ref int value)
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive && ctrl.Rules.UseSharedSeed)
                {
                    value = ctrl.SharedSeed;
                    UnityEngine.Random.InitState(ctrl.SharedSeed);
                    Plugin.Log?.LogInfo($"[PvPPatches] Enforced SharedSeed={ctrl.SharedSeed} on GameplayData.Seed");
                }
            }
        }

        /// <summary>
        /// Configures Wave 1 (PvE Build vs Clash) and 5 Hearts once Core.Wave.Start() finishes scene setup.
        /// </summary>
        [HarmonyPatch(typeof(Wave), nameof(Wave.Start))]
        private static class WaveStartPatch
        {
            private static void Postfix()
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.OnGameplaySceneStarted();
                }
            }
        }

        /// <summary>
        /// Gates the automatic build -> battle transition:
        /// passes straight through on PvE Build Years; pauses & swaps snapshots on PvP Clash Years.
        /// </summary>
        [HarmonyPatch(typeof(Wave), nameof(Wave.BeginNextWaveFromPlacedCard))]
        private static class BeginNextWavePatch
        {
            private static bool Prefix()
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive)
                    return true;

                bool paused = ctrl.TryHandleBuildToBattleTransition(fromStartBattleButton: false);
                return !paused;
            }
        }

        /// <summary>
        /// Gates the manual Start Battle button through the same Build & Clash transition handler.
        /// </summary>
        [HarmonyPatch(typeof(GameplayUI_PlacingView), nameof(GameplayUI_PlacingView.StartBattle))]
        private static class StartBattleButtonPatch
        {
            private static bool Prefix()
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive)
                    return true;

                bool paused = ctrl.TryHandleBuildToBattleTransition(fromStartBattleButton: true);
                return !paused;
            }
        }

        /// <summary>
        /// When 9 Kings calls Core.Wave.SpawnWave() before an upcoming Clash Year, we MUST let
        /// SpawnWave() run so Wave.WaveKing and Wave.CurrentWaveProperties are initialized properly
        /// (skipping it leaves WaveKing == null and breaks EndWave + reward cards!).
        /// Temporarily setting IsMultiplayer = true during SpawnWave() tells 9 Kings natively to
        /// initialize the wave metadata WITHOUT spawning a PvE AI army (zero double armies!).
        /// </summary>
        [HarmonyPatch(typeof(Wave), nameof(Wave.SpawnWave))]
        private static class SpawnWaveClashPrepPatch
        {
            private static bool _flippedMultiplayerForSpawn;

            private static void Prefix()
            {
                _flippedMultiplayerForSpawn = false;
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive || Wave.Data == null)
                    return;

                int upcomingWave = Wave.Data.Wave + 1;
                if (!Wave.Data.IsMultiplayer && ctrl.Rules.IsClashWave(upcomingWave))
                {
                    // Ensure any surviving PvE enemies from a lost Build wave are despawned BEFORE
                    // flipping IsMultiplayer=true (in MP mode SpawnWave skips DespawnWaveEnemies!).
                    ctrl.FlushLeftoverPvEEnemiesCleanup("PreClashSpawnWave");

                    Wave.Data.IsMultiplayer = true;
                    _flippedMultiplayerForSpawn = true;
                    Plugin.Log?.LogInfo(
                        $"[PvPPatches] Running SpawnWave() with IsMultiplayer=true for upcoming Clash Year {upcomingWave} " +
                        "(initializes WaveKing cleanly with zero PvE AI troops).");
                }
            }

            private static void Postfix()
            {
                if (_flippedMultiplayerForSpawn && Wave.Data != null)
                {
                    _flippedMultiplayerForSpawn = false;
                    var ctrl = PvPMatchController.Instance;
                    if (ctrl.TurnPhase != PvPTurnPhase.ClashReadyToStart && ctrl.TurnPhase != PvPTurnPhase.ClashInBattle)
                    {
                        Wave.Data.IsMultiplayer = false;
                    }
                }
            }
        }

        /// <summary>
        /// Flushes deferred Clash board cleanup once end-of-wave effects finish and ensures
        /// PlacingView opens cleanly if the card reward shop was forfeited after a PvE defeat.
        /// </summary>
        [HarmonyPatch(typeof(GameplayInterface.GameplayUI), nameof(GameplayInterface.GameplayUI.CallEndWaveUIs))]
        private static class FlushBoardCleanupOnEndWaveUIsPatch
        {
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

        /// <summary>
        /// Enforces balanced Build-phase punishment: losing a PvE battle between Clashes restricts
        /// that wave's card reward shop to 1 random card with no rerolls (no empty-hand death spiral,
        /// while losing draft agency & upgrade hunting). Treasure Chests and Clash shops are unaffected.
        /// </summary>
        [HarmonyPatch(typeof(GameplayInterface.GameplayUI_ShopView), nameof(GameplayInterface.GameplayUI_ShopView.CreateStoreCards))]
        private static class RestrictShopCardsOnPvELossPatch
        {
            private static void Postfix(GameplayInterface.GameplayUI_ShopView __instance)
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.OnShopCreateStoreCards(__instance);
                }
            }
        }

        [HarmonyPatch(typeof(GameplayInterface.GameplayUI_ShopView), nameof(GameplayInterface.GameplayUI_ShopView.Show))]
        private static class RestrictShopShowOnPvELossPatch
        {
            private static void Postfix(GameplayInterface.GameplayUI_ShopView __instance)
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.OnShopShown(__instance);
                }
            }
        }

        [HarmonyPatch(typeof(GameplayInterface.GameplayUI_ShopView), nameof(GameplayInterface.GameplayUI_ShopView.Reroll))]
        private static class BlockShopRerollOnPvELossPatch
        {
            private static bool Prefix(GameplayInterface.GameplayUI_ShopView __instance)
            {
                return !PvPMatchController.Instance.ShouldBlockShopReroll(__instance);
            }
        }

        [HarmonyPatch(typeof(GameplayInterface.GameplayUI_ShopView), nameof(GameplayInterface.GameplayUI_ShopView.Hide))]
        private static class RestoreShopOnHidePatch
        {
            private static void Postfix(GameplayInterface.GameplayUI_ShopView __instance)
            {
                PvPMatchController.Instance.OnShopHidden(__instance);
            }
        }

        /// <summary>
        /// Applies Clash Auto-1x speed right AFTER ChangeSpeedView.Show / ApplyInitialState finishes
        /// (so 9 Kings' m_PreferredFastingForward never overrides our 1x drop back to 3x!).
        /// </summary>
        [HarmonyPatch(typeof(Core.GameplayUI_ChangeSpeedView), nameof(Core.GameplayUI_ChangeSpeedView.Show))]
        private static class ClashAuto1xOnSpeedShowPatch
        {
            private static void Postfix(Core.GameplayUI_ChangeSpeedView __instance)
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.OnChangeSpeedViewShown(__instance, "ChangeSpeedView.Show");
                }
            }
        }

        [HarmonyPatch(typeof(Core.GameplayUI_ChangeSpeedView), nameof(Core.GameplayUI_ChangeSpeedView.ApplyInitialState))]
        private static class ClashAuto1xOnSpeedInitPatch
        {
            private static void Postfix(Core.GameplayUI_ChangeSpeedView __instance)
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.OnChangeSpeedViewShown(__instance, "ChangeSpeedView.ApplyInitialState");
                }
            }
        }

        /// <summary>
        /// Guards StartCombat against duplicate re-entrant calls from summoned Clash units (e.g. Sporelings)
        /// and logs wave-start / combat / stalemate / castle diagnostics.
        /// </summary>
        [HarmonyPatch(typeof(Wave), nameof(Wave.StartWave))]
        private static class ClashStartWaveDiagnosticsPatch
        {
            private static void Prefix()
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.OnBeforeStartWave();
                }
            }

            private static void Postfix()
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.LogStartWaveDiagnostics();
                }
            }
        }

        [HarmonyPatch(typeof(Wave), nameof(Wave.StartCombat))]
        private static class ClashStartCombatDiagnosticsPatch
        {
            private static bool Prefix(bool instant)
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive)
                    return true;

                return ctrl.ShouldAllowStartCombat(instant);
            }

            private static void Postfix(bool instant)
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.LogClashCombatDiagnostics(instant);
                }
            }
        }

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

        [HarmonyPatch(typeof(GameplayInterface.GameplayUI_Stalemate), nameof(GameplayInterface.GameplayUI_Stalemate.Show))]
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

        // ---- Clean Early Exit to Main Menu (never hang trying to exit to MultiplayerHub) ----

        [HarmonyPatch(typeof(GameplayInterface.GameplayUI_PauseMenu_Quit_AreYouSure), nameof(GameplayInterface.GameplayUI_PauseMenu_Quit_AreYouSure.YesBtn_Click))]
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

        /// <summary>
        /// Captures Clash battle stats and flips IsMultiplayer = false right before Core.Wave.EndWave(bool)
        /// runs so 9 Kings always executes its clean normal wave advance + Shop/Build phase
        /// instead of entering the 8-player Gauntlet jump/loop branch.
        /// </summary>
        [HarmonyPatch(typeof(Wave), nameof(Wave.EndWave), new[] { typeof(bool) })]
        private static class EndWavePatch
        {
            private static void Prefix()
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.OnBeforeEndWave();
                }
            }
        }

        /// <summary>
        /// Handles post-wave cleanup, Clash Round Arbiter reporting, and switching back to PvE Build years.
        /// </summary>
        [HarmonyPatch(typeof(Wave), nameof(Wave.CompleteWave))]
        private static class CompleteWavePatch
        {
            private static void Postfix()
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    ctrl.OnWaveCompleted();
                }
            }
        }

        /// <summary>
        /// Prevents PvE build years and single-sided Clash losses from directly triggering Game Over
        /// or desyncing Hearts — PvPRoundArbiter is the single source of truth for the 5 PvP Hearts.
        /// </summary>
        [HarmonyPatch(typeof(PlayerLife), nameof(PlayerLife.ModifyLifeBy))]
        private static class ProtectPvPHeartsOnModifyLifePatch
        {
            private static bool Prefix(int value)
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive)
                    return true;

                if (value < 0)
                {
                    Plugin.Log?.LogInfo(
                        $"[PvPPatches] Intercepted PlayerLife.ModifyLifeBy({value}) during {ctrl.TurnPhase} " +
                        $"(PvPRoundArbiter manages authoritative 5 Hearts).");
                    return false;
                }

                return true;
            }
        }

        /// <summary>
        /// Keeps Auto-Attack locked ON during PvP Clashes when Rules.ForceAutoAttackOnClash is enabled.
        /// </summary>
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

        /// <summary>
        /// Routes any opponent king lookup during a 1v1 PvP match to our live 1v1 opponent's
        /// synthetic MultiplayerRunData.
        /// </summary>
        [HarmonyPatch(typeof(MultiplayerSession), nameof(MultiplayerSession.GetDataByPlayerKing))]
        private static class SessionGetDataByKingPatch
        {
            private static bool Prefix(ref MultiplayerRunData __result)
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive || ctrl.SyntheticOpponentRun == null)
                    return true;

                __result = ctrl.SyntheticOpponentRun;
                return false;
            }
        }

        /// <summary>
        /// Ensures GetWaveSnapshot on our synthetic opponent ONLY returns our freshly received Clash snapshot
        /// during ClashReadyToStart / ClashInBattle — never serving a stale prior Clash's snapshot during
        /// end-of-PvE SpawnWave() prep!
        /// </summary>
        [HarmonyPatch(typeof(MultiplayerGameSnapshots), nameof(MultiplayerGameSnapshots.GetWaveSnapshot))]
        private static class GetWaveSnapshotPatch
        {
            private static bool Prefix(MultiplayerGameSnapshots __instance, ref GameSnapshot __result)
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive)
                    return true;

                if (ctrl.SyntheticOpponentSnapshots != null &&
                    __instance.Pointer == ctrl.SyntheticOpponentSnapshots.Pointer)
                {
                    bool allowClashSnapshot =
                        ctrl.TurnPhase == PvPTurnPhase.ClashReadyToStart ||
                        ctrl.TurnPhase == PvPTurnPhase.ClashInBattle;
                    __result = allowClashSnapshot ? ctrl.ActiveOpponentSnapshot : null;
                    return false;
                }

                return true;
            }
        }

        /// <summary>
        /// Ensures GetBoardSnapshots on our synthetic opponent yields our freshly received Clash snapshot
        /// ONLY during ClashReadyToStart / ClashInBattle (empty otherwise so stale boards never spawn).
        /// </summary>
        [HarmonyPatch(typeof(MultiplayerGameSnapshots), nameof(MultiplayerGameSnapshots.GetBoardSnapshots))]
        private static class GetBoardSnapshotsPatch
        {
            private static bool Prefix(
                MultiplayerGameSnapshots __instance,
                ref IEnumerable<GameSnapshot> __result)
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive)
                    return true;

                if (ctrl.SyntheticOpponentSnapshots != null &&
                    __instance.Pointer == ctrl.SyntheticOpponentSnapshots.Pointer)
                {
                    var list = new List<GameSnapshot>();
                    bool allowClashSnapshot =
                        ctrl.TurnPhase == PvPTurnPhase.ClashReadyToStart ||
                        ctrl.TurnPhase == PvPTurnPhase.ClashInBattle;
                    if (allowClashSnapshot && ctrl.ActiveOpponentSnapshot != null)
                        list.Add(ctrl.ActiveOpponentSnapshot);

                    __result = list.Cast<IEnumerable<GameSnapshot>>();
                    return false;
                }

                return true;
            }
        }

        /// <summary>
        /// Only allows RefreshMultiplayerMap when we are actually launching/fighting a Clash
        /// (prevents premature default-castle loads during PvE Build years or SpawnWave prep).
        /// </summary>
        [HarmonyPatch(typeof(Wave), nameof(Wave.RefreshMultiplayerMap))]
        private static class RefreshMultiplayerMapPatch
        {
            private static bool Prefix()
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive)
                    return true;

                if (Wave.Data == null || !Wave.Data.IsMultiplayer ||
                    (ctrl.TurnPhase != PvPTurnPhase.ClashReadyToStart && ctrl.TurnPhase != PvPTurnPhase.ClashInBattle))
                {
                    return false;
                }

                Plugin.Log?.LogInfo(
                    $"[PvPPatches] RefreshMultiplayerMap() for Clash Year {ctrl.CurrentWaveNumber} " +
                    $"(OpponentSnap={ctrl.LatestOpponentSnapshotSummary})");
                return true;
            }
        }

        // ---- Strong Suppression of 9 Kings' Built-In 8-Player Async Multiplayer Mode ----
        // 1. Hard-block any unauthorized forward wave jump (e.g. Year 3 -> Year 32/33 Gauntlet jump)
        // 2. Suppress 8-player async UI (MultiplayerScreen sidebar, layout sync, enemy death popups,
        //    Gauntlet screens, map preview toggle) which caused card selection jitter & NREs.

        [HarmonyPatch(typeof(GameplayData), nameof(GameplayData.SetWave))]
        private static class BlockUnauthorizedGameplayDataSetWavePatch
        {
            private static void Prefix(GameplayData __instance, ref int wave)
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive || __instance == null)
                    return;

                int current = __instance.Wave;
                if (wave > current + 1)
                {
                    Plugin.Log?.LogWarning(
                        $"[PvPPatches] Clamped unauthorized GameplayData.SetWave jump: Year {current} -> {wave} clamped to {current + 1}!");
                    wave = current + 1;
                }
            }
        }

        [HarmonyPatch(typeof(GameplayData), nameof(GameplayData.Wave), MethodType.Setter)]
        private static class BlockUnauthorizedGameplayDataWaveSetterPatch
        {
            private static void Prefix(GameplayData __instance, ref int value)
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive || __instance == null)
                    return;

                int current = __instance._Wave_k__BackingField;
                if (value > current + 1)
                {
                    Plugin.Log?.LogWarning(
                        $"[PvPPatches] Clamped unauthorized GameplayData.Wave setter jump: Year {current} -> {value} clamped to {current + 1}!");
                    value = current + 1;
                }
            }
        }

        [HarmonyPatch(typeof(Wave), nameof(Wave.SetWave))]
        private static class GuardWaveSetWavePatch
        {
            private static void Prefix(ref int wave)
            {
                var ctrl = PvPMatchController.Instance;
                if (!ctrl.IsMatchActive || Wave.Data == null)
                    return;

                int current = Wave.Data.Wave;
                if (wave > current + 1)
                {
                    Plugin.Log?.LogWarning(
                        $"[PvPPatches] Clamped unauthorized Wave.SetWave jump: Year {current} -> {wave} clamped to {current + 1}!");
                    wave = current + 1;
                }
            }
        }

        [HarmonyPatch(typeof(GameplayInterface.GameplayUI), nameof(GameplayInterface.GameplayUI.RegisterMultiplayerEnemyDeathDiplomacy))]
        private static class BlockMultiplayerEnemyDeathDiplomacyPatch
        {
            private static bool Prefix()
            {
                if (PvPMatchController.Instance.IsMatchActive)
                {
                    return false;
                }
                return true;
            }
        }

        [HarmonyPatch(typeof(GameplayInterface.GameplayUI_DiplomatView), nameof(GameplayInterface.GameplayUI_DiplomatView.TryJumpToMultiplayerVictoryWave))]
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

        [HarmonyPatch(typeof(Wave), nameof(Wave.PrepareMultiplayerGauntlet))]
        private static class BlockPrepareMultiplayerGauntletPatch
        {
            private static bool Prefix()
            {
                if (PvPMatchController.Instance.IsMatchActive)
                {
                    return false;
                }
                return true;
            }
        }

        [HarmonyPatch(typeof(MultiplayerSession), nameof(MultiplayerSession.PopulateGauntletEnemies))]
        private static class BlockPopulateGauntletEnemiesPatch
        {
            private static bool Prefix()
            {
                if (PvPMatchController.Instance.IsMatchActive)
                {
                    return false;
                }
                return true;
            }
        }

        // ---- Suppress 8-Player Async Sidebar & Preview UI (eliminates card jitter & end-screen NRE) ----

        [HarmonyPatch(typeof(GameplayInterface.GameplayUI_MultiplayerScreen), nameof(GameplayInterface.GameplayUI_MultiplayerScreen.Show))]
        private static class SuppressMultiplayerScreenShowPatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        [HarmonyPatch(typeof(GameplayInterface.GameplayUI_MultiplayerScreen), nameof(GameplayInterface.GameplayUI_MultiplayerScreen.PopulateEnemyFaces))]
        private static class SuppressMultiplayerScreenPopulatePatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        [HarmonyPatch(typeof(GameplayInterface.GameplayUI_MultiplayerScreen), nameof(GameplayInterface.GameplayUI_MultiplayerScreen.UpdateFaces))]
        private static class SuppressMultiplayerScreenUpdateFacesPatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        [HarmonyPatch(typeof(GameplayInterface.GameplayUI_MultiplayerScreen), nameof(GameplayInterface.GameplayUI_MultiplayerScreen.ShowResults))]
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

        [HarmonyPatch(typeof(GameplayInterface.GameplayUI_MultiplayerEnemyDeathScreen), nameof(GameplayInterface.GameplayUI_MultiplayerEnemyDeathScreen.Show))]
        private static class SuppressMultiplayerEnemyDeathScreenPatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        [HarmonyPatch(typeof(GameplayInterface.GameplayUI_GauntletWonScreen), nameof(GameplayInterface.GameplayUI_GauntletWonScreen.Show))]
        private static class SuppressGauntletWonScreenPatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        [HarmonyPatch(typeof(GameplayInterface.GameplayUI_MultiplayerLeaderboard), nameof(GameplayInterface.GameplayUI_MultiplayerLeaderboard.Show))]
        private static class SuppressMultiplayerLeaderboardPatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        // ---- ALWAYS-ON Official 9 Kings Server Isolation Shield ----
        // While NineKingsPvP is loaded via BepInEx, we UNCONDITIONALLY block all official
        // 9 Kings multiplayer backend calls (auth, run submission, abandon, missions, matchmaking,
        // rank/gold mutations) so modded users can NEVER trigger server issues or bans —
        // even if they accidentally click the official Multiplayer Hub while modded.
        // Our 1v1 PvP mod communicates exclusively over Steam P2P (steam_api64.dll).

        private static string _cachedOfficialApiHost;

        private static bool IsOfficialBackendUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;

            if (_cachedOfficialApiHost == null)
            {
                try
                {
                    string probe = MultiplayerRoutes.SubmitRunUrl ?? MultiplayerRoutes.HealthUrl ?? string.Empty;
                    if (Uri.TryCreate(probe, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
                        _cachedOfficialApiHost = uri.Host;
                    else
                        _cachedOfficialApiHost = string.Empty;
                }
                catch
                {
                    _cachedOfficialApiHost = string.Empty;
                }
            }

            if (!string.IsNullOrEmpty(_cachedOfficialApiHost) &&
                url.IndexOf(_cachedOfficialApiHost, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            return url.IndexOf("/runs", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   url.IndexOf("/matchmaking", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   url.IndexOf("/leaderboard", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        [HarmonyPatch(typeof(Multiplayer), nameof(Multiplayer.TryGetAuthToken))]
        private static class BlockOfficialAuthTokenPatch
        {
            private static bool Prefix(ref string token, ref bool __result)
            {
                token = null;
                __result = false;
                Plugin.Log?.LogInfo("[PvP-Safety] Always-On Shield blocked Multiplayer.TryGetAuthToken.");
                return false;
            }
        }

        [HarmonyPatch(typeof(UnityWebRequest), nameof(UnityWebRequest.SendWebRequest))]
        private static class BlockOfficialWebRequestPatch
        {
            private static void Prefix(UnityWebRequest __instance)
            {
                if (__instance == null) return;

                string url = __instance.url ?? string.Empty;
                if (PvPMatchController.Instance.ShouldBlockOfficialServers || IsOfficialBackendUrl(url))
                {
                    Plugin.Log?.LogWarning($"[PvP-Safety] Always-On Shield ABORTED outbound HTTP request: {url}");
                    __instance.url = "http://127.0.0.1:1/ninekingspvp-blocked";
                    __instance.Abort();
                }
            }
        }

        [HarmonyPatch(typeof(MultiplayerManager), nameof(MultiplayerManager.SubmitMultiplayerRun))]
        private static class BlockSubmitMultiplayerRunPatch
        {
            private static bool Prefix()
            {
                Plugin.Log?.LogInfo("[PvP-Safety] Always-On Shield blocked MultiplayerManager.SubmitMultiplayerRun.");
                return false;
            }
        }

        [HarmonyPatch(typeof(MultiplayerManager), nameof(MultiplayerManager.SaveMissionSettings))]
        private static class BlockSaveMissionSettingsPatch
        {
            private static bool Prefix()
            {
                Plugin.Log?.LogInfo("[PvP-Safety] Always-On Shield blocked MultiplayerManager.SaveMissionSettings.");
                return false;
            }
        }

        [HarmonyPatch(typeof(Steamworks.Steam), nameof(Steamworks.Steam.UnlockAchievement))]
        private static class BlockModdedAchievementsPatch
        {
            private static int _lastLoggedWave = -1;

            private static bool Prefix()
            {
                var ctrl = PvPMatchController.Instance;
                if (ctrl.IsMatchActive)
                {
                    if (_lastLoggedWave != ctrl.CurrentWaveNumber)
                    {
                        _lastLoggedWave = ctrl.CurrentWaveNumber;
                        Plugin.Log?.LogInfo($"[PvP-Safety] Suppressed Steam achievement unlock(s) during modded 1v1 PvP Year {ctrl.CurrentWaveNumber}.");
                    }
                    return false;
                }
                return true;
            }
        }
    }
}
