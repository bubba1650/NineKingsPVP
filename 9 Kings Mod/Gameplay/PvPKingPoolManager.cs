using System;
using System.Collections.Generic;
using Core;
using Core.Entities;
using Gameplay;
using GameplayInterface;
using MultiplayerSystems;

namespace _9_Kings_Mod.Gameplay
{
    /// <summary>
    /// Restores Solo 9 Kings' full Enemy King progression (2 starting AI Enemy Kings -> 3rd via War
    /// Diplomat, full 9-King pool for Diplomacy) when launching via isMultiplayer = true, and grants
    /// post-Clash reward shop cards from your opponent's King ("CLASH SPOILS").
    /// </summary>
    internal sealed class PvPKingPoolManager
    {
        private const int TargetStartingEnemyKings = 2;

        private readonly HashSet<string> _disabledKingNames = new(StringComparer.OrdinalIgnoreCase);

        public string LocalPlayerKingName { get; private set; } = string.Empty;
        public string OpponentKingName { get; private set; } = string.Empty;
        public CardOwnership OpponentKingOwner { get; private set; }

        private bool _armOpponentKingClashShop;
        private KingAffection _clashRewardKingAffection;
        private string _clashRewardHeaderText;
        private string _savedShopTitleText;

        private bool _overrodeShopKingsThisCall;
        private KingAffection _savedPrevLastWaveKing;
        private KingAffection _savedPrevWaveKing;
        private Il2CppSystem.Nullable<CardOwnership> _savedPrevWavePropsKing;
        private bool _hasSavedWaveKingsForShop;
        private bool _savedOppKingWasEnabled;

        public void Reset()
        {
            _disabledKingNames.Clear();
            LocalPlayerKingName = string.Empty;
            OpponentKingName = string.Empty;
            OpponentKingOwner = default;
            ClearClashSpoilsState();
        }

        public void BeginMatch(string localPlayerKingName, Il2CppSystem.Collections.Generic.List<string> disabledKings)
        {
            Reset();
            LocalPlayerKingName = localPlayerKingName ?? string.Empty;

            if (disabledKings != null)
            {
                for (int i = 0; i < disabledKings.Count; i++)
                {
                    string name = disabledKings[i];
                    if (!string.IsNullOrWhiteSpace(name))
                        _disabledKingNames.Add(name.Trim());
                }
            }
        }

        public void RecordOpponentKing(string kingName)
        {
            if (string.IsNullOrWhiteSpace(kingName)) return;
            kingName = kingName.Trim();
            OpponentKingName = kingName;

            if (TryResolveKingOwnership(kingName, out var owner))
            {
                OpponentKingOwner = owner;
            }
        }

        public void ClearClashSpoilsState()
        {
            _armOpponentKingClashShop = false;
            _clashRewardKingAffection = null;
            _clashRewardHeaderText = null;
            _savedShopTitleText = null;
            _overrodeShopKingsThisCall = false;
            _savedPrevLastWaveKing = null;
            _savedPrevWaveKing = null;
            _hasSavedWaveKingsForShop = false;
        }

