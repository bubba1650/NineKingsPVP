using System;
using System.Collections.Generic;
using Core;
using Core.Entities;
using Core.Kingdoms;
using Il2CppInterop.Runtime;

namespace _9_Kings_Mod.Gameplay
{
    /// <summary>
    /// Manages symmetric Clash Castle auto-aim (1.5s opening-shot hold + Smart Cluster & Lead
    /// targeting for AoE/lobbed Castles) and protects CastleBase.Instance against enemy-castle
    /// singleton overwrites during opponent board spawn/clear.
    /// </summary>
    internal sealed class ClashCastleAutoAim
    {
        private CastleBase _cachedLocalPlayerCastle;
        private Il2CppSystem.Func<UnityEngine.Vector3> _savedPlayerBaseAutoAttackPos;
        private Il2CppSystem.Func<UnityEngine.Vector3> _wrappedPlayerBaseAutoAttackPos;
        private Il2CppSystem.Func<UnityEngine.Vector3> _wrappedEnemyBaseAutoAttackPos;

        public void Reset()
        {
            _cachedLocalPlayerCastle = null;
            _savedPlayerBaseAutoAttackPos = null;
            _wrappedPlayerBaseAutoAttackPos = null;
            _wrappedEnemyBaseAutoAttackPos = null;
        }

        public void CacheLocalPlayerCastleIfValid()
        {
            try
            {
                var inst = CastleBase.Instance;
                if (inst != null && inst.Pointer != IntPtr.Zero && !inst.IsMultiplayerEnemy)
                {
                    _cachedLocalPlayerCastle = inst;
                }
            }
            catch
            {
                // Ignore during teardown
            }
        }

        public void EnsureLocalPlayerCastleInstanceIntact(string context)
        {
            try
            {
                var inst = CastleBase.Instance;
                if (inst != null && inst.Pointer != IntPtr.Zero && !inst.IsMultiplayerEnemy)
                {
                    _cachedLocalPlayerCastle = inst;
                    return;
                }

                if (_cachedLocalPlayerCastle != null && _cachedLocalPlayerCastle.Pointer != IntPtr.Zero)
                {
                    Plugin.Log?.LogWarning(
                        $"[PvPMatch] Restored CastleBase.Instance to local player castle ({context}; " +
                        $"was {(inst == null ? "null" : "MultiplayerEnemy")}).");
                    CastleBase.Instance = _cachedLocalPlayerCastle;
                }
            }
            catch
            {
                // Ignore
            }
        }

        /// <summary>
        /// Called from Postfix of Core.Kingdoms.PlayerBase.CombatOn_Change(bool combatOn).
        /// During 1v1 Clashes, applies symmetrically to BOTH PlayerBase and MultiplayerEnemyBase:
        /// 1. 1.5s opening-shot hold so neither Castle whiffs its first volley while armies sprint to mid-field.
        /// 2. Smart Cluster + Lead Auto-Aim for AoE/lobbed Castles (Ent, Castle, Stronghold, Bastion)
        ///    so volleys target the densest living enemy clump (or exposed Castle) instead of stray outliers.
        /// </summary>
        public void OnPlayerBaseCombatOnChanged(PlayerBase pb, bool combatOn, bool isClashPhase)
        {
            if (pb == null) return;

            if (!combatOn)
            {
                if (!pb._multiplayerEnemyBase)
                    RestorePlayerBaseAutoAttackDelegate();
                return;
            }

            if (!isClashPhase) return;

            try
            {
                // 1. Symmetric 1.5s opening-shot hold on both Castles
                const float ClashOpeningHoldSeconds = 1.5f;
                float holdUntil = UnityEngine.Time.time + ClashOpeningHoldSeconds;
                if (pb._nextAttackTime < holdUntil)
                {
                    pb._nextAttackTime = holdUntil;
                }

                // 2. Smart Cluster + Lead Auto-Aim for AoE/lobbed Castles (leaves Wat/Citadel/Mothership/Pagoda native)
                if (IsAoEClusterTargetCastle(pb, out float leadSeconds))
                {
                    InstallSmartClusterAutoAim(pb, leadSeconds);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] OnPlayerBaseCombatOnChanged warning: {ex.Message}");
            }
        }

