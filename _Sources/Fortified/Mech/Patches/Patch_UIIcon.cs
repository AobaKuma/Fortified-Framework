using HarmonyLib;
using RimWorld;
using System;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using Verse;

namespace Fortified
{

    [HarmonyPatch(typeof(Widgets), nameof(Widgets.ThingIcon), new Type[]
    {
        typeof(Rect),
        typeof(Thing),
        typeof(float),
        typeof(Rot4?),
        typeof(bool),
        typeof(float),
        typeof(bool)
    })]
    public class Patch_ThingIcon
    {
        [HarmonyPrefix]
        public static bool Prefix(Rect rect, Thing thing, float alpha, Rot4? rot, bool stackOfOne, float scale, bool grayscale)
        {
            if (thing is IHumanlikeMech && thing is Pawn pawn)
            {
                float scale2;
                float angle;
                Vector2 iconProportions;
                Color color;
                Material material;
                Texture texture = Widgets.GetIconFor(thing, new Vector2(rect.width, rect.height), rot, stackOfOne, out scale2, out angle, out iconProportions, out color, out material);
                if (texture == null || texture == BaseContent.BadTex)
                {
                    return false;
                }
                GUI.color = color;
                ThingStyleDef styleDef = thing.StyleDef;
                texture = PortraitsCache.Get(pawn, new Vector2(rect.width, rect.height), rot ?? Rot4.East);
                Material mat = material;
                if (grayscale)
                {
                    MaterialRequest materialRequest = default(MaterialRequest);
                    materialRequest.shader = ShaderDatabase.GrayscaleGUI;
                    materialRequest.color = color;
                    MaterialRequest req = materialRequest;
                    req.maskTex = Texture2D.redTexture;
                    mat = MaterialPool.MatFrom(req);
                }
                thingIconWorker.Invoke(null, new object[8] { rect, thing.def, texture, angle, scale2 * scale, rot, mat, alpha });
                GUI.color = Color.white;
                return false;
            }
            return true;
        }

        public static MethodInfo thingIconWorker = AccessTools.Method(typeof(Widgets), "ThingIconWorker", new Type[8] { typeof(Rect), typeof(ThingDef), typeof(Texture), typeof(float), typeof(float), typeof(Rot4?), typeof(Material), typeof(float) }, (Type[])null);
    }
}
