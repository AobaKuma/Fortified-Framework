using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace Fortified
{
    // 武器與服裝的塗裝工作。穿戴中的裝備以穿戴者為目標
    public class WorkGiver_PaintItem : WorkGiver_Scanner
    {
        private static ThingDef[] paintableItemDefs;

        public override PathEndMode PathEndMode => PathEndMode.Touch;

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            paintableItemDefs ??= CompPaintable.GetOwnerThingDefs().Where(def => def.category == ThingCategory.Item).ToArray();
            if (paintableItemDefs.Length == 0) yield break;

            foreach (ThingDef def in paintableItemDefs)
            {
                List<Thing> things = pawn.Map.listerThings.ThingsOfDef(def);
                for (int i = 0; i < things.Count; i++)
                    if (RequestedItem(things[i]) != null) yield return things[i];
            }

            List<Pawn> pawns = pawn.Map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer);
            for (int i = 0; i < pawns.Count; i++)
                if (RequestedItem(pawns[i]) != null) yield return pawns[i];
        }

        // 物品本身，或角色身上第一件等待塗裝的裝備
        private static Thing RequestedItem(Thing target)
        {
            if (target is Pawn wearer)
            {
                foreach (CompPaintable comp in EquipmentPaint.PaintablesOn(wearer))
                    if (comp.activePaintRequest) return comp.parent;
                return null;
            }
            return target.def.category == ThingCategory.Item && target.TryGetComp<CompPaintable>() is { activePaintRequest: true } ? target : null;
        }

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false) => JobOnThing(pawn, t, forced) != null;

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (!t.Spawned || RequestedItem(t) is not { } item) return null;

            Pawn wearer = t as Pawn;
            if (wearer != null && wearer != pawn && !CanPaintOn(wearer, forced)) return null;
            if (!pawn.CanReserve(t, 1, -1, null, forced)) return null;

            int cost = PaintWork.DyeCost(item);
            if (!PaintWork.TryFindDye(pawn, cost, out Thing dye))
            {
                JobFailReason.Is("FFF_NoDye".Translate());
                return null;
            }
            Job job = JobMaker.MakeJob(FFF_JobDefOf.FFF_PaintItem, item, dye, wearer);
            job.count = cost;
            return job;
        }

        private bool CanPaintOn(Pawn wearer, bool forced)
        {
            if (wearer.Faction != Faction.OfPlayer || wearer.Drafted || wearer.InMentalState) return false;
            if (forced) return true;
            // 能自己處理的人留給他自己做，不打斷手上的工作；也不吵醒睡覺的人
            return wearer.Awake() && !(wearer.workSettings?.WorkIsActive(def.workType) ?? false);
        }
    }
}