        public void RestorePlayerBaseAutoAttackDelegate()
        {
            try
            {
                if (_savedPlayerBaseAutoAttackPos != null && Wave.PlayerBase != null)
                {
                    Wave.PlayerBase._autoAttackPosition = _savedPlayerBaseAutoAttackPos;
                }
            }
            catch
            {
                // Ignore if scene is tearing down
            }
            finally
            {
                _savedPlayerBaseAutoAttackPos = null;
                _wrappedPlayerBaseAutoAttackPos = null;
                _wrappedEnemyBaseAutoAttackPos = null;
            }
        }

        private static bool IsAoEClusterTargetCastle(PlayerBase pb, out float leadSeconds)
        {
            leadSeconds = 0.65f;
            var area = pb?._targetArea;
            if (area == null || area.InPlot == null) return false;

            for (int i = 0; i < area.InPlot.Count; i++)
            {
                var ent = area.InPlot[i];
                if (ent == null || ent.Pointer == IntPtr.Zero) continue;

                if (ent.TryCast<Castle>() != null)
                {
                    leadSeconds = 0.75f; // Boulder flight time
                    return true;
                }
                if (ent.TryCast<Ent>() != null)
                {
                    leadSeconds = 0.55f; // Grass/root eruption delay
                    return true;
                }
                if (ent.TryCast<Stronghold>() != null)
                {
                    leadSeconds = 0.60f;
                    return true;
                }
                if (ent.TryCast<Bastion>() != null)
                {
                    leadSeconds = 0.45f;
                    return true;
                }
            }

            return false;
        }

        private void InstallSmartClusterAutoAim(PlayerBase pb, float leadSeconds)
        {
            var origDelegate = pb._autoAttackPosition;
            if (origDelegate == null) return;

            bool isEnemyBase = pb._multiplayerEnemyBase;

            // Avoid double-wrapping if already wrapped
            if (!isEnemyBase && _wrappedPlayerBaseAutoAttackPos != null &&
                origDelegate.Pointer == _wrappedPlayerBaseAutoAttackPos.Pointer)
            {
                return;
            }
            if (isEnemyBase && _wrappedEnemyBaseAutoAttackPos != null &&
                origDelegate.Pointer == _wrappedEnemyBaseAutoAttackPos.Pointer)
            {
                return;
            }

            if (!isEnemyBase)
                _savedPlayerBaseAutoAttackPos = origDelegate;

            var wrapped = DelegateSupport.ConvertDelegate<Il2CppSystem.Func<UnityEngine.Vector3>>(
                new Func<UnityEngine.Vector3>(() => ComputeSmartCastleTargetPosition(pb, isEnemyBase, leadSeconds, origDelegate)));

            pb._autoAttackPosition = wrapped;
            if (!isEnemyBase)
                _wrappedPlayerBaseAutoAttackPos = wrapped;
            else
                _wrappedEnemyBaseAutoAttackPos = wrapped;

            Plugin.Log?.LogInfo(
                $"[PvPMatch] Smart Cluster+Lead Auto-Aim enabled for {(isEnemyBase ? "ENEMY" : "PLAYER")} AoE Castle " +
                $"(openingHold=1.50s, lead={leadSeconds:0.00}s).");
        }

