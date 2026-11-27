using System;
using Core;
using Core.Kingdoms;
using Gameplay;
using MultiplayerSystems;

namespace _9_Kings_Mod.Gameplay
{
    /// <summary>
    /// Owns opponent Clash board lifecycle: native KingdomArea.ClearInternal cleanup,
    /// leftover PvE enemy despawn, Clash board rebuild via Wave.SpawnWave(), dynamic
    /// readiness polling, and multiplayer board visual toggles.
    /// (Future home for optional Clash enemy visual highlighting once troops spawn.)
    /// </summary>
    internal sealed class ClashBoardManager
    {
        private readonly ClashCastleAutoAim _castleAutoAim;
        private readonly ClashControlOverrides _controlOverrides;
        private readonly ClashCombatGuards _combatGuards;

        private bool _pendingPrepareClashOnNextUpdate;
        private bool _waitingForOldBoardDespawn;
        private int _oldBoardDespawnClearFrames;
        private bool _waitingForClashBoardReady;
        private DateTime _clashBoardPrepStartedUtc = DateTime.MinValue;
        private DateTime _clashBoardMinWaitUtc = DateTime.MinValue;
        private DateTime _clashBoardTimeoutUtc = DateTime.MinValue;
        private int _expectedClashPlots;
        private int _expectedTotalTroopQuantity;
        private int _lastPolledEnemyEntities = -1;
        private int _stableReadyFrames;
        private bool _pendingClearMultiplayerBoard;
        private bool _pendingDespawnLeftoverPvEEnemies;

        public ClashBoardManager(
            ClashCastleAutoAim castleAutoAim,
            ClashControlOverrides controlOverrides,
            ClashCombatGuards combatGuards)
        {
            _castleAutoAim = castleAutoAim;
            _controlOverrides = controlOverrides;
            _combatGuards = combatGuards;
        }

        public void Reset()
        {
            _pendingPrepareClashOnNextUpdate = false;
            _waitingForOldBoardDespawn = false;
            _oldBoardDespawnClearFrames = 0;
            _waitingForClashBoardReady = false;
            _lastPolledEnemyEntities = -1;
            _stableReadyFrames = 0;
            _pendingClearMultiplayerBoard = false;
            _pendingDespawnLeftoverPvEEnemies = false;
        }

        public void ScheduleClashBoardPreparation()
        {
            _pendingPrepareClashOnNextUpdate = true;
        }

        public void ScheduleDeferredMultiplayerBoardCleanup()
        {
            _pendingClearMultiplayerBoard = true;
        }

        public void MarkLeftoverPvEEnemiesForDespawn()
        {
            _pendingDespawnLeftoverPvEEnemies = true;
        }

        public void ClearLeftoverPvEEnemiesFlag()
        {
            _pendingDespawnLeftoverPvEEnemies = false;
        }

        public void Update(
            bool isMatchActive,
            int currentWaveNumber,
            bool forceAutoAttackOnClash,
            MultiplayerGameSnapshots syntheticOpponentSnapshots,
            Func<GameSnapshot> getActiveClashSnapshot,
            Action onBoardReadyToLaunch,
            Action onStatusChanged)
        {
            if (_pendingPrepareClashOnNextUpdate)
            {
                _pendingPrepareClashOnNextUpdate = false;
                PrepareClashBoardForLaunch(
                    isMatchActive,
                    currentWaveNumber,
                    forceAutoAttackOnClash,
                    syntheticOpponentSnapshots,
                    getActiveClashSnapshot,
                    onBoardReadyToLaunch,
                    onStatusChanged);
            }

            if (_waitingForOldBoardDespawn)
            {
                PollOldBoardDespawnBeforeRebuild(
                    isMatchActive,
                    currentWaveNumber,
                    forceAutoAttackOnClash,
                    syntheticOpponentSnapshots,
                    getActiveClashSnapshot,
                    onBoardReadyToLaunch,
                    onStatusChanged);
            }

            if (_waitingForClashBoardReady)
            {
                PollClashBoardReadiness(onBoardReadyToLaunch);
            }
        }

