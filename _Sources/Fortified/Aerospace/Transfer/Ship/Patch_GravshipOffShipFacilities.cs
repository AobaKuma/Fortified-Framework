using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 原版逆重船起飛時（<c>Gravship.CopyCellContents</c>）會把引擎連到的所有 <see cref="CompGravshipFacility"/> 一起帶走，
    /// 不管它站不站在這艘船的底層結構上。設施只看距離連結（<see cref="CompAffectedByFacilities"/>），
    /// 所以逆重船停在轉移船或另一艘船旁邊時，起飛會把旁邊船上的推進器（含轉移引擎）整個拔走。
    /// 這裡讓起飛只帶走「會生效」的設施：跟 <see cref="CompGravshipFacility.CanBeActive"/> 同一條件，
    /// 站在本船有效底層結構上，或設定為只需鬆散連接且確實相連。
    /// </summary>
    [HarmonyPatch(typeof(Gravship), "CopyCellContents")]
    [HarmonyPatchCategory(FFF_AerospaceFeatures.TransferPatches)]
    public static class Patch_Gravship_SkipOffShipFacilities
    {
        private static readonly AccessTools.FieldRef<Building_GravEngine, bool> ComponentsDirty =
            AccessTools.FieldRefAccess<Building_GravEngine, bool>("gravshipComponentsDirty");

        [HarmonyPrefix]
        public static void Prefix(Gravship __instance, ref bool __state)
        {
            Building_GravEngine engine = __instance.Engine;
            if (engine == null)
            {
                return;
            }
            // 取用一次讓快取重建，再就地剔除船外的設施；Postfix 把快取標回 dirty，之後照原版重建
            List<CompGravshipFacility> comps = engine.GravshipComponents;
            int removed = comps.RemoveAll(c => c?.parent == null || !OnThisShip(engine, c));
            __state = removed > 0;
        }

        [HarmonyPostfix]
        public static void Postfix(Gravship __instance, bool __state)
        {
            if (__state && __instance.Engine != null)
            {
                ComponentsDirty(__instance.Engine) = true;
            }
        }

        private static bool OnThisShip(Building_GravEngine engine, CompGravshipFacility comp)
        {
            Thing t = comp.parent;
            if (!t.Spawned || t.Map != engine.Map)
            {
                return false;
            }
            if (comp.Props.onlyRequiresLooseConnection && engine.LooselyConnectedToGravEngine(t))
            {
                return true;
            }
            return engine.OnValidSubstructure(t);
        }
    }
}