        private static UnityEngine.Vector3 ComputeSmartCastleTargetPosition(
            PlayerBase pb,
            bool isEnemyCastle,
            float leadSeconds,
            Il2CppSystem.Func<UnityEngine.Vector3> fallback)
        {
            try
            {
                var targetList = isEnemyCastle ? Wave.Allies : Wave.Enemies;
                if (targetList == null || targetList.Count == 0)
                    return fallback != null ? fallback.Invoke() : UnityEngine.Vector3.zero;

                // Determine Castle's actual blast radius (falls back to 3.5 world units)
                float blastRadius = 3.5f;
                try
                {
                    if (pb != null && pb._getAttackCircleRadius != null)
                    {
                        var rad = pb._getAttackCircleRadius.Invoke();
                        float r = Math.Max(rad.x, rad.y);
                        if (r >= 0.75f && r <= 15f)
                            blastRadius = r;
                    }
                }
                catch { }

                // Sample up to 40 living enemy troops (keeps late-game 500-unit Clashes < 0.05ms!)
                const int MaxSamples = 40;
                int totalCount = targetList.Count;
                int stride = totalCount > MaxSamples ? Math.Max(1, totalCount / MaxSamples) : 1;

                var predictedPositions = new List<UnityEngine.Vector3>(Math.Min(totalCount, MaxSamples + 4));
                Troop exposedBaseTarget = null;

                for (int i = 0; i < totalCount; i += stride)
                {
                    var t = targetList[i];
                    if (t == null || t.Pointer == IntPtr.Zero || t.CurrentHP <= 0) continue;
                    if (t.gameObject == null || !t.gameObject.activeInHierarchy) continue;

                    if (t.TryCast<PlayerBaseTarget>() != null)
                    {
                        exposedBaseTarget = t;
                        continue;
                    }

                    var pos = t.Position;
                    // Apply movement lead only while marching (stationary attacking troops get zero lead)
                    if (!t.IsEnemyOnAttackRange && leadSeconds > 0f)
                    {
                        UnityEngine.Vector3 dest = t.m_AttackEntity != null && t.m_AttackEntity.Pointer != IntPtr.Zero
                            ? t.m_AttackEntity.Position
                            : t.TargetBattlePoint;
                        UnityEngine.Vector3 delta = dest - pos;
                        float distSq = delta.x * delta.x + delta.y * delta.y;
                        if (distSq > 0.25f)
                        {
                            float dist = (float)Math.Sqrt(distSq);
                            float speed = (float)Math.Clamp(t.GetMoveSpeed(), 0.0, 12.0);
                            float leadDist = Math.Min(dist * 0.75f, Math.Min(speed * leadSeconds, 2.8f));
                            pos = new UnityEngine.Vector3(
                                pos.x + (delta.x / dist) * leadDist,
                                pos.y + (delta.y / dist) * leadDist,
                                pos.z);
                        }
                    }

                    predictedPositions.Add(pos);
                }

                // If striding skipped the exposed base target or zero regular troops remain, check exact base target
                if (predictedPositions.Count == 0)
                {
                    if (exposedBaseTarget != null)
                        return exposedBaseTarget.Position;

                    var oppBase = isEnemyCastle ? Wave.PlayerBase : Wave.MultiplayerEnemyBase;
                    if (oppBase != null && oppBase.HasTarget && oppBase._target != null)
                        return oppBase._target.Position;

                    return fallback != null ? fallback.Invoke() : UnityEngine.Vector3.zero;
                }

                // Score each sampled unit's blast neighborhood and aim at the centroid of the densest cluster
                UnityEngine.Vector3 castlePos = pb != null ? pb.transform.position : UnityEngine.Vector3.zero;
                float radiusSq = blastRadius * blastRadius;
                int bestIndex = 0;
                float bestScore = -1f;

                int n = predictedPositions.Count;
                for (int i = 0; i < n; i++)
                {
                    var center = predictedPositions[i];
                    int clusterHits = 0;
                    for (int j = 0; j < n; j++)
                    {
                        float dx = predictedPositions[j].x - center.x;
                        float dy = predictedPositions[j].y - center.y;
                        if (dx * dx + dy * dy <= radiusSq)
                            clusterHits++;
                    }

                    // Tie-breaker slightly favors frontline clusters closer to this Castle
                    float cdx = center.x - castlePos.x;
                    float cdy = center.y - castlePos.y;
                    float distToCastle = (float)Math.Sqrt(cdx * cdx + cdy * cdy);
                    float score = clusterHits + (1f / (1f + distToCastle * 0.1f)) * 0.35f;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestIndex = i;
                    }
                }

                // Compute centroid of the winning cluster so AoE lands dead-center on the group
                var winCenter = predictedPositions[bestIndex];
                float sumX = 0f, sumY = 0f;
                int count = 0;
                for (int j = 0; j < n; j++)
                {
                    float dx = predictedPositions[j].x - winCenter.x;
                    float dy = predictedPositions[j].y - winCenter.y;
                    if (dx * dx + dy * dy <= radiusSq)
                    {
                        sumX += predictedPositions[j].x;
                        sumY += predictedPositions[j].y;
                        count++;
                    }
                }

                if (count > 0)
                    return new UnityEngine.Vector3(sumX / count, sumY / count, winCenter.z);

                return winCenter;
            }
            catch
            {
                return fallback != null ? fallback.Invoke() : UnityEngine.Vector3.zero;
            }
        }
    }
}

