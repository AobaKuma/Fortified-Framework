using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 原版逆重船降落過場結束後，船上設成自動展開的臨時橋接到對岸（轉移船走 <see cref="TransferLandingUtility"/>）。
    /// LandingEnded 途中會清掉 map 與 gravship，所以先在 prefix 記下來。
    /// </summary>
    [HarmonyPatch(typeof(WorldComponent_GravshipController), "LandingEnded")]
    [HarmonyPatchCategory(FFF_AerospaceFeatures.TransferPatches)]
    public static class Patch_GravshipLandingEnded
    {
        [HarmonyPrefix]
        public static void Prefix(Gravship ___gravship, out Building_GravEngine __state)
        {
            __state = ___gravship?.Engine;
        }

        [HarmonyPostfix]
        public static void Postfix(Building_GravEngine __state)
        {
            // 降落事故可能毀掉引擎
            if (__state != null && __state.Spawned)
            {
                RetractableBridgeUtility.ExtendAfterLanding(__state.Map, new HashSet<IntVec3>(__state.ValidSubstructure));
            }
        }
    }
}
