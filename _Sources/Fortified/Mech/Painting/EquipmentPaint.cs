using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 武器與服裝的塗裝。圖形在建立時就套用塗裝，由原版的欄位與繪製節點快取保存，繪製時沒有額外成本；
    /// 改色後呼叫 parent.Notify_ColorChanged() 即會重建。
    /// </summary>
    public static class EquipmentPaint
    {
        private static readonly AccessTools.FieldRef<Graphic_RandomRotated, float> maxAngle =
            AccessTools.FieldRefAccess<Graphic_RandomRotated, float>("maxAngle");

        // 暫時當成沒上色的服裝：造型台預覽新的染色，或調色視窗要取得原圖時使用
        internal static readonly HashSet<Apparel> treatAsUnpainted = new HashSet<Apparel>();

        /// <summary>物品目前要套用的方案；null 表示維持原圖。</summary>
        public static PaintScheme SchemeFor(Thing thing)
        {
            CompPaintable comp = thing?.TryGetComp<CompPaintable>();
            if (comp == null) return null;
            if (thing is Apparel apparel)
            {
                // 沒上色的服裝交給原版，保留材料色、染色、意識形態配色與風格顏色
                if (comp.IsDefaultPaint || treatAsUnpainted.Contains(apparel)) return null;
                if (apparel.WornByCorpse) return comp.Scheme.Rotted;
            }
            return comp.Scheme;
        }

        /// <summary>自訂的穿著節點用，原版節點由 TryGetGraphicApparel 的掛鉤處理。雕像維持單色。</summary>
        public static Graphic ResolveWorn(Graphic graphic, Apparel apparel, Pawn pawn) =>
            pawn.Drawer.renderer.StatueColor.HasValue ? graphic : Resolve(graphic, SchemeFor(apparel));

        public static Graphic Resolve(Graphic baseGraphic, PaintScheme scheme)
        {
            Shader shader = FFF_AssetLoader.PaintShader;
            if (baseGraphic == null || scheme == null || shader == null) return baseGraphic;

            // BaseWeapon 與衣物都設了 onGroundRandomRotateAngle，圖形外面多一層沒有路徑的包裝，GraphicDatabase 無法直接建立
            if (baseGraphic is Graphic_RandomRotated rotated)
            {
                Graphic inner = Resolve(rotated.SubGraphic, scheme);
                return ReferenceEquals(inner, rotated.SubGraphic)
                    ? rotated
                    : new Graphic_RandomRotated(inner, maxAngle(rotated)) { data = rotated.data, drawSize = rotated.drawSize };
            }
            if (!HasMask(baseGraphic)) return baseGraphic;

            // 不可接 ApplyPerDirectionProps：單張圖四個方向是同一個材質，迷彩旋轉會互相覆蓋
            return GraphicDatabase.Get(baseGraphic.GetType(), baseGraphic.path, shader, baseGraphic.drawSize,
                Color.white, scheme.key.colorTwo, baseGraphic.data, scheme.WithoutOverlay.shaderParams, baseGraphic.maskPath);
        }

        /// <summary>這名角色身上可以塗裝的裝備。</summary>
        public static IEnumerable<CompPaintable> PaintablesOn(Pawn pawn)
        {
            if (pawn.equipment != null)
            {
                List<ThingWithComps> equipment = pawn.equipment.AllEquipmentListForReading;
                for (int i = 0; i < equipment.Count; i++)
                    if (equipment[i].GetComp<CompPaintable>() is { } comp) yield return comp;
            }
            if (pawn.apparel != null)
            {
                List<Apparel> worn = pawn.apparel.WornApparel;
                for (int i = 0; i < worn.Count; i++)
                    if (worn[i].GetComp<CompPaintable>() is { } comp) yield return comp;
            }
        }

        public static Pawn WearerOf(Thing thing) =>
            (thing.ParentHolder as Pawn_ApparelTracker)?.pawn ?? (thing.ParentHolder as Pawn_EquipmentTracker)?.pawn;

        /// <summary>調色視窗的底圖，未塗裝。服裝優先取穿著圖，因為地上的圖示多半沒有遮罩。</summary>
        public static Graphic PreviewBaseFor(Thing thing)
        {
            if (thing is Apparel apparel && WornBaseFor(apparel) is { } worn) return worn;

            Graphic graphic = thing.StyleDef?.graphicData != null ? thing.StyleDef.Graphic : thing.def.graphicData.Graphic;
            return graphic is Graphic_RandomRotated rotated ? rotated.SubGraphic : graphic;
        }

        private static Graphic WornBaseFor(Apparel apparel)
        {
            BodyTypeDef body = apparel.Wearer?.story?.bodyType;
            if (body == null)
            {
                bool adult = apparel.def.apparel.developmentalStageFilter.Has(DevelopmentalStage.Adult);
                body = (adult ? null : BodyTypeDefOf.Child) ?? BodyTypeDefOf.Male;
            }
            treatAsUnpainted.Add(apparel);
            try
            {
                if (ApparelGraphicRecordGetter.TryGetGraphicApparel(apparel, body, false, out ApparelGraphicRecord rec) && HasMask(rec.graphic)) return rec.graphic;
            }
            finally { treatAsUnpainted.Remove(apparel); }

            if (!apparel.def.apparel.HasDefinedGraphicProperties) return null;
            foreach (PawnRenderNodeProperties props in apparel.def.apparel.RenderNodeProperties)
            {
                if (props.texPath.NullOrEmpty() || props.nodeClass == null) continue;
                if (!typeof(PawnRenderNode_MaskedApparel).IsAssignableFrom(props.nodeClass) && !typeof(PawnRenderNode_ApparelColor).IsAssignableFrom(props.nodeClass)) continue;
                Graphic graphic = GraphicDatabase.Get<Graphic_Multi>(props.texPath, props.shaderTypeDef?.Shader ?? ShaderDatabase.CutoutComplex, Vector2.one, apparel.DrawColor);
                if (HasMask(graphic)) return graphic;
            }
            return null;
        }

        // 沒有遮罩就沒有可塗裝的區域，維持原圖
        internal static bool HasMask(Graphic graphic)
        {
            if (graphic.path.NullOrEmpty()) return false;
            switch (graphic)
            {
                case Graphic_Single _:
                    return TextureExists(graphic.maskPath.NullOrEmpty() ? graphic.path + Graphic_Single.MaskSuffix : graphic.maskPath);
                case Graphic_Multi _:
                    return TextureExists(graphic.maskPath.NullOrEmpty() ? graphic.path + "_southm" : graphic.maskPath + "_south");
                default:
                    return graphic is Graphic_Collection;
            }
        }

        private static bool TextureExists(string path) => ContentFinder<Texture2D>.Get(path, false) != null;
    }

    /// <summary>每幀都要取圖形的地方用：來源圖形或方案改變時才重新解析，所以不需要另外通知失效。</summary>
    public struct PaintedGraphicCache
    {
        private Graphic source;
        private PaintScheme scheme;
        private Graphic result;

        public Graphic Get(Graphic source, PaintScheme scheme)
        {
            if (!ReferenceEquals(source, this.source) || !ReferenceEquals(scheme, this.scheme))
            {
                this.source = source;
                this.scheme = scheme;
                result = EquipmentPaint.Resolve(source, scheme);
            }
            return result;
        }
    }

    // Thing.Graphic 與 Thing.DefaultGraphic 都由這裡取得圖形並存進欄位，所以不在每幀路徑上
    [HarmonyPatch(typeof(GraphicData), nameof(GraphicData.GraphicColoredFor))]
    internal static class Patch_GraphicData_GraphicColoredFor
    {
        private static void Postfix(GraphicData __instance, Thing t, ref Graphic __result)
        {
            if (t?.def == null || t.def.category != ThingCategory.Item) return;
            PaintScheme scheme = EquipmentPaint.SchemeFor(t);
            if (scheme == null) return;
            // 其他元件也會拿自己的 GraphicData 來問，只處理物品本身的圖
            if (!ReferenceEquals(__instance, t.def.graphicData) && !ReferenceEquals(__instance, t.StyleDef?.graphicData)) return;
            Graphic painted = EquipmentPaint.Resolve(__result, scheme);
            // 服裝的地面圖示多半沒有遮罩，改用主色整張染色，與原版染色的做法相同
            if (t is Apparel && ReferenceEquals(painted, __result))
                painted = __result.GetColoredVersion(__result.Shader, scheme.key.colorOne, __result.ColorTwo);
            __result = painted;
        }
    }

    // 穿著圖形不經過 GraphicColoredFor；結果存在繪製節點（或服裝架）裡，改色時由原版重建
    [HarmonyPatch(typeof(ApparelGraphicRecordGetter), nameof(ApparelGraphicRecordGetter.TryGetGraphicApparel))]
    internal static class Patch_ApparelGraphicRecordGetter_TryGetGraphicApparel
    {
        private static void Postfix(Apparel apparel, bool forStatue, ref ApparelGraphicRecord rec, bool __result)
        {
            if (!__result || forStatue) return;
            rec.graphic = EquipmentPaint.Resolve(rec.graphic, EquipmentPaint.SchemeFor(apparel));
        }
    }

    // 塗裝著色器以 uv 取樣遮罩與迷彩，併入靜態圖集後 uv 只剩一小塊且沒有遮罩，塗裝會消失
    [HarmonyPatch(typeof(Graphic), nameof(Graphic.TryGetTextureAtlasReplacementInfo))]
    internal static class Patch_Graphic_TryGetTextureAtlasReplacementInfo
    {
        private static bool Prefix(Material mat, ref Material material, ref Vector2[] uvs, ref Color32 vertexColor, ref bool __result)
        {
            if (mat == null || mat.shader != FFF_AssetLoader.PaintShader) return true;
            material = mat;
            uvs = null;
            vertexColor = new Color32(255, 255, 255, 255);
            __result = false;
            return false;
        }
    }
}
