using System;
using Core;
using Core.Entities;
using Core.Kingdoms;
using StalemateSystem;

namespace _9_Kings_Mod.Gameplay
{
    /// <summary>
    /// Guards Clash combat against duplicate StartCombat re-entry and premature stalemate triggers,
    /// and collects structured wave/combat/castle diagnostics for LogOutput.log audits.
    /// </summary>
    internal sealed class ClashCombatGuards
    {
        private const float ExtendedClashStalemateSeconds = 120f;
        private const float ZeroTroopStalemateFloorSeconds = 45f;

        private int _startCombatLogCountThisWave;
        private bool _startCombatFiredThisWave;
        private bool _lastStartCombatAllowed;
        private int _blockedDuplicateStartCombatCount;
        private bool _loggedStalemateGateThisWave;
        private int _castleAttackLogCountThisWave;
        private bool _pendingMidClashInspection;
        private DateTime _midClashInspectionDueUtc = DateTime.MinValue;

        public void ResetAll()
        {
            ResetForNewWave();
            _lastStartCombatAllowed = false;
            _pendingMidClashInspection = false;
            _midClashInspectionDueUtc = DateTime.MinValue;
        }

        public void ResetForNewWave()
        {
            _startCombatFiredThisWave = false;
            _startCombatLogCountThisWave = 0;
            _blockedDuplicateStartCombatCount = 0;
            _loggedStalemateGateThisWave = false;
            _castleAttackLogCountThisWave = 0;
        }

        public void Update(bool isMatchActive, PvPTurnPhase phase, int currentWaveNumber)
        {
            if (_pendingMidClashInspection && DateTime.UtcNow >= _midClashInspectionDueUtc)
            {
                _pendingMidClashInspection = false;
                if (isMatchActive && phase == PvPTurnPhase.ClashInBattle)
                {
                    LogMidClashEntityDiagnostics(currentWaveNumber);
                }
            }
        }

        public bool ShouldAllowStartCombat(bool isMatchActive, int currentWaveNumber, bool instant)
        {
            if (!isMatchActive)
            {
                _lastStartCombatAllowed = true;
                return true;
            }

            if (_startCombatFiredThisWave)
            {
                _lastStartCombatAllowed = false;
                _blockedDuplicateStartCombatCount++;
                if (_blockedDuplicateStartCombatCount == 1)
                {
                    Plugin.Log?.LogInfo(
                        $"[PvPMatch] Blocked duplicate StartCombat(instant={instant}) re-entry on Year {currentWaveNumber} " +
                        $"(Ready A:{Wave.AlliesReady}/{Wave.TotalAllies}, E:{Wave.EnemiesReady}/{Wave.TotalEnemies}, CombatOn={Wave.Data?.CombatOn}).");
                }
                return false;
            }

            _startCombatFiredThisWave = true;
            _lastStartCombatAllowed = true;
            return true;
        }

        public bool ShouldAllowStalemateUpdate(bool isMatchActive)
        {
            if (!isMatchActive || Wave.Instance == null || Wave.Data == null)
                return true;

            if (!Wave.Data.CombatOn)
                return true;

            float battleDur = Wave.CurrentBattleDuration;
            bool noTroopsAlive = Wave.AlliesAlive <= 0 && Wave.EnemiesAlive <= 0;
            float requiredSeconds = noTroopsAlive ? ZeroTroopStalemateFloorSeconds : ExtendedClashStalemateSeconds;

            if (battleDur < requiredSeconds)
            {
                if (Wave.Data.StalemateActive)
                    Wave.Data.StalemateActive = false;
                return false;
            }

            return true;
        }

        public bool ShouldAllowStalemateUI(bool isMatchActive, int currentWaveNumber)
        {
            if (!isMatchActive) return true;
            bool allow = ShouldAllowStalemateUpdate(isMatchActive);
            if (!allow && !_loggedStalemateGateThisWave)
            {
                _loggedStalemateGateThisWave = true;
                float battleDur = Wave.Instance != null ? Wave.CurrentBattleDuration : 0f;
                Plugin.Log?.LogInfo(
                    $"[PvPMatch] Blocked early GameplayUI_Stalemate.Show() on Y{currentWaveNumber} (battleDur={battleDur:0.0}s).");
            }
            return allow;
        }

