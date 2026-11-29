using System;
using Core;
using Gameplay;
using HarmonyLib;
using Il2CppSystem.Collections.Generic;
using KingSelectionUI;
using MultiplayerSystems;
using _9_Kings_Mod.Gameplay;

namespace _9_Kings_Mod.Patches
{
    /// <summary>
    /// Harmony patches for 1v1 match lifecycle: KingSelection launch, shared seed enforcement,
    /// Build & Clash wave gating, SpawnWave/StartWave/StartCombat/EndWave/CompleteWave hooks,
    /// Heart protection, synthetic opponent snapshot injection, and unauthorized wave-jump clamping.
    /// </summary>
    internal static class PvPMatchLifecyclePatches
    {
        /// <summary>
        /// Intercepts KingSelection_KingPreview.StartGame (zero Nullable&lt;T&gt; parameters)
        /// and calls Core.Wave.StartNewGame directly with synced difficulty, optional SharedSeed,
        /// and isMultiplayer = true so both MultiplayerEnemyBase and normal EnemyKings initialize cleanly.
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
                    ctrl.PrepareSyntheticMultiplayerSession(kingName, disabledKings);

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
        /// Temporarily sets IsMultiplayer = true during SpawnWave() for upcoming Clash years
        /// so WaveKing and WaveProperties initialize cleanly without spawning PvE AI troops,
        /// after first despawning any leftover PvE enemies from a lost Build wave.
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

        // ---- Hard-Block Unauthorized 8-Player Gauntlet Wave Jumps ----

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

        [HarmonyPatch(typeof(Wave), nameof(Wave.PrepareMultiplayerGauntlet))]
        private static class BlockPrepareMultiplayerGauntletPatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }

        [HarmonyPatch(typeof(MultiplayerSession), nameof(MultiplayerSession.PopulateGauntletEnemies))]
        private static class BlockPopulateGauntletEnemiesPatch
        {
            private static bool Prefix() => !PvPMatchController.Instance.IsMatchActive;
        }
    }
}

