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
            return true;
        }
    }
}