        public bool ShouldAllowStalemateActivation(bool isMatchActive, int currentWaveNumber, StalemateManager manager)
        {
            if (!isMatchActive) return true;

            float battleDur = Wave.Instance != null ? Wave.CurrentBattleDuration : 0f;
            int alliesAlive = Wave.Instance != null ? Wave.AlliesAlive : 0;
            int enemiesAlive = Wave.Instance != null ? Wave.EnemiesAlive : 0;
            bool pBaseTarget = Wave.PlayerBase != null && Wave.PlayerBase.HasTarget;
            bool eBaseTarget = Wave.MultiplayerEnemyBase != null && Wave.MultiplayerEnemyBase.HasTarget;

            bool noTroopsAlive = alliesAlive <= 0 && enemiesAlive <= 0;
            float requiredSeconds = noTroopsAlive ? ZeroTroopStalemateFloorSeconds : ExtendedClashStalemateSeconds;
            bool allow = battleDur >= requiredSeconds;

            if (!_loggedStalemateGateThisWave || allow)
            {
                _loggedStalemateGateThisWave = true;
                float actSec = manager != null ? manager._combatActivatedSeconds : -1f;
                float lastDmg = manager != null ? manager._lastDamageTime : -1f;
                Plugin.Log?.LogInfo(
                    $"[PvPMatch] StalemateManager.OnEnableStalemate -> {(allow ? "ALLOWED" : "BLOCKED")} " +
                    $"(Y{currentWaveNumber}, battleDur={battleDur:0.0}s, req={requiredSeconds:0.0}s, " +
                    $"_combatAct={actSec:0.0}, _lastDmg={lastDmg:0.0}, time={UnityEngine.Time.time:0.0}, " +
                    $"Alive A:{alliesAlive}/E:{enemiesAlive}, BaseTargets P:{pBaseTarget}/E:{eBaseTarget})");
            }

            if (!allow && Wave.Data != null)
            {
                Wave.Data.StalemateActive = false;
            }

            return allow;
        }

        public void LogStartWaveDiagnostics(bool isMatchActive, PvPTurnPhase phase, bool isCurrentWaveClash, int currentWaveNumber)
        {
            if (!isMatchActive) return;

            if (phase == PvPTurnPhase.ClashInBattle || isCurrentWaveClash)
            {
                LogWaveIntegrity($"Clash Y{currentWaveNumber} StartWave");
                _pendingMidClashInspection = true;
                _midClashInspectionDueUtc = DateTime.UtcNow.AddSeconds(1.5);
            }
        }

        public void LogClashCombatDiagnostics(bool isMatchActive, PvPTurnPhase phase, int currentWaveNumber, bool instant)
        {
            if (!isMatchActive || !_lastStartCombatAllowed) return;

            _startCombatLogCountThisWave++;
            if (_startCombatLogCountThisWave > 3) return;

            string tag = phase == PvPTurnPhase.ClashInBattle
                ? $"Clash Y{currentWaveNumber} StartCombat#{_startCombatLogCountThisWave}(instant={instant})"
                : $"PvE Y{currentWaveNumber} StartCombat#{_startCombatLogCountThisWave}(instant={instant})";
            LogWaveIntegrity(tag);
        }

