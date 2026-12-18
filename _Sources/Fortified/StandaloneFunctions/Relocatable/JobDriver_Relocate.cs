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
        public static JobDef FFF_ReturnTowCart;

        static FFF_RelocateDefOf() { DefOfHelper.EnsureInitializedInCtor(typeof(FFF_RelocateDefOf)); }
    }

    /// <summary>
    /// 搬移一座建築。A = 建築（新的搬移）或中斷處的格子（接手），B = 要用的拖車（無效 = 徒手），C = 站的格子。
    /// 徒手：走到建築 → 拆固定 → 建築交給 <see cref="MapComponent_RelocationTransit"/> → 推到目標旁 → 重新固定、放下。
    /// 用車：先取車拖到建築旁再裝上；放下建築後，同一台車還有別的命令可搬就換掉 A 接著搬（<see cref="TowCartFinder.NextLoad"/>），
    /// 都搬完才把空車停好（<see cref="MapComponent_RelocationTransit.ChooseParking"/>）。
    /// </summary>
    public class JobDriver_Relocate : JobDriver
    {
        protected const int HitchTicks = 30;
        private const int MaxParkTries = 3;

        /// <summary>這份工作是怎麼開始的。接著搬下一單時目標會換，所以要記下來：步驟清單讀檔後必須排得一樣。</summary>
        private enum StartMode { Unset, ByHand, FetchCart, TakeOver }

        private StartMode mode;
        private int waitTotal;
        private int parkTries;

        protected MapComponent_RelocationTransit Transit => Map?.GetComponent<MapComponent_RelocationTransit>();

        /// <summary>這個人正在推的那一筆。</summary>
        public RelocationEntry Entry => Transit?.EntryCarriedBy(pawn);

        private bool UsesCart => TargetB.HasThing;

        private CompRelocatable LoadComp => TargetThingA?.TryGetComp<CompRelocatable>();

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            if (!pawn.Reserve(TargetA, job, 1, -1, null, errorOnFailed)) { return false; }
            return !UsesCart || pawn.Reserve(TargetB, job, 1, -1, null, errorOnFailed);
        }

        /// <summary>要搬的建築現在還能不能搬（命令還在、沒被禁用、沒在作業）。</summary>
        private bool LoadAvailable()
        {
            CompRelocatable comp = LoadComp;
            return comp != null && comp.HasOrder && comp.parent.Spawned && !comp.parent.IsForbidden(pawn) && comp.CanRelocateNow(out _);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            ReleaseOnFinish();
            if (mode == StartMode.Unset) { mode = !TargetA.HasThing ? StartMode.TakeOver : UsesCart ? StartMode.FetchCart : StartMode.ByHand; }
            Toil chooseParking = ChooseParkingToil();

            // 放下時站的格子：目標範圍外圍、走得到、離自己最近的一格。
            Toil deliver = Do(() =>
            {
                RelocationEntry e = Entry;
                if (e == null) { EndJobWith(JobCondition.Incompletable); return; }
                job.SetTarget(TargetIndex.C, StandCellFor(e));
            });

            if (mode == StartMode.TakeOver)
            {
                yield return Toils_Goto.GotoCell(TargetIndex.A, PathEndMode.Touch);
                yield return Do(() =>
                {
                    MapComponent_RelocationTransit t = Transit;
                    RelocationEntry found = null;
                    if (t != null)
                    {
                        foreach (RelocationEntry e in t.Entries)
                        {
                            if (e.Interrupted && !e.EmptyCart && e.lastCell == TargetA.Cell) { found = e; break; }
                        }
                    }
                    if (found == null || !t.Resume(found, pawn)) { EndJobWith(JobCondition.Incompletable); return; }
                    JumpToToil(deliver);
                });
            }
            else if (mode == StartMode.FetchCart)
            {
                // 取車
                Toil goCart = Toils_Goto.GotoThing(TargetIndex.B, PathEndMode.Touch);
                goCart.FailOnDespawnedNullOrForbidden(TargetIndex.B);
                goCart.FailOn(() => !LoadAvailable());
                yield return goCart;
                Toil hitch = WaitToil(() => HitchTicks, TargetIndex.B);
                hitch.FailOnDespawnedNullOrForbidden(TargetIndex.B);
                hitch.FailOn(() => !LoadAvailable());
                yield return hitch;
                yield return Do(() =>
                {
                    if (!Transit.FetchCart(TargetThingB.TryGetComp<CompTowCart>(), pawn, out string reason))
                    {
                        Log.Warning($"[Fortified] {pawn} could not take {TargetThingB}: {reason}");
                        EndJobWith(JobCondition.Incompletable);
                    }
                });
            }
            else
            {
                Toil go = Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);
                go.FailOnDespawnedNullOrForbidden(TargetIndex.A);
                go.FailOn(() => LoadComp?.HasOrder != true);
                yield return go;
                Toil unfix = WaitToil(() => LoadComp?.Props.workTicksPickup ?? 120, TargetIndex.A);
                unfix.FailOnDespawnedNullOrForbidden(TargetIndex.A);
                unfix.FailOn(() => !LoadAvailable());
                yield return unfix;
                yield return Do(() =>
                {
                    if (!Transit.PickUp(TargetThingA, pawn, out string reason))
                    {
                        Log.Warning($"[Fortified] {pawn} could not pick up {TargetThingA} to relocate it: {reason}");
                        EndJobWith(JobCondition.Incompletable);
                    }
                });
            }

            // 拖空車到建築旁、裝上。途中命令取消就看有沒有別的可搬，沒有才去停車。
            Toil nextLoad = null;
            if (mode != StartMode.ByHand)
            {
                Toil approach = Do(() => { if (!LoadAvailable()) { JumpToToil(nextLoad); } });
                nextLoad = Do(() =>
                {
                    RelocationEntry e = Entry;
                    if (e == null || !e.EmptyCart) { return; } // 徒手搬的接手做完了
                    CompRelocatable next = TowCartFinder.NextLoad(pawn, e.building.TryGetComp<CompTowCart>());
                    if (next == null || !pawn.Reserve(next.parent, job, 1, -1, null, false)) { return; }
                    job.SetTarget(TargetIndex.A, next.parent);
                    job.SetTarget(TargetIndex.B, e.building);
                    Transit.FetchNext(e);
                    JumpToToil(approach);
                });
                yield return approach;
                Toil goLoad = GoToLoad();
                goLoad.FailOn(() => Entry == null);
                goLoad.JumpIf(() => !LoadAvailable(), nextLoad);
                yield return goLoad;
                Toil hook = WaitToil(() => WorkTicks(LoadComp?.Props.workTicksPickup ?? 120), TargetIndex.A);
                hook.FailOn(() => Entry == null);
                hook.JumpIf(() => !LoadAvailable(), nextLoad);
                yield return hook;
                yield return Do(() =>
                {
                    if (!Transit.Load(Entry, TargetThingA, out string reason))
                    {
                        Log.Warning($"[Fortified] {pawn} could not load {TargetThingA} onto a tow cart: {reason}");
                        JumpToToil(chooseParking);
                    }
                });
            }

            yield return deliver;
            Toil push = Toils_Goto.GotoCell(TargetIndex.C, PathEndMode.OnCell);
            push.FailOn(() => Entry == null);
            yield return push;
            Toil fix = WaitToil(() => WorkTicks(Entry?.building.TryGetComp<CompRelocatable>()?.Props.workTicksPlace ?? 180), TargetIndex.C);
            fix.FailOn(() => Entry == null);
            yield return fix;
            yield return Do(() =>
            {
                RelocationEntry e = Entry;
                if (e == null) { return; }
                Thing b = e.building;
                IntVec3 want = e.targetCell;
                bool told = e.blocked;
                if (!Transit.Place(e, out IntVec3 at))
                {
                    if (!told) { Messages.Message("FFF.Relocate.NoRoom".Translate(b.LabelShort), new TargetInfo(pawn.Position, Map), MessageTypeDefOf.RejectInput, historical: false); }
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }
                if (at != want)
                {
                    Messages.Message("FFF.Relocate.PlacedNearby".Translate(b.LabelShort), b, MessageTypeDefOf.CautionInput, historical: false);
                }
            });

            if (nextLoad != null) { yield return nextLoad; }
            foreach (Toil t in ParkingToils(chooseParking)) { yield return t; }
        }

        /// <summary>走到建築旁；車接在前緣的，盡量走到正前方，車才不會從別處跳過去。正前方站不了就任一側。</summary>
        private Toil GoToLoad()
        {
            Toil t = new Toil { defaultCompleteMode = ToilCompleteMode.PatherArrival };
            t.initAction = () =>
            {
                Thing load = TargetThingA;
                CompProperties_TowCart cart = Entry?.building?.TryGetComp<CompTowCart>()?.Props;
                if (load != null && load.Spawned && cart != null && (cart.mount == TowCartMount.Tug || cart.draw.carryAtFront))
                {
                    CellRect rect = load.OccupiedRect();
                    IntVec3 c = load.Position;
                    while (rect.Contains(c)) { c += load.Rotation.FacingCell; }
                    if (c.InBounds(Map) && c.Standable(Map) && pawn.CanReach(c, PathEndMode.OnCell, Danger.Deadly)) { pawn.pather.StartPath(c, PathEndMode.OnCell); return; }
                }
                pawn.pather.StartPath(load, PathEndMode.Touch);
            };
            t.FailOnDespawnedOrNull(TargetIndex.A);
            return t;
        }

        /// <summary>工作結束時還在手上的：建築停在原地等人接手，空車就近落地。</summary>
        protected void ReleaseOnFinish()
        {
            AddFinishAction(_ =>
            {
                RelocationEntry e = Entry;
                if (e != null) { Transit.Release(e); }
            });
        }

        protected Toil ChooseParkingToil() => Do(() =>
        {
            RelocationEntry e = Entry;
            // 徒手搬完就結束。
            if (e == null) { EndJobWith(JobCondition.Succeeded); return; }
            Thing spot = Transit.ChooseParking(e, pawn);
            if (!e.targetCell.IsValid) { EndJobWith(JobCondition.Incompletable); return; }
            if (spot != null && !pawn.Reserve(spot, job, 1, -1, null, false)) { EndJobWith(JobCondition.Incompletable); return; }
            job.SetTarget(TargetIndex.C, StandCellFor(e));
        });

        /// <summary>把手上的空車拖去停好。</summary>
        protected IEnumerable<Toil> ParkingToils(Toil chooseParking)
        {
            yield return chooseParking;
            Toil goPark = Toils_Goto.GotoCell(TargetIndex.C, PathEndMode.OnCell);
            goPark.FailOn(() => Entry == null);
            yield return goPark;
            Toil unhitch = WaitToil(() => HitchTicks, TargetIndex.C);
            unhitch.FailOn(() => Entry == null);
            yield return unhitch;
            yield return Do(() =>
            {
                if (Transit.Park(Entry)) { return; }
                // 到了才發現被占：重新找。
                if (++parkTries < MaxParkTries) { JumpToToil(chooseParking); }
                else { EndJobWith(JobCondition.Incompletable); }
            });
        }

        protected static Toil Do(System.Action action) => new Toil { initAction = action, defaultCompleteMode = ToilCompleteMode.Instant };

        /// <summary>站著等，時間在開始時才決定（用車與徒手、每座建築都不同）。</summary>
        protected Toil WaitToil(System.Func<int> ticks, TargetIndex at)
        {
            Toil t = new Toil { defaultCompleteMode = ToilCompleteMode.Delay, handlingFacing = true };
            t.initAction = () =>
            {
                pawn.pather.StopDead();
                waitTotal = System.Math.Max(1, ticks());
                ticksLeftThisToil = waitTotal;
            };
            t.tickAction = () => pawn.rotationTracker.FaceTarget(job.GetTarget(at));
            t.WithProgressBar(at, () => waitTotal <= 0 ? 1f : 1f - (float)ticksLeftThisToil / waitTotal);
            return t;
        }

        private int WorkTicks(int ticks)
        {
            CompProperties_TowCart cart = Entry?.CartThing?.TryGetComp<CompTowCart>()?.Props;
            return cart == null ? ticks : (int)(ticks * cart.workFactor);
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

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref mode, "startMode");
            Scribe_Values.Look(ref waitTotal, "waitTotal");
            Scribe_Values.Look(ref parkTries, "parkTries");
        }

        public override string GetReport()
        {
            RelocationEntry e = Entry;
            if (e?.stage == RigStage.Returning) { return "FFF.TowCart.ReportReturn".Translate(e.building.LabelShort); }
            if (UsesCart && TargetThingA != null && (e?.stage == RigStage.Fetching || (e == null && TargetThingB.Spawned)))
            {
                return "FFF.TowCart.ReportFetch".Translate(TargetThingB.LabelShort, TargetThingA.LabelShort);
            }
            Thing b = e?.building ?? TargetThingA;
            return b != null ? "FFF.Relocate.Report".Translate(b.LabelShort) : base.GetReport();
        }
    }

    /// <summary>把中途被放下的空車（<see cref="CompTowCart.NeedsReturn"/>）送去停好。A = 拖車，C = 站的格子。</summary>
    public class JobDriver_ReturnTowCart : JobDriver_Relocate
    {
        protected override IEnumerable<Toil> MakeNewToils()
        {
            ReleaseOnFinish();
            Toil go = Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);
            go.FailOnDespawnedNullOrForbidden(TargetIndex.A);
            yield return go;
            Toil hitch = WaitToil(() => HitchTicks, TargetIndex.A);
            hitch.FailOnDespawnedNullOrForbidden(TargetIndex.A);
            yield return hitch;
            yield return Do(() =>
            {
                if (!Transit.FetchCart(TargetThingA.TryGetComp<CompTowCart>(), pawn, out _)) { EndJobWith(JobCondition.Incompletable); }
            });
            foreach (Toil t in ParkingToils(ChooseParkingToil())) { yield return t; }
        }

        public override string GetReport() => TargetThingA != null ? "FFF.TowCart.ReportReturn".Translate(TargetThingA.LabelShort).ToString() : base.GetReport();
    }

    /// <summary>送回空車（優先度低於搬移，有命令要用車時先搬）。</summary>
    public class WorkGiver_ReturnTowCart : WorkGiver_Scanner
    {
        public override PathEndMode PathEndMode => PathEndMode.Touch;

        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            MapComponent_RelocationTransit t = pawn.Map?.GetComponent<MapComponent_RelocationTransit>();
            if (t == null) { return true; }
            for (int i = 0; i < t.Carts.Count; i++)
            {
                if (t.Carts[i].NeedsReturn) { return false; }
            }
            return true;
        }

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            // 功能沒啟用時地圖上沒有這個組件；右鍵選單會先呼叫這裡才問 ShouldSkip，不能靠它擋。
            MapComponent_RelocationTransit t = pawn.Map?.GetComponent<MapComponent_RelocationTransit>();
            if (t == null) { yield break; }
            for (int i = 0; i < t.Carts.Count; i++)
            {
                if (t.Carts[i].NeedsReturn) { yield return t.Carts[i].parent; }
            }
        }

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            CompTowCart cart = t.TryGetComp<CompTowCart>();
            return cart != null && pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation) && TowCartFinder.CanReturn(cart, pawn);
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false) => JobMaker.MakeJob(FFF_RelocateDefOf.FFF_ReturnTowCart, t);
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

        /// <summary>這個人現在能不能搬這座建築（不看拖車）。</summary>
        internal static bool CanWorkOn(Pawn pawn, CompRelocatable comp, bool forced = false)
        {
            Thing t = comp.parent;
            return comp.HasOrder && t.Spawned && !t.IsForbidden(pawn) && pawn.CanReserve(t, 1, -1, null, forced)
                && PawnCanPush(pawn, comp) && comp.CanRelocateNow(out _) && pawn.CanReach(t, PathEndMode.Touch, Danger.Deadly);
        }

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            CompRelocatable comp = t.TryGetComp<CompRelocatable>();
            if (comp == null || !CanWorkOn(pawn, comp, forced)) { return false; }
            string wait = TowCartFinder.WaitReason(TowCartFinder.Decide(pawn, comp, out _));
            if (wait != null) { JobFailReason.Is(wait); return false; }
            return true;
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            CompRelocatable comp = t.TryGetComp<CompRelocatable>();
            TowCartDecision decision = TowCartFinder.Decide(pawn, comp, out CompTowCart cart);
            if (TowCartFinder.WaitReason(decision) != null) { return null; }
            return cart != null
                ? JobMaker.MakeJob(FFF_RelocateDefOf.FFF_RelocateBuilding, t, cart.parent)
                : JobMaker.MakeJob(FFF_RelocateDefOf.FFF_RelocateBuilding, t);
        }

        public override Job NonScanJob(Pawn pawn)
        {
            MapComponent_RelocationTransit t = TransitOf(pawn);
            if (t == null) { return null; }
            foreach (RelocationEntry e in t.Entries)
            {
                if (!e.Interrupted || e.EmptyCart || !t.WorthResuming(e) || !PawnCanPush(pawn, e.building.TryGetComp<CompRelocatable>())) { continue; }
                if (!pawn.CanReserve(e.lastCell) || !pawn.CanReach(e.lastCell, PathEndMode.Touch, Danger.Deadly)) { continue; }
                return JobMaker.MakeJob(FFF_RelocateDefOf.FFF_RelocateBuilding, e.lastCell);
            }
            return null;
        }
    }
}
