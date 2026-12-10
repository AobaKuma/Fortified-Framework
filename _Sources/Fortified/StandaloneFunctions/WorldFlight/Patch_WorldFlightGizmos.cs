using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Fortified
{
    // 裝備沒有服裝 CompGetWornGizmosExtra 那樣的入口（原版只問主手的 CompEquippable），
    // 所以由這裡替持有者的每件裝備加上飛行指令。
    // 屬於功能 FFF_Feature_WorldFlight（Base_WorldFlight.xml）：沒有模組用到 CompWorldFlight 時這些補丁不掛。
    [HarmonyPatch(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.GetGizmos))]
    [HarmonyPatchCategory(WorldFlightFeature.HarmonyCategory)]
    public static class Patch_WorldFlightEquipmentGizmos
    {
        public static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result, Pawn_EquipmentTracker __instance)
        {
            foreach (Gizmo gizmo in __result)
            {
                yield return gizmo;
            }
            List<ThingWithComps> equipment = __instance.AllEquipmentListForReading;
            for (int i = 0; i < equipment.Count; i++)
            {
                Gizmo flight = equipment[i].GetComp<CompWorldFlight>()?.MapGizmo();
                if (flight != null)
                {
                    yield return flight;
                }
            }
        }
    }

    // 大地圖上，商隊裡有成員穿著或持有 CompWorldFlight 物品時，在商隊上顯示飛行指令。
    [HarmonyPatch(typeof(Caravan), nameof(Caravan.GetGizmos))]
    [HarmonyPatchCategory(WorldFlightFeature.HarmonyCategory)]
    public static class Patch_WorldFlightCaravanGizmos
    {
        private static readonly List<(Pawn pawn, CompWorldFlight comp)> tmpFliers = new List<(Pawn, CompWorldFlight)>();

        public static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result, Caravan __instance)
        {
            foreach (Gizmo gizmo in __result)
            {
                yield return gizmo;
            }
            if (__instance.IsPlayerControlled)
            {
                Gizmo flight = MakeFlightGizmo(__instance);
                if (flight != null)
                {
                    yield return flight;
                }
            }
        }

        private static void AddFlier(Pawn pawn, ThingWithComps item)
        {
            CompWorldFlight comp = item.GetComp<CompWorldFlight>();
            if (comp != null)
            {
                tmpFliers.Add((pawn, comp));
            }
        }

        private static Gizmo MakeFlightGizmo(Caravan caravan)
        {
            tmpFliers.Clear();
            List<Pawn> pawns = caravan.PawnsListForReading;
            for (int i = 0; i < pawns.Count; i++)
            {
                List<Apparel> worn = pawns[i].apparel?.WornApparel;
                if (worn != null)
                {
                    for (int j = 0; j < worn.Count; j++)
                    {
                        AddFlier(pawns[i], worn[j]);
                    }
                }
                List<ThingWithComps> equipment = pawns[i].equipment?.AllEquipmentListForReading;
                if (equipment != null)
                {
                    for (int j = 0; j < equipment.Count; j++)
                    {
                        AddFlier(pawns[i], equipment[j]);
                    }
                }
            }
            try
            {
                if (tmpFliers.Count == 0)
                {
                    return null;
                }
                if (tmpFliers.Count == 1)
                {
                    return tmpFliers[0].comp.MakeCommand(tmpFliers[0].pawn, labelWithPawn: true);
                }
                // 多個飛行者：一個指令，點下去選人；不能飛的人列出原因
                List<FloatMenuOption> options = new List<FloatMenuOption>();
                bool anyCanFly = false;
                foreach ((Pawn pawn, CompWorldFlight comp) in tmpFliers)
                {
                    Command_Action command = comp.MakeCommand(pawn, labelWithPawn: true);
                    if (command.Disabled)
                    {
                        options.Add(new FloatMenuOption($"{pawn.LabelShort}: {command.disabledReason}", null));
                    }
                    else
                    {
                        anyCanFly = true;
                        options.Add(new FloatMenuOption(pawn.LabelShort, command.action));
                    }
                }
                CompWorldFlight first = tmpFliers[0].comp;
                Command_Action menu = new Command_Action
                {
                    defaultLabel = first.Props.commandLabel ?? "FFF.WorldFlight.Label".Translate().ToString(),
                    defaultDesc = "FFF.WorldFlight.ChoosePawnDesc".Translate(),
                    icon = first.Icon,
                    action = delegate
                    {
                        Find.WindowStack.Add(new FloatMenu(options));
                    },
                };
                if (!anyCanFly)
                {
                    menu.Disable("FFF.WorldFlight.NoneCanFly".Translate());
                }
                return menu;
            }
            finally
            {
                tmpFliers.Clear();
            }
        }
    }

    public static class WorldFlightFeature
    {
        public const string DefName = "FFF_Feature_WorldFlight";

        public const string HarmonyCategory = "FFF.WorldFlight";
    }
}
