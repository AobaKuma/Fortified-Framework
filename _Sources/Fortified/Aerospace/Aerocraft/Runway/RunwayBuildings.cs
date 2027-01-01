using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 跑道頭（docs §5.1.2、§5.6.2）：飛機停在上面、機頭朝跑道頭方向就能起飛；返航時從淨空區遠端進來、反向下滑，停在跑道頭正前方。
    /// 淨空區是 <see cref="CompAirGate"/>（<see cref="AirGateKind.Both"/>，從跑道頭前緣往前延伸）。跑道頭本身是非 edifice 的地面建築，飛機可以停在上面。
    /// </summary>
    public class Building_AerocraftRunwayHead : Building, IAerocraftLaunchMount, IMissileRackLoadGate
    {
        private CompAirGate gateInt;
        /// <summary>淨空區加進原版「禁止屋頂」區。</summary>
        private bool noRoof = true;

        private static readonly List<Pawn> tmpPawns = new List<Pawn>();
        private static readonly List<IntVec3> tmpBlockers = new List<IntVec3>();

        public CompAirGate Gate => gateInt ??= GetComp<CompAirGate>();

        /// <summary>跑道起飛的巡飛彈（def 掛 <see cref="CompMissileRackStorage"/>＋<see cref="CompMissileLauncher_Runway"/> 時）。</summary>
        public CompMissileRackStorage Munitions => GetComp<CompMissileRackStorage>();

        public bool HoldsMunition => Munitions is CompMissileRackStorage m && m.StoredCount > 0;

        /// <summary>停著飛機時不裝巡飛彈。</summary>
        public bool LoadBlocked => Spawned && ParkedAircraft != null;

        /// <summary>巡飛彈現在不能從這裡起飛的原因；可以時為 null。<paramref name="checkPawns"/>：淨空區有人也算。</summary>
        public string MunitionLaunchBlockedReason(bool checkPawns)
        {
            if (!Spawned || Gate == null) { return "FFF.Aerocraft.Gate.NoMap".Translate(); }
            if (ParkedAircraft != null) { return "FFF.Aerocraft.Runway.AircraftOnHead".Translate(); }
            if (AerocraftTakeoffRun.RunwayBusy(Map, Position)) { return "FFF.Aerocraft.Runway.TakeoffInProgress".Translate(); }
            AcceptanceReport clear = Gate.CheckClearCached(out _);
            if (!clear.Accepted) { return clear.Reason; }
            if (checkPawns && PawnsInCorridor() is List<Pawn> pawns && pawns.Count > 0) { return "FFF.Aerocraft.Runway.PawnsInWay".Translate(pawns[0].LabelShort); }
            return null;
        }

        public Thing Parent => this;
        public ThingOwner HeldContainer => null;
        public Rot4 LaunchRotation => Rotation;
        public IntVec3 LaunchCell => Position;

        /// <summary>完全停在跑道頭上的飛機。</summary>
        public Building_Aerocraft ParkedAircraft
        {
            get
            {
                if (!Spawned) { return null; }
                CellRect rect = this.OccupiedRect();
                foreach (IntVec3 c in rect)
                {
                    if (c.GetEdifice(Map) is Building_Aerocraft a && rect.Contains(a.OccupiedRect().Min) && rect.Contains(a.OccupiedRect().Max)) { return a; }
                }
                return null;
            }
        }

        /// <summary>降落彈從哪個方位進入地圖（「從哪裡來」）：淨空區遠端那一側。</summary>
        public float ApproachFrom => Gate == null ? Rotation.AsAngle : (Gate.InboundHeading + 180f) % 360f;

        /// <summary>淨空區裡的人（不算阻礙：起飛等待、降落復飛）。</summary>
        public List<Pawn> PawnsInCorridor()
        {
            tmpPawns.Clear();
            if (Spawned && Gate != null) { GateCorridor.Check(Map, Gate.Origin, Gate.OutboundHeading, Gate.Corridor, tmpBlockers, tmpPawns, this); }
            return tmpPawns;
        }

        public bool CanLaunch(out string reason)
        {
            reason = null;
            if (!Spawned || Gate == null) { reason = "FFF.Aerocraft.Gate.NoMap".Translate(); return false; }
            Building_Aerocraft parked = ParkedAircraft;
            if (parked == null) { reason = "FFF.Aerocraft.Runway.NoAircraft".Translate(); return false; }
            if (HoldsMunition) { reason = "FFF.Aerocraft.Runway.MunitionOnHead".Translate(); return false; }
            if (AerocraftTakeoffRun.RunwayBusy(Map, Position)) { reason = "FFF.Aerocraft.Runway.TakeoffInProgress".Translate(); return false; }
            if (parked.Rotation != Rotation) { reason = "FFF.Aerocraft.Runway.WrongFacing".Translate(); return false; }
            if (PawnsInCorridor().Count > 0) { reason = "FFF.Aerocraft.Runway.PawnsInWay".Translate(tmpPawns[0].LabelShort); return false; }
            return true;
        }

        /// <summary>降落時停放的位置：跑道頭正前方的淨空區，機頭朝跑道頭。</summary>
        public IntVec3 LandingCell(ThingDef aircraftDef)
        {
            int ahead = def.size.z / 2 + 1 + aircraftDef.size.z / 2;
            return Position + new IntVec3(0, 0, ahead).RotatedBy(Rotation);
        }

        public Rot4 LandingRotation => Rotation.Opposite;

        /// <summary>
        /// 能不能讓 <paramref name="airframe"/> 降落：閘門接受、淨空區沒有阻礙（停著的飛機也算阻礙）、停放位置合法。人員不算（<paramref name="pawnsInWay"/> 另外回報）。
        /// </summary>
        public bool CanReceive(Thing airframe, out bool pawnsInWay, out string reason)
        {
            pawnsInWay = false;
            reason = null;
            if (!Spawned || Gate == null || Gate.Kind == AirGateKind.Launch) { reason = "no landing gate"; return false; }
            if (!Gate.Accepts(airframe, out reason)) { return false; }
            AcceptanceReport clear = GateCorridor.Check(Map, Gate.Origin, Gate.OutboundHeading, Gate.Corridor, tmpBlockers, tmpPawns, this);
            if (!clear.Accepted) { reason = clear.Reason; return false; }
            pawnsInWay = tmpPawns.Count > 0;
            return true;
        }

        /// <summary>找 <paramref name="faction"/> 能接 <paramref name="airframe"/> 的跑道頭，以淨空區方向最接近世界進場方位者優先。</summary>
        public static Building_AerocraftRunwayHead FindFor(Map map, Thing airframe, Faction faction, float? worldApproachFrom, out bool pawnsInWay)
        {
            pawnsInWay = false;
            MapComponent_AirGates gates = map?.GetComponent<MapComponent_AirGates>();
            if (gates == null) { return null; }
            Building_AerocraftRunwayHead best = null;
            bool bestPawns = false;
            float bestScore = float.MaxValue;
            foreach (IAirGate gate in gates.Gates)
            {
                if (!(gate.Parent is Building_AerocraftRunwayHead head) || head.Faction != faction) { continue; }
                if (!head.CanReceive(airframe, out bool pawns, out _)) { continue; }
                // 有人的跑道排在沒人的後面。
                float score = (pawns ? 1000f : 0f) + (worldApproachFrom.HasValue ? Mathf.Abs(Mathf.DeltaAngle(head.ApproachFrom, worldApproachFrom.Value)) : 0f);
                if (best == null || score < bestScore)
                {
                    best = head;
                    bestScore = score;
                    bestPawns = pawns;
                }
            }
            pawnsInWay = bestPawns;
            return best;
        }

        // ── 禁止屋頂區 ─────────────────────────────────────────────────────

        private IEnumerable<IntVec3> CorridorCells()
        {
            List<IntVec3> ground = new List<IntVec3>(), climb = new List<IntVec3>();
            if (Gate != null) { GateCorridor.Cells(Map, Gate.Origin, Gate.OutboundHeading, Gate.Corridor, ground, climb); }
            foreach (IntVec3 c in ground) { yield return c; }
            foreach (IntVec3 c in climb) { yield return c; }
        }

        private void ApplyNoRoof(bool add)
        {
            if (!Spawned) { return; }
            Area_NoRoof area = Map.areaManager.NoRoof;
            if (area == null) { return; }
            foreach (IntVec3 c in CorridorCells()) { area[c] = add; }
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            if (!respawningAfterLoad && noRoof) { ApplyNoRoof(true); }
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo g in base.GetGizmos()) { yield return g; }
            if (Faction != Faction.OfPlayer) { yield break; }
            yield return new Command_Toggle
            {
                defaultLabel = "FFF.Aerocraft.Runway.NoRoof".Translate(),
                defaultDesc = "FFF.Aerocraft.Runway.NoRoofDesc".Translate(),
                icon = ContentFinder<Texture2D>.Get("UI/Designators/NoRoofArea", false),
                isActive = () => noRoof,
                toggleAction = () =>
                {
                    noRoof = !noRoof;
                    ApplyNoRoof(noRoof);
                },
            };
        }

        public override string GetInspectString()
        {
            string s = base.GetInspectString();
            Building_Aerocraft parked = ParkedAircraft;
            if (parked != null)
            {
                string line = parked.Rotation == Rotation ? "FFF.Aerocraft.Runway.Parked".Translate(parked.LabelShort) : "FFF.Aerocraft.Runway.ParkedWrongFacing".Translate(parked.LabelShort);
                s = s.NullOrEmpty() ? line : s + "\n" + line;
            }
            return s;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref noRoof, "noRoof", true);
        }
    }

    /// <summary>機庫停機坪：自行起降型飛機推上去停放、整補。非 edifice 的地面建築，可以蓋在有屋頂的房間裡。</summary>
    public class Building_AerocraftHangarPad : Building
    {
        public Building_Aerocraft ParkedAircraft
        {
            get
            {
                if (!Spawned) { return null; }
                foreach (IntVec3 c in this.OccupiedRect())
                {
                    if (c.GetEdifice(Map) is Building_Aerocraft a) { return a; }
                }
                return null;
            }
        }
    }

    /// <summary>
    /// 自行起降型飛機（建築）：停在跑道頭或停機坪上；停在跑道頭上、機頭朝跑道方向時可以起飛。
    /// 油箱是機體上的原版 <see cref="CompRefuelable"/>（見 <see cref="CompAerocraft.Tank"/>），殖民者照原版加油。耐久用原版維修。
    /// </summary>
    public class Building_Aerocraft : Building
    {
        private CompAerocraft compInt;

        public CompAerocraft Aerocraft => compInt ??= GetComp<CompAerocraft>();

        /// <summary>機體之外再印上掛點的飛彈與砲莢（<see cref="AerocraftHardpointSpec.graphicData"/>）。</summary>
        public override void Print(SectionLayer layer)
        {
            base.Print(layer);
            AerocraftHardpointRenderer.Print(layer, Aerocraft, DrawPos, Rotation.AsAngle, def.graphicData?.drawSize.x ?? 1f);
        }

        /// <summary>完全停在上面的跑道頭。</summary>
        public Building_AerocraftRunwayHead RunwayHead
        {
            get
            {
                if (!Spawned) { return null; }
                foreach (Thing t in Position.GetThingList(Map))
                {
                    if (t is Building_AerocraftRunwayHead head && head.ParkedAircraft == this) { return head; }
                }
                return null;
            }
        }

        /// <summary>停放位置是否在某條跑道的淨空區裡（擋住那條跑道）。</summary>
        public Building_AerocraftRunwayHead BlockedRunway
        {
            get
            {
                if (!Spawned) { return null; }
                MapComponent_AirGates gates = Map.GetComponent<MapComponent_AirGates>();
                if (gates == null) { return null; }
                CellRect rect = this.OccupiedRect();
                foreach (IAirGate gate in gates.Gates)
                {
                    if (!(gate.Parent is Building_AerocraftRunwayHead head)) { continue; }
                    if (GateCorridor.OverlapsGround(Map, gate.Origin, gate.OutboundHeading, gate.Corridor, rect)) { return head; }
                }
                return null;
            }
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo g in base.GetGizmos()) { yield return g; }
            if (Faction != Faction.OfPlayer || !Spawned) { yield break; }
            bool vtol = AerocraftVtol.IsVtol(def);
            Building vtolSpot = vtol ? AerocraftVtol.SpotUnder(this) : null;
            Building_AerocraftRunwayHead head = vtol ? null : RunwayHead;
            if (vtolSpot != null)
            {
                yield return AerocraftSortie.LaunchCommand(new AerocraftVtolMount(vtolSpot, this), this);
            }
            else if (head != null)
            {
                yield return AerocraftSortie.LaunchCommand(head, this);
            }
            else
            {
                Command_Action cmd = new Command_Action
                {
                    defaultLabel = "FFF.Aerocraft.Sortie.Label".Translate(),
                    defaultDesc = "FFF.Aerocraft.Sortie.Desc".Translate(),
                    icon = AerocraftTex.TakeOff,
                };
                cmd.Disable((vtol ? "FFF.Aerocraft.Vtol.NotOnPad" : "FFF.Aerocraft.Runway.NotOnRunway").Translate());
                yield return cmd;
            }
            CompAerocraft comp = Aerocraft;
            if (AerocraftRefit.OverhaulCommand(this, comp) is Gizmo overhaul) { yield return overhaul; }
        }

        public override string GetInspectString()
        {
            string s = base.GetInspectString();
            CompAerocraft a = Aerocraft;
            List<string> lines = new List<string>();
            if (a != null)
            {
                foreach (AerocraftHardpoint h in AerocraftHardpoints.Pods(a)) { lines.Add("FFF.Aerocraft.Pod.InspectLine".Translate(h.slot + 1, h.pod.LabelCap, AerocraftHardpoints.PodStatus(h))); }
                if (a.State.overhaulRequested) { lines.Add("FFF.Aerocraft.Refit.OverhaulPending".Translate()); }
            }
            if (!AerocraftVtol.IsVtol(def) && RunwayHead is Building_AerocraftRunwayHead head && head.Rotation != Rotation) { lines.Add("FFF.Aerocraft.Runway.TurnToTakeOff".Translate()); }
            if (BlockedRunway != null) { lines.Add("FFF.Aerocraft.Runway.BlockingRunway".Translate()); }
            foreach (string l in lines) { s = s.NullOrEmpty() ? l : s + "\n" + l; }
            return s;
        }
    }

    /// <summary>飛機只能停在跑道頭或停機坪上（垂直起降型也能停起降坪；整架落在同一座上）。建造與推移都套用。</summary>
    public class PlaceWorker_AerocraftParking : PlaceWorker
    {
        public override AcceptanceReport AllowsPlacing(BuildableDef checkingDef, IntVec3 loc, Rot4 rot, Map map, Thing thingToIgnore = null, Thing thing = null)
        {
            CellRect rect = GenAdj.OccupiedRect(loc, rot, checkingDef.Size);
            bool vtol = checkingDef is ThingDef td && AerocraftVtol.IsVtol(td);
            foreach (Thing t in loc.GetThingList(map))
            {
                // 起降坪只給垂直起降型；跑道頭與機庫停機坪兩型都能停。
                if (!(t is Building_AerocraftRunwayHead) && !(t is Building_AerocraftHangarPad) && !(vtol && t is Building_AerocraftVtolPad)) { continue; }
                CellRect pad = t.OccupiedRect();
                if (!pad.Contains(rect.Min) || !pad.Contains(rect.Max)) { continue; }
                if (t is Building_AerocraftRunwayHead head && head.HoldsMunition) { return "FFF.Aerocraft.Runway.MunitionOnHead".Translate(); }
                return true;
            }
            return "FFF.Aerocraft.Runway.MustPark".Translate();
        }
    }

    /// <summary>放跑道頭時畫出淨空區；淨空區出界時不能放，有阻礙只畫紅格提醒。</summary>
    public class PlaceWorker_AerocraftRunwayHead : PlaceWorker
    {
        private static readonly List<IntVec3> ground = new List<IntVec3>(), climb = new List<IntVec3>(), outside = new List<IntVec3>();

        private static bool Corridor(BuildableDef def, IntVec3 center, Rot4 rot, out IntVec3 origin, out float heading, out GateCorridorSpec spec)
        {
            CompProperties_AirGate p = (def as ThingDef)?.GetCompProperties<CompProperties_AirGate>();
            origin = center + (p?.originOffset ?? IntVec3.Zero).RotatedBy(rot);
            heading = ((rot.AsAngle + (p?.headingOffset ?? 0f)) % 360f + 360f) % 360f;
            spec = p?.corridor;
            return spec != null;
        }

        public override AcceptanceReport AllowsPlacing(BuildableDef checkingDef, IntVec3 loc, Rot4 rot, Map map, Thing thingToIgnore = null, Thing thing = null)
        {
            if (!Corridor(checkingDef, loc, rot, out IntVec3 origin, out float heading, out GateCorridorSpec spec)) { return true; }
            GateCorridor.Cells(map, origin, heading, spec, ground, climb, outside);
            return outside.Count > 0 ? (AcceptanceReport)"FFF.Aerocraft.Gate.OutOfBounds".Translate() : true;
        }

        public override void DrawGhost(ThingDef def, IntVec3 center, Rot4 rot, Color ghostCol, Thing thing = null)
        {
            if (!Corridor(def, center, rot, out IntVec3 origin, out float heading, out GateCorridorSpec spec)) { return; }
            GateCorridor.Draw(Find.CurrentMap, origin, heading, spec, true, thing);
        }
    }

    /// <summary>跑道淨空區裡停著飛機（降落後還沒推走）。</summary>
    [FFF_Feature(FFF_AerospaceFeatures.Aerocraft)]
    public class Alert_AircraftOnRunway : Alert
    {
        private readonly List<GlobalTargetInfo> culprits = new List<GlobalTargetInfo>();

        public Alert_AircraftOnRunway()
        {
            defaultLabel = "FFF.Aerocraft.Runway.AlertLabel".Translate();
            defaultPriority = AlertPriority.Medium;
        }

        public override TaggedString GetExplanation() => "FFF.Aerocraft.Runway.AlertDesc".Translate();

        public override AlertReport GetReport()
        {
            culprits.Clear();
            List<Map> maps = Find.Maps;
            for (int m = 0; m < maps.Count; m++)
            {
                if (!maps[m].IsPlayerHome || !HasRunway(maps[m])) { continue; }
                foreach (Building_Aerocraft a in maps[m].listerBuildings.AllBuildingsColonistOfClass<Building_Aerocraft>())
                {
                    if (a.BlockedRunway != null) { culprits.Add(a); }
                }
            }
            return AlertReport.CulpritsAre(culprits);
        }

        /// <summary>沒有跑道就不必在全部建築裡找飛機。</summary>
        private static bool HasRunway(Map map)
        {
            MapComponent_AirGates gates = map.GetComponent<MapComponent_AirGates>();
            if (gates == null) { return false; }
            for (int i = 0; i < gates.Gates.Count; i++)
            {
                if (gates.Gates[i].Parent is Building_AerocraftRunwayHead) { return true; }
            }
            return false;
        }
    }
}
