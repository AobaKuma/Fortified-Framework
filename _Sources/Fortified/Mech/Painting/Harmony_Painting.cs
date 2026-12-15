using HarmonyLib;
using Verse;
using UnityEngine;
using System.Collections.Generic;

namespace Fortified
{
    // 涂装补丁
    [HarmonyPatch]
    public static class Harmony_Painting
    {
        // 属性ID缓存
        public static readonly int OverlayTexID = Shader.PropertyToID("_OverlayTex");
        public static readonly int UseOverlayID = Shader.PropertyToID("_UseOverlay");
        public static readonly int OverlayMultiplyID = Shader.PropertyToID("_OverlayMultiply");
        public static readonly int CamoRotationID = Shader.PropertyToID("_CamoRotation");
        private static readonly int ColorOneID = Shader.PropertyToID("_ColorOne");
        private static readonly int ColorThreeID = Shader.PropertyToID("_ColorThree");
        private static readonly int UseCamoID = Shader.PropertyToID("_UseCamo");
        private static readonly int CamoTexID = Shader.PropertyToID("_CamoTex");

        // 动物部件补丁
        [HarmonyPostfix]
        [HarmonyPatch(typeof(PawnRenderNode_AnimalPart), nameof(PawnRenderNode_AnimalPart.GraphicFor))]
        static void AnimalPartPostfix(Pawn pawn, ref Graphic __result)
        {
            TryApplyPaint(pawn, ref __result);
        }

        // 实体图形补丁
        [HarmonyPostfix]
        [HarmonyPatch(typeof(Thing), "get_Graphic")]
        static void ThingGraphicPostfix(Thing __instance, ref Graphic __result)
        {
            try
            {
                if (__result != null && __instance is Building building && building.def.HasComp(typeof(CompPaintable)))
                {
                    var comp = building.GetComp<CompPaintable>();
                    if (comp != null)
                    {
                        __result = comp.GetPaintedGraphic(__result);
                    }
                }
            }
            catch (System.Exception e) { Log.ErrorOnce($"[Fortified] ThingGraphic涂装补丁异常: {e}", __instance.thingIDNumber ^ 0xBEEF); }
        }



        // 应用涂装
        static void TryApplyPaint(Pawn pawn, ref Graphic result)
        {
            try
            {
                if (result == null || pawn.TryGetComp<CompPaintable>() is not CompPaintable comp) return;

                if (comp.IsBlank) return;
                result = comp.PaintGraphic(result);
            }
            catch (System.Exception e) { Log.ErrorOnce($"[Fortified] 涂装补丁异常: {e}", pawn.thingIDNumber ^ 0xABCD); }
        }

        private static readonly System.Reflection.FieldInfo subGraphicsField = AccessTools.Field(typeof(Graphic_Collection), "subGraphics");

        // 共用材質的每個使用者都必須寫入相同的值，所以 camo 與 overlay 都包含在 PaintKey 內。
        // previewColors 只給 PaintPreview：連顏色一起改寫
        public static void ApplyPerDirectionProps(Graphic graphic, FFF_CamoDef camo, FFF_OverlayDef overlay, PaintKey? previewColors = null, bool rotateCamo = true)
        {
            if (graphic == null) return;

            // 递归处理子集合
            if (graphic is Graphic_Collection collection)
            {
                var subGraphics = (Graphic[])subGraphicsField.GetValue(collection);
                if (subGraphics != null)
                {
                    foreach (var sub in subGraphics)
                    {
                        ApplyPerDirectionProps(sub, camo, overlay, previewColors, rotateCamo);
                    }
                }
                return;
            }
            else if (graphic is Graphic_RandomRotated rotated)
            {
                ApplyPerDirectionProps(rotated.SubGraphic, camo, overlay, previewColors, rotateCamo);
                return;
            }

            for (int i = 0; i < 4; i++)
            {
                var rot = new Rot4(i);
                var mat = graphic.MatAt(rot);
                if (mat == null) continue;
                if (previewColors.HasValue) ApplyPreviewColors(mat, previewColors.Value);

                // 设置叠加层
                if (overlay != null)
                {
                    var tex = overlay.GetTexture(rot);
                    if (tex != null)
                    {
                        mat.SetFloat(UseOverlayID, 1f);
                        mat.SetTexture(OverlayTexID, tex);
                        mat.SetFloat(OverlayMultiplyID, overlay.multiplyBase ? 1f : 0f);
                    }
                    else
                    {
                        mat.SetFloat(UseOverlayID, 0f);
                    }
                }
                else
                {
                    mat.SetFloat(UseOverlayID, 0f);
                }

                // 设置迷彩旋转
                if (camo?.Texture != null)
                {
                    float angle = 0f;
                    if (!rotateCamo) { }
                    else if (rot == Rot4.East) angle = -Mathf.PI / 2f;
                    else if (rot == Rot4.North) angle = Mathf.PI;
                    else if (rot == Rot4.West) angle = Mathf.PI / 2f;
                    mat.SetFloat(CamoRotationID, angle);
                }
            }
        }

        // 結果必須與 ShaderParamBuilder 加 MaterialPool 建立的材質相同
        private static void ApplyPreviewColors(Material mat, PaintKey key)
        {
            mat.SetVector(ColorOneID, (Color)key.colorOne);
            mat.SetVector(ColorThreeID, (Color)key.colorThree);

            Texture2D camoTex = key.camo?.Texture;
            mat.SetFloat(UseCamoID, camoTex != null ? 1f : 0f);
            if (camoTex != null) mat.SetTexture(CamoTexID, camoTex);

            // MaterialPool 只在有遮罩時寫入第二色（亮度也存在這裡）
            if (MaterialPool.TryGetRequestForMat(mat, out MaterialRequest request) && request.maskTex != null)
            {
                mat.SetColor(ShaderPropertyIDs.ColorTwo, key.colorTwo);
            }
        }
    }
}