        public void ConfigureWaveMode(
            bool isClash,
            bool forceAutoAttackOnClash,
            MultiplayerGameSnapshots syntheticOpponentSnapshots)
        {
            if (!isClash && (HasAnyPlacedMultiplayerEnemyArea() || Wave.CurrentMultiplayerEnemySnapshot != null))
            {
                ClearMultiplayerBoard(syntheticOpponentSnapshots);
            }

            if (Wave.Data != null)
            {
                Wave.Data.IsMultiplayer = isClash;
            }

            SetMultiplayerBoardVisible(isClash);

            if (isClash)
            {
                _controlOverrides.EnforceAutoAttackForClash(forceAutoAttackOnClash);
            }
        }

        public void FlushDeferredMultiplayerBoardCleanup(
            bool isMatchActive,
            int currentWaveNumber,
            bool isCurrentWaveClash,
            bool forceAutoAttackOnClash,
            MultiplayerGameSnapshots syntheticOpponentSnapshots)
        {
            if (!isMatchActive || !_pendingClearMultiplayerBoard) return;
            _pendingClearMultiplayerBoard = false;

            if (!isCurrentWaveClash)
            {
                Plugin.Log?.LogInfo($"[PvPMatch] Post-effects cleanup: clearing & hiding Clash board for Year {currentWaveNumber} PvE Build.");
                ConfigureWaveMode(false, forceAutoAttackOnClash, syntheticOpponentSnapshots);
                _combatGuards.LogWaveIntegrity("PostClashCleanup");
            }
        }

        public void FlushLeftoverPvEEnemiesCleanup(bool isMatchActive, string context)
        {
            if (!isMatchActive || Wave.Instance == null) return;

            bool shouldDespawn = _pendingDespawnLeftoverPvEEnemies ||
                                 (context == "PreClashSpawnWave" && Wave.Enemies != null && Wave.Enemies.Count > 0);
            _pendingDespawnLeftoverPvEEnemies = false;

            if (!shouldDespawn) return;

            try
            {
                int enemyCount = Wave.Enemies != null ? Wave.Enemies.Count : 0;
                int aliveCount = Wave.EnemiesAlive;
                if (enemyCount > 0 || aliveCount > 0)
                {
                    Plugin.Log?.LogInfo(
                        $"[PvPMatch] Despawning leftover PvE enemies ({context}: Enemies={enemyCount}, Alive={aliveCount}).");
                    Wave.Instance.DespawnWaveEnemies();
                    Wave.ProcessDespawn();
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] FlushLeftoverPvEEnemiesCleanup({context}) warning: {ex.Message}");
            }
        }

