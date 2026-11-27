using System;
using GameplayInterface;

namespace _9_Kings_Mod.Gameplay
{
    /// <summary>
    /// Enforces the balanced Build-phase PvE defeat penalty: losing a PvE battle between Clashes
    /// trims that wave's 3-card reward shop down to 1 random card and disables rerolls, while
    /// leaving Treasure Chests, Clash shops, and winning PvE waves completely untouched.
    /// </summary>
    internal sealed class PvEShopPenaltyController
    {
        private bool _restrictShopToSingleCardThisWave;
        private bool _activeRestrictedShop;
        private bool _hidShopRerollButton;
        private string _savedShopTitleText;

        public void Reset()
        {
            _restrictShopToSingleCardThisWave = false;
            _activeRestrictedShop = false;
            _hidShopRerollButton = false;
            _savedShopTitleText = null;
        }

        public void ArmSingleCardRestriction()
        {
            _restrictShopToSingleCardThisWave = true;
        }

        public void ClearWaveRestriction()
        {
            _restrictShopToSingleCardThisWave = false;
            _activeRestrictedShop = false;
        }

        public void OnShopCreateStoreCards(bool isMatchActive, GameplayUI_ShopView shop)
        {
            if (!isMatchActive || shop == null) return;

            if (!_restrictShopToSingleCardThisWave || shop.m_IsTreasureShop)
            {
                RestoreShopControlsIfModified(shop);
                return;
            }

            try
            {
                _activeRestrictedShop = true;

                var cards = shop.m_Cards;
                int originalCount = cards != null ? cards.Count : 0;
                string keptCardName = "none";

                if (cards != null && cards.Count > 1)
                {
                    int keepIndex = UnityEngine.Random.Range(0, cards.Count);
                    var keptHandCard = cards[keepIndex];
                    keptCardName = keptHandCard?.Card != null ? keptHandCard.Card.name : $"slot#{keepIndex}";

                    // Remove all other cards cleanly so exactly 1 random card remains & centers immediately
                    for (int i = cards.Count - 1; i >= 0; i--)
                    {
                        if (i == keepIndex) continue;
                        var hc = cards[i];
                        cards.RemoveAt(i);
                        if (hc != null && hc.gameObject != null)
                        {
                            hc.gameObject.SetActive(false);
                            UnityEngine.Object.Destroy(hc.gameObject);
                        }
                    }

                    shop.Update_HolderPosition();
                    shop.UpdateNavigations();
                }

                ApplyRestrictedShopUI(shop);

                Plugin.Log?.LogInfo(
                    $"[PvPMatch] PvE defeat penalty applied: trimmed shop from {originalCount} cards -> 1 random card ('{keptCardName}'), rerolls disabled.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] OnShopCreateStoreCards penalty warning: {ex.Message}");
            }
        }

        public void OnShopShown(bool isMatchActive, GameplayUI_ShopView shop)
        {
            if (!isMatchActive || shop == null) return;

            if (_activeRestrictedShop && !shop.m_IsTreasureShop)
            {
                ApplyRestrictedShopUI(shop);
            }
            else if (!_restrictShopToSingleCardThisWave || shop.m_IsTreasureShop)
            {
                RestoreShopControlsIfModified(shop);
            }
        }

        public bool ShouldBlockShopReroll(bool isMatchActive, GameplayUI_ShopView shop)
        {
            if (!isMatchActive || shop == null || shop.m_IsTreasureShop) return false;
            if (!_activeRestrictedShop && !_restrictShopToSingleCardThisWave) return false;

            Plugin.Log?.LogInfo("[PvPMatch] Blocked shop reroll due to PvE Build defeat penalty.");
            return true;
        }

        public void OnShopHidden(GameplayUI_ShopView shop)
        {
            if (shop != null)
            {
                RestoreShopControlsIfModified(shop);
            }

            if (_activeRestrictedShop)
            {
                _activeRestrictedShop = false;
                _restrictShopToSingleCardThisWave = false;
            }
        }

        private void ApplyRestrictedShopUI(GameplayUI_ShopView shop)
        {
            try
            {
                if (shop.m_RerollButton != null)
                {
                    shop.m_RerollButton.interactable = false;
                    shop.m_RerollButton.gameObject.SetActive(false);
                    _hidShopRerollButton = true;
                }

                if (shop.m_Title != null)
                {
                    if (_savedShopTitleText == null)
                        _savedShopTitleText = shop.m_Title.text;
                    shop.m_Title.text = "PvE DEFEAT - 1 CARD ONLY";
                }
            }
            catch { }
        }

        private void RestoreShopControlsIfModified(GameplayUI_ShopView shop)
        {
            try
            {
                if (_hidShopRerollButton && shop.m_RerollButton != null)
                {
                    shop.m_RerollButton.gameObject.SetActive(true);
                    shop.m_RerollButton.interactable = true;
                    _hidShopRerollButton = false;
                }

                if (_savedShopTitleText != null && shop.m_Title != null)
                {
                    shop.m_Title.text = _savedShopTitleText;
                    _savedShopTitleText = null;
                }
            }
            catch { }
        }
    }
}

