using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace Fortified
{
    /// <summary>
    /// 掛彈：發射架上的機體掛點有空、發射架指定了要掛的彈種時，殖民者從地上或玩家的儲存彈架取一枚來掛上
    /// （docs/固定翼UAV_出擊回收_實作計畫.md §5.7；每掛點的指定彈種、卸彈工作與地面上的機體留到 P7）。
    /// </summary>
    public class WorkGiver_ArmAerocraft : WorkGiver_Scanner
    {
        public override PathEndMode PathEndMode => PathEndMode.Touch;

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            IReadOnlyList<IMissileRack> racks = MapComponent_MissileRacks.For(pawn.Map)?.Racks;
            if (racks == null) { yield break; }
            for (int i = 0; i < racks.Count; i++)
            {
                if (racks[i].RackThing is Building_AerocraftLauncher l && l.Faction == Faction.OfPlayer && l.WantsArming) { yield return l; }
            }
        }

        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            IReadOnlyList<IMissileRack> racks = MapComponent_MissileRacks.For(pawn.Map)?.Racks;
            if (racks == null) { return true; }
            for (int i = 0; i < racks.Count; i++)
            {
                if (racks[i].RackThing is Building_AerocraftLauncher l && l.Faction == Faction.OfPlayer && l.WantsArming) { return false; }
            }
            return true;
        }

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (!(t is Building_AerocraftLauncher launcher) || !launcher.WantsArming) { return false; }
            if (t.IsForbidden(pawn) || !pawn.CanReserve(t, 1, -1, null, forced)) { return false; }
            if (FindSource(pawn, launcher, forced) == null)
            {
                JobFailReason.Is("FFF.Aerocraft.Arm.NoMissile".Translate());
                return false;
            }
            return true;
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (!(t is Building_AerocraftLauncher launcher)) { return null; }
            Thing source = FindSource(pawn, launcher, forced);
            if (source == null) { return null; }
            Job job = JobMaker.MakeJob(FFF_AerocraftDefOf.FFF_ArmAerocraft, launcher, source);
            job.count = 1;
            return job;
        }

        /// <summary>
        /// 要去拿彈的地方：地上的飛彈本身，或裝著它的玩家儲存彈架。被打擊任務保留的彈不用。
        /// </summary>
        public static Thing FindSource(Pawn pawn, Building_AerocraftLauncher launcher, bool forced = false)
        {
            MapComponent_StrikePlanner planner = pawn.Map.GetComponent<MapComponent_StrikePlanner>();
            Thing best = null;
            float bestDist = float.MaxValue;
            foreach (Thing m in AerocraftHardpoints.AvailableOnMap(pawn.Map))
            {
                if (!launcher.WantsMissile(m) || (planner != null && planner.IsReserved(m))) { continue; }
                Thing at = m.Spawned ? m : (m.ParentHolder as Thing);
                if (at == null || !at.Spawned || at.IsForbidden(pawn)) { continue; }
                float d = (at.Position - pawn.Position).LengthHorizontalSquared;
                if (d >= bestDist) { continue; }
                if (!pawn.CanReserve(at, 1, m.Spawned ? 1 : -1, null, forced)) { continue; }
                if (!pawn.CanReach(at, PathEndMode.Touch, Danger.Deadly)) { continue; }
                best = at;
                bestDist = d;
            }
            return best;
        }
    }

    /// <summary>TargetA = 發射架；TargetB = 地上的飛彈或儲存彈架。取一枚 → 走到發射架 → 掛上第一個相容的空掛點。</summary>
    public class JobDriver_ArmAerocraft : JobDriver
    {
        private const TargetIndex LauncherInd = TargetIndex.A;
        private const TargetIndex SourceInd = TargetIndex.B;
        private const int MountTicks = 120;

        private bool taken;

        private Building_AerocraftLauncher Launcher => job.GetTarget(LauncherInd).Thing as Building_AerocraftLauncher;

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            if (!pawn.Reserve(job.GetTarget(LauncherInd), job, 1, -1, null, errorOnFailed)) { return false; }
            Thing source = job.GetTarget(SourceInd).Thing;
            bool item = source != null && source.def.category == ThingCategory.Item;
            return pawn.Reserve(job.GetTarget(SourceInd), job, 1, item ? 1 : -1, null, errorOnFailed);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref taken, "taken");
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedNullOrForbidden(LauncherInd);
            AddFailCondition(() => !taken && (Launcher == null || !Launcher.WantsArming));

            yield return Toils_Goto.GotoThing(SourceInd, PathEndMode.Touch).FailOnDespawnedNullOrForbidden(SourceInd);
            yield return Toils_General.Wait(30).WithProgressBarToilDelay(SourceInd);

            Toil take = ToilMaker.MakeToil("TakeMissileForHardpoint");
            take.initAction = () =>
            {
                Building_AerocraftLauncher launcher = Launcher;
                Thing source = job.GetTarget(SourceInd).Thing;
                Thing missile = null;
                if (source is IThingHolder holder && !(source.def.category == ThingCategory.Item))
                {
                    foreach (Thing m in holder.GetDirectlyHeldThings())
                    {
                        if (launcher != null && launcher.WantsMissile(m)) { missile = m; break; }
                    }
                    if (missile != null && missile.holdingOwner.TryTransferToContainer(missile, pawn.carryTracker.innerContainer, 1, out Thing carried) > 0 && carried != null)
                    {
                        taken = true;
                        carried.def.soundPickup?.PlayOneShot(new TargetInfo(pawn.Position, pawn.Map));
                    }
                }
                else if (source != null && source.Spawned && launcher != null && launcher.WantsMissile(source))
                {
                    taken = pawn.carryTracker.TryStartCarry(source, 1) > 0;
                }
                if (!taken) { EndJobWith(JobCondition.Incompletable); }
            };
            take.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return take;

            yield return Toils_Goto.GotoThing(LauncherInd, PathEndMode.Touch);
            yield return Toils_General.Wait(MountTicks).WithProgressBarToilDelay(LauncherInd);

            Toil mount = ToilMaker.MakeToil("MountMissileOnHardpoint");
            mount.initAction = () =>
            {
                Thing carried = pawn.carryTracker.CarriedThing;
                Building_AerocraftLauncher launcher = Launcher;
                CompAerocraft comp = launcher?.AirframeComp;
                int slot = carried != null && comp != null ? AerocraftHardpoints.FirstFreeSlotFor(comp, carried) : -1;
                if (slot < 0 || AerocraftHardpoints.Mount(comp, carried, slot, out _) == null)
                {
                    if (carried != null) { pawn.carryTracker.TryDropCarriedThing(pawn.Position, ThingPlaceMode.Near, out _); }
                    return;
                }
                SoundDefOf.Standard_Drop?.PlayOneShot(new TargetInfo(launcher.Position, launcher.Map));
            };
            mount.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return mount;
        }
    }

    [DefOf]
    public static class FFF_AerocraftDefOf
    {
        public static JobDef FFF_ArmAerocraft;

        static FFF_AerocraftDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(FFF_AerocraftDefOf));
    }
}
