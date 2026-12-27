using HarmonyLib;
using RimWorld;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Verse;

namespace Fortified
{
    public interface IFloatOptionWhitelist
    {
        List<Type> Whitelist { get; }
    }

    [HarmonyPatch(typeof(FloatMenuOptionProvider), nameof(FloatMenuOptionProvider.SelectedPawnValid))]
    public static class Patch_FloatMenuOptionProvider_SelectedPawnValid
    {
        public static bool Prefix(Pawn pawn, FloatMenuContext context, ref bool __result)
        {
            if (pawn is IFloatOptionWhitelist item && item.Whitelist?.Contains(FloatMenuMakerMap.currentProvider.GetType()) == true)
            {
                __result = true;
                return false;
            }
            // 人形機兵能穿可裝填的裝備，原版的裝填選單卻排除所有機械體。徵召與否都能裝填，不必再走原版檢查。
            if (pawn is IHumanlikeMech && FloatMenuMakerMap.currentProvider is FloatMenuOptionProvider_Reload)
            {
                __result = true;
                return false;
            }
            return true;
        }
    }
}