        public static bool HasAnyPlacedMultiplayerEnemyArea()
        {
            var enemyAreas = KingdomAreaManager.multiplayerEnemyAreas;
            if (enemyAreas == null) return false;

            for (int i = 0; i < enemyAreas.Length; i++)
            {
                var area = enemyAreas[i];
                if (area == null) continue;
                if (area.HasPlaced ||
                    (area.InPlot != null && area.InPlot.Count > 0) ||
                    (area.Skeletons != null && area.Skeletons.Count > 0))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Clears the opponent's Clash board exclusively through 9 Kings' native KingdomArea.ClearInternal
        /// lifecycle. NEVER manually mutate Wave.Entities, Wave.EntityTransforms, Wave.EntityDatas,
        /// Wave.ValidTroops, or Wave.ClearTargetCollections — those are parallel job-system arrays
        /// indexed by Entity.indexInTroopsList and are kept in lockstep by Entity.OnDestroy/Dispose.
        /// </summary>
        public void ClearMultiplayerBoard(MultiplayerGameSnapshots syntheticOpponentSnapshots)
        {
            try
            {
                if (Wave.Instance == null) return;
                _castleAutoAim.CacheLocalPlayerCastleIfValid();

                var enemyAreas = KingdomAreaManager.multiplayerEnemyAreas;
                if (enemyAreas != null)
                {
                    for (int i = 0; i < enemyAreas.Length; i++)
                    {
                        var area = enemyAreas[i];
                        if (area == null) continue;

                        if (!area.gameObject.activeSelf)
                            area.gameObject.SetActive(true);

                        area.CancelPendingTroopSpawns();

                        if (area.HasPlaced ||
                            (area.InPlot != null && area.InPlot.Count > 0) ||
                            (area.Skeletons != null && area.Skeletons.Count > 0))
                        {
                            area.ClearInternal(
                                trackPermanentLoss: false,
                                triggerTroopRemovalEffects: false,
                                playClearSFX: false);
                        }
                    }
                }

                TrapperTrapsManager.ReleaseMultiplayerEnemyTraps();
                Wave.MultiplayerEnemyWallsRepresentation?.Clear(false);

                // CRITICAL: Clear dangling attack delegates & reset attack timers on MultiplayerEnemyBase
                // and MultiplayerEnemyWarlordManager so PlayerBase.Update() never throws NRE during PvE
                // and never carries stale attack cooldown timestamps into the next Clash.
                var enemyBase = Wave.MultiplayerEnemyBase;
                if (enemyBase != null)
                {
                    enemyBase._canAttack = null;
                    enemyBase._attackFunction = null;
                    enemyBase._autoAttackPosition = null;
                    enemyBase._getAttackCircleRadius = null;
                    enemyBase._targetArea = null;
                    enemyBase._lastAttackTime = 0f;
                    enemyBase._nextAttackTime = 0f;
                    enemyBase.TakingDamage = false;
                    enemyBase.forceAutoAttack = false;
                }

                var enemyWarlords = Wave.MultiplayerEnemyWarlordManager;
                if (enemyWarlords != null)
                {
                    enemyWarlords.HideBanner();
                    enemyWarlords._canAttack = null;
                    enemyWarlords._attackFunction = null;
                    enemyWarlords._autoAttackPosition = null;
                    enemyWarlords._getAttackCircleRadius = null;
                }

                Wave.CurrentMultiplayerEnemySnapshot = null;
                if (syntheticOpponentSnapshots != null)
                {
                    syntheticOpponentSnapshots.Clear();
                    syntheticOpponentSnapshots.FinalSnapshot = null;
                }

                _castleAutoAim.EnsureLocalPlayerCastleInstanceIntact("PostClearMultiplayerBoard");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] ClearMultiplayerBoard warning: {ex.Message}");
            }
        }

        public static void SetMultiplayerBoardVisible(bool visible)
        {
            try
            {
                if (Wave.Instance == null) return;

                // IMPORTANT: Keep Wave.MultiplayerEnemyBase and KingdomAreaManager.multiplayerEnemyAreas
                // GameObjects ACTIVE at all times! Toggling SetActive(false) on them breaks PlayerBaseTarget
                // subscriptions and causes NullReferenceExceptions inside SpawnWave/RefreshMultiplayerMap.
                // ClearMultiplayerBoard() already wipes all placed enemy entities cleanly during PvE Build years;
                // we only toggle the purely visual map/life/wall overlays here.
                if (Wave.MultiplayerMap != null)
                    Wave.MultiplayerMap.SetActive(visible);

                if (Wave.MultiplayerEnemyLifeVisual != null)
                    Wave.MultiplayerEnemyLifeVisual.gameObject.SetActive(visible);

                if (Wave.MultiplayerEnemyWallsRepresentation != null)
                    Wave.MultiplayerEnemyWallsRepresentation.gameObject.SetActive(visible);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] SetMultiplayerBoardVisible({visible}) warning: {ex.Message}");
            }
        }

        /// <summary>
        /// Stage 1 of Clash launch: if any previous opponent entities remain on multiplayerEnemyAreas
        /// (e.g. Every-Year Duel mode), clear them cleanly and wait for Unity OnDestroy / Wave.DespawnQueue
        /// to finish draining BEFORE invoking RefreshMultiplayerMap().
        /// </summary>
        private void PrepareClashBoardForLaunch(
            bool isMatchActive,
            int currentWaveNumber,
            bool forceAutoAttackOnClash,
            MultiplayerGameSnapshots syntheticOpponentSnapshots,
            Func<GameSnapshot> getActiveClashSnapshot,
            Action onBoardReadyToLaunch,
            Action onStatusChanged)
        {
            if (!isMatchActive || Wave.Instance == null) return;

            try
            {
                _pendingClearMultiplayerBoard = false;

                if (HasAnyPlacedMultiplayerEnemyArea())
                {
                    Plugin.Log?.LogInfo("[PvPMatch] Previous enemy plots still present — clearing & draining despawn before Clash rebuild.");
                    ClearMultiplayerBoard(syntheticOpponentSnapshots);
                    Wave.ProcessDespawn();
                    _waitingForOldBoardDespawn = true;
                    _oldBoardDespawnClearFrames = 0;
                    return;
                }

                BeginMultiplayerMapRebuild(
                    currentWaveNumber,
                    forceAutoAttackOnClash,
                    syntheticOpponentSnapshots,
                    getActiveClashSnapshot(),
                    onBoardReadyToLaunch,
                    onStatusChanged);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[PvPMatch] Failed to prepare Clash board: {ex}");
                onBoardReadyToLaunch?.Invoke();
            }
        }

