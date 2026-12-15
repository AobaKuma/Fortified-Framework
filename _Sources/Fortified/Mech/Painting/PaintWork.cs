using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Fortified
{
    // 塗裝工作共用的染料計算與取用
    internal static class PaintWork
    {
        private static ThingDef dyeDef;

        public static int DyeCost(Thing thing)
        {
            if (thing is Pawn pawn) return Mathf.CeilToInt(pawn.BodySize * 4f);
            if (thing is Building) return Mathf.FloorToInt(thing.def.size.x * thing.def.size.z * 1.5f);
            return 1;
        }

        public static bool TryFindDye(Pawn pawn, int needed, out Thing dye)
        {
            dye = null;
            dyeDef ??= DefDatabase<ThingDef>.GetNamed("Dye", false);
            if (dyeDef == null) return false;

            dye = GenClosest.ClosestThing_Global_Reachable(
                pawn.Position,
                pawn.Map,
                pawn.Map.listerThings.ThingsOfDef(dyeDef),
                PathEndMode.ClosestTouch,
                TraverseParms.For(pawn),
                9999f,
                t => !t.IsForbidden(pawn) && pawn.CanReserve(t) && t.stackCount >= needed);
            return dye != null;
        }

        public static void ConsumeDye(Pawn pawn, Thing targetDye, int cost)
        {
            Thing carried = pawn.carryTracker.CarriedThing;
            Thing dye = carried != null && carried.def == targetDye?.def ? carried : targetDye;
            if (dye != null) dye.SplitOff(Mathf.Min(cost, dye.stackCount)).Destroy();
        }

        // 塗裝者被叫走時等待會自動結束
        public static void MakeWait(Pawn target, Pawn painter)
        {
            if (target?.jobs != null && !target.Downed)
                target.jobs.StartJob(JobMaker.MakeJob(FFF_JobDefOf.FFF_WaitForPainting, painter), JobCondition.InterruptForced);
        }

        public static void EndWait(Pawn target)
        {
            if (target?.jobs?.curDriver is JobDriver_WaitForPainting) target.jobs.EndCurrentJob(JobCondition.Succeeded);
        }
    }
}
