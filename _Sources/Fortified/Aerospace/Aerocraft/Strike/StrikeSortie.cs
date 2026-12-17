using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Fortified
{
    /// <summary>出擊編組的階段（docs/固定翼UAV_出擊回收_實作計畫.md §5.12.4）。</summary>
    public enum SortieStage
    {
        /// <summary>殖民者把機體搬上起飛閘門、卸掉不要的彈、掛上預定彈、加油。</summary>
        Preparing,
        /// <summary>整備完成，等起飛時機。</summary>
        ReadyToLaunch,
        /// <summary>已起飛，飛向發射點。</summary>
        Launched,
        /// <summary>在發射點上空盤旋，可以發射。</summary>
        OnStation,
        /// <summary>這架的槽位都結束，已照「打完後」處理，交還玩家。</summary>
        Released,
        /// <summary>任務取消或機體損失。</summary>
        Aborted,
    }

    public enum SortieLaunchTiming
    {
        /// <summary>整備完成即起飛。</summary>
        WhenReady,
        /// <summary>第 N 波發射時起飛。</summary>
        AfterWave,
        /// <summary>玩家按「起飛」。</summary>
        Manual,
    }

    public enum SortieAfterAction
    {
        ReturnHome,
        Loiter,
        /// <summary>交還玩家，不下新指令（照目前航點盤旋）。</summary>
        Release,
    }

    /// <summary>編組的一個掛點計畫：掛這一枚（保留給任務的具體物品），或清空。沒有列出的掛點保留現掛。</summary>
    public class SortieLoad : IExposable
    {
        public int slot;
        /// <summary>預定彈；null = 這個掛點要清空。</summary>
        public Thing round;

        public void ExposeData()
        {
            if (Scribe.mode == LoadSaveMode.Saving && round != null && round.Destroyed) { round = null; }
            Scribe_Values.Look(ref slot, "slot");
            Scribe_References.Look(ref round, "round");
        }
    }

    /// <summary>
    /// 出擊編組（§5.12.3–5.12.4）：停在本圖的 UAV 為打擊任務出擊。任務確認後殖民者把機體搬上起飛閘門（發射架型）或推到跑道頭／起降坪
    /// （跑道型、垂直起降型，用 <see cref="CompRelocatable"/> 搬移單）、照計畫卸彈與掛彈，
    /// 閘門的油槽把油轉進機體；整備完成後依時機起飛、飛到發射點盤旋，輪到它的波次時從空中發射；這架的槽位都結束後照「打完後」處理。
    /// 預定彈是具體的物品（任務保留）；掛上時若殖民者拿了同型的另一枚，保留跟著改到實際掛上的那枚。
    /// </summary>
    public class StrikeSortie : IExposable
    {
        public ThingWithComps airframe;
        /// <summary>
        /// 起飛閘門：發射架型是 <see cref="Building_AerocraftLauncher"/> 或有 <see cref="CompAerocraftLaunchMount"/> 的發射架；
        /// 跑道型是跑道頭；垂直起降型是起降坪或跑道頭。
        /// </summary>
        public ThingWithComps gate;
        public List<SortieLoad> loads = new List<SortieLoad>();
        public PlanetTile launchTile = PlanetTile.Invalid;
        public SortieLaunchTiming timing;
        /// <summary><see cref="SortieLaunchTiming.AfterWave"/> 的波次（0 起算）。</summary>
        public int afterWave;
        public SortieAfterAction afterAction;
        public SortieStage stage = SortieStage.Preparing;
        public WorldObject_Aerocraft craft;
        /// <summary>玩家按了「起飛」（手動時機）。</summary>
        public bool launchOrdered;
        /// <summary>確認前機體上的掛點指定；結束時還原。</summary>
        public List<AerocraftSlotOrder> savedOrders = new List<AerocraftSlotOrder>();
        /// <summary>整備或起飛卡住的原因（只供顯示，不存檔）。</summary>
        [Unsaved] public string blocked;

        public CompAerocraft Comp => airframe?.TryGetComp<CompAerocraft>();

        public bool Live => stage != SortieStage.Released && stage != SortieStage.Aborted;

        public bool BeforeLaunch => stage == SortieStage.Preparing || stage == SortieStage.ReadyToLaunch;

        public string Label => Comp?.AerocraftName ?? airframe?.LabelShort ?? "?";

        public bool Plans(Thing round) => round != null && loads.Any(l => l.round == round);

        public IEnumerable<Thing> PlannedRounds => loads.Where(l => l.round != null && !l.round.Destroyed).Select(l => l.round);

        /// <summary>停在地圖上的飛機（跑道型、垂直起降型）；發射架型是物品，為 null。</summary>
        public Building_Aerocraft Plane => airframe as Building_Aerocraft;

        public bool IsVtol => Plane != null && AerocraftVtol.IsVtol(Plane.def);

        public IAerocraftLaunchMount Mount
        {
            get
            {
                if (gate == null) { return null; }
                if (IsVtol) { return gate is Building spot ? new AerocraftVtolMount(spot, Plane) : null; }
                return gate as IAerocraftLaunchMount ?? gate.GetComp<CompAerocraftLaunchMount>();
            }
        }

        /// <summary>機體已在起飛位置：發射架的容器裡；跑道頭上且機頭朝跑道；或停在起降位置上。</summary>
        public bool InGate
        {
            get
            {
                if (airframe == null || gate == null) { return false; }
                if (Plane == null) { return Mount?.HeldContainer != null && Mount.HeldContainer.Contains(airframe); }
                if (IsVtol) { return AerocraftVtol.SpotUnder(Plane) == gate; }
                return gate is Building_AerocraftRunwayHead head && head.ParkedAircraft == Plane && Plane.Rotation == head.Rotation;
            }
        }

        /// <summary>起飛位置上有別的東西（另一架機體或飛彈），這架上不去。</summary>
        public bool GateBusy
        {
            get
            {
                if (gate == null || InGate) { return false; }
                if (Plane == null) { return Mount?.HeldContainer != null && Mount.HeldContainer.Count > 0; }
                Building_Aerocraft other = AerocraftVtol.AircraftOn(gate as Building);
                return other != null && other != Plane;
            }
        }

        /// <summary>跑道型、垂直起降型推上起飛位置時的目標格與方向：中心對齊；跑道型機頭朝跑道，垂直起降型保持原方向。</summary>
        public IntVec3 ParkCell => gate?.Position ?? IntVec3.Invalid;

        public Rot4 ParkRot => IsVtol || gate == null ? (airframe?.Rotation ?? Rot4.North) : gate.Rotation;

        public void ExposeData()
        {
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                if (craft != null && craft.Destroyed) { craft = null; }
                if (gate != null && gate.Destroyed) { gate = null; }
            }
            Scribe_References.Look(ref airframe, "airframe");
            Scribe_References.Look(ref gate, "gate");
            Scribe_Collections.Look(ref loads, "loads", LookMode.Deep);
            Scribe_Values.Look(ref launchTile, "launchTile", PlanetTile.Invalid);
            Scribe_Values.Look(ref timing, "timing");
            Scribe_Values.Look(ref afterWave, "afterWave");
            Scribe_Values.Look(ref afterAction, "afterAction");
            Scribe_Values.Look(ref stage, "stage", SortieStage.Preparing);
            Scribe_References.Look(ref craft, "craft");
            Scribe_Values.Look(ref launchOrdered, "launchOrdered");
            Scribe_Collections.Look(ref savedOrders, "savedOrders", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                loads ??= new List<SortieLoad>();
                savedOrders ??= new List<AerocraftSlotOrder>();
            }
        }
    }

    /// <summary>出擊編組的查詢、規劃估算與每 60 tick 的推進。</summary>
    public static class StrikeSorties
    {
        /// <summary>規劃視窗開著時的草稿任務：編組還沒確認，也要讓發射源找得到它。</summary>
        public static StrikeMission draft;

        /// <summary>整備預估（還在整備的編組，時間軸用）。</summary>
        public const int PrepEstimateTicks = 2500;

        /// <summary>發射點預設落在掛點彈射程的這個比例（§5.12.3）。</summary>
        public const float StandoffFactor = 0.85f;

        /// <summary>預估在發射點等待盤旋的時間（加油目標用）。</summary>
        public const int LoiterEstimateTicks = GenDate.TicksPerDay / 2;

        /// <summary>機體目前所屬、還沒結束的編組（已確認的任務或開著的草稿）。</summary>
        public static StrikeSortie For(Thing airframe) => For(airframe, out _, out _);

        public static StrikeSortie For(Thing airframe, out CompStrikeConsole console, out StrikeMission mission)
        {
            console = null;
            mission = null;
            if (airframe == null) { return null; }
            List<Map> maps = Find.Maps;
            for (int m = 0; m < maps.Count; m++)
            {
                MapComponent_StrikePlanner planner = maps[m].GetComponent<MapComponent_StrikePlanner>();
                if (planner == null) { continue; }
                foreach (CompStrikeConsole c in planner.consoles)
                {
                    StrikeSortie s = c.mission?.sorties.Find(x => x.airframe == airframe && x.Live);
                    if (s != null) { console = c; mission = c.mission; return s; }
                }
            }
            StrikeSortie d = draft?.sorties.Find(x => x.airframe == airframe && x.Live);
            if (d != null) { mission = draft; }
            return d;
        }

        /// <summary>某地圖上的指揮台（含草稿）所有還沒結束的編組。</summary>
        public static IEnumerable<StrikeSortie> OnMap(Map map)
        {
            MapComponent_StrikePlanner planner = map?.GetComponent<MapComponent_StrikePlanner>();
            if (planner != null)
            {
                foreach (CompStrikeConsole c in planner.consoles)
                {
                    if (c.mission == null) { continue; }
                    foreach (StrikeSortie s in c.mission.sorties) { if (s.Live) { yield return s; } }
                }
            }
            if (draft != null)
            {
                foreach (StrikeSortie s in draft.sorties)
                {
                    if (s.Live && s.airframe?.MapHeld == map) { yield return s; }
                }
            }
        }

        /// <summary>這枚飛彈可以掛上這架機體（沒被保留，或是這架編組自己的預定彈）。</summary>
        public static bool MayArmWith(CompAerocraft comp, Thing missile)
        {
            if (!StrikeReservation.IsReservedAnywhere(missile)) { return true; }
            StrikeSortie s = For(comp?.parent);
            return s != null && s.BeforeLaunch && s.Plans(missile);
        }

        // ---------------- 規劃估算 ----------------

        /// <summary>預設發射點：母圖到目標的大圓上，目標落在射程 × <see cref="StandoffFactor"/> 的那一格；射程夠就是母圖上空。</summary>
        public static PlanetTile DefaultLaunchTile(PlanetTile home, PlanetTile target, float range)
        {
            if (!home.Valid || !target.Valid || !MissileWorldUtility.SameLayer(home, target)) { return home; }
            Vector3 a = MissileWorldUtility.TileCenter(home);
            Vector3 b = MissileWorldUtility.TileCenter(target);
            float total = MissileWorldUtility.SurfaceTilesBetween(a, b);
            float standoff = range * StandoffFactor;
            if (total <= standoff || total <= 0.01f) { return home; }
            Vector3 point = Vector3.Slerp(a, b, (total - standoff) / total);
            return WorldObject_Aerocraft.ClosestTile(point, home);
        }

        /// <summary>計畫所需油量：去程＋預估盤旋＋回程＋保留。</summary>
        public static float FuelNeeded(AerocraftExtension ext, PlanetTile home, PlanetTile launchTile)
        {
            if (ext == null) { return 0f; }
            float vertical = ext.kind == AerocraftKind.Vtol && ext.vtol != null ? ext.vtol.verticalFuelCost : 0f;
            return AerocraftSortie.RoundTripFuel(ext, home, launchTile) + ext.fuelPerDayLoiter * LoiterEstimateTicks / GenDate.TicksPerDay
                + ext.fuelCapacity * ext.fuelReserveFactor + vertical;
        }

        /// <summary>從母圖飛到發射點的 tick 數。</summary>
        public static int TransitTicks(AerocraftExtension ext, PlanetTile from, PlanetTile to)
        {
            if (ext == null || !from.Valid || !to.Valid) { return 0; }
            return Mathf.CeilToInt(MissileWorldUtility.SurfaceTilesBetween(MissileWorldUtility.TileCenter(from), MissileWorldUtility.TileCenter(to)) * ext.worldTicksPerTile);
        }

        /// <summary>從起飛到飛出地圖的估計 tick 數（跑道起飛動畫較長）。</summary>
        private static int DepartureTicks(AerocraftExtension ext)
            => ext?.kind == AerocraftKind.Runway && ext.takeoffRun != null ? AerocraftTakeoffRun.EstimateTicks(ext.takeoffRun, ext) : 300;

        /// <summary>還要多久到位（時間軸用）；已到位為 0。</summary>
        public static int TicksUntilOnStation(StrikeSortie s)
        {
            AerocraftExtension ext = s.Comp?.Ext;
            PlanetTile home = s.gate?.MapHeld?.Tile ?? s.airframe?.MapHeld?.Tile ?? PlanetTile.Invalid;
            switch (s.stage)
            {
                case SortieStage.OnStation: return 0;
                case SortieStage.Launched:
                    if (s.craft == null || s.craft.Destroyed) { return 0; }
                    return ext == null ? 0 : Mathf.CeilToInt(MissileWorldUtility.SurfaceTilesBetween(s.craft.PositionAt(0), MissileWorldUtility.TileCenter(s.launchTile)) * ext.worldTicksPerTile);
                case SortieStage.ReadyToLaunch: return DepartureTicks(ext) + TransitTicks(ext, home, s.launchTile);
                case SortieStage.Preparing: return PrepEstimateTicks + DepartureTicks(ext) + TransitTicks(ext, home, s.launchTile);
                default: return 0;
            }
        }

        /// <summary>草稿編組能不能確認；可以時回傳 null。</summary>
        public static string Validate(StrikeSortie s, Map map)
        {
            CompAerocraft comp = s.Comp;
            AerocraftExtension ext = comp?.Ext;
            if (ext == null || s.airframe.Destroyed || s.airframe.MapHeld != map) { return "FFF.Aerocraft.Plan.AirframeGone".Translate(); }
            if ((ext.kind == AerocraftKind.Launched) != (s.Plane == null)) { return "FFF.Aerocraft.Plan.AirframeGone".Translate(); }
            if (s.Mount == null || s.gate.Destroyed || s.gate.MapHeld != map || !SortiePlanning.GateFits(s.airframe, s.gate)) { return "FFF.Aerocraft.Plan.NoGate".Translate(); }
            if (s.Plane != null && !s.InGate && s.Plane.GetComp<CompRelocatable>() == null) { return "FFF.Aerocraft.Plan.CannotMove".Translate(); }
            if (!s.launchTile.Valid || !MissileWorldUtility.SameLayer(map.Tile, s.launchTile)) { return "FFF.Aerocraft.Sortie.NoTarget".Translate(); }
            if (s.loads.Any(l => l.round != null) && !ext.HardpointsUnlocked) { return "FFF.Aerocraft.Plan.NeedResearch".Translate(ext.hardpointResearch.LabelCap); }
            float needed = FuelNeeded(ext, map.Tile, s.launchTile);
            if (needed > comp.Tank.Capacity) { return "FFF.Aerocraft.Plan.FuelOver".Translate(needed.ToString("0"), comp.Tank.Capacity.ToString("0")); }
            if (s.loads.Any(l => l.round != null && (l.round.Destroyed || l.round.MapHeld != map)))
            {
                return "FFF.Strike.RoundUnavailable".Translate();
            }
            return null;
        }

        // ---------------- 確認、推進、結束 ----------------

        /// <summary>確認任務時：保留機體與預定彈，把計畫寫成機體的掛點指定（原本的指定先存起來）。</summary>
        public static bool Commit(StrikeMission mission, MapComponent_StrikePlanner planner, out string reason)
        {
            reason = null;
            foreach (StrikeSortie s in mission.sorties)
            {
                reason = Validate(s, planner.map);
                if (reason == null && !planner.TryReserve(s.airframe, mission.id)) { reason = "FFF.Strike.RoundTaken".Translate(); }
                foreach (Thing r in s.PlannedRounds)
                {
                    if (reason == null && !planner.TryReserve(r, mission.id)) { reason = "FFF.Strike.RoundTaken".Translate(); }
                }
                if (reason != null) { return false; }
            }
            foreach (StrikeSortie s in mission.sorties)
            {
                CompAerocraft comp = s.Comp;
                s.savedOrders = comp.State.orders.ToList();
                foreach (SortieLoad l in s.loads)
                {
                    if (l.round == null) { comp.State.SetOrder(l.slot, AerocraftSlotOrderKind.Empty); }
                    else { comp.State.SetOrder(l.slot, AerocraftSlotOrderKind.Missile, AerocraftHardpoints.GroupKey(l.round), AerocraftHardpoints.GroupLabel(l.round)); }
                }
                s.stage = SortieStage.Preparing;
            }
            return true;
        }

        /// <summary>讀檔後重建保留索引。</summary>
        public static void Rereserve(StrikeMission mission, MapComponent_StrikePlanner planner)
        {
            foreach (StrikeSortie s in mission.sorties.Where(x => x.Live))
            {
                if (s.airframe != null) { planner.TryReserve(s.airframe, mission.id); }
                foreach (Thing r in s.PlannedRounds) { planner.TryReserve(r, mission.id); }
            }
        }

        /// <summary>每 60 tick：推進所有編組。</summary>
        public static void Tick(CompStrikeConsole console, StrikeMission mission, MapComponent_StrikePlanner planner)
        {
            foreach (StrikeSortie s in mission.sorties)
            {
                if (!s.Live) { continue; }
                if (s.airframe == null || s.airframe.Destroyed)
                {
                    Abort(s, mission, planner, "FFF.Aerocraft.Plan.Msg.Lost");
                    continue;
                }
                // 執行中調整波次可能釋放了預定彈：編組還在就一直保留
                planner.TryReserve(s.airframe, mission.id);
                foreach (Thing r in s.PlannedRounds) { planner.TryReserve(r, mission.id); }
                switch (s.stage)
                {
                    case SortieStage.Preparing: TickPreparing(s, mission, planner); break;
                    case SortieStage.ReadyToLaunch: TickReady(s, mission, console); break;
                    case SortieStage.Launched: TickLaunched(s, console, mission); break;
                    case SortieStage.OnStation: TickOnStation(s, mission, planner, console); break;
                }
            }
        }

        private static void TickPreparing(StrikeSortie s, StrikeMission mission, MapComponent_StrikePlanner planner)
        {
            CompAerocraft comp = s.Comp;
            Rebind(s, mission, planner);
            Map map = planner.map;
            if (s.Mount == null || s.gate.Destroyed) { s.blocked = "FFF.Aerocraft.Plan.NoGate".Translate(); return; }
            if (!s.InGate)
            {
                if (s.GateBusy) { s.blocked = "FFF.Aerocraft.Plan.GateBusy".Translate(); }
                else if (s.Plane != null) { s.blocked = OrderRelocation(s, map); }
                else { s.blocked = "FFF.Aerocraft.Plan.Status.Positioning".Translate(); }
                return;
            }
            if (AerocraftRefit.NeedsUnload(comp) || s.loads.Any(l => l.round != null && AerocraftHardpoints.StoreAt(comp, l.slot) == null))
            {
                s.blocked = "FFF.Aerocraft.Plan.Status.Arming".Translate(s.loads.Count(l => l.round != null && AerocraftHardpoints.StoreAt(comp, l.slot) != null),
                    s.loads.Count(l => l.round != null));
                string why = ArmingProblem(s, map);
                if (why != null) { s.blocked += ": " + why; }
                return;
            }
            float needed = FuelNeeded(comp.Ext, map.Tile, s.launchTile);
            if (comp.Tank.Fuel + 0.01f < needed)
            {
                s.blocked = "FFF.Aerocraft.Plan.Status.Fuel".Translate(comp.Tank.Fuel.ToString("0"), needed.ToString("0"));
                return;
            }
            s.blocked = null;
            s.stage = SortieStage.ReadyToLaunch;
            Messages.Message("FFF.Aerocraft.Plan.Msg.Ready".Translate(s.Label, mission.Label), s.gate, MessageTypeDefOf.PositiveEvent, false);
        }

        /// <summary>殖民者為什麼掛不上預定彈（研究、禁用、預定彈不在）；看不出原因為 null。</summary>
        public static string ArmingProblem(StrikeSortie s, Map map)
        {
            CompAerocraft comp = s.Comp;
            if (comp?.Ext == null) { return null; }
            if (!comp.Ext.HardpointsUnlocked) { return "FFF.Aerocraft.Plan.NeedResearch".Translate(comp.Ext.hardpointResearch.LabelCap); }
            if (s.airframe.Spawned && s.airframe.IsForbidden(Faction.OfPlayer)) { return "FFF.Aerocraft.Plan.AirframeForbidden".Translate(); }
            foreach (SortieLoad l in s.loads)
            {
                if (l.round == null || AerocraftHardpoints.StoreAt(comp, l.slot) != null) { continue; }
                Thing at = l.round.Spawned ? l.round : l.round.ParentHolder as Thing;
                if (l.round.Destroyed || at == null || !at.Spawned || at.Map != map) { return "FFF.Strike.RoundUnavailable".Translate(); }
                if (at.IsForbidden(Faction.OfPlayer)) { return "FFF.Aerocraft.Plan.RoundForbidden".Translate(at.LabelShort); }
            }
            return null;
        }

        /// <summary>跑道型、垂直起降型：下搬移單把飛機推到起飛位置（已有同樣的單、或正在搬就等）。回傳狀態列的原因。</summary>
        private static string OrderRelocation(StrikeSortie s, Map map)
        {
            CompRelocatable reloc = s.Plane.GetComp<CompRelocatable>();
            if (reloc == null) { return "FFF.Aerocraft.Plan.CannotMove".Translate(); }
            string waiting = "FFF.Aerocraft.Plan.Status.Positioning".Translate();
            if (map.GetComponent<MapComponent_RelocationTransit>()?.IsCarrying(s.Plane) == true) { return waiting; }
            if (!s.Plane.Spawned) { return waiting; }
            if (reloc.HasOrder && reloc.TargetCell == s.ParkCell && reloc.TargetRot == s.ParkRot)
            {
                string cart = TowCartFinder.WaitReason(TowCartFinder.Decide(null, reloc, out _));
                return cart == null ? waiting : waiting + ": " + cart;
            }
            if (!reloc.CanRelocateNow(out string why)) { return why; }
            AcceptanceReport place = reloc.CanPlaceAt(s.ParkCell, s.ParkRot, map);
            if (!place.Accepted) { return place.Reason; }
            reloc.SetOrder(s.ParkCell, s.ParkRot);
            return waiting;
        }

        /// <summary>撤銷時：還沒開始搬的、往這個起飛位置的搬移單取消。</summary>
        private static void CancelRelocation(StrikeSortie s)
        {
            CompRelocatable reloc = s.Plane?.GetComp<CompRelocatable>();
            if (reloc == null || !reloc.HasOrder || reloc.TargetCell != s.ParkCell) { return; }
            if (s.Plane.MapHeld?.GetComponent<MapComponent_RelocationTransit>()?.IsCarrying(s.Plane) == true) { return; }
            reloc.CancelOrder();
        }

        /// <summary>
        /// 預定彈跟著實際掛上的那枚：計畫的那枚不在機體上，而機體上有一枚同型、沒列在計畫裡的彈，就把計畫、任務槽位與保留都改到那枚。
        /// 計畫的那枚被用掉或摧毀、也還沒有替代時，改保留本圖同型的另一枚。
        /// </summary>
        private static void Rebind(StrikeSortie s, StrikeMission mission, MapComponent_StrikePlanner planner)
        {
            CompAerocraft comp = s.Comp;
            foreach (SortieLoad l in s.loads)
            {
                if (l.round == null || (!l.round.Destroyed && comp.OwnsMounted(l.round))) { continue; }
                string key = l.round.Destroyed ? null : AerocraftHardpoints.GroupKey(l.round);
                string wantKey = key ?? comp.State.OrderAt(l.slot)?.groupKey;
                Thing mounted = comp.State.hardpoints.Select(h => h.store)
                    .FirstOrDefault(m => m != null && AerocraftHardpoints.GroupKey(m) == wantKey && !s.Plans(m));
                Thing replacement = mounted;
                if (replacement == null && (l.round.Destroyed || l.round.MapHeld != planner.map))
                {
                    replacement = AerocraftHardpoints.AvailableOnMap(planner.map)
                        .FirstOrDefault(m => AerocraftHardpoints.GroupKey(m) == wantKey && !StrikeReservation.IsReservedAnywhere(m));
                }
                if (replacement == null) { continue; }
                Thing old = l.round;
                if (!planner.TryReserve(replacement, mission.id)) { continue; }
                planner.Release(old);
                l.round = replacement;
                foreach (StrikeSlot slot in mission.AllSlots.Where(x => x.round == old)) { slot.round = replacement; }
            }
        }

        private static void TickReady(StrikeSortie s, StrikeMission mission, CompStrikeConsole console)
        {
            if (!s.InGate)
            {
                s.stage = SortieStage.Preparing;   // 被搬走或卸下了：回去整備
                return;
            }
            bool time = s.timing switch
            {
                SortieLaunchTiming.WhenReady => true,
                SortieLaunchTiming.AfterWave => s.afterWave < mission.waves.Count && mission.waves[s.afterWave].launchedTick >= 0,
                _ => s.launchOrdered,
            };
            if (!time)
            {
                s.blocked = s.timing == SortieLaunchTiming.Manual ? "FFF.Aerocraft.Plan.Status.WaitManual".Translate().ToString()
                    : "FFF.Aerocraft.Plan.Status.WaitWave".Translate(s.afterWave + 1).ToString();
                return;
            }
            WorldObject_Aerocraft craft = AerocraftSortie.Launch(s.Mount, s.airframe, s.launchTile, out string reason);
            if (craft == null)
            {
                s.blocked = reason;
                return;
            }
            s.blocked = null;
            s.craft = craft;
            s.stage = SortieStage.Launched;
            Messages.Message("FFF.Aerocraft.Plan.Msg.Launched".Translate(s.Label, mission.Label), console.parent, MessageTypeDefOf.NeutralEvent, false);
        }

        private static void TickLaunched(StrikeSortie s, CompStrikeConsole console, StrikeMission mission)
        {
            WorldObject_Aerocraft craft = s.craft;
            // 還在起飛（升空彈或跑道起飛動畫還在地圖上，世界物件還沒加入世界）或已損失（Tick 開頭處理）
            if (craft == null || craft.Destroyed || !craft.Spawned || !craft.Airborne) { return; }
            if (craft.Mode == AerocraftWorldMode.Loiter && !craft.InTransit)
            {
                s.stage = SortieStage.OnStation;
                Messages.Message("FFF.Aerocraft.Plan.Msg.OnStation".Translate(s.Label, mission.Label), craft, MessageTypeDefOf.NeutralEvent, false);
            }
        }

        private static void TickOnStation(StrikeSortie s, StrikeMission mission, MapComponent_StrikePlanner planner, CompStrikeConsole console)
        {
            if (mission.AllSlots.Any(x => x.launcher == s.airframe && x.Open)) { return; }
            Release(s, mission, planner, applyAfterAction: true);
        }

        /// <summary>這架的事做完（或任務結束）：照「打完後」處理、還原掛點指定、釋放保留。</summary>
        public static void Release(StrikeSortie s, StrikeMission mission, MapComponent_StrikePlanner planner, bool applyAfterAction)
        {
            if (!s.Live) { return; }
            WorldObject_Aerocraft craft = s.craft;
            if (applyAfterAction && craft != null && !craft.Destroyed && craft.Airborne)
            {
                if (s.afterAction == SortieAfterAction.ReturnHome) { craft.ReturnHome(); }
                else if (s.afterAction == SortieAfterAction.Loiter) { craft.LoiterHere(); }
            }
            RestoreOrders(s);
            planner?.Release(s.airframe);
            foreach (Thing r in s.PlannedRounds) { planner?.Release(r); }
            s.stage = SortieStage.Released;
            s.blocked = null;
        }

        private static void Abort(StrikeSortie s, StrikeMission mission, MapComponent_StrikePlanner planner, string messageKey)
        {
            if (!s.Live) { return; }
            if (s.BeforeLaunch) { CancelRelocation(s); }
            RestoreOrders(s);
            planner?.Release(s.airframe);
            foreach (Thing r in s.PlannedRounds) { planner?.Release(r); }
            s.stage = SortieStage.Aborted;
            if (!messageKey.NullOrEmpty()) { Messages.Message(messageKey.Translate(s.Label, mission.Label), MessageTypeDefOf.NegativeEvent, false); }
        }

        /// <summary>任務取消或結束：起飛前的編組撤銷（已掛的彈留在掛點），起飛後的照「打完後」處理。</summary>
        public static void EndAll(StrikeMission mission, MapComponent_StrikePlanner planner)
        {
            foreach (StrikeSortie s in mission.sorties)
            {
                if (!s.Live) { continue; }
                if (s.BeforeLaunch) { Abort(s, mission, planner, null); }
                else { Release(s, mission, planner, applyAfterAction: true); }
            }
        }

        private static void RestoreOrders(StrikeSortie s)
        {
            CompAerocraft comp = s.Comp;
            if (comp == null) { return; }
            comp.State.orders = s.savedOrders?.ToList() ?? new List<AerocraftSlotOrder>();
        }

        /// <summary>執行頁與指揮台說明列的一行：「名稱：階段（原因）」。</summary>
        public static string StatusLine(StrikeSortie s)
        {
            string stage = ("FFF.Aerocraft.Plan.Stage." + s.stage).Translate();
            return s.blocked.NullOrEmpty() ? s.Label + ": " + stage : s.Label + ": " + stage + " (" + s.blocked + ")";
        }
    }

    /// <summary>發射架型出擊編組的定位：把機體搬上起飛閘門（跑道型、垂直起降型走搬移單；掛彈、加油走一般整補工作）。</summary>
    public class WorkGiver_PrepareSortie : WorkGiver_Scanner
    {
        public override PathEndMode PathEndMode => PathEndMode.ClosestTouch;

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            foreach (StrikeSortie s in StrikeSorties.OnMap(pawn.Map))
            {
                if (s.stage == SortieStage.Preparing && s.Plane == null && s.airframe != null && s.airframe.Spawned && s.Mount != null && !s.InGate && !s.GateBusy
                    && StrikeSorties.draft?.sorties.Contains(s) != true)
                {
                    yield return s.airframe;
                }
            }
        }

        public override bool ShouldSkip(Pawn pawn, bool forced = false) => !PotentialWorkThingsGlobal(pawn).Any();

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            StrikeSortie s = StrikeSorties.For(t);
            if (s == null || s.Plane != null || s.stage != SortieStage.Preparing || !t.Spawned || s.gate == null || !s.gate.Spawned) { return false; }
            if (s.GateBusy) { JobFailReason.Is("FFF.Aerocraft.Plan.GateBusy".Translate()); return false; }
            if (t.IsForbidden(pawn) || s.gate.IsForbidden(pawn)) { return false; }
            if (!pawn.CanReserve(t, 1, -1, null, forced) || !pawn.CanReserve(s.gate, 1, -1, null, forced)) { return false; }
            return pawn.CanReach(t, PathEndMode.ClosestTouch, Danger.Deadly) && pawn.CanReach(s.gate, PathEndMode.Touch, Danger.Deadly);
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            StrikeSortie s = StrikeSorties.For(t);
            if (s?.gate == null) { return null; }
            Job job = JobMaker.MakeJob(JobDefOf.HaulToContainer, t, s.gate);
            job.count = 1;
            job.haulMode = HaulMode.ToContainer;
            return job;
        }
    }
}
