using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace Fortified
{
    [DefOf]
    public static class FFF_RelocateDefOf
    {
        public static JobDef FFF_RelocateBuilding;

        static FFF_RelocateDefOf() { DefOfHelper.EnsureInitializedInCtor(typeof(FFF_RelocateDefOf)); }
    }

    /// <summary>
    /// 推移一座建築。A = 建築（新的推移）或中斷處的格子（接手），B = 目標格，C = 放下時站的格子。
    /// 走到建築 → 拆固定 → 建築交給 <see cref="MapComponent_RelocationTransit"/> → 推到目標旁 → 重新固定、放下。
    /// </summary>
    public class JobDriver_Relocate : JobDriver
    {
        private MapComponent_RelocationTransit Transit => Map?.GetComponent<MapComponent_RelocationTransit>();

        /// <summary>這個人正在推的那一筆。</summary>
        public RelocationEntry Entry => Transit?.EntryCarriedBy(pawn);

        private bool Resuming => !TargetA.HasThing;

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return pawn.Reserve(TargetA, job, 1, -1, null, errorOnFailed);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            AddFinishAction(_ =>
            {
                RelocationEntry e = Entry;
                if (e != null) { Transit.Release(e); }
            });

            if (!Resuming)
            {
                Toil go = Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);
                go.FailOnDespawnedNullOrForbidden(TargetIndex.A);
                go.FailOn(() => TargetThingA.TryGetComp<CompRelocatable>()?.HasOrder != true);
                yield return go;

                CompRelocatable comp = TargetThingA.TryGetComp<CompRelocatable>();
                Toil unfix = Toils_General.Wait(comp?.Props.workTicksPickup ?? 120, TargetIndex.A).WithProgressBarToilDelay(TargetIndex.A);
                unfix.FailOnDespawnedNullOrForbidden(TargetIndex.A);
                unfix.FailOn(() => TargetThingA.TryGetComp<CompRelocatable>()?.HasOrder != true);
                unfix.FailOn(() => !(TargetThingA.TryGetComp<CompRelocatable>()?.CanRelocateNow(out _) ?? false));
                yield return unfix;

                yield return new Toil
                {
                    initAction = () =>
                    {
                        if (!Transit.PickUp(TargetThingA, pawn, out string reason))
                        {
                            Log.Warning($"[Fortified] {pawn} could not pick up {TargetThingA} to relocate it: {reason}");
                            EndJobWith(JobCondition.Incompletable);
                        }
                    },
                    defaultCompleteMode = ToilCompleteMode.Instant,
                };
            }
            else
            {
                yield return Toils_Goto.GotoCell(TargetIndex.A, PathEndMode.Touch);
                yield return new Toil
                {
                    initAction = () =>
                    {
                        MapComponent_RelocationTransit t = Transit;
                        RelocationEntry found = null;
                        if (t != null)
                        {
                            foreach (RelocationEntry e in t.Entries)
                            {
                                if (e.Interrupted && e.lastCell == TargetA.Cell) { found = e; break; }
                            }
                        }
                        if (found == null || !t.Resume(found, pawn)) { EndJobWith(JobCondition.Incompletable); }
                    },
                    defaultCompleteMode = ToilCompleteMode.Instant,
                };
            }

            // 放下時站的格子：目標範圍外圍、走得到、離自己最近的一格。
            yield return new Toil
            {
                initAction = () =>
                {
                    RelocationEntry e = Entry;
                    if (e == null) { EndJobWith(JobCondition.Incompletable); return; }
                    job.SetTarget(TargetIndex.C, StandCellFor(e));
                },
                defaultCompleteMode = ToilCompleteMode.Instant,
            };
            Toil push = Toils_Goto.GotoCell(TargetIndex.C, PathEndMode.OnCell);
            push.FailOn(() => Entry == null);
            yield return push;

            int placeTicks = 180;
            if (TargetA.HasThing) { placeTicks = TargetThingA.TryGetComp<CompRelocatable>()?.Props.workTicksPlace ?? placeTicks; }
            Toil fix = Toils_General.Wait(placeTicks, TargetIndex.C).WithProgressBarToilDelay(TargetIndex.C);
            fix.FailOn(() => Entry == null);
            yield return fix;

            yield return new Toil
            {
                initAction = () =>
                {
                    RelocationEntry e = Entry;
                    if (e == null) { return; }
                    Thing b = e.building;
                    if (!Transit.Place(e, out IntVec3 at))
                    {
                        Messages.Message("FFF.Relocate.NoRoom".Translate(b.LabelShort), new TargetInfo(pawn.Position, Map), MessageTypeDefOf.RejectInput, historical: false);
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }
                    if (at != e.targetCell)
                    {
                        Messages.Message("FFF.Relocate.PlacedNearby".Translate(b.LabelShort), b, MessageTypeDefOf.CautionInput, historical: false);
                    }
                },
                defaultCompleteMode = ToilCompleteMode.Instant,
            };
        }

        private IntVec3 StandCellFor(RelocationEntry e)
        {
            CellRect rect = GenAdj.OccupiedRect(e.targetCell, e.targetRot, e.building.def.size).ExpandedBy(1);
            IntVec3 best = IntVec3.Invalid;
            float bestDist = float.MaxValue;
            foreach (IntVec3 c in rect.EdgeCells)
            {
                if (!c.InBounds(Map) || !c.Standable(Map)) { continue; }
                float d = c.DistanceToSquared(pawn.Position);
                if (d >= bestDist || !pawn.CanReach(c, PathEndMode.OnCell, Danger.Deadly)) { continue; }
                best = c;
                bestDist = d;
            }
            return best.IsValid ? best : e.targetCell;
        }

        public override string GetReport()
        {
            RelocationEntry e = Entry;
            if (e?.building != null) { return "FFF.Relocate.Report".Translate(e.building.LabelShort); }
            return base.GetReport();
        }
    }

    /// <summary>推移工作（搬運類）：找有推移命令的建築，或接手中斷的推移。</summary>
    public class WorkGiver_Relocate : WorkGiver_Scanner
    {
        public override PathEndMode PathEndMode => PathEndMode.Touch;

        private static MapComponent_RelocationTransit TransitOf(Pawn pawn) => pawn.Map?.GetComponent<MapComponent_RelocationTransit>();

        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            MapComponent_RelocationTransit t = TransitOf(pawn);
            return t == null || (t.Orders.Count == 0 && t.Entries.Count == 0);
        }

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            MapComponent_RelocationTransit t = TransitOf(pawn);
            if (t == null) { yield break; }
            for (int i = 0; i < t.Orders.Count; i++)
            {
                if (t.Orders[i].parent.Spawned) { yield return t.Orders[i].parent; }
            }
        }

        private static bool PawnCanPush(Pawn pawn, CompRelocatable comp)
        {
            if (!pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation)) { return false; }
            int need = comp?.Props.minConstructionSkill ?? 0;
            return need <= 0 || (pawn.skills?.GetSkill(SkillDefOf.Construction)?.Level ?? 0) >= need;
        }

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            CompRelocatable comp = t.TryGetComp<CompRelocatable>();
            if (comp == null || !comp.HasOrder || !t.Spawned) { return false; }
            if (t.IsForbidden(pawn) || !pawn.CanReserve(t, 1, -1, null, forced)) { return false; }
            if (!PawnCanPush(pawn, comp) || !comp.CanRelocateNow(out _)) { return false; }
            return pawn.CanReach(t, PathEndMode.Touch, Danger.Deadly);
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            CompRelocatable comp = t.TryGetComp<CompRelocatable>();
            return JobMaker.MakeJob(FFF_RelocateDefOf.FFF_RelocateBuilding, t, comp.TargetCell);
        }

        public override Job NonScanJob(Pawn pawn)
        {
            MapComponent_RelocationTransit t = TransitOf(pawn);
            if (t == null) { return null; }
            foreach (RelocationEntry e in t.Entries)
            {
                if (!e.Interrupted || !PawnCanPush(pawn, e.building.TryGetComp<CompRelocatable>())) { continue; }
                if (!pawn.CanReserve(e.lastCell) || !pawn.CanReach(e.lastCell, PathEndMode.Touch, Danger.Deadly)) { continue; }
                return JobMaker.MakeJob(FFF_RelocateDefOf.FFF_RelocateBuilding, e.lastCell, e.targetCell);
            }
            return null;
        }
    }
}