        private void PollOldBoardDespawnBeforeRebuild(
            bool isMatchActive,
            int currentWaveNumber,
            bool forceAutoAttackOnClash,
            MultiplayerGameSnapshots syntheticOpponentSnapshots,
            Func<GameSnapshot> getActiveClashSnapshot,
            Action onBoardReadyToLaunch,
            Action onStatusChanged)
        {
            if (!isMatchActive || Wave.Instance == null)
            {
                _waitingForOldBoardDespawn = false;
                return;
            }

            try
            {
                if (Wave.Despawning)
                {
                    Wave.ProcessDespawn();
                    _oldBoardDespawnClearFrames = 0;
                    return;
                }

                if (HasAnyPlacedMultiplayerEnemyArea())
                {
                    _oldBoardDespawnClearFrames = 0;
                    return;
                }

                // Wait 2 clean frames so Unity finishes End-of-Frame OnDestroy() -> Entity.Dispose()
                // for all old opponent entities before spawning the new Clash board.
                _oldBoardDespawnClearFrames++;
                if (_oldBoardDespawnClearFrames < 2)
                    return;

                _waitingForOldBoardDespawn = false;
                BeginMultiplayerMapRebuild(
                    currentWaveNumber,
                    forceAutoAttackOnClash,
                    syntheticOpponentSnapshots,
                    getActiveClashSnapshot(),
                    onBoardReadyToLaunch,
                    onStatusChanged);
            }
            catch (Exception ex)
            {
                _waitingForOldBoardDespawn = false;
                Plugin.Log?.LogError($"[PvPMatch] PollOldBoardDespawnBeforeRebuild failed: {ex}");
                BeginMultiplayerMapRebuild(
                    currentWaveNumber,
                    forceAutoAttackOnClash,
                    syntheticOpponentSnapshots,
                    getActiveClashSnapshot(),
                    onBoardReadyToLaunch,
                    onStatusChanged);
            }
        }

        /// <summary>
        /// Stage 2 of Clash launch: switch wave mode to Clash, trigger Wave.SpawnWave() with the fresh
        /// snapshot, and poll until every expected plot and full troop squad has finished spawning
        /// (scales dynamically from early 3-plot Year 3 boards up to massive 25-plot / 500+ troop Year 33 boards).
        /// </summary>
        private void BeginMultiplayerMapRebuild(
            int currentWaveNumber,
            bool forceAutoAttackOnClash,
            MultiplayerGameSnapshots syntheticOpponentSnapshots,
            GameSnapshot snap,
            Action onBoardReadyToLaunch,
            Action onStatusChanged)
        {
            try
            {
                ConfigureWaveMode(true, forceAutoAttackOnClash, syntheticOpponentSnapshots);

                _expectedClashPlots = 0;
                _expectedTotalTroopQuantity = 0;

                if (snap?.Areas != null)
                {
                    for (int i = 0; i < snap.Areas.Count; i++)
                    {
                        var a = snap.Areas[i];
                        if (a != null && !string.IsNullOrEmpty(a.PlacedCardName))
                        {
                            _expectedClashPlots++;
                            if (a.TroopQuantity > 0)
                                _expectedTotalTroopQuantity += a.TroopQuantity;
                        }
                    }
                }

                if (snap != null)
                {
                    if (syntheticOpponentSnapshots != null)
                    {
                        syntheticOpponentSnapshots.Clear();
                        syntheticOpponentSnapshots.Add(snap);
                        syntheticOpponentSnapshots.FinalSnapshot = snap;
                    }

                    // Clear CurrentMultiplayerEnemySnapshot first so Wave.SpawnWave() -> RefreshMultiplayerMap()
                    // never early-outs thinking the board is already loaded; GetWaveSnapshot / GetBoardSnapshots
                    // supply the fresh Clash snapshot directly.
                    Wave.CurrentMultiplayerEnemySnapshot = null;
                    Plugin.Log?.LogInfo($"[PvPMatch] Calling Wave.SpawnWave() for Clash Year {currentWaveNumber} with fresh snapshot...");
                    Wave.SpawnWave();
                }

                // Scale readiness timeout dynamically for late-game armies (Year 20-33, 25 plots, 500+ troops)
                double timeoutSec = Math.Clamp(6.0 + _expectedClashPlots * 0.4 + _expectedTotalTroopQuantity * 0.02, 6.0, 25.0);
                var now = DateTime.UtcNow;
                _clashBoardPrepStartedUtc = now;
                _clashBoardMinWaitUtc = now.AddMilliseconds(250);
                _clashBoardTimeoutUtc = now.AddSeconds(timeoutSec);
                _lastPolledEnemyEntities = -1;
                _stableReadyFrames = 0;
                _waitingForClashBoardReady = true;
                onStatusChanged?.Invoke();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[PvPMatch] BeginMultiplayerMapRebuild failed: {ex}");
                onBoardReadyToLaunch?.Invoke();
            }
        }

