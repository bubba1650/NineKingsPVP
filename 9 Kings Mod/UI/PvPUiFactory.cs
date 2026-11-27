using System;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace _9_Kings_Mod.UI
{
    /// <summary>
    /// Reusable framed container with independent fill + pixel-art border tinting.
    /// </summary>
    internal sealed class PvPPanelFrame
    {
        public GameObject Root { get; }
        public RectTransform Rect { get; }
        public Image FillImage { get; }
        public Image BorderImage { get; }

        public PvPPanelFrame(GameObject root, RectTransform rect, Image fillImage, Image borderImage)
        {
            Root = root;
            Rect = rect;
            FillImage = fillImage;
            BorderImage = borderImage;
        }

        public void SetColors(Color fill, Color border)
        {
            if (FillImage != null) FillImage.color = fill;
            if (BorderImage != null) BorderImage.color = border;
        }
    }

    /// <summary>
    /// Reusable framed uGUI Button with native hover/press transitions and live theme restyling.
    /// </summary>
    internal sealed class PvPButton
    {
        public GameObject Root { get; }
        public RectTransform Rect { get; }
        public Button Button { get; }
        public Image FillImage { get; }
        public Image BorderImage { get; }
        public TextMeshProUGUI Label { get; }
        public LayoutElement Layout { get; }
        public PvPButtonVariant Variant { get; private set; }

        private string _lastText;

        public PvPButton(
            GameObject root,
            RectTransform rect,
            Button button,
            Image fillImage,
            Image borderImage,
            TextMeshProUGUI label,
            LayoutElement layout,
            PvPButtonVariant variant)
        {
            Root = root;
            Rect = rect;
            Button = button;
            FillImage = fillImage;
            BorderImage = borderImage;
            Label = label;
            Layout = layout;
            Variant = variant;
        }

        public void SetText(string text)
        {
            string clean = PvPUiTheme.SanitizeText(text);
            if (_lastText == clean) return;
            _lastText = clean;
            if (Label != null) Label.text = clean;
        }

        public void SetVisible(bool visible)
        {
            if (Root != null && Root.activeSelf != visible)
                Root.SetActive(visible);
        }

        public void ApplyVariant(PvPUiTheme theme, PvPButtonVariant variant)
        {
            Variant = variant;
            var p = theme.Palette;
            Color fill;
            Color border;
            Color textColor = p.TextPrimary;

            switch (variant)
            {
                case PvPButtonVariant.Success:
                    fill = p.SuccessFill;
                    border = p.SuccessBorder;
                    break;
                case PvPButtonVariant.Danger:
                    fill = p.DangerFill;
                    border = p.DangerBorder;
                    break;
                case PvPButtonVariant.Gold:
                    fill = p.BtnGoldFill;
                    border = p.BtnGoldBorder;
                    textColor = p.TextPrimary;
                    break;
                case PvPButtonVariant.Secondary:
                    fill = p.BtnSecondaryFill;
                    border = p.BtnSecondaryBorder;
                    break;
                case PvPButtonVariant.Ghost:
                    fill = p.BtnGhostFill;
                    border = p.BtnGhostBorder;
                    textColor = p.TextSecondary;
                    break;
                default:
                    fill = p.BtnPrimaryFill;
                    border = p.BtnPrimaryBorder;
                    break;
            }

            if (FillImage != null) FillImage.color = Color.white; // ColorBlock drives FillImage tint
            if (BorderImage != null) BorderImage.color = border;
            if (Label != null) Label.color = textColor;

            if (Button != null)
            {
                var cb = new ColorBlock
                {
                    m_NormalColor = fill,
                    m_HighlightedColor = Brighten(fill, 0.16f),
                    m_PressedColor = Darken(fill, 0.18f),
                    m_SelectedColor = fill,
                    m_DisabledColor = new Color(fill.r * 0.55f, fill.g * 0.55f, fill.b * 0.55f, 0.65f),
                    m_ColorMultiplier = 1f,
                    m_FadeDuration = 0.06f
                };
                Button.colors = cb;
            }
        }

        private static Color Brighten(Color c, float delta) =>
            new(Mathf.Clamp01(c.r + delta), Mathf.Clamp01(c.g + delta), Mathf.Clamp01(c.b + delta), c.a);

        private static Color Darken(Color c, float delta) =>
            new(Mathf.Clamp01(c.r - delta), Mathf.Clamp01(c.g - delta), Mathf.Clamp01(c.b - delta), c.a);
    }

    /// <summary>
    /// Compact pixel-framed status pill (e.g. HOST, CONNECTED, ARMED, 53 ms).
    /// </summary>
    internal sealed class PvPBadge
    {
        public GameObject Root { get; }
        public Image FillImage { get; }
        public Image BorderImage { get; }
        public TextMeshProUGUI Label { get; }

        private string _lastText;

        public PvPBadge(GameObject root, Image fillImage, Image borderImage, TextMeshProUGUI label)
        {
            Root = root;
            FillImage = fillImage;
            BorderImage = borderImage;
            Label = label;
        }

        public void Set(string text, Color fill, Color border, Color textColor)
        {
            string clean = PvPUiTheme.SanitizeText(text);
            if (_lastText != clean && Label != null)
            {
                _lastText = clean;
                Label.text = clean;
            }
            if (FillImage != null) FillImage.color = fill;
            if (BorderImage != null) BorderImage.color = border;
            if (Label != null) Label.color = textColor;
        }

        public void SetVisible(bool visible)
        {
            if (Root != null && Root.activeSelf != visible)
                Root.SetActive(visible);
        }
    }

    /// <summary>
    /// Factory helpers for creating crisp, DPI-scaled uGUI elements using 9 Kings'
    /// native TextMeshPro font and procedural pixel-art 9-slice frames.
    /// </summary>
    internal static class PvPUiFactory
    {
        public static Canvas CreateRootCanvas(string name, int sortingOrder = 5000)
        {
            var go = new GameObject(name);
            UnityEngine.Object.DontDestroyOnLoad(go);

            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = sortingOrder;
            canvas.pixelPerfect = false;

            var scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            go.AddComponent<GraphicRaycaster>();
            return canvas;
        }

        public static RectTransform CreateEmptyRect(Transform parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go.AddComponent<RectTransform>();
        }

        public static PvPPanelFrame CreateFramedPanel(
            Transform parent,
            string name,
            Sprite fillSprite,
            Sprite frameSprite,
            Color fillColor,
            Color borderColor,
            bool blockRaycasts = true)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rect = go.AddComponent<RectTransform>();

            var fill = go.AddComponent<Image>();
            fill.sprite = fillSprite;
            fill.type = Image.Type.Sliced;
            fill.color = fillColor;
            fill.raycastTarget = blockRaycasts;

            Image borderImg = null;
            if (frameSprite != null)
            {
                var borderGo = new GameObject("Frame");
                borderGo.transform.SetParent(go.transform, false);
                var borderRect = borderGo.AddComponent<RectTransform>();
                StretchFull(borderRect);

                // Ensure border ignores parent layout groups if any are added to root
                var le = borderGo.AddComponent<LayoutElement>();
                le.ignoreLayout = true;

                borderImg = borderGo.AddComponent<Image>();
                borderImg.sprite = frameSprite;
                borderImg.type = Image.Type.Sliced;
                borderImg.color = borderColor;
                borderImg.raycastTarget = false;
            }

            return new PvPPanelFrame(go, rect, fill, borderImg);
        }

        public static Image CreateSolidRect(Transform parent, string name, Color color, bool blockRaycasts = false)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<RectTransform>();
            var img = go.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = blockRaycasts;
            return img;
        }

        public static Image CreateDivider(Transform parent, Color color, float height = 2f)
        {
            var img = CreateSolidRect(parent, "Divider", color, blockRaycasts: false);
            var le = img.gameObject.AddComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;
            le.flexibleWidth = 1f;
            return img;
        }

        public static TextMeshProUGUI CreateText(
            Transform parent,
            PvPUiTheme theme,
            string name,
            string text,
            float fontSize,
            Color color,
            TextAlignmentOptions alignment = TextAlignmentOptions.MidlineLeft,
            bool bold = false,
            bool wrap = false,
            bool addShadow = true)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<RectTransform>();

            var tmp = go.AddComponent<TextMeshProUGUI>();
            if (theme.GameFont != null)
                tmp.font = theme.GameFont;
            theme.RegisterText(tmp);

            tmp.text = PvPUiTheme.SanitizeText(text);
            tmp.fontSize = fontSize;
            tmp.color = color;
            tmp.alignment = alignment;
            tmp.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
            tmp.textWrappingMode = wrap ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
            tmp.overflowMode = wrap ? TextOverflowModes.Overflow : TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;
            tmp.richText = false;

            if (addShadow)
            {
                var shadow = go.AddComponent<Shadow>();
                shadow.effectColor = theme.Palette.TextShadow;
                shadow.effectDistance = new Vector2(1.5f, -1.5f);
            }

            return tmp;
        }

        public static PvPButton CreateButton(
            Transform parent,
            PvPUiTheme theme,
            string name,
            string labelText,
            PvPButtonVariant variant,
            Action onClick,
            float fontSize = 18f,
            float height = 38f,
            float preferredWidth = -1f,
            bool flexibleWidth = true)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rect = go.AddComponent<RectTransform>();

            var fill = go.AddComponent<Image>();
            fill.sprite = theme.ButtonFillSprite;
            fill.type = Image.Type.Sliced;
            fill.color = Color.white;
            fill.raycastTarget = true;

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = fill;
            btn.transition = Selectable.Transition.ColorTint;
            // Prevent hijacking 9 Kings' keyboard/gamepad UI navigation
            var nav = new Navigation { mode = Navigation.Mode.None };
            btn.navigation = nav;

            if (onClick != null)
            {
                btn.onClick.AddListener((UnityAction)(() =>
                {
                    try { onClick(); }
                    catch (Exception ex) { Plugin.Log?.LogError($"[PvPUI] Button '{name}' click error: {ex}"); }
                }));
            }

            // Crisp border overlay
            var borderGo = new GameObject("Frame");
            borderGo.transform.SetParent(go.transform, false);
            StretchFull(borderGo.AddComponent<RectTransform>());
            var borderImg = borderGo.AddComponent<Image>();
            borderImg.sprite = theme.ButtonFrameSprite;
            borderImg.type = Image.Type.Sliced;
            borderImg.raycastTarget = false;

            // Label
            var label = CreateText(
                go.transform,
                theme,
                "Label",
                labelText,
                fontSize,
                theme.Palette.TextPrimary,
                TextAlignmentOptions.Center,
                bold: true,
                wrap: false,
                addShadow: true);
            StretchFull(label.rectTransform, left: 10f, right: 10f, top: 2f, bottom: 2f);

            var le = go.AddComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;
            if (preferredWidth > 0f)
            {
                le.minWidth = preferredWidth;
                le.preferredWidth = preferredWidth;
                le.flexibleWidth = 0f;
            }
            else if (flexibleWidth)
            {
                le.flexibleWidth = 1f;
            }

            var wrapped = new PvPButton(go, rect, btn, fill, borderImg, label, le, variant);
            wrapped.ApplyVariant(theme, variant);
            return wrapped;
        }

        public static PvPBadge CreateBadge(
            Transform parent,
            PvPUiTheme theme,
            string name,
            string text,
            float fontSize = 14f,
            float height = 26f,
            float minWidth = 68f)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<RectTransform>();

            var fill = go.AddComponent<Image>();
            fill.sprite = theme.BadgeFillSprite;
            fill.type = Image.Type.Sliced;
            fill.color = theme.Palette.InsetBg;
            fill.raycastTarget = false;

            var borderGo = new GameObject("Frame");
            borderGo.transform.SetParent(go.transform, false);
            StretchFull(borderGo.AddComponent<RectTransform>());
            var borderLe = borderGo.AddComponent<LayoutElement>();
            borderLe.ignoreLayout = true;
            var border = borderGo.AddComponent<Image>();
            border.sprite = theme.BadgeFrameSprite;
            border.type = Image.Type.Sliced;
            border.color = theme.Palette.CardBorder;
            border.raycastTarget = false;

            var hlg = go.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(10, 10, 2, 2);
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;

            var csf = go.AddComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            csf.verticalFit = ContentSizeFitter.FitMode.Unconstrained;

            var le = go.AddComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;
            le.minWidth = minWidth;

            var label = CreateText(
                go.transform,
                theme,
                "Text",
                text,
                fontSize,
                theme.Palette.TextPrimary,
                TextAlignmentOptions.Center,
                bold: true,
                wrap: false,
                addShadow: true);

            return new PvPBadge(go, fill, border, label);
        }

        public static HorizontalLayoutGroup CreateHorizontalRow(
            Transform parent,
            string name,
            float spacing = 8f,
            RectOffset padding = null,
            TextAnchor alignment = TextAnchor.MiddleLeft,
            bool forceExpandWidth = true,
            bool forceExpandHeight = false)
        {
            var rect = CreateEmptyRect(parent, name);
            var hlg = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = spacing;
            if (padding != null) hlg.padding = padding;
            hlg.childAlignment = alignment;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = forceExpandWidth;
            hlg.childForceExpandHeight = forceExpandHeight;
            return hlg;
        }

        public static VerticalLayoutGroup CreateVerticalStack(
            Transform parent,
            string name,
            float spacing = 8f,
            RectOffset padding = null,
            TextAnchor alignment = TextAnchor.UpperLeft,
            bool forceExpandWidth = true,
            bool forceExpandHeight = false)
        {
            var rect = CreateEmptyRect(parent, name);
            var vlg = rect.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = spacing;
            if (padding != null) vlg.padding = padding;
            vlg.childAlignment = alignment;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = forceExpandWidth;
            vlg.childForceExpandHeight = forceExpandHeight;
            return vlg;
        }

        public static void StretchFull(RectTransform rect, float left = 0f, float right = 0f, float top = 0f, float bottom = 0f)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }

        public static void SetTextIfChanged(TextMeshProUGUI tmp, string text)
        {
            if (tmp == null) return;
            string clean = PvPUiTheme.SanitizeText(text);
            if (tmp.text != clean)
                tmp.text = clean;
        }
    }
}