        /// <summary>
        /// Because 1v1 PvP calls Wave.StartNewGame(..., isMultiplayer: true) against a 1-entry synthetic
        /// MultiplayerSession so MultiplayerEnemyBase &amp; enemy plots initialize, 9 Kings narrows the
        /// starting EnemyKings pool down to 1 King and disables the rest. This restores Solo's authentic
        /// 2 starting AI Enemy Kings + full FriendlyKings roster so War/Peace Diplomacy flows naturally
        /// (2 -> 3 Enemy Kings).
        /// </summary>
        public void EnsureSoloEnemyKingProgression(string context, bool refreshWaveSchedule)
        {
            try
            {
                var data = Wave.Data;
                if (data == null || data.Kings == null || data.Kings.Length == 0)
                    return;

                string beforeEnemies = DescribeKingList(data.EnemyKings);
                int beforeFriendly = data.FriendlyKings != null ? data.FriendlyKings.Count : 0;

                // Always keep normal Solo diplomacy enabled so War Diplomat adds a 3rd Enemy King
                data.DisableDiplomacy = false;

                var playerKing = Wave.PlayerKing;
                CardOwnership playerOwner = playerKing != null ? playerKing.Owner : default;
                if (playerOwner == default && !string.IsNullOrEmpty(LocalPlayerKingName))
                    TryResolveKingOwnership(LocalPlayerKingName, out playerOwner);

                // 1. Re-enable all valid core enemy kings (respecting Banisher / disabledKings)
                for (int i = 0; i < data.Kings.Length; i++)
                {
                    var ka = data.Kings[i];
                    if (ka == null || ka.Scriptable == null) continue;
                    if (ka.Owner == playerOwner) continue;
                    if (!IsEligibleCoreEnemyKing(ka)) continue;

                    ka.IsEnabled = true;
                }

                // 2. Ensure player's own King is never left in EnemyKings (could happen when synthetic run defaulted to local king)
                if (data.EnemyKings != null)
                {
                    for (int i = data.EnemyKings.Count - 1; i >= 0; i--)
                    {
                        var ek = data.EnemyKings[i];
                        if (ek == null || ek.Owner == playerOwner || !IsEligibleCoreEnemyKing(ek))
                        {
                            if (ek != null) ek.IsEnemy = false;
                            data.EnemyKings.RemoveAt(i);
                        }
                    }
                }

                // 3. Synchronize FriendlyKings and EnemyKings cleanly from Wave.Data.Kings
                if (data.FriendlyKings != null && data.EnemyKings != null)
                {
                    for (int i = data.FriendlyKings.Count - 1; i >= 0; i--)
                    {
                        var fk = data.FriendlyKings[i];
                        if (fk == null || fk.IsEnemy || fk.Owner == playerOwner || !fk.IsEnabled)
                            data.FriendlyKings.RemoveAt(i);
                    }

                    for (int i = 0; i < data.Kings.Length; i++)
                    {
                        var ka = data.Kings[i];
                        if (ka == null || ka.Scriptable == null || ka.Owner == playerOwner) continue;
                        if (!ka.IsEnabled) continue;

                        if (ka.IsEnemy)
                        {
                            if (!ContainsKing(data.EnemyKings, ka.Owner))
                                data.EnemyKings.Add(ka);
                        }
                        else
                        {
                            if (!ContainsKing(data.FriendlyKings, ka.Owner))
                                data.FriendlyKings.Add(ka);
                        }
                    }
                }

                // 4. At match start (Year 0/1), promote friendly kings until we have 2 starting AI Enemy Kings
                if (data.Wave <= 1 && data.EnemyKings != null)
                {
                    int guard = 0;
                    while (data.EnemyKings.Count < TargetStartingEnemyKings && guard++ < 16)
                    {
                        var candidates = new List<KingAffection>();
                        for (int i = 0; i < data.Kings.Length; i++)
                        {
                            var ka = data.Kings[i];
                            if (ka == null || ka.Scriptable == null) continue;
                            if (ka.Owner == playerOwner || !ka.IsEnabled || ka.IsEnemy) continue;
                            if (!IsEligibleCoreEnemyKing(ka)) continue;
                            candidates.Add(ka);
                        }

                        if (candidates.Count == 0)
                            break;

                        int pick = UnityEngine.Random.Range(0, candidates.Count);
                        var chosen = candidates[pick];
                        chosen.BecomeEnemy();

                        if (!chosen.IsEnemy)
                            chosen.IsEnemy = true;
                        if (!ContainsKing(data.EnemyKings, chosen.Owner))
                            data.EnemyKings.Add(chosen);
                        if (data.FriendlyKings != null)
                            RemoveKing(data.FriendlyKings, chosen.Owner);
                    }
                }

                // 5. Refresh wave calendar & timeline icons so both starting Enemy Kings appear immediately
                if (refreshWaveSchedule)
                {
                    bool prevIsMp = data.IsMultiplayer;
                    try
                    {
                        data.IsMultiplayer = false;
                        Wave.UpdateWaveTypes();
                    }
                    finally
                    {
                        data.IsMultiplayer = prevIsMp;
                    }

                    try
                    {
                        GameplayUI.PlacingView?.ResetTimelineIcons();
                    }
                    catch { }
                }

                string afterEnemies = DescribeKingList(data.EnemyKings);
                int afterFriendly = data.FriendlyKings != null ? data.FriendlyKings.Count : 0;
                int warWave = Wave.Options != null ? Wave.Options.WarDiplomatWave : -1;
                int peaceWave = Wave.Options != null ? Wave.Options.PeaceDiplomatWave : -1;

                Plugin.Log?.LogInfo(
                    $"[PvPMatch] Enemy King pool ({context}): Enemies [{beforeEnemies}] -> [{afterEnemies}] " +
                    $"(Friendly: {beforeFriendly} -> {afterFriendly}, WarDiplomat=Y{warWave}, PeaceDiplomat=Y{peaceWave}).");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] EnsureSoloEnemyKingProgression({context}) warning: {ex.Message}");
            }
        }