        private void PollClashBoardReadiness(Action onBoardReadyToLaunch)
        {
            var now = DateTime.UtcNow;
            if (now < _clashBoardMinWaitUtc) return;

            int spawnedPlots = 0;
            int populatedPlots = 0;
            int troopPlots = 0;
            int fullTroopPlots = 0;
            int totalEnemyEntities = 0;

            try
            {
                var enemyAreas = KingdomAreaManager.multiplayerEnemyAreas;
                if (enemyAreas != null)
                {
                    for (int i = 0; i < enemyAreas.Length; i++)
                    {
                        var area = enemyAreas[i];
                        if (area == null || !area.HasPlaced) continue;
                        spawnedPlots++;

                        int inPlot = area.InPlot != null ? area.InPlot.Count : 0;
                        totalEnemyEntities += inPlot;
                        if (inPlot > 0)
                            populatedPlots++;

                        if (area.IsTroop)
                        {
                            troopPlots++;
                            int targetPhys = Math.Max(1, area.TargetPhysicalTroopCount);
                            if (inPlot >= targetPhys)
                                fullTroopPlots++;
                        }
                    }
                }
            }
            catch
            {
                // Keep waiting until timeout if transiently unavailable
            }

            bool spawningDone = Wave.Data == null ||
                                (!Wave.Data.SpawningEnemies && Wave.Data.AreasSpawningAllies == 0 && !Wave.Despawning);
            bool criteriaMet = spawnedPlots >= _expectedClashPlots &&
                               populatedPlots >= _expectedClashPlots &&
                               fullTroopPlots >= troopPlots &&
                               spawningDone;

            if (criteriaMet && totalEnemyEntities == _lastPolledEnemyEntities)
            {
                _stableReadyFrames++;
            }
            else
            {
                _stableReadyFrames = 0;
            }
            _lastPolledEnemyEntities = totalEnemyEntities;

            bool boardReady = criteriaMet && _stableReadyFrames >= 2;
            bool timedOut = now >= _clashBoardTimeoutUtc;

            if (!boardReady && !timedOut)
                return;

            _waitingForClashBoardReady = false;

            int elapsedMs = (int)(now - _clashBoardPrepStartedUtc).TotalMilliseconds;
            int waveEnemiesNow = Wave.Enemies != null ? Wave.Enemies.Count : -1;
            Plugin.Log?.LogInfo(
                $"[PvPMatch] Opponent Clash board {(boardReady ? "READY" : "TIMEOUT")} in {elapsedMs}ms " +
                $"(plots={spawnedPlots}/{_expectedClashPlots}, populated={populatedPlots}/{_expectedClashPlots}, " +
                $"troopSquads={fullTroopPlots}/{troopPlots}, plotEnts={totalEnemyEntities}, Wave.Enemies={waveEnemiesNow}) -> launching combat!");

            onBoardReadyToLaunch?.Invoke();
        }
    }
}