        public void LogCastleAttackEvent(bool isMatchActive, PvPTurnPhase phase, int currentWaveNumber, CastleBase castle)
        {
            if (!isMatchActive || phase != PvPTurnPhase.ClashInBattle) return;
            if (_castleAttackLogCountThisWave >= 6) return;
            _castleAttackLogCountThisWave++;

            float dur = Wave.Instance != null ? Wave.CurrentBattleDuration : 0f;
            var pb = castle != null && castle.IsMultiplayerEnemy ? Wave.MultiplayerEnemyBase : Wave.PlayerBase;
            double delay = pb != null ? pb.attackDelay : -1;
            float nextAtk = pb != null ? pb._nextAttackTime : -1f;
            bool forceAuto = pb != null && pb.forceAutoAttack;
            var aim = pb != null ? pb.AimingPosition : UnityEngine.Vector3.zero;

            Plugin.Log?.LogInfo(
                $"[PvPMatch] CastleAttack #{_castleAttackLogCountThisWave} (Y{currentWaveNumber}, dur={dur:0.00}s): " +
                $"side={(castle != null && castle.IsMultiplayerEnemy ? "ENEMY" : "PLAYER")}, " +
                $"delay={delay:0.00}s, nextAtk={nextAtk:0.00}, forceAuto={forceAuto}, aim=({aim.x:0.0},{aim.y:0.0})");
        }

        public void LogBaseTargetExposed(bool isMatchActive, int currentWaveNumber, PlayerBase playerBase)
        {
            if (!isMatchActive || playerBase == null) return;
            float dur = Wave.Instance != null ? Wave.CurrentBattleDuration : 0f;
            Plugin.Log?.LogInfo(
                $"[PvPMatch] PlayerBase.ExposeTarget (Y{currentWaveNumber}, dur={dur:0.00}s): " +
                $"side={(playerBase._multiplayerEnemyBase ? "ENEMY" : "PLAYER")}, " +
                $"HasTarget={playerBase.HasTarget}, AlliesAlive={Wave.AlliesAlive}, EnemiesAlive={Wave.EnemiesAlive}");
        }

        public void LogWaveIntegrity(string tag)
        {
            try
            {
                int allies = Wave.Allies != null ? Wave.Allies.Count : -1;
                int enemies = Wave.Enemies != null ? Wave.Enemies.Count : -1;
                int entities = Wave.Entities != null ? Wave.Entities.Count : -1;
                int valid = Wave.ValidTroops != null ? Wave.ValidTroops.Count : -1;
                int despawnQ = Wave.DespawnQueue != null ? Wave.DespawnQueue.Count : -1;
                int aMelee = Wave.PlayerMeleeTroops != null ? Wave.PlayerMeleeTroops.count : -1;
                int aRanged = Wave.PlayerRangedTroops != null ? Wave.PlayerRangedTroops.count : -1;
                int aNotPrio = Wave.PlayerNotPriorityTroops != null ? Wave.PlayerNotPriorityTroops.count : -1;
                int eMelee = Wave.EnemyMeleeTroops != null ? Wave.EnemyMeleeTroops.count : -1;
                int eRanged = Wave.EnemyRangedTroops != null ? Wave.EnemyRangedTroops.count : -1;
                int eNotPrio = Wave.EnemyNotPriorityTroops != null ? Wave.EnemyNotPriorityTroops.count : -1;
                bool pBaseTarget = Wave.PlayerBase != null && Wave.PlayerBase.HasTarget;
                bool eBaseTarget = Wave.MultiplayerEnemyBase != null && Wave.MultiplayerEnemyBase.HasTarget;
                bool combatOn = Wave.Data != null && Wave.Data.CombatOn;
                bool canAct = Wave.Data != null && Wave.Data.EntitiesCanAct;
                bool isMp = Wave.Data != null && Wave.Data.IsMultiplayer;

                int enemyAreaEntities = 0;
                var enemyAreas = KingdomAreaManager.multiplayerEnemyAreas;
                if (enemyAreas != null)
                {
                    for (int i = 0; i < enemyAreas.Length; i++)
                    {
                        var area = enemyAreas[i];
                        if (area != null && area.InPlot != null)
                            enemyAreaEntities += area.InPlot.Count;
                    }
                }

                Plugin.Log?.LogInfo(
                    $"[PvPMatch] {tag}: IsMP={isMp}, CombatOn={combatOn}, CanAct={canAct} | " +
                    $"Allies={allies} (Ready={Wave.AlliesReady}/{Wave.TotalAllies}, Alive={Wave.AlliesAlive}, M:{aMelee}/R:{aRanged}/NP:{aNotPrio}) | " +
                    $"Enemies={enemies} (Ready={Wave.EnemiesReady}/{Wave.TotalEnemies}, Alive={Wave.EnemiesAlive}, M:{eMelee}/R:{eRanged}/NP:{eNotPrio}) | " +
                    $"Entities={entities}, Valid={valid}, EnemyPlotEnts={enemyAreaEntities}, DespawnQ={despawnQ} | " +
                    $"BaseTargets=P:{pBaseTarget}/E:{eBaseTarget}");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] {tag} diagnostics warning: {ex.Message}");
            }
        }

