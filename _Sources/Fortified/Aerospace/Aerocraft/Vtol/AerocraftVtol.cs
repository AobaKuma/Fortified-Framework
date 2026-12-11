using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 垂直起降坪（docs §5.11）：VTOL 停在上面就能垂直起飛；返航時近垂直落到坪上，朝向＝坪的朝向。
    /// 閘門是 <see cref="CompAirGate"/>（<see cref="AirGateKind.Both"/>、<c>corridor.vertical</c>）：坪中心外擴 <c>radius</c> 的柱狀淨空。非 edifice 的地面建築。
    /// </summary>
    public class Building_AerocraftVtolPad : Building
    {
        private CompAirGate gateInt;

        public CompAirGate Gate => gateInt ??= GetComp<CompAirGate>();

        /// <summary>停在坪上的飛機（佔地任何一格在坪上就算）。</summary>
        public Building_Aerocraft ParkedAircraft => AerocraftVtol.AircraftOn(this);

        public override string GetInspectString()
        {
            string s = base.GetInspectString();
            Building_Aerocraft parked = ParkedAircraft;
            if (parked == null) { return s; }
            string line = "FFF.Aerocraft.Runway.Parked".Translate(parked.LabelShort);
            return s.NullOrEmpty() ? line : s + "\n" + line;
        }
    }

    /// <summary>
    /// VTOL 的起飛點：停放位置（起降坪、跑道頭、機庫停機坪）＋飛機。起降坪用它自己的垂直閘門；跑道頭與機庫停機坪沒有垂直閘門，
    /// 柱狀淨空由 <see cref="CanLaunch"/> 用機體的 <see cref="AerocraftVtolSpec.clearRadius"/> 檢查。
    /// </summary>
    public class AerocraftVtolMount : IAerocraftLaunchMount
    {
        private readonly Building spot;
        private readonly Building_Aerocraft plane;

        public AerocraftVtolMount(Building spot, Building_Aerocraft plane)
        {
            this.spot = spot;
            this.plane = plane;
        }

        public Thing Parent => spot;
        public ThingOwner HeldContainer => null;
        public Rot4 LaunchRotation => plane.Rotation;
        public IntVec3 LaunchCell => plane.Position;
        public IAirGate Gate => (spot as Building_AerocraftVtolPad)?.Gate;

        public bool CanLaunch(out string reason)
        {
            reason = null;
            if (spot == null || !spot.Spawned || !plane.Spawned) { reason = "FFF.Aerocraft.Gate.NoMap".Translate(); return false; }
            if (AerocraftVtol.SpotUnder(plane) != spot) { reason = "FFF.Aerocraft.Vtol.NotOnPad".Translate(); return false; }
            AerocraftExtension ext = AerocraftExtension.Of(plane.def);
            if (ext?.vtol != null && plane.Aerocraft != null && plane.Aerocraft.Tank.Fuel < ext.vtol.verticalFuelCost)
            {
                reason = "FFF.Aerocraft.Sortie.LowFuel".Translate();
                return false;
            }
            List<Pawn> pawns = new List<Pawn>();
            AcceptanceReport clear = AerocraftVtol.CheckColumn(spot.Map, plane.Position, plane.def, spot, pawns);
            if (!clear.Accepted) { reason = clear.Reason; return false; }
            if (pawns.Count > 0) { reason = "FFF.Aerocraft.Runway.PawnsInWay".Translate(pawns[0].LabelShort); return false; }
            return true;
        }
    }

    /// <summary>VTOL 的共用規則：停放位置、柱狀淨空、降落點選擇、野外降落。</summary>
    public static class AerocraftVtol
    {
        private static readonly List<IntVec3> tmpBlockers = new List<IntVec3>();

        public static bool IsVtol(ThingDef def) => AerocraftExtension.Of(def)?.kind == AerocraftKind.Vtol;

        /// <summary>機體的柱狀淨空：佔地半寬＋<see cref="AerocraftVtolSpec.clearRadius"/>。</summary>
        public static GateCorridorSpec ColumnSpec(ThingDef aircraft)
        {
            AerocraftExtension ext = AerocraftExtension.Of(aircraft);
            float half = Mathf.Max(aircraft.size.x, aircraft.size.z) * 0.5f;
            return new GateCorridorSpec { vertical = true, radius = half + (ext?.vtol?.clearRadius ?? 2f) };
        }

        /// <summary>
        /// 以 <paramref name="center"/> 為中心的柱狀淨空（同垂直閘門的規則：屋頂、樹、高的東西擋；人放進 <paramref name="pawns"/>）。
        /// 出界不擋（野外降落可以貼邊）。
        /// </summary>
        public static AcceptanceReport CheckColumn(Map map, IntVec3 center, ThingDef aircraft, Thing ignore, List<Pawn> pawns)
        {
            pawns?.Clear();
            if (map == null) { return "FFF.Aerocraft.Gate.NoMap".Translate(); }
            GateCorridorSpec spec = ColumnSpec(aircraft);
            int blocked = 0;
            foreach (IntVec3 c in GenRadial.RadialCellsAround(center, spec.radius, true))
            {
                if (!c.InBounds(map)) { continue; }
                if (GateCorridor.BlocksClimb(map, c, spec, ignore)) { blocked++; }
                if (pawns == null) { continue; }
                List<Thing> things = c.GetThingList(map);
                for (int i = 0; i < things.Count; i++)
                {
                    if (things[i] is Pawn p && !pawns.Contains(p)) { pawns.Add(p); }
                }
            }
            return blocked == 0 ? AcceptanceReport.WasAccepted : (AcceptanceReport)"FFF.Aerocraft.Gate.Blocked".Translate(blocked);
        }

        /// <summary>佔地和 <paramref name="spot"/> 重疊的飛機。</summary>
        public static Building_Aerocraft AircraftOn(Building spot)
        {
            if (spot == null || !spot.Spawned) { return null; }
            foreach (IntVec3 c in spot.OccupiedRect())
            {
                if (c.GetEdifice(spot.Map) is Building_Aerocraft a) { return a; }
            }
            return null;
        }

        /// <summary>完全停在上面的 VTOL 停放位置（起降坪、跑道頭、機庫停機坪）。</summary>
        public static Building SpotUnder(Building_Aerocraft plane)
        {
            if (plane == null || !plane.Spawned) { return null; }
            CellRect rect = plane.OccupiedRect();
            foreach (Thing t in plane.Position.GetThingList(plane.Map))
            {
                if (!(t is Building_AerocraftVtolPad) && !(t is Building_AerocraftRunwayHead) && !(t is Building_AerocraftHangarPad)) { continue; }
                CellRect r = t.OccupiedRect();
                if (r.Contains(rect.Min) && r.Contains(rect.Max)) { return (Building)t; }
            }
            return null;
        }

        /// <summary>
        /// 找降落點：先找起降坪（垂直閘門接受、淨空），再找跑道頭與屋頂開著的機庫停機坪（柱狀淨空）。位置上不能有飛機。
        /// 有人在淨空範圍內的位置排在沒人的後面；同級以起降坪優先、再以離 <paramref name="near"/> 近者優先。
        /// </summary>
        public static Building FindLandingSpot(Map map, Thing airframe, Faction faction, IntVec3 near, out IntVec3 cell, out Rot4 rot, out bool pawnsInWay)
        {
            cell = IntVec3.Invalid;
            rot = Rot4.North;
            pawnsInWay = false;
            if (map == null || airframe == null) { return null; }
            Building best = null;
            float bestScore = float.MaxValue;
            List<Pawn> pawns = new List<Pawn>();
            IntVec3 anchor = near.IsValid && near.InBounds(map) ? near : map.Center;
            foreach (Building b in map.listerBuildings.allBuildingsColonist)
            {
                if (b.Faction != faction) { continue; }
                int tier;
                if (b is Building_AerocraftVtolPad pad)
                {
                    if (pad.Gate == null || pad.ParkedAircraft != null || !pad.Gate.Accepts(airframe, out _)) { continue; }
                    if (!GateCorridor.Check(map, pad.Gate.Origin, pad.Gate.OutboundHeading, pad.Gate.Corridor, tmpBlockers, pawns, pad).Accepted) { continue; }
                    tier = 0;
                }
                else if (b is Building_AerocraftRunwayHead || b is Building_AerocraftHangarPad)
                {
                    if (AircraftOn(b) != null || !Fits(b, airframe.def)) { continue; }
                    if (!CheckColumn(map, b.Position, airframe.def, b, pawns).Accepted) { continue; }
                    tier = 1;
                }
                else { continue; }
                float score = (pawns.Count > 0 ? 100000f : 0f) + tier * 10000f + b.Position.DistanceToSquared(anchor) * 0.001f;
                if (best == null || score < bestScore)
                {
                    best = b;
                    bestScore = score;
                    pawnsInWay = pawns.Count > 0;
                }
            }
            if (best != null)
            {
                cell = best.Position;
                rot = best is Building_AerocraftHangarPad ? Rot4.North : best.Rotation;
            }
            return best;
        }

        private static bool Fits(Building spot, ThingDef aircraft)
        {
            IntVec2 size = spot.def.size;
            return aircraft.size.x <= size.x && aircraft.size.z <= size.z;
        }

        /// <summary>
        /// 野外降落點（D15）：佔地內可站立、沒有 edifice、沒有迷霧、不在著火的格子上，柱狀淨空（人不算，會被推開）。
        /// 從 <paramref name="near"/>（沒有就地圖中心）往外找最近的。
        /// </summary>
        public static bool TryFindFieldSpot(Map map, ThingDef aircraft, IntVec3 near, out IntVec3 cell)
        {
            cell = IntVec3.Invalid;
            IntVec3 anchor = near.IsValid && near.InBounds(map) ? near : map.Center;
            int margin = Mathf.Max(aircraft.size.x, aircraft.size.z) / 2 + 2;
            List<IntVec3> candidates = new List<IntVec3>();
            for (int x = margin; x < map.Size.x - margin; x += 2)
            {
                for (int z = margin; z < map.Size.z - margin; z += 2) { candidates.Add(new IntVec3(x, 0, z)); }
            }
            candidates.SortBy(c => c.DistanceToSquared(anchor));
            int tested = 0;
            foreach (IntVec3 c in candidates)
            {
                if (++tested > 3000) { break; }
                if (c.Fogged(map) || !FootprintFree(map, aircraft, c)) { continue; }
                if (!CheckColumn(map, c, aircraft, null, null).Accepted) { continue; }
                cell = c;
                return true;
            }
            return false;
        }

        private static bool FootprintFree(Map map, ThingDef aircraft, IntVec3 center)
        {
            foreach (IntVec3 c in GenAdj.OccupiedRect(center, Rot4.North, aircraft.size))
            {
                if (!c.InBounds(map) || !c.Standable(map) || c.GetEdifice(map) != null || c.ContainsStaticFire(map)) { return false; }
            }
            return true;
        }
    }

    /// <summary>起降坪放置：畫出柱狀淨空；範圍出界或頭上有屋頂時拒絕（起降坪不能放室內）。</summary>
    public class PlaceWorker_AerocraftVtolPad : PlaceWorker
    {
        private static readonly List<IntVec3> ground = new List<IntVec3>(), outside = new List<IntVec3>();

        public override AcceptanceReport AllowsPlacing(BuildableDef checkingDef, IntVec3 loc, Rot4 rot, Map map, Thing thingToIgnore = null, Thing thing = null)
        {
            GateCorridorSpec spec = (checkingDef as ThingDef)?.GetCompProperties<CompProperties_AirGate>()?.corridor;
            if (spec == null) { return true; }
            GateCorridor.Cells(map, loc, 0f, spec, ground, null, outside);
            if (outside.Count > 0) { return "FFF.Aerocraft.Gate.OutOfBounds".Translate(); }
            for (int i = 0; i < ground.Count; i++)
            {
                if (ground[i].Roofed(map)) { return "FFF.Aerocraft.Vtol.PadRoofed".Translate(); }
            }
            return true;
        }

        public override void DrawGhost(ThingDef def, IntVec3 center, Rot4 rot, Color ghostCol, Thing thing = null)
        {
            GateCorridorSpec spec = def.GetCompProperties<CompProperties_AirGate>()?.corridor;
            if (spec != null) { GateCorridor.Draw(Find.CurrentMap, center, 0f, spec, true, thing); }
        }
    }
}
