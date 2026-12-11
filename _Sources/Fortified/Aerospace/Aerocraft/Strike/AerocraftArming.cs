using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace Fortified
{
    /// <summary>
    /// 整補（docs/固定翼UAV_出擊回收_實作計畫.md §5.7）：整補對象是發射架（架上的機體）或停在地上的飛機建築。
    /// 每個掛點照 <see cref="AerocraftSlotOrder"/> 掛彈、裝砲莢、補彈藥或卸下；發射架上沒有指定的掛點改用發射架的「掛彈」設定。
    /// </summary>
    public static class AerocraftRefit
    {
        private static readonly List<Thing> tmpTargets = new List<Thing>();

        /// <summary>整補對象上的機體資料；不是整補對象為 null。</summary>
        public static CompAerocraft CompOf(Thing target) => target switch
        {
            Building_AerocraftLauncher l => l.AirframeComp,
            Building_Aerocraft a => a.Aerocraft,
            ThingWithComps t when t.GetComp<CompAerocraftLaunchMount>() is CompAerocraftLaunchMount m => m.AirframeComp,
            _ => null,
        };

        /// <summary>機體本身（發射架上的物品或飛機建築）。</summary>
        public static Thing AirframeOf(Thing target) => target switch
        {
            Building_AerocraftLauncher l => l.Airframe,
            Building_Aerocraft => target,
            ThingWithComps t when t.GetComp<CompAerocraftLaunchMount>() is CompAerocraftLaunchMount m => m.Airframe,
            _ => null,
        };

        /// <summary>整補對象是放著物品機體的發射架（專用發射架或兼做發射點的導彈發射架）。</summary>
        public static bool HoldsItemAirframe(Thing target) => AirframeOf(target) is Thing a && a != target;

        /// <summary>地圖上玩家的整補對象。回傳的清單是共用的，呼叫端不要保留。</summary>
        public static List<Thing> TargetsOn(Map map)
        {
            tmpTargets.Clear();
            if (map == null) { return tmpTargets; }
            IReadOnlyList<IMissileRack> racks = MapComponent_MissileRacks.For(map)?.Racks;
            if (racks != null)
            {
                for (int i = 0; i < racks.Count; i++)
                {
                    Thing r = racks[i].RackThing;
                    if (r != null && r.Spawned && r.Faction == Faction.OfPlayer && (r is Building_AerocraftLauncher || r.TryGetComp<CompAerocraftLaunchMount>() != null) && CompOf(r) != null) { tmpTargets.Add(r); }
                }
            }
            foreach (Building_Aerocraft a in map.listerBuildings.AllBuildingsColonistOfClass<Building_Aerocraft>())
            {
                if (a.Spawned && a.Aerocraft != null) { tmpTargets.Add(a); }
            }
            return tmpTargets;
        }

        /// <summary>掛點實際依循的指定：機體上的指定，沒有時發射架的「掛彈」設定（只用於飛彈掛點）；都沒有為 null。</summary>
        public static AerocraftSlotOrder OrderFor(Thing target, CompAerocraft comp, int slot)
        {
            AerocraftSlotOrder own = comp?.State.OrderAt(slot);
            if (own != null) { return own; }
            return target is Building_AerocraftLauncher l ? l.FallbackOrder(comp, slot) : null;
        }

        public static bool MissileSlot(CompAerocraft comp, int slot) => AerocraftHardpoints.SpecFor(comp?.Ext, slot) is AerocraftHardpointSpec spec && !spec.sizeClasses.NullOrEmpty();

        /// <summary>這個掛點要不要這枚飛彈（掛點空著、指定相符、掛得上）。</summary>
        public static bool SlotWantsMissile(Thing target, CompAerocraft comp, int slot, Thing missile)
        {
            if (comp?.Ext == null || missile == null || !comp.Ext.HardpointsUnlocked || !AerocraftHardpoints.IsUsableFromAir(missile)) { return false; }
            AerocraftSlotOrder order = OrderFor(target, comp, slot);
            if (order == null) { return false; }
            switch (order.kind)
            {
                // 「任何相容」只掛對地彈；攔截彈要指定彈種。
                case AerocraftSlotOrderKind.AnyStrike: if (!MissileRoleExtension.CanStrike(missile)) { return false; } break;
                case AerocraftSlotOrderKind.Missile: if (AerocraftHardpoints.GroupKey(missile) != order.groupKey) { return false; } break;
                default: return false;
            }
            return AerocraftHardpoints.CanMount(comp, missile, slot, out _);
        }

        public static int SlotForMissile(Thing target, CompAerocraft comp, Thing missile)
        {
            int slots = comp?.Ext?.HardpointCount ?? 0;
            for (int i = 0; i < slots; i++)
            {
                if (SlotWantsMissile(target, comp, i, missile)) { return i; }
            }
            return -1;
        }

        /// <summary>有沒有空著、指定要掛飛彈的掛點。</summary>
        public static bool WantsMissiles(Thing target, CompAerocraft comp)
        {
            if (comp?.Ext == null || !comp.Ext.HardpointsUnlocked) { return false; }
            int slots = comp.Ext.HardpointCount;
            for (int i = 0; i < slots; i++)
            {
                if (!MissileSlot(comp, i) || AerocraftHardpoints.StoreAt(comp, i) != null || AerocraftHardpoints.PodAt(comp, i) != null) { continue; }
                AerocraftSlotOrder o = OrderFor(target, comp, i);
                if (o != null && (o.kind == AerocraftSlotOrderKind.AnyStrike || o.kind == AerocraftSlotOrderKind.Missile)) { return true; }
            }
            return false;
        }

        /// <summary>
        /// 指定要裝砲莢、還空著的掛點。<paramref name="itemless"/> 時只找不需要物品的砲莢；否則 <paramref name="itemDef"/> 不為 null 時只找要這種砲莢物品的。沒有為 -1。
        /// </summary>
        public static int SlotWantingPod(Thing target, CompAerocraft comp, ThingDef itemDef, bool itemless, out AerocraftWeaponPodDef pod)
        {
            pod = null;
            int slots = comp?.Ext?.HardpointCount ?? 0;
            for (int i = 0; i < slots; i++)
            {
                AerocraftSlotOrder o = comp.State.OrderAt(i);
                if (o?.kind != AerocraftSlotOrderKind.Pod || o.pod == null) { continue; }
                if (itemless ? o.pod.itemDef != null : (itemDef != null && o.pod.itemDef != itemDef)) { continue; }
                if (!AerocraftHardpoints.CanMountPod(comp, o.pod, i, out _)) { continue; }
                pod = o.pod;
                return i;
            }
            return -1;
        }

        /// <summary>還沒補滿、要彈藥物品的砲莢（與指定不符、等著卸下的除外）；<paramref name="ammoDef"/> 不為 null 時只找用這種彈藥的。</summary>
        public static AerocraftHardpoint PodWantingAmmo(Thing target, CompAerocraft comp, ThingDef ammoDef = null)
        {
            foreach (AerocraftHardpoint h in AerocraftHardpoints.Pods(comp))
            {
                if (AerocraftHardpoints.AmmoNeeded(h) <= 0 || (ammoDef != null && h.pod.ammoDef != ammoDef)) { continue; }
                if (Mismatched(comp, h.slot)) { continue; }
                return h;
            }
            return null;
        }

        /// <summary>掛點上的東西與機體上的指定不符（發射架的設定不會讓殖民者卸彈）。</summary>
        public static bool Mismatched(CompAerocraft comp, int slot)
        {
            AerocraftSlotOrder o = comp?.State.OrderAt(slot);
            if (o == null) { return false; }
            Thing missile = AerocraftHardpoints.StoreAt(comp, slot);
            AerocraftHardpoint pod = AerocraftHardpoints.PodAt(comp, slot);
            if (missile == null && pod == null) { return false; }
            switch (o.kind)
            {
                case AerocraftSlotOrderKind.Empty: return true;
                case AerocraftSlotOrderKind.AnyStrike: return pod != null || !MissileRoleExtension.CanStrike(missile);
                case AerocraftSlotOrderKind.Missile: return pod != null || AerocraftHardpoints.GroupKey(missile) != o.groupKey;
                case AerocraftSlotOrderKind.Pod: return missile != null || pod.pod != o.pod;
                default: return false;
            }
        }

        public static bool NeedsUnload(CompAerocraft comp)
        {
            int slots = comp?.Ext?.HardpointCount ?? 0;
            for (int i = 0; i < slots; i++)
            {
                if (Mismatched(comp, i)) { return true; }
            }
            return false;
        }

        /// <summary>有沒有掛彈、裝砲莢或補彈藥的事要做（不看材料在不在）。</summary>
        public static bool WantsLoading(Thing target, CompAerocraft comp)
            => WantsMissiles(target, comp) || SlotWantingPod(target, comp, null, false, out _) >= 0 || PodWantingAmmo(target, comp) != null;

        /// <summary>
        /// 把掛點上與指定不符的東西卸到 <paramref name="cell"/> 附近（飛彈還原成物品、砲莢還原成物品＋剩餘彈藥）。回傳卸下的掛點數。
        /// </summary>
        public static int UnloadMismatched(CompAerocraft comp, IntVec3 cell, Map map)
        {
            int n = 0;
            int slots = comp?.Ext?.HardpointCount ?? 0;
            for (int i = 0; i < slots; i++)
            {
                if (!Mismatched(comp, i)) { continue; }
                if (AerocraftHardpoints.PodAt(comp, i) != null)
                {
                    Thing item = AerocraftHardpoints.TakePod(comp, i, out Thing ammo);
                    if (item != null) { GenPlace.TryPlaceThing(item, cell, map, ThingPlaceMode.Near); }
                    if (ammo != null) { GenPlace.TryPlaceThing(ammo, cell, map, ThingPlaceMode.Near); }
                }
                else if (AerocraftHardpoints.Unmount(comp, i) is Thing t)
                {
                    GenPlace.TryPlaceThing(t, cell, map, ThingPlaceMode.Near);
                }
                n++;
            }
            return n;
        }

        /// <summary>把地面油槽（原版 <see cref="CompRefuelable"/>）的油轉進機體油箱。回傳轉了多少。</summary>
        public static float TransferFuel(CompRefuelable port, CompAerocraft comp)
        {
            // 機體自己的燃料元件就是油箱，不用轉。
            if (port == null || comp == null || port.Fuel <= 0f || port == comp.FuelComp) { return 0f; }
            float room = comp.Tank.Capacity - comp.Tank.Fuel;
            if (room <= 0.01f) { return 0f; }
            float moved = Mathf.Min(room, port.Fuel);
            port.ConsumeFuel(moved);
            comp.Tank.Refuel(moved);
            return moved;
        }

        /// <summary>要去拿彈的地方：地上的飛彈本身，或裝著它的玩家儲存彈架。被打擊任務保留的彈不用。</summary>
        public static Thing FindMissileSource(Pawn pawn, Thing target, CompAerocraft comp, bool forced = false)
        {
            MapComponent_StrikePlanner planner = pawn.Map.GetComponent<MapComponent_StrikePlanner>();
            Thing best = null;
            float bestDist = float.MaxValue;
            foreach (Thing m in AerocraftHardpoints.AvailableOnMap(pawn.Map))
            {
                if (SlotForMissile(target, comp, m) < 0 || !StrikeSorties.MayArmWith(comp, m)) { continue; }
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

        /// <summary>同一堆材料最多幾個小人同時預約。</summary>
        public const int MaxItemPawns = 10;

        /// <summary>
        /// 替這個砲莢湊彈藥：由近到遠從多堆取，總量是小人一次拿得動的整數趟。連一趟都湊不齊時回傳 false（不派工，免得拿去又放下）。
        /// </summary>
        public static bool TryGatherAmmo(Pawn pawn, AerocraftHardpoint h, List<Thing> sources, List<int> counts)
        {
            sources.Clear();
            counts.Clear();
            ThingDef def = h.pod.ammoDef;
            int per = h.pod.ammoPerPass;
            int want = Mathf.Min(AerocraftHardpoints.AmmoNeeded(h), pawn.carryTracker.MaxStackSpaceEver(def));
            want -= want % per;
            if (want <= 0) { return false; }
            int total = 0;
            foreach (Thing t in pawn.Map.listerThings.ThingsOfDef(def).OrderBy(t => t.Position.DistanceToSquared(pawn.Position)))
            {
                if (!t.Spawned || t.IsForbidden(pawn)) { continue; }
                int n = Mathf.Min(want - total, pawn.Map.reservationManager.CanReserveStack(pawn, t, MaxItemPawns));
                if (n <= 0 || !pawn.CanReach(t, PathEndMode.ClosestTouch, Danger.Deadly)) { continue; }
                sources.Add(t);
                counts.Add(n);
                total += n;
                if (total >= want) { break; }
            }
            if (total < per) { return false; }
            // 不滿一趟的零頭不拿。
            int excess = total % per;
            while (excess > 0)
            {
                int last = counts.Count - 1;
                int cut = Mathf.Min(excess, counts[last]);
                counts[last] -= cut;
                excess -= cut;
                if (counts[last] == 0) { counts.RemoveAt(last); sources.RemoveAt(last); }
            }
            return true;
        }

        /// <summary>最近的、至少有 <paramref name="minCount"/> 個的一堆 <paramref name="def"/>（地上，沒有禁用，可以預約）。</summary>
        public static Thing FindItem(Pawn pawn, ThingDef def, bool forced = false, int minCount = 1)
        {
            if (def == null) { return null; }
            return GenClosest.ClosestThingReachable(pawn.Position, pawn.Map, ThingRequest.ForDef(def), PathEndMode.ClosestTouch, TraverseParms.For(pawn), 9999f,
                t => t.stackCount >= minCount && !t.IsForbidden(pawn) && pawn.CanReserve(t, MaxItemPawns, minCount, null, forced));
        }

        /// <summary>飛機整架停在機庫停機坪上（大修的地點）。</summary>
        public static bool OnHangarPad(Building_Aerocraft plane)
        {
            if (plane == null || !plane.Spawned) { return false; }
            CellRect rect = plane.OccupiedRect();
            foreach (Thing t in plane.Position.GetThingList(plane.Map))
            {
                if (t is Building_AerocraftHangarPad pad && pad.OccupiedRect().Contains(rect.Min) && pad.OccupiedRect().Contains(rect.Max)) { return true; }
            }
            return false;
        }

        /// <summary>這裡能不能大修（發射架上，或飛機在機庫停機坪上）。</summary>
        public static bool CanOverhaulHere(Thing target, out string reason)
        {
            reason = null;
            if (target is Building_Aerocraft plane && !OnHangarPad(plane)) { reason = "FFF.Aerocraft.Refit.OverhaulNeedsHangar".Translate(); return false; }
            return true;
        }

        public static bool CanOverhaul(CompAerocraft comp) => comp?.Ext?.overhaulMaterial != null && comp.Ext.overhaulCount > 0;

        /// <summary>修好這架物品機體要用的材料數（缺的耐久 × 每點用量 × (1＋磨損)）。</summary>
        public static int RepairCost(Thing airframe, CompAerocraft comp)
        {
            if (airframe == null || comp?.Ext == null || !airframe.def.useHitPoints) { return 0; }
            int missing = airframe.MaxHitPoints - airframe.HitPoints;
            return missing <= 0 ? 0 : Mathf.Max(1, Mathf.CeilToInt(missing * comp.Ext.repairCostPerHP * (1f + comp.State.wear)));
        }

        /// <summary>「大修」切換指令（發射架與飛機建築都用）；不能大修或沒有磨損時為 null。</summary>
        public static Gizmo OverhaulCommand(Thing target, CompAerocraft comp)
        {
            if (!CanOverhaul(comp) || (comp.State.wear <= 0f && !comp.State.overhaulRequested)) { return null; }
            Command_Toggle t = new Command_Toggle
            {
                defaultLabel = "FFF.Aerocraft.Refit.Overhaul".Translate(),
                defaultDesc = "FFF.Aerocraft.Refit.OverhaulDesc".Translate(comp.State.wear.ToStringPercent(), comp.Ext.overhaulCount, comp.Ext.overhaulMaterial.label),
                icon = AerocraftTex.SupplyRepair,
                isActive = () => comp.State.overhaulRequested,
                toggleAction = () => comp.State.overhaulRequested = !comp.State.overhaulRequested,
            };
            if (!CanOverhaulHere(target, out string why)) { t.Disable(why); }
            return t;
        }
    }

    /// <summary>掛彈、裝砲莢、補砲莢彈藥、卸下：對發射架與停在地上的飛機。先卸下與指定不符的，再補。</summary>
    public class WorkGiver_ArmAerocraft : WorkGiver_Scanner
    {
        private static readonly List<Thing> tmpSources = new List<Thing>();
        private static readonly List<int> tmpCounts = new List<int>();

        public override PathEndMode PathEndMode => PathEndMode.Touch;

        private static bool HasWork(Thing t)
        {
            CompAerocraft c = AerocraftRefit.CompOf(t);
            return AerocraftRefit.NeedsUnload(c) || AerocraftRefit.WantsLoading(t, c);
        }

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn) => AerocraftRefit.TargetsOn(pawn.Map).Where(HasWork).ToList();

        public override bool ShouldSkip(Pawn pawn, bool forced = false) => !AerocraftRefit.TargetsOn(pawn.Map).Any(HasWork);

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false) => JobOnThing(pawn, t, forced) != null;

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            CompAerocraft comp = AerocraftRefit.CompOf(t);
            if (comp == null || t.IsForbidden(pawn) || !pawn.CanReserve(t, 1, -1, null, forced)) { return null; }
            if (AerocraftRefit.NeedsUnload(comp)) { return JobMaker.MakeJob(FFF_AerocraftDefOf.FFF_UnarmAerocraft, t); }

            if (AerocraftRefit.WantsMissiles(t, comp) && AerocraftRefit.FindMissileSource(pawn, t, comp, forced) is Thing missileSource)
            {
                Job job = JobMaker.MakeJob(FFF_AerocraftDefOf.FFF_ArmAerocraft, t, missileSource);
                job.count = 1;
                return job;
            }
            if (AerocraftRefit.SlotWantingPod(t, comp, null, true, out _) >= 0)
            {
                return JobMaker.MakeJob(FFF_AerocraftDefOf.FFF_ArmAerocraft, t);
            }
            foreach (AerocraftSlotOrder o in comp.State.orders)
            {
                if (o.kind != AerocraftSlotOrderKind.Pod || o.pod?.itemDef == null) { continue; }
                if (AerocraftRefit.SlotWantingPod(t, comp, o.pod.itemDef, false, out _) < 0) { continue; }
                if (AerocraftRefit.FindItem(pawn, o.pod.itemDef, forced) is Thing podItem)
                {
                    Job job = JobMaker.MakeJob(FFF_AerocraftDefOf.FFF_ArmAerocraft, t, podItem);
                    job.count = 1;
                    return job;
                }
            }
            ThingDef missing = null;
            foreach (AerocraftHardpoint h in AerocraftHardpoints.Pods(comp))
            {
                if (AerocraftRefit.PodWantingAmmo(t, comp, h.pod.ammoDef) != h) { continue; }
                if (AerocraftRefit.TryGatherAmmo(pawn, h, tmpSources, tmpCounts))
                {
                    Job job = JobMaker.MakeJob(FFF_AerocraftDefOf.FFF_ArmAerocraft, t, tmpSources[0]);
                    job.count = tmpCounts[0];
                    for (int i = 1; i < tmpSources.Count; i++)
                    {
                        job.AddQueuedTarget(TargetIndex.B, tmpSources[i]);
                        (job.countQueue ??= new List<int>()).Add(tmpCounts[i]);
                    }
                    return job;
                }
                missing = h.pod.ammoDef;
            }
            JobFailReason.Is(missing != null ? "FFF.Aerocraft.Refit.NoMaterial".Translate(missing.label) : "FFF.Aerocraft.Arm.NoMissile".Translate());
            return null;
        }

        /// <summary>發射架的入口（P4）：找要掛的彈。</summary>
        public static Thing FindSource(Pawn pawn, Building_AerocraftLauncher launcher, bool forced = false)
            => AerocraftRefit.FindMissileSource(pawn, launcher, launcher?.AirframeComp, forced);
    }

    /// <summary>
    /// TargetA = 發射架或飛機；TargetB = 要帶過去的東西（地上的飛彈或儲存彈架、砲莢物品、砲莢彈藥；不需要物品的砲莢為空）。
    /// 彈藥分散在多堆時，TargetB 佇列與 countQueue 是後續要拿的堆與數量。
    /// 取來 → 走到機體 → 掛上、裝上或補進去。
    /// </summary>
    public class JobDriver_ArmAerocraft : JobDriver
    {
        private const TargetIndex TargetInd = TargetIndex.A;
        private const TargetIndex SourceInd = TargetIndex.B;

        private bool taken;

        private Thing Target => job.GetTarget(TargetInd).Thing;
        private CompAerocraft Comp => AerocraftRefit.CompOf(Target);
        private bool HasSource => job.GetTarget(SourceInd).IsValid;

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            if (!pawn.Reserve(job.GetTarget(TargetInd), job, 1, -1, null, errorOnFailed)) { return false; }
            if (!HasSource) { return true; }
            Thing source = job.GetTarget(SourceInd).Thing;
            bool item = source != null && source.def.category == ThingCategory.Item;
            if (!pawn.Reserve(job.GetTarget(SourceInd), job, item ? AerocraftRefit.MaxItemPawns : 1, item ? Mathf.Max(1, job.count) : -1, null, errorOnFailed)) { return false; }
            for (int i = 0; i < QueuedCount; i++)
            {
                if (!pawn.Reserve(job.targetQueueB[i], job, AerocraftRefit.MaxItemPawns, job.countQueue[i], null, errorOnFailed)) { return false; }
            }
            return true;
        }

        private int QueuedCount => Mathf.Min(job.targetQueueB?.Count ?? 0, job.countQueue?.Count ?? 0);

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref taken, "taken");
        }

        /// <summary>這件東西現在還有掛點要嗎。</summary>
        private bool Wanted(Thing thing)
        {
            Thing target = Target;
            CompAerocraft comp = Comp;
            if (thing == null || comp == null) { return false; }
            if (AerocraftRefit.SlotForMissile(target, comp, thing) >= 0) { return StrikeSorties.MayArmWith(comp, thing); }
            if (AerocraftRefit.SlotWantingPod(target, comp, thing.def, false, out AerocraftWeaponPodDef pod) >= 0 && pod.itemDef == thing.def) { return true; }
            return AerocraftRefit.PodWantingAmmo(target, comp, thing.def) != null;
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedNullOrForbidden(TargetInd);
            AddFailCondition(() => Comp == null);

            if (HasSource)
            {
                Toil gotoSource = Toils_Goto.GotoThing(SourceInd, PathEndMode.ClosestTouch).FailOnDespawnedNullOrForbidden(SourceInd);
                yield return gotoSource;
                yield return Toils_General.Wait(30).WithProgressBarToilDelay(SourceInd);

                Toil take = ToilMaker.MakeToil("TakeForHardpoint");
                take.initAction = () =>
                {
                    Thing source = job.GetTarget(SourceInd).Thing;
                    if (source is IThingHolder holder && source.def.category != ThingCategory.Item)
                    {
                        Thing missile = holder.GetDirectlyHeldThings().FirstOrDefault(Wanted);
                        if (missile != null && missile.holdingOwner.TryTransferToContainer(missile, pawn.carryTracker.innerContainer, 1, out Thing carried) > 0 && carried != null)
                        {
                            taken = true;
                            carried.def.soundPickup?.PlayOneShot(new TargetInfo(pawn.Position, pawn.Map));
                        }
                    }
                    else if (source != null && source.Spawned && Wanted(source))
                    {
                        int n = Mathf.Min(Mathf.Max(1, job.count), pawn.carryTracker.AvailableStackSpace(source.def));
                        if (n > 0 && pawn.carryTracker.TryStartCarry(source, n) > 0) { taken = true; }
                    }
                    if (!taken) { EndJobWith(JobCondition.Incompletable); }
                };
                take.defaultCompleteMode = ToilCompleteMode.Instant;
                yield return take;

                Toil next = ToilMaker.MakeToil("NextAmmoStack");
                next.initAction = () =>
                {
                    if (QueuedCount == 0) { return; }
                    job.SetTarget(SourceInd, job.targetQueueB[0]);
                    job.count = job.countQueue[0];
                    job.targetQueueB.RemoveAt(0);
                    job.countQueue.RemoveAt(0);
                    JumpToToil(gotoSource);
                };
                next.defaultCompleteMode = ToilCompleteMode.Instant;
                yield return next;
            }

            yield return Toils_Goto.GotoThing(TargetInd, PathEndMode.Touch);
            yield return Toils_General.Wait(AerocraftTuningDef.Current.refitTicks).WithProgressBarToilDelay(TargetInd);

            Toil mount = ToilMaker.MakeToil("MountOnHardpoint");
            mount.initAction = () =>
            {
                Thing target = Target;
                CompAerocraft comp = Comp;
                Thing carried = pawn.carryTracker.CarriedThing;
                bool done = false;
                if (comp != null)
                {
                    if (carried == null && !HasSource)
                    {
                        int slot = AerocraftRefit.SlotWantingPod(target, comp, null, true, out AerocraftWeaponPodDef pod);
                        done = slot >= 0 && AerocraftHardpoints.MountPodItem(comp, pod, null, slot, out _);
                    }
                    else if (carried != null && AerocraftRefit.SlotForMissile(target, comp, carried) is int ms && ms >= 0)
                    {
                        done = AerocraftHardpoints.Mount(comp, carried, ms, out _) != null;
                    }
                    else if (carried != null && AerocraftRefit.SlotWantingPod(target, comp, carried.def, false, out AerocraftWeaponPodDef pod2) is int ps && ps >= 0 && pod2.itemDef == carried.def)
                    {
                        done = AerocraftHardpoints.MountPodItem(comp, pod2, carried, ps, out _);
                    }
                    else if (carried != null && AerocraftRefit.PodWantingAmmo(target, comp, carried.def) is AerocraftHardpoint h)
                    {
                        done = AerocraftHardpoints.LoadPodAmmo(h, carried) > 0;
                    }
                }
                if (done) { SoundDefOf.Standard_Drop?.PlayOneShot(new TargetInfo(target.Position, target.Map)); }
                if (pawn.carryTracker.CarriedThing != null) { pawn.carryTracker.TryDropCarriedThing(pawn.Position, ThingPlaceMode.Near, out _); }
            };
            mount.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return mount;
        }
    }

    /// <summary>TargetA = 發射架或飛機：走過去，把與指定不符的掛載卸到旁邊。</summary>
    public class JobDriver_UnarmAerocraft : JobDriver
    {
        public override bool TryMakePreToilReservations(bool errorOnFailed) => pawn.Reserve(job.targetA, job, 1, -1, null, errorOnFailed);

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedNullOrForbidden(TargetIndex.A);
            AddFailCondition(() => !AerocraftRefit.NeedsUnload(AerocraftRefit.CompOf(job.targetA.Thing)));
            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);
            yield return Toils_General.Wait(AerocraftTuningDef.Current.refitTicks).WithProgressBarToilDelay(TargetIndex.A);
            Toil unload = ToilMaker.MakeToil("UnloadHardpoints");
            unload.initAction = () =>
            {
                if (AerocraftRefit.UnloadMismatched(AerocraftRefit.CompOf(job.targetA.Thing), pawn.Position, pawn.Map) > 0)
                {
                    SoundDefOf.Standard_Drop?.PlayOneShot(new TargetInfo(pawn.Position, pawn.Map));
                }
            };
            unload.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return unload;
        }
    }

    /// <summary>
    /// 修理發射架上的物品機體（建築型飛機用原版維修），以及大修（清掉磨損）：對發射架或停在機庫停機坪上的飛機。
    /// </summary>
    public class WorkGiver_RepairAerocraft : WorkGiver_Scanner
    {
        public override PathEndMode PathEndMode => PathEndMode.Touch;

        private static bool Overhaul(Thing t, CompAerocraft c) => AerocraftRefit.CanOverhaul(c) && c.State.overhaulRequested && AerocraftRefit.CanOverhaulHere(t, out _);

        private static bool Repair(Thing t, CompAerocraft c) => AerocraftRefit.HoldsItemAirframe(t) && AerocraftRefit.RepairCost(AerocraftRefit.AirframeOf(t), c) > 0;

        private static bool HasWork(Thing t)
        {
            CompAerocraft c = AerocraftRefit.CompOf(t);
            return Overhaul(t, c) || Repair(t, c);
        }

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn) => AerocraftRefit.TargetsOn(pawn.Map).Where(HasWork).ToList();

        public override bool ShouldSkip(Pawn pawn, bool forced = false) => !AerocraftRefit.TargetsOn(pawn.Map).Any(HasWork);

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false) => JobOnThing(pawn, t, forced) != null;

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            CompAerocraft comp = AerocraftRefit.CompOf(t);
            if (comp == null || t.IsForbidden(pawn) || !pawn.CanReserve(t, 1, -1, null, forced)) { return null; }
            bool overhaul = Overhaul(t, comp);
            if (!overhaul && !Repair(t, comp)) { return null; }
            ThingDef material = overhaul ? comp.Ext.overhaulMaterial : comp.Ext.RepairMaterial;
            int need = overhaul ? comp.Ext.overhaulCount : AerocraftRefit.RepairCost(AerocraftRefit.AirframeOf(t), comp);
            // 大修的材料要一次帶齊；拿不齊就不派工。
            Thing source = AerocraftRefit.FindItem(pawn, material, forced, overhaul ? need : 1);
            if (source == null || (overhaul && pawn.carryTracker.MaxStackSpaceEver(material) < need))
            {
                JobFailReason.Is("FFF.Aerocraft.Refit.NoMaterial".Translate(material.label));
                return null;
            }
            Job job = JobMaker.MakeJob(overhaul ? FFF_AerocraftDefOf.FFF_OverhaulAerocraft : FFF_AerocraftDefOf.FFF_RepairAerocraft, t, source);
            job.count = Mathf.Min(need, source.stackCount);
            return job;
        }
    }

    /// <summary>TargetA = 發射架或飛機；TargetB = 材料。修理：材料夠多少修多少；大修：材料要湊齊，完成時磨損歸零。</summary>
    public class JobDriver_RepairAerocraft : JobDriver
    {
        private int workTotal = 1;

        private bool Overhaul => job.def == FFF_AerocraftDefOf.FFF_OverhaulAerocraft;

        public override bool TryMakePreToilReservations(bool errorOnFailed)
            => pawn.Reserve(job.targetA, job, 1, -1, null, errorOnFailed) && pawn.Reserve(job.targetB, job, 10, job.count, null, errorOnFailed);

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref workTotal, "workTotal", 1);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedNullOrForbidden(TargetIndex.A);
            AddFailCondition(() => AerocraftRefit.CompOf(job.targetA.Thing) == null);
            yield return Toils_Goto.GotoThing(TargetIndex.B, PathEndMode.ClosestTouch).FailOnDespawnedNullOrForbidden(TargetIndex.B);
            yield return Toils_Haul.StartCarryThing(TargetIndex.B, subtractNumTakenFromJobCount: false);
            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);

            Toil work = ToilMaker.MakeToil("RepairAerocraft");
            work.initAction = () =>
            {
                Thing airframe = AerocraftRefit.AirframeOf(job.targetA.Thing);
                AerocraftTuningDef tuning = AerocraftTuningDef.Current;
                float speed = Mathf.Max(0.1f, pawn.GetStatValue(StatDefOf.ConstructionSpeed));
                int missing = airframe == null ? 0 : airframe.MaxHitPoints - airframe.HitPoints;
                workTotal = Mathf.Max(30, Mathf.CeilToInt((Overhaul ? tuning.overhaulTicks : missing * tuning.repairTicksPerHP) / speed));
                ticksLeftThisToil = workTotal;
            };
            work.defaultCompleteMode = ToilCompleteMode.Delay;
            work.WithProgressBar(TargetIndex.A, () => 1f - (float)ticksLeftThisToil / Mathf.Max(1, workTotal));
            work.WithEffect(EffecterDefOf.ConstructMetal, TargetIndex.A);
            work.activeSkill = () => SkillDefOf.Construction;
            work.tickIntervalAction = delta => pawn.skills?.Learn(SkillDefOf.Construction, 0.1f * delta);
            yield return work;

            Toil finish = ToilMaker.MakeToil("FinishRepairAerocraft");
            finish.initAction = () =>
            {
                CompAerocraft comp = AerocraftRefit.CompOf(job.targetA.Thing);
                Thing airframe = AerocraftRefit.AirframeOf(job.targetA.Thing);
                Thing carried = pawn.carryTracker.CarriedThing;
                if (comp != null && carried != null)
                {
                    if (Overhaul)
                    {
                        if (carried.def == comp.Ext.overhaulMaterial && carried.stackCount >= comp.Ext.overhaulCount)
                        {
                            carried.SplitOff(comp.Ext.overhaulCount).Destroy();
                            comp.State.wear = 0f;
                            comp.State.overhaulRequested = false;
                        }
                    }
                    else if (airframe != null && carried.def == comp.Ext.RepairMaterial)
                    {
                        int cost = AerocraftRefit.RepairCost(airframe, comp);
                        int used = Mathf.Min(cost, carried.stackCount);
                        if (used > 0)
                        {
                            int missing = airframe.MaxHitPoints - airframe.HitPoints;
                            airframe.HitPoints += used >= cost ? missing : Mathf.FloorToInt(missing * (float)used / cost);
                            carried.SplitOff(used).Destroy();
                        }
                    }
                }
                if (pawn.carryTracker.CarriedThing != null) { pawn.carryTracker.TryDropCarriedThing(pawn.Position, ThingPlaceMode.Near, out _); }
            };
            finish.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return finish;
        }
    }

    [DefOf]
    public static class FFF_AerocraftDefOf
    {
        public static JobDef FFF_ArmAerocraft;
        public static JobDef FFF_UnarmAerocraft;
        public static JobDef FFF_RepairAerocraft;
        public static JobDef FFF_OverhaulAerocraft;

        static FFF_AerocraftDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(FFF_AerocraftDefOf));
    }
}
