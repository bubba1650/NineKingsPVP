using System;
using UnityEngine;

namespace _9_Kings_Mod.UI
{
    /// <summary>
    /// Centralized IMGUI palette, input state, and verified-unstripped drawing primitives
    /// (GUI.DrawTexture, GUI.Label, GUI.color, Texture2D.whiteTexture).
    /// Keeping all visual styling here makes future theme/readability upgrades clean and isolated.
    /// </summary>
    internal sealed class ImGuiTheme
    {
        public readonly Color BgColor = new(0.08f, 0.09f, 0.12f, 0.92f);
        public readonly Color HeaderColor = new(0.14f, 0.17f, 0.24f, 0.98f);
        public readonly Color BorderColor = new(0.42f, 0.52f, 0.70f, 0.90f);
        public readonly Color BtnNormalColor = new(0.18f, 0.24f, 0.34f, 0.95f);
        public readonly Color BtnHoverColor = new(0.28f, 0.38f, 0.54f, 0.98f);
        public readonly Color BtnDangerColor = new(0.42f, 0.16f, 0.16f, 0.95f);
        public readonly Color BtnDangerHoverColor = new(0.58f, 0.22f, 0.22f, 0.98f);
        public readonly Color LogBgColor = new(0.04f, 0.05f, 0.07f, 0.90f);

        public Vector2 MouseGuiPos { get; set; }
        public bool ClickPending { get; set; }
        public Vector2 ClickGuiPos { get; set; }

        public bool DrawButton(Rect rect, string label, bool danger = false)
        {
            bool hovered = RectContains(rect, MouseGuiPos);
            Color fill = danger
                ? (hovered ? BtnDangerHoverColor : BtnDangerColor)
                : (hovered ? BtnHoverColor : BtnNormalColor);

            DrawFilledRectWithBorder(rect, fill, BorderColor);

            // Centered-ish padding for unstripped GUI.Label(Rect, string)
            DrawLabel(new Rect(rect.x + 8f, rect.y + Math.Max(1f, (rect.height - 20f) * 0.5f), rect.width - 16f, 20f), label);

            if (ClickPending && RectContains(rect, ClickGuiPos))
            {
                ClickPending = false;
                return true;
            }

            return false;
        }

        public static bool RectContains(Rect r, Vector2 p) =>
            p.x >= r.x && p.x <= r.x + r.width && p.y >= r.y && p.y <= r.y + r.height;

        public static void DrawLabel(Rect rect, string text)
        {
            Color prev = GUI.color;
            GUI.color = Color.white;
            GUI.Label(rect, text);
            GUI.color = prev;
        }

        public static void DrawFilledRect(Rect rect, Color color)
        {
            Color prev = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = prev;
        }

        public static void DrawFilledRectWithBorder(Rect rect, Color fill, Color border)
        {
            DrawFilledRect(rect, fill);
            DrawFilledRect(new Rect(rect.x, rect.y, rect.width, 1f), border);
            DrawFilledRect(new Rect(rect.x, rect.y + rect.height - 1f, rect.width, 1f), border);
            DrawFilledRect(new Rect(rect.x, rect.y, 1f, rect.height), border);
            DrawFilledRect(new Rect(rect.x + rect.width - 1f, rect.y, 1f, rect.height), border);
        }
    }
}

