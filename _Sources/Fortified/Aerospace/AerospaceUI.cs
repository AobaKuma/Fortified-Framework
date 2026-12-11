using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    // 轉移船介面共用的間距與顏色（2026-11 從 DMSE 的 DMSEUI 複製）。
    // Refactoring UI §1.5, §2.1, §3.6: preserve the game's dark surfaces and font scale.
    internal static class AerospaceUI
    {
        public const float Gap = 8f;
        public const float SectionGap = 16f;
        public const float ButtonHeight = 34f;
        public const float RowHeight = 28f;
        public const float ScrollbarWidth = 16f;
        public static readonly Color Muted = new Color(0.65f, 0.65f, 0.65f);
        public static readonly Color Warning = new Color(1f, 0.85f, 0.35f);
        public static readonly Color Success = new Color(0.55f, 0.9f, 0.55f);
        public static readonly Color Error = ColorLibrary.RedReadable;

        /// <summary>物品圖示，縮到格內：原版圖示會乘上地圖上的繪製尺寸，飛彈與機體的大圖會蓋到鄰列。</summary>
        public static void FittedIcon(Rect rect, Thing thing)
            => Widgets.ThingIcon(rect, thing, scale: 1f / Mathf.Max(1f, GenUI.IconDrawScale(thing.GetInnerIfMinified().def)));

        /// <summary>原版樣式的量條（黑框、置中的數值）。回傳內框。</summary>
        public static Rect Bar(Rect rect, float percent, Texture2D fill, string text)
        {
            Rect inner = Widgets.FillableBar(rect, Mathf.Clamp01(percent), fill, AerocraftTex.BarBackground, doBorder: true);
            TextAnchor anchor = Text.Anchor;
            Text.Anchor = TextAnchor.MiddleCenter;
            Widgets.Label(rect, text);
            Text.Anchor = anchor;
            return inner;
        }

        /// <summary>原版按鈕，圖示與文字一起置中。</summary>
        public static bool IconButton(Rect rect, Texture2D icon, string label)
        {
            const float iconSize = 22f;
            const float gap = 6f;
            bool clicked = Widgets.ButtonText(rect, string.Empty);
            float textWidth = Mathf.Min(Text.CalcSize(label).x + 2f, rect.width - iconSize - gap - 12f);
            float x = rect.center.x - (iconSize + gap + textWidth) / 2f;
            GUI.DrawTexture(new Rect(x, rect.center.y - iconSize / 2f, iconSize, iconSize), icon, ScaleMode.ScaleToFit);
            TextAnchor anchor = Text.Anchor;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(x + iconSize + gap, rect.y, textWidth, rect.height), label.Truncate(textWidth));
            Text.Anchor = anchor;
            return clicked;
        }

        // §3.3: long translated labels/statuses must grow, not collide in a fixed row.
        public static Rect ValueRow(Listing_Standard listing, string label, string value, Color? valueColor = null)
        {
            float width = listing.ColumnWidth;
            float labelWidth = width * 0.6f - Gap;
            float valueWidth = width * 0.4f;
            Rect row = listing.GetRect(Mathf.Max(Text.CalcHeight(label, labelWidth), Text.CalcHeight(value, valueWidth)));
            Color old = GUI.color;
            TextAnchor anchor = Text.Anchor;
            Text.Anchor = TextAnchor.UpperLeft;
            GUI.color = Muted;
            Widgets.Label(new Rect(row.x, row.y, labelWidth, row.height), label);
            GUI.color = valueColor ?? old;
            Text.Anchor = TextAnchor.UpperRight;
            Widgets.Label(new Rect(row.xMax - valueWidth, row.y, valueWidth, row.height), value);
            Text.Anchor = anchor;
            GUI.color = old;
            return row;
        }
    }
}
