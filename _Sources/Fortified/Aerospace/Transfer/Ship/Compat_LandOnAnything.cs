using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 相容：Land On Anything（nep.landonanything）在逆重船降落結束時（LandingEnded 的 prefix）呼叫
    /// <c>NepLandOnAnything.Utility.ClearAroundGravship</c>，對底層結構周圍幾格的東西造成傷害來清場。
    /// 逆重船停靠在轉移船旁邊時，這會打掉相鄰的結構樁（800 HP 一次歸零）與對接夾，整個船體網路因此斷開。
    /// 這裡只在它執行期間擋掉對結構樁、對接夾的傷害；其他東西照它原本的清場規則處理。沒裝該模組時不掛補丁。
    /// </summary>
    [HarmonyPatch]
    [HarmonyPatchCategory(FFF_AerospaceFeatures.TransferPatches)]
    public static class Compat_LandOnAnything_ClearAroundGravship
    {
        /// <summary>ClearAroundGravship 會遞迴呼叫自己，所以用深度計數。</summary>
        internal static int depth;

        private static MethodBase target;

        public static bool Prepare()
        {
            Type type = AccessTools.TypeByName("NepLandOnAnything.Utility");
            target = type == null ? null : AccessTools.Method(type, "ClearAroundGravship");
            return target != null;
        }

        public static MethodBase TargetMethod() => target;

        [HarmonyPrefix]
        public static void Prefix()
        {
            depth++;
        }

        [HarmonyFinalizer]
        public static Exception Finalizer(Exception __exception)
        {
            if (depth > 0)
            {
                depth--;
            }
            return __exception;
        }
    }

    /// <summary>配合 <see cref="Compat_LandOnAnything_ClearAroundGravship"/>：清場期間結構樁與對接夾不受傷害。</summary>
    [HarmonyPatch(typeof(Thing), nameof(Thing.TakeDamage))]
    [HarmonyPatchCategory(FFF_AerospaceFeatures.TransferPatches)]
    public static class Compat_LandOnAnything_ProtectTransferStructure
    {
        public static bool Prepare()
        {
            return AccessTools.TypeByName("NepLandOnAnything.Utility") != null;
        }

        [HarmonyPrefix]
        public static bool Prefix(Thing __instance, ref DamageWorker.DamageResult __result)
        {
            if (Compat_LandOnAnything_ClearAroundGravship.depth <= 0 || !(__instance is ThingWithComps twc))
            {
                return true;
            }
            if (twc.GetComp<CompStructuralPile>() == null && twc.GetComp<CompDockingClamp>() == null)
            {
                return true;
            }
            __result = new DamageWorker.DamageResult();
            return false;
        }
    }
}