        /// <summary>
        /// Arms the post-Clash reward shop to draw cards from your friend's King.
        /// In Build &amp; Clash, every Clash grants your opponent's King's cards;
        /// in Every-Year Duel, every 3rd Clash (Y3, Y6, Y9...) grants your opponent's King's cards
        /// while the other waves draw from your 2-3 AI Enemy Kings so card variety stays rich.
        /// </summary>
        public void ArmClashSpoilsShopIfApplicable(PvPGameMode mode, int clashWave, GameSnapshot activeClashSnapshot)
        {
            ClearClashSpoilsState();

            bool grantOpponentKingCards = mode == PvPGameMode.BuildAndClash || (clashWave > 0 && clashWave % 3 == 0);
            if (!grantOpponentKingCards)
                return;

            try
            {
                string snapKingName = activeClashSnapshot?.Kings?.PlayerKing;
                if (!string.IsNullOrEmpty(snapKingName))
                    RecordOpponentKing(snapKingName);

                var oppAffection = ResolveOpponentKingAffection();
                if (oppAffection == null || oppAffection.Scriptable == null)
                {
                    Plugin.Log?.LogWarning(
                        $"[PvPMatch] Could not resolve opponent KingAffection for Clash Y{clashWave} rewards " +
                        $"(OpponentKingName='{OpponentKingName}', Owner={OpponentKingOwner}).");
                    return;
                }

                _clashRewardKingAffection = oppAffection;
                _armOpponentKingClashShop = true;
                _clashRewardHeaderText = $"CLASH SPOILS - {FormatKingShortName(oppAffection).ToUpperInvariant()}";

                // Also align Wave.LastWaveKing / Wave.WaveKing / CurrentWaveProperties.King right before EndWave() -> CompleteWave()
                Wave.LastWaveKing = oppAffection;
                Wave.WaveKing = oppAffection;
                if (Wave.CurrentWaveProperties != null)
                    Wave.CurrentWaveProperties.King = new Il2CppSystem.Nullable<CardOwnership>(oppAffection.Owner);

                Plugin.Log?.LogInfo(
                    $"[PvPMatch] Armed Clash Year {clashWave} Spoils shop -> opponent King '{FormatKingShortName(oppAffection)}' ({oppAffection.Owner}).");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] ArmClashSpoilsShopIfApplicable warning: {ex.Message}");
            }
        }

        public void OnBeforeShopCreateStoreCards(bool isMatchActive, GameplayUI_ShopView shop)
        {
            _overrodeShopKingsThisCall = false;
            if (!isMatchActive || !_armOpponentKingClashShop || _clashRewardKingAffection == null || shop == null)
                return;

            // Never override Treasure Chest or Rainbow shops
            if (shop.m_IsTreasureShop || shop.RainbowTitleStacks > 0)
                return;

            try
            {
                if (!_hasSavedWaveKingsForShop)
                {
                    _savedPrevLastWaveKing = Wave.LastWaveKing;
                    _savedPrevWaveKing = Wave.WaveKing;
                    _savedPrevWavePropsKing = Wave.CurrentWaveProperties != null
                        ? Wave.CurrentWaveProperties.King
                        : new Il2CppSystem.Nullable<CardOwnership>();
                    _hasSavedWaveKingsForShop = true;
                }

                _savedOppKingWasEnabled = _clashRewardKingAffection.IsEnabled;
                _clashRewardKingAffection.IsEnabled = true;

                Wave.LastWaveKing = _clashRewardKingAffection;
                Wave.WaveKing = _clashRewardKingAffection;
                if (Wave.CurrentWaveProperties != null)
                    Wave.CurrentWaveProperties.King = new Il2CppSystem.Nullable<CardOwnership>(_clashRewardKingAffection.Owner);
                _overrodeShopKingsThisCall = true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] OnBeforeShopCreateStoreCards warning: {ex.Message}");
            }
        }

        public void OnAfterShopCreateStoreCards(bool isMatchActive, GameplayUI_ShopView shop)
        {
            if (!_overrodeShopKingsThisCall)
                return;

            _overrodeShopKingsThisCall = false;

            try
            {
                if (_clashRewardKingAffection != null)
                    _clashRewardKingAffection.IsEnabled = _savedOppKingWasEnabled;

                if (isMatchActive && shop != null && !shop.m_IsTreasureShop && shop.RainbowTitleStacks <= 0)
                {
                    ApplyClashSpoilsHeader(shop);

                    var cardDescriptions = new List<string>();
                    if (shop.m_Cards != null)
                    {
                        for (int i = 0; i < shop.m_Cards.Count; i++)
                        {
                            var hc = shop.m_Cards[i];
                            if (hc?.Card != null)
                                cardDescriptions.Add($"{hc.Card.name}({hc.Card.Owner})");
                        }
                    }

                    Plugin.Log?.LogInfo(
                        $"[PvPMatch] Clash Spoils shop rolled {cardDescriptions.Count} card(s) from opponent King " +
                        $"'{FormatKingShortName(_clashRewardKingAffection)}': [{string.Join(", ", cardDescriptions)}]");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] OnAfterShopCreateStoreCards warning: {ex.Message}");
            }
        }

        public void OnShopShown(bool isMatchActive, GameplayUI_ShopView shop)
        {
            if (!isMatchActive || !_armOpponentKingClashShop || shop == null)
                return;

            if (shop.m_IsTreasureShop || shop.RainbowTitleStacks > 0)
                return;

            ApplyClashSpoilsHeader(shop);
        }

        public void OnShopHidden(GameplayUI_ShopView shop)
        {
            try
            {
                if (_savedShopTitleText != null && shop != null && shop.m_Title != null)
                {
                    shop.m_Title.text = _savedShopTitleText;
                    _savedShopTitleText = null;
                }
            }
            catch { }

            if (shop != null && (shop.m_IsTreasureShop || shop.RainbowTitleStacks > 0))
                return;

            if (_hasSavedWaveKingsForShop)
            {
                try
                {
                    if (_savedPrevLastWaveKing != null)
                        Wave.LastWaveKing = _savedPrevLastWaveKing;
                    if (_savedPrevWaveKing != null)
                        Wave.WaveKing = _savedPrevWaveKing;
                    if (Wave.CurrentWaveProperties != null)
                        Wave.CurrentWaveProperties.King = _savedPrevWavePropsKing;
                }
                catch { }
                _hasSavedWaveKingsForShop = false;
                _savedPrevLastWaveKing = null;
                _savedPrevWaveKing = null;
            }

            _armOpponentKingClashShop = false;
            _clashRewardKingAffection = null;
            _clashRewardHeaderText = null;
        }

        private void ApplyClashSpoilsHeader(GameplayUI_ShopView shop)
        {
            try
            {
                if (shop?.m_Title != null && !string.IsNullOrEmpty(_clashRewardHeaderText))
                {
                    if (_savedShopTitleText == null)
                        _savedShopTitleText = shop.m_Title.text;
                    shop.m_Title.text = _clashRewardHeaderText;
                }
            }
            catch { }
        }

        private KingAffection ResolveOpponentKingAffection()
        {
            var data = Wave.Data;
            if (data == null || data.Kings == null) return null;

            if (OpponentKingOwner != default)
            {
                var byOwner = data.GetKing(OpponentKingOwner);
                if (byOwner != null) return byOwner;

                for (int i = 0; i < data.Kings.Length; i++)
                {
                    var ka = data.Kings[i];
                    if (ka != null && ka.Owner == OpponentKingOwner)
                        return ka;
                }
            }

            if (!string.IsNullOrEmpty(OpponentKingName))
            {
                for (int i = 0; i < data.Kings.Length; i++)
                {
                    var ka = data.Kings[i];
                    if (ka == null || ka.Scriptable == null) continue;
                    if (MatchesKingName(ka, OpponentKingName))
                        return ka;
                }
            }

            return null;
        }

        private bool IsEligibleCoreEnemyKing(KingAffection ka)
        {
            if (ka == null || ka.Scriptable == null) return false;

            if (!IsCorePlayableKingOwner(ka.Owner))
                return false;

            string objName = ((UnityEngine.Object)ka.Scriptable).name ?? string.Empty;
            string affName = ka.Name ?? string.Empty;
            if (_disabledKingNames.Contains(objName) || _disabledKingNames.Contains(affName))
                return false;

            try
            {
                var entry = Wave.Options?.Kings?.GetEntry(ka.Owner);
                if (entry != null && !entry.IsEnabledAsEnemyInCurrentBuild())
                    return false;
            }
            catch { }

            return true;
        }

        private static bool IsCorePlayableKingOwner(CardOwnership owner)
        {
            return owner == CardOwnership.KingOfNothing ||
                   owner == CardOwnership.KingOfSpells ||
                   owner == CardOwnership.KingOfBlood ||
                   owner == CardOwnership.KingOfGreed ||
                   owner == CardOwnership.KingOfProgress ||
                   owner == CardOwnership.KingOfStone ||
                   owner == CardOwnership.KingOfNomads ||
                   owner == CardOwnership.KingOfNature ||
                   owner == CardOwnership.KingOfTime;
        }

        private static bool TryResolveKingOwnership(string kingName, out CardOwnership owner)
        {
            owner = default;
            if (string.IsNullOrWhiteSpace(kingName)) return false;

            try
            {
                var kings = Wave.Data?.Kings;
                if (kings != null)
                {
                    for (int i = 0; i < kings.Length; i++)
                    {
                        var ka = kings[i];
                        if (ka != null && MatchesKingName(ka, kingName))
                        {
                            owner = ka.Owner;
                            return true;
                        }
                    }
                }
            }
            catch { }

            int[] candidates = { 1, 2, 4, 8, 16, 32, 64, 128, 256 };
            foreach (int id in candidates)
            {
                try
                {
                    if (MultiplayerManager.TryResolveKing(id, out KingSo resolved) && resolved != null)
                    {
                        if (string.Equals(((UnityEngine.Object)resolved).name, kingName, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(resolved.name, kingName, StringComparison.OrdinalIgnoreCase) ||
                            resolved.Owner.ToString().IndexOf(kingName, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            owner = resolved.Owner;
                            return true;
                        }
                    }
                }
                catch { }
            }

            // Fallback enum name match (e.g., "Blood" -> KingOfBlood)
            foreach (CardOwnership val in Enum.GetValues(typeof(CardOwnership)))
            {
                if (!IsCorePlayableKingOwner(val)) continue;
                if (val.ToString().IndexOf(kingName, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    owner = val;
                    return true;
                }
            }

            return false;
        }

        private static bool MatchesKingName(KingAffection ka, string kingName)
        {
            if (ka == null || string.IsNullOrEmpty(kingName)) return false;
            if (string.Equals(ka.Name, kingName, StringComparison.OrdinalIgnoreCase)) return true;
            if (ka.Scriptable != null)
            {
                if (string.Equals(((UnityEngine.Object)ka.Scriptable).name, kingName, StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(ka.Scriptable.name, kingName, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return ka.Owner.ToString().IndexOf(kingName, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool ContainsKing(Il2CppSystem.Collections.Generic.List<KingAffection> list, CardOwnership owner)
        {
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && list[i].Owner == owner)
                    return true;
            }
            return false;
        }

        private static void RemoveKing(Il2CppSystem.Collections.Generic.List<KingAffection> list, CardOwnership owner)
        {
            if (list == null) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] != null && list[i].Owner == owner)
                    list.RemoveAt(i);
            }
        }

        private static string FormatKingShortName(KingAffection ka)
        {
            if (ka == null) return "Opponent";
            return ka.Owner switch
            {
                CardOwnership.KingOfNothing => "King of Nothing",
                CardOwnership.KingOfSpells => "King of Spells",
                CardOwnership.KingOfBlood => "King of Blood",
                CardOwnership.KingOfGreed => "King of Greed",
                CardOwnership.KingOfProgress => "King of Progress",
                CardOwnership.KingOfStone => "King of Stone",
                CardOwnership.KingOfNomads => "King of Nomads",
                CardOwnership.KingOfNature => "King of Nature",
                CardOwnership.KingOfTime => "King of Time",
                _ => !string.IsNullOrEmpty(ka.Name) ? ka.Name : ka.Owner.ToString()
            };
        }

        private static string DescribeKingList(Il2CppSystem.Collections.Generic.List<KingAffection> list)
        {
            if (list == null || list.Count == 0) return "none";
            var parts = new List<string>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null)
                    parts.Add(FormatKingShortName(list[i]));
            }
            return string.Join(", ", parts);
        }
    }
}
