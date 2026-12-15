using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    // 穿戴中的裝備不能直接選取，由穿戴者提供一個共用按鈕
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    internal static class Patch_Pawn_GetGizmos_EquipmentPaint
    {
        private static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result, Pawn __instance)
        {
            foreach (Gizmo gizmo in __result) yield return gizmo;

            // 選單只對應一名角色，多選時不顯示
            if (__instance.Drafted || Find.Selector.NumSelected != 1) yield break;
            if (!__instance.IsColonistPlayerControlled && !__instance.IsColonyMechPlayerControlled) yield break;
            if (!EquipmentPaint.PaintablesOn(__instance).Any()) yield break;

            yield return new Command_Action
            {
                defaultLabel = "FFF_PaintEquipment".Translate(),
                defaultDesc = "FFF_PaintEquipmentDesc".Translate(),
                icon = ContentFinder<Texture2D>.Get("UI/Toggle"),
                action = () => Open(__instance)
            };
        }

        internal static void Open(Pawn pawn)
        {
            List<FloatMenuOption> options = OptionsFor(pawn);
            if (options.Count == 1) options[0].action();
            else if (options.Count > 1) Find.WindowStack.Add(new FloatMenu(options));
        }

        internal static List<FloatMenuOption> OptionsFor(Pawn pawn)
        {
            var options = new List<FloatMenuOption>();
            foreach (CompPaintable comp in EquipmentPaint.PaintablesOn(pawn).ToList())
            {
                string label = comp.parent.LabelShortCap;
                options.Add(new FloatMenuOption("FFF_ChangePaint".Translate() + ": " + label, () => Find.WindowStack.Add(new Dialog_PaintConfig(comp))));
                if (CompPaintable.hasClipboard)
                    options.Add(new FloatMenuOption("FFF_PastePaintConfig".Translate() + ": " + label, comp.RequestPaintFromClipboard));
                if (comp.activePaintRequest)
                    options.Add(new FloatMenuOption("FFF_CancelPaint".Translate() + ": " + label, comp.CancelPaintRequest));
            }
            return options;
        }
    }
}