        private void LogMidClashEntityDiagnostics(int currentWaveNumber)
        {
            try
            {
                LogWaveIntegrity($"Clash Y{currentWaveNumber} MidCombat(+1.5s)");

                if (Wave.Allies != null && Wave.Allies.Count > 0)
                {
                    var a = Wave.Allies[0];
                    if (a != null)
                    {
                        Plugin.Log?.LogInfo(
                            $"[PvPMatch] Sample Ally[0]: name={a.name}, IsEnemy={a.IsEnemy}, IsMpEnemy={a.IsMultiplayerEnemy}, " +
                            $"Range={a.Range}, HP={a.CurrentHP:0.0}, CanAtk={a.CanAttack}, Blk={a.AttackBlocked}, " +
                            $"HasTargetCol={a.TargetCollection != null}, AtkTarget={a.m_AttackEntity?.name ?? "null"}, " +
                            $"idx={a.indexInTroopsList}, pos=({a.Position.x:0.1},{a.Position.y:0.1})");
                    }
                }

                Troop sampleEnemy = null;
                int nonNullWaveEnemies = 0;
                if (Wave.Enemies != null)
                {
                    for (int i = 0; i < Wave.Enemies.Count; i++)
                    {
                        var e = Wave.Enemies[i];
                        if (e != null && e.Pointer != IntPtr.Zero)
                        {
                            nonNullWaveEnemies++;
                            if (sampleEnemy == null) sampleEnemy = e;
                        }
                    }
                }
                if (sampleEnemy == null && KingdomAreaManager.multiplayerEnemyAreas != null)
                {
                    var areas = KingdomAreaManager.multiplayerEnemyAreas;
                    for (int i = 0; i < areas.Length && sampleEnemy == null; i++)
                    {
                        var area = areas[i];
                        if (area == null || !area.IsTroop || area.InPlot == null) continue;
                        for (int j = 0; j < area.InPlot.Count; j++)
                        {
                            sampleEnemy = area.InPlot[j]?.TryCast<Troop>();
                            if (sampleEnemy != null) break;
                        }
                    }
                }

                if (sampleEnemy != null)
                {
                    bool inWaveEnemies = Wave.Enemies != null && Wave.Enemies.Contains(sampleEnemy);
                    bool inWaveEntities = Wave.Entities != null && Wave.Entities.Contains(sampleEnemy);
                    Plugin.Log?.LogInfo(
                        $"[PvPMatch] Sample Enemy[0] (nonNullWaveEnemies={nonNullWaveEnemies}): name={sampleEnemy.name}, IsEnemy={sampleEnemy.IsEnemy}, IsMpEnemy={sampleEnemy.IsMultiplayerEnemy}, " +
                        $"Range={sampleEnemy.Range}, HP={sampleEnemy.CurrentHP:0.0}, CanAtk={sampleEnemy.CanAttack}, Blk={sampleEnemy.AttackBlocked}, " +
                        $"HasTargetCol={sampleEnemy.TargetCollection != null}, inWaveEnemies={inWaveEnemies}, inWaveEntities={inWaveEntities}, " +
                        $"AtkTarget={sampleEnemy.m_AttackEntity?.name ?? "null"}, idx={sampleEnemy.indexInTroopsList}, " +
                        $"pos=({sampleEnemy.Position.x:0.1},{sampleEnemy.Position.y:0.1})");
                }
                else
                {
                    Plugin.Log?.LogWarning($"[PvPMatch] Sample Enemy[0]: NONE found (nonNullWaveEnemies={nonNullWaveEnemies})!");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] MidCombat diagnostics warning: {ex.Message}");
            }
        }
    }
}

