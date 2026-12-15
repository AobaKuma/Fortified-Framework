using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;
using System.Linq;

namespace Fortified
{
    // 机械体涂装工作分配
    public class WorkGiver_PaintMech : WorkGiver_Scanner
    {
        private static ThingDef[] cachedPaintablePawnDefs = null;

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            if (pawn?.Map?.listerThings is { } listerThings)
            {
                cachedPaintablePawnDefs ??= CompPaintable.GetOwnerThingDefs().Where(thingDef => typeof(Pawn).IsAssignableFrom(thingDef.thingClass)).ToArray();

                return cachedPaintablePawnDefs.SelectMany(listerThings.ThingsOfDef).Where(thing =>
                    thing.Faction.IsPlayer &&
                    (thing.TryGetComp<CompPaintable>()?.activePaintRequest ?? false)
                );
            }
            else
            {
                return Enumerable.Empty<Thing>();
            }
        }

        public override PathEndMode PathEndMode => PathEndMode.Touch;

        // 检查是否有工作
        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (t is not Pawn mech || !mech.Spawned) return false;

            var comp = mech.TryGetComp<CompPaintable>();
            if (comp == null || !comp.activePaintRequest) return false;

            if (!pawn.CanReserve(mech, 1, -1, null, forced)) return false;

            int needed = PaintWork.DyeCost(t);
            if (!PaintWork.TryFindDye(pawn, needed, out _))
            {
                JobFailReason.Is("FFF_NoDye".Translate());
                return false;
            }

            return true;
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (t is not Pawn mech) return null;
            int needed = PaintWork.DyeCost(t);
            if (PaintWork.TryFindDye(pawn, needed, out var dye))
            {
                var job = JobMaker.MakeJob(FFF_JobDefOf.FFF_PaintMech, t, dye);
                job.count = needed;
                return job;
            }
            return null;
        }
    }

    // 建筑涂装工作分配
    public class WorkGiver_PaintBuilding : WorkGiver_Scanner
    {
        private static ThingDef[] cachedPaintableBuildingDefs;

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            if (pawn?.Map?.listerThings is { } listerThings)
            {
                cachedPaintableBuildingDefs ??= CompPaintable.GetOwnerThingDefs().Where(thingDef => typeof(Building).IsAssignableFrom(thingDef.thingClass)).ToArray();

                return cachedPaintableBuildingDefs.SelectMany(listerThings.ThingsOfDef).Where(thing =>
                    thing.Faction.IsPlayer &&
                    (thing.TryGetComp<CompPaintable>()?.activePaintRequest ?? false)
                );
            }
            else
            {
                return Enumerable.Empty<Thing>();
            }
        }

        public override PathEndMode PathEndMode => PathEndMode.Touch;

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (t is not Building building || !building.Spawned) return false;

            var comp = building.TryGetComp<CompPaintable>();
            if (comp == null || !comp.activePaintRequest) return false;

            if (!pawn.CanReserve(building, 1, -1, null, forced)) return false;

            int needed = PaintWork.DyeCost(t);
            if (!PaintWork.TryFindDye(pawn, needed, out _))
            {
                JobFailReason.Is("FFF_NoDye".Translate());
                return false;
            }

            return true;
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (t is not Building building) return null;

            int needed = PaintWork.DyeCost(t);
            if (PaintWork.TryFindDye(pawn, needed, out var dye))
            {
                var job = JobMaker.MakeJob(FFF_JobDefOf.FFF_PaintMech, t, dye);
                job.count = needed;
                return job;
            }
            return null;
        }
    }
}
