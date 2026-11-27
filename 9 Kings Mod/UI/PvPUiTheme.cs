using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace _9_Kings_Mod.UI
{
    internal enum PvPButtonVariant
    {
        Primary = 0,
        Secondary = 1,
        Success = 2,
        Danger = 3,
        Gold = 4,
        Ghost = 5
    }

    internal readonly struct PvPUiPalette
    {
        // Surfaces
        public readonly Color PanelBg;
        public readonly Color HeaderBg;
        public readonly Color CardBg;
        public readonly Color InsetBg;
        public readonly Color ScrimBg;

        // Borders & Dividers
        public readonly Color PanelBorder;
        public readonly Color CardBorder;
        public readonly Color Divider;
        public readonly Color GoldAccent;

        // Text
        public readonly Color TextPrimary;
        public readonly Color TextSecondary;
        public readonly Color TextMuted;
        public readonly Color TextGold;
        public readonly Color TextShadow;

        // Semantic Accents
        public readonly Color SuccessFill;
        public readonly Color SuccessBorder;
        public readonly Color DangerFill;
        public readonly Color DangerBorder;
        public readonly Color WarningFill;
        public readonly Color WarningBorder;
        public readonly Color InfoFill;
        public readonly Color InfoBorder;

        // Buttons
        public readonly Color BtnPrimaryFill;
        public readonly Color BtnPrimaryBorder;
        public readonly Color BtnSecondaryFill;
        public readonly Color BtnSecondaryBorder;
        public readonly Color BtnGoldFill;
        public readonly Color BtnGoldBorder;
        public readonly Color BtnGhostFill;
        public readonly Color BtnGhostBorder;

        public PvPUiPalette(
            Color panelBg, Color headerBg, Color cardBg, Color insetBg, Color scrimBg,
            Color panelBorder, Color cardBorder, Color divider, Color goldAccent,
            Color textPrimary, Color textSecondary, Color textMuted, Color textGold, Color textShadow,
            Color successFill, Color successBorder,
            Color dangerFill, Color dangerBorder,
            Color warningFill, Color warningBorder,
            Color infoFill, Color infoBorder,
            Color btnPrimaryFill, Color btnPrimaryBorder,
            Color btnSecondaryFill, Color btnSecondaryBorder,
            Color btnGoldFill, Color btnGoldBorder,
            Color btnGhostFill, Color btnGhostBorder)
        {
            PanelBg = panelBg;
            HeaderBg = headerBg;
            CardBg = cardBg;
            InsetBg = insetBg;
            ScrimBg = scrimBg;
            PanelBorder = panelBorder;
            CardBorder = cardBorder;
            Divider = divider;
            GoldAccent = goldAccent;
            TextPrimary = textPrimary;
            TextSecondary = textSecondary;
            TextMuted = textMuted;
            TextGold = textGold;
            TextShadow = textShadow;
            SuccessFill = successFill;
            SuccessBorder = successBorder;
            DangerFill = dangerFill;
            DangerBorder = dangerBorder;
            WarningFill = warningFill;
            WarningBorder = warningBorder;
            InfoFill = infoFill;
            InfoBorder = infoBorder;
            BtnPrimaryFill = btnPrimaryFill;
            BtnPrimaryBorder = btnPrimaryBorder;
            BtnSecondaryFill = btnSecondaryFill;
            BtnSecondaryBorder = btnSecondaryBorder;
            BtnGoldFill = btnGoldFill;
            BtnGoldBorder = btnGoldBorder;
            BtnGhostFill = btnGhostFill;
            BtnGhostBorder = btnGhostBorder;
        }
    }

    /// <summary>
    /// Royal Obsidian &amp; Gold visual design system for Nine Kings 1v1 PvP native uGUI menus.
    /// Generates crisp pixel-art 9-slice sprites (FilterMode.Point), resolves 9 Kings'
    /// native TauSans TMP font, and sanitizes text to pure ASCII (0 missing-glyph warnings).
    /// </summary>
    internal sealed class PvPUiTheme
    {
        public PvPUiPalette Palette { get; } = BuildRoyalPalette();

        public Sprite PanelFillSprite { get; private set; }
        public Sprite PanelFrameSprite { get; private set; }
        public Sprite CardFillSprite { get; private set; }
        public Sprite CardFrameSprite { get; private set; }
        public Sprite ButtonFillSprite { get; private set; }
        public Sprite ButtonFrameSprite { get; private set; }
        public Sprite BadgeFillSprite { get; private set; }
        public Sprite BadgeFrameSprite { get; private set; }

        public TMP_FontAsset GameFont { get; private set; }

        private readonly List<TextMeshProUGUI> _registeredTexts = new();
        private float _nextFontResolveTime;
        private bool _spritesBuilt;

        public void EnsureResources()
        {
            if (!_spritesBuilt)
            {
                BuildPixelSprites();
                _spritesBuilt = true;
            }

            TryResolveGameFont();
        }

        public void RegisterText(TextMeshProUGUI tmp)
        {
            if (tmp == null) return;
            _registeredTexts.Add(tmp);
            if (GameFont != null)
            {
                tmp.font = GameFont;
            }
        }

        public void TickFontResolution()
        {
            if (GameFont != null) return;
            if (Time.unscaledTime < _nextFontResolveTime) return;
            _nextFontResolveTime = Time.unscaledTime + 0.5f;

            if (TryResolveGameFont() && GameFont != null)
            {
                for (int i = _registeredTexts.Count - 1; i >= 0; i--)
                {
                    var t = _registeredTexts[i];
                    if (t == null)
                    {
                        _registeredTexts.RemoveAt(i);
                        continue;
                    }
                    t.font = GameFont;
                }
            }
        }

        /// <summary>
        /// Replaces non-ASCII punctuation that 9 Kings' TauSans TMP font lacks
        /// so TMP never logs missing-glyph warnings or renders blank squares.
        /// </summary>
        public static string SanitizeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            bool needsClean = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c > 126 && c != '\n' && c != '\r' && c != '\t')
                {
                    needsClean = true;
                    break;
                }
            }
            if (!needsClean) return text;

            return text
                .Replace("\u2014", "-")
                .Replace("\u2013", "-")
                .Replace("\u2192", "->")
                .Replace("\u2190", "<-")
                .Replace("\u2022", "|")
                .Replace("\u25B8", ">")
                .Replace("\u25BE", "v")
                .Replace("\u2665", "HP")
                .Replace("\u2764", "HP")
                .Replace("\u2018", "'")
                .Replace("\u2019", "'")
                .Replace("\u201C", "\"")
                .Replace("\u201D", "\"");
        }

        private bool TryResolveGameFont()
        {
            if (GameFont != null) return true;

            try
            {
                var settings = TMP_Settings.s_Instance;
                if (settings != null && settings.m_defaultFontAsset != null)
                {
                    GameFont = settings.m_defaultFontAsset;
                    Plugin.Log?.LogInfo($"[PvPUI] Resolved native TMP font from TMP_Settings: '{GameFont.name}'");
                    return true;
                }

                var existing = UnityEngine.Object.FindObjectsOfType<TMP_Text>();
                if (existing != null)
                {
                    TMP_FontAsset fallback = null;
                    for (int i = 0; i < existing.Length; i++)
                    {
                        var t = existing[i];
                        if (t == null || t.font == null) continue;
                        string fname = t.font.name ?? string.Empty;
                        if (fname.IndexOf("TauSans", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            GameFont = t.font;
                            Plugin.Log?.LogInfo($"[PvPUI] Resolved native TauSans TMP font from scene: '{GameFont.name}'");
                            return true;
                        }
                        if (fallback == null) fallback = t.font;
                    }

                    if (fallback != null)
                    {
                        GameFont = fallback;
                        Plugin.Log?.LogInfo($"[PvPUI] Resolved fallback TMP font from scene: '{GameFont.name}'");
                        return true;
                    }
                }
            }
            catch
            {
                // Scene may still be initializing
            }

            return false;
        }

        private void BuildPixelSprites()
        {
            PanelFillSprite = CreateChamferedFillSprite(16, 16, cornerCut: 2, border: new Vector4(5, 5, 5, 5));
            PanelFrameSprite = CreateMedievalFrameSprite(16, 16, cornerCut: 2, border: new Vector4(5, 5, 5, 5), doubleTrim: true);

            CardFillSprite = CreateChamferedFillSprite(12, 12, cornerCut: 1, border: new Vector4(4, 4, 4, 4));
            CardFrameSprite = CreateMedievalFrameSprite(12, 12, cornerCut: 1, border: new Vector4(4, 4, 4, 4), doubleTrim: false);

            ButtonFillSprite = CreateButtonFillSprite(12, 12, cornerCut: 1, border: new Vector4(4, 4, 4, 4));
            ButtonFrameSprite = CreateMedievalFrameSprite(12, 12, cornerCut: 1, border: new Vector4(4, 4, 4, 4), doubleTrim: false);

            BadgeFillSprite = CreateChamferedFillSprite(10, 10, cornerCut: 1, border: new Vector4(3, 3, 3, 3));
            BadgeFrameSprite = CreateSimpleOutlineSprite(10, 10, cornerCut: 1, border: new Vector4(3, 3, 3, 3));
        }

        private static Sprite CreateChamferedFillSprite(int w, int h, int cornerCut, Vector4 border)
        {
            var tex = MakePointTexture(w, h);
            Color clear = new(0f, 0f, 0f, 0f);
            Color white = Color.white;

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    tex.SetPixel(x, y, IsCornerCut(x, y, w, h, cornerCut) ? clear : white);
                }
            }

            tex.Apply(false, false);
            return MakeSlicedSprite(tex, border);
        }

        private static Sprite CreateButtonFillSprite(int w, int h, int cornerCut, Vector4 border)
        {
            var tex = MakePointTexture(w, h);
            Color clear = new(0f, 0f, 0f, 0f);
            Color topLip = new(1.00f, 1.00f, 1.00f, 1f);
            Color body = new(0.88f, 0.88f, 0.88f, 1f);
            Color bottomLip = new(0.68f, 0.68f, 0.68f, 1f);

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (IsCornerCut(x, y, w, h, cornerCut))
                    {
                        tex.SetPixel(x, y, clear);
                        continue;
                    }

                    if (y >= h - 3)
                        tex.SetPixel(x, y, topLip);
                    else if (y <= 2)
                        tex.SetPixel(x, y, bottomLip);
                    else
                        tex.SetPixel(x, y, body);
                }
            }

            tex.Apply(false, false);
            return MakeSlicedSprite(tex, border);
        }

        private static Sprite CreateMedievalFrameSprite(int w, int h, int cornerCut, Vector4 border, bool doubleTrim)
        {
            var tex = MakePointTexture(w, h);
            Color clear = new(0f, 0f, 0f, 0f);
            Color darkRim = new(0.08f, 0.07f, 0.09f, 0.96f);
            Color trimBright = new(1.00f, 1.00f, 1.00f, 1.00f);
            Color trimBase = new(0.82f, 0.80f, 0.78f, 0.98f);
            Color innerShadow = new(0.15f, 0.13f, 0.16f, 0.72f);

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (IsCornerCut(x, y, w, h, cornerCut))
                    {
                        tex.SetPixel(x, y, clear);
                        continue;
                    }

                    int distEdge = MinDistToEdge(x, y, w, h);
                    bool isCornerStep = IsCornerCut(x + 1, y, w, h, cornerCut)
                        || IsCornerCut(x - 1, y, w, h, cornerCut)
                        || IsCornerCut(x, y + 1, w, h, cornerCut)
                        || IsCornerCut(x, y - 1, w, h, cornerCut);

                    if (distEdge == 0 || isCornerStep)
                    {
                        tex.SetPixel(x, y, darkRim);
                    }
                    else if (distEdge == 1)
                    {
                        bool lit = (y == h - 2) || (x == 1);
                        tex.SetPixel(x, y, lit ? trimBright : trimBase);
                    }
                    else if (doubleTrim && distEdge == 2)
                    {
                        bool cornerPin = (x == 2 || x == w - 3) && (y == 2 || y == h - 3);
                        tex.SetPixel(x, y, cornerPin ? trimBright : innerShadow);
                    }
                    else if (!doubleTrim && distEdge == 2)
                    {
                        tex.SetPixel(x, y, innerShadow);
                    }
                    else
                    {
                        tex.SetPixel(x, y, clear);
                    }
                }
            }

            tex.Apply(false, false);
            return MakeSlicedSprite(tex, border);
        }

        private static Sprite CreateSimpleOutlineSprite(int w, int h, int cornerCut, Vector4 border)
        {
            var tex = MakePointTexture(w, h);
            Color clear = new(0f, 0f, 0f, 0f);
            Color rim = new(0.95f, 0.95f, 0.95f, 0.96f);

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (IsCornerCut(x, y, w, h, cornerCut))
                    {
                        tex.SetPixel(x, y, clear);
                        continue;
                    }

                    int d = MinDistToEdge(x, y, w, h);
                    bool step = IsCornerCut(x + 1, y, w, h, cornerCut)
                        || IsCornerCut(x - 1, y, w, h, cornerCut)
                        || IsCornerCut(x, y + 1, w, h, cornerCut)
                        || IsCornerCut(x, y - 1, w, h, cornerCut);

                    tex.SetPixel(x, y, (d == 0 || step) ? rim : clear);
                }
            }

            tex.Apply(false, false);
            return MakeSlicedSprite(tex, border);
        }

        private static bool IsCornerCut(int x, int y, int w, int h, int cut)
        {
            if (x < 0 || y < 0 || x >= w || y >= h) return false;
            int dx = Math.Min(x, w - 1 - x);
            int dy = Math.Min(y, h - 1 - y);
            return (dx + dy) < cut;
        }

        private static int MinDistToEdge(int x, int y, int w, int h)
        {
            int dx = Math.Min(x, w - 1 - x);
            int dy = Math.Min(y, h - 1 - y);
            return Math.Min(dx, dy);
        }

        private static Texture2D MakePointTexture(int w, int h)
        {
            return new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
        }

        private static Sprite MakeSlicedSprite(Texture2D tex, Vector4 border)
        {
            var sprite = Sprite.Create(
                tex,
                new Rect(0f, 0f, tex.width, tex.height),
                new Vector2(0.5f, 0.5f),
                100f,
                0u,
                SpriteMeshType.FullRect,
                border);
            sprite.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return sprite;
        }

        private static Color Hex(int rgb, float a = 1f)
        {
            float r = ((rgb >> 16) & 0xFF) / 255f;
            float g = ((rgb >> 8) & 0xFF) / 255f;
            float b = (rgb & 0xFF) / 255f;
            return new Color(r, g, b, a);
        }

        private static PvPUiPalette BuildRoyalPalette()
        {
            return new PvPUiPalette(
                panelBg: Hex(0x14121B, 0.96f),
                headerBg: Hex(0x211C2D, 0.99f),
                cardBg: Hex(0x1C1826, 0.96f),
                insetBg: Hex(0x0E0C13, 0.95f),
                scrimBg: Hex(0x07050B, 0.72f),
                panelBorder: Hex(0xD8B154, 1.00f),
                cardBorder: Hex(0x524566, 0.95f),
                divider: Hex(0x453A57, 0.88f),
                goldAccent: Hex(0xF0CA67, 1.00f),
                textPrimary: Hex(0xF6EFE0, 1.00f),
                textSecondary: Hex(0xC9BFCE, 1.00f),
                textMuted: Hex(0x8E8499, 1.00f),
                textGold: Hex(0xF2CC68, 1.00f),
                textShadow: Hex(0x06040A, 0.92f),
                successFill: Hex(0x1E5434, 0.98f),
                successBorder: Hex(0x52C77D, 1.00f),
                dangerFill: Hex(0x6D1E26, 0.98f),
                dangerBorder: Hex(0xE65C68, 1.00f),
                warningFill: Hex(0x664612, 0.98f),
                warningBorder: Hex(0xF0B948, 1.00f),
                infoFill: Hex(0x24385C, 0.98f),
                infoBorder: Hex(0x6A9CE0, 1.00f),
                btnPrimaryFill: Hex(0x312847, 1.00f),
                btnPrimaryBorder: Hex(0xC9A24B, 1.00f),
                btnSecondaryFill: Hex(0x262133, 1.00f),
                btnSecondaryBorder: Hex(0x6C5D85, 1.00f),
                btnGoldFill: Hex(0x6B4F19, 1.00f),
                btnGoldBorder: Hex(0xF2CC68, 1.00f),
                btnGhostFill: Hex(0x1D1928, 0.92f),
                btnGhostBorder: Hex(0x544869, 0.90f));
        }
    }
}
