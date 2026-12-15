using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    // 讓裝備欄、儲存區與交易等清單的圖示顯示塗裝
    [HarmonyPatch(typeof(Widgets), nameof(Widgets.GetIconFor), new[]
    {
        typeof(Thing), typeof(Vector2), typeof(Rot4?), typeof(bool),
        typeof(float), typeof(float), typeof(Vector2), typeof(Color), typeof(Material)
    }, new[]
    {
        ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal,
        ArgumentType.Out, ArgumentType.Out, ArgumentType.Out, ArgumentType.Out, ArgumentType.Out
    })]
    internal static class Patch_Widgets_GetIconFor
    {
        private const int IconSize = 128;

        // 塗裝著色器在 UI 內不會被捲動區裁切，所以烘焙成貼圖。材質由 MaterialPool 共用且不釋放，數量與它相同
        private static readonly Dictionary<Material, Texture2D> icons = new Dictionary<Material, Texture2D>();

        private static void Postfix(Thing thing, ref Texture __result, ref Color color, ref Material material)
        {
            thing = thing?.GetInnerIfMinified();
            if (thing?.def == null || thing.def.category != ThingCategory.Item || __result == null) return;
            PaintScheme scheme = EquipmentPaint.SchemeFor(thing);
            if (scheme == null) return;
            // 沒上色且另外指定了圖示：指定的圖示就是預設外觀
            if (!thing.def.uiIconPath.NullOrEmpty() && thing.TryGetComp<CompPaintable>().IsDefaultPaint) return;

            Material painted = thing.Graphic?.MatSingleFor(thing);
            if (painted != null && painted.shader == FFF_AssetLoader.PaintShader)
            {
                if (!icons.TryGetValue(painted, out Texture2D icon) || icon == null)
                    icons[painted] = icon = PaintPreview.Bake(painted, IconSize, mipChain: true);
                if (icon == null) return;
                __result = icon;
                color = Color.white;
                material = null;
            }
            else if (thing is Apparel)
            {
                color = scheme.key.colorOne;
            }
        }
    }

    // 染色完成後以新的染色為準，否則塗裝會蓋住它，玩家看不出變化
    [HarmonyPatch(typeof(CompColorable), nameof(CompColorable.Recolor))]
    internal static class Patch_CompColorable_Recolor
    {
        private static void Prefix(CompColorable __instance)
        {
            if (!__instance.DesiredColor.HasValue) return;
            if (__instance.parent.GetComp<CompPaintable>() is { IsItem: true, IsDefaultPaint: false } comp) comp.ClearPaint();
        }
    }

    // 造型台預覽：換了染色的服裝以沒上色的樣子呈現，也就是染色完成後的外觀
    [HarmonyPatch(typeof(PawnRenderer), nameof(PawnRenderer.RenderCache))]
    internal static class Patch_PawnRenderer_RenderCache
    {
        private static void Prefix(IReadOnlyDictionary<Apparel, Color> overrideApparelColor)
        {
            if (overrideApparelColor == null) return;
            foreach (KeyValuePair<Apparel, Color> pair in overrideApparelColor)
            {
                if (pair.Key.GetColorIgnoringTainted() != pair.Value && pair.Key.GetComp<CompPaintable>() != null)
                    EquipmentPaint.treatAsUnpainted.Add(pair.Key);
            }
        }

        private static void Finalizer(IReadOnlyDictionary<Apparel, Color> overrideApparelColor)
        {
            if (overrideApparelColor != null) EquipmentPaint.treatAsUnpainted.Clear();
        }
    }
}
