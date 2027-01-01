using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>出擊閘門的用途。</summary>
    public enum AirGateKind
    {
        Launch,
        Recover,
        Both,
    }

    /// <summary>
    /// 閘門的淨空範圍。水平閘門（跑道、彈射架）是從原點沿出發方位延伸的長條：前段 <see cref="length"/> 是地面滑跑／彈射段，
    /// 套用全部阻擋規則；後段 <see cref="climbLength"/> 是爬升段，只有屋頂與高的東西會擋。垂直閘門（起降墊）是半徑 <see cref="radius"/> 的圓柱，只有屋頂、樹與高的東西會擋。
    /// </summary>
    public class GateCorridorSpec
    {
        public float length = 12f;
        public float climbLength = 16f;
        public float width = 3f;
        public bool vertical;
        public float radius = 2.5f;

        /// <summary>爬升段被擋的物件最低填充率（牆、樹、高建築）。</summary>
        public float climbBlockFillPercent = 0.5f;
    }

    /// <summary>
    /// 出擊與回收閘門：跑道、彈射架、起降墊、地圖邊（<see cref="EdgeGate"/>）。方位一律 0 = 北、順時針（與飛彈進入方位相同）。
    /// </summary>
    public interface IAirGate
    {
        /// <summary>閘門所在的建築；地圖邊閘門為 null。</summary>
        Thing Parent { get; }

        Map Map { get; }

        AirGateKind Kind { get; }

        /// <summary>滑跑起點／起降墊中心。</summary>
        IntVec3 Origin { get; }

        /// <summary>起飛後的飛行方位。</summary>
        float OutboundHeading { get; }

        /// <summary>降落時的飛行方位（飛機沿這個方位接近並落地）。</summary>
        float InboundHeading { get; }

        GateCorridorSpec Corridor { get; }

        /// <summary>這個閘門能不能起降 <paramref name="aircraft"/>（尺寸、類型）；不行時 <paramref name="reason"/> 給玩家看。</summary>
        bool Accepts(Thing aircraft, out string reason);

        /// <summary>淨空檢查；擋路的格子放進 <paramref name="blockers"/>（不含人員，人員只會讓飛機等待）。</summary>
        AcceptanceReport CheckClear(out List<IntVec3> blockers);

        /// <summary>畫出淨空範圍；<paramref name="withBlockers"/> 時把擋路的格子標紅。</summary>
        void DrawCorridor(bool withBlockers);

        /// <summary>垂直起降墊：只接受能垂直起降的機體。</summary>
        bool IsVertical => Corridor?.vertical ?? false;

        /// <summary>垂直閘門需要的淨空半徑。</summary>
        float RequiredClearRadius => Corridor?.vertical == true ? Corridor.radius : 0f;

        /// <summary>即將使用（有排定的起降）：淨空不足時要警示玩家。</summary>
        bool InUse => false;
    }

    /// <summary>淨空判定的共用規則，閘門實作都走這裡，畫面與邏輯看到的是同一組格子。</summary>
    public static class GateCorridor
    {
        public static readonly Color CorridorColor = new Color(0.45f, 0.8f, 1f);
        public static readonly Color ClimbColor = new Color(0.45f, 0.8f, 1f, 0.45f);
        public static readonly Color BlockerColor = new Color(1f, 0.25f, 0.2f);

        /// <summary>
        /// 範圍內的格子。<paramref name="ground"/> 是全部規則都套用的段落（水平閘門的滑跑段、垂直閘門的整個圓），
        /// <paramref name="climb"/> 是只看高障礙的爬升段。超出地圖的滑跑格會放進 <paramref name="outOfBounds"/>。
        /// </summary>
        public static void Cells(Map map, IntVec3 origin, float heading, GateCorridorSpec spec,
            List<IntVec3> ground, List<IntVec3> climb, List<IntVec3> outOfBounds = null)
        {
            ground.Clear();
            climb?.Clear();
            outOfBounds?.Clear();
            if (map == null || spec == null) { return; }
            if (spec.vertical)
            {
                foreach (IntVec3 c in GenRadial.RadialCellsAround(origin, spec.radius, true))
                {
                    if (c.InBounds(map)) { ground.Add(c); }
                    else { outOfBounds?.Add(c); }
                }
                return;
            }
            Vector3 d = MissileMapEntryUtility.HeadingVector(heading);
            Vector3 n = new Vector3(d.z, 0f, -d.x);
            float half = Mathf.Max(0.5f, spec.width * 0.5f);
            float total = spec.length + Mathf.Max(0f, spec.climbLength);
            Vector3 o = origin.ToVector3Shifted();
            Vector3 far = o + d * total;
            int minX = Mathf.FloorToInt(Mathf.Min(o.x, far.x) - half - 1f), maxX = Mathf.CeilToInt(Mathf.Max(o.x, far.x) + half + 1f);
            int minZ = Mathf.FloorToInt(Mathf.Min(o.z, far.z) - half - 1f), maxZ = Mathf.CeilToInt(Mathf.Max(o.z, far.z) + half + 1f);
            for (int x = minX; x <= maxX; x++)
            {
                for (int z = minZ; z <= maxZ; z++)
                {
                    IntVec3 c = new IntVec3(x, 0, z);
                    Vector3 v = c.ToVector3Shifted() - o;
                    float along = v.x * d.x + v.z * d.z;
                    float side = Mathf.Abs(v.x * n.x + v.z * n.z);
                    if (along < -0.5f || along > total || side > half) { continue; }
                    bool inGround = along <= spec.length;
                    if (!c.InBounds(map))
                    {
                        if (inGround) { outOfBounds?.Add(c); }
                        continue;
                    }
                    if (inGround) { ground.Add(c); }
                    else { climb?.Add(c); }
                }
            }
        }

        /// <summary>
        /// <paramref name="rect"/> 是否有任何一格落在 <see cref="Cells"/> 的 ground 段裡（判定條件必須與它一致）。
        /// 只檢查 rect 自己的格子，成本與跑道長度無關，提示可以頻繁呼叫。
        /// </summary>
        public static bool OverlapsGround(Map map, IntVec3 origin, float heading, GateCorridorSpec spec, CellRect rect)
        {
            if (map == null || spec == null) { return false; }
            Vector3 d = MissileMapEntryUtility.HeadingVector(heading);
            Vector3 n = new Vector3(d.z, 0f, -d.x);
            float half = Mathf.Max(0.5f, spec.width * 0.5f);
            Vector3 o = origin.ToVector3Shifted();
            foreach (IntVec3 c in rect)
            {
                if (!c.InBounds(map)) { continue; }
                if (spec.vertical)
                {
                    if ((c - origin).LengthHorizontal <= spec.radius) { return true; }
                    continue;
                }
                Vector3 v = c.ToVector3Shifted() - o;
                float along = v.x * d.x + v.z * d.z;
                float side = Mathf.Abs(v.x * n.x + v.z * n.z);
                if (along >= -0.5f && along <= spec.length && side <= half) { return true; }
            }
            return false;
        }

        /// <summary>滑跑段（或起降墊）上這格是否擋路：屋頂、不可站立的地形、樹、碎石、立起來的建築（平貼地面的地板類設施不算）。<paramref name="ignore"/> 是閘門自己的建築。</summary>
        public static bool BlocksGround(Map map, IntVec3 c, Thing ignore = null)
        {
            if (map.roofGrid.Roofed(c)) { return true; }
            TerrainDef terrain = c.GetTerrain(map);
            if (terrain == null || terrain.passability == Traversability.Impassable) { return true; }
            List<Thing> things = c.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                Thing t = things[i];
                if (t is Pawn || t == ignore) { continue; }
                if (t is Plant plant) { if (plant.def.plant != null && plant.def.plant.IsTree) { return true; } continue; }
                if (t.def.category == ThingCategory.Building)
                {
                    if (t.def.passability == Traversability.Standable && t.def.fillPercent < 0.2f) { continue; }
                    return true;
                }
                if (t.def.category == ThingCategory.Item && t.def.passability != Traversability.Standable) { return true; } // 碎石
            }
            return false;
        }

        /// <summary>爬升段：只有屋頂與夠高的東西會擋。</summary>
        public static bool BlocksClimb(Map map, IntVec3 c, GateCorridorSpec spec, Thing ignore = null)
        {
            if (map.roofGrid.Roofed(c)) { return true; }
            List<Thing> things = c.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                Thing t = things[i];
                if (t is Pawn || t == ignore) { continue; }
                if (t is Plant plant) { if (plant.def.plant != null && plant.def.plant.IsTree) { return true; } continue; }
                if (t.def.category == ThingCategory.Building && t.def.fillPercent >= spec.climbBlockFillPercent) { return true; }
            }
            return false;
        }

        /// <summary>完整淨空檢查。人員不算阻擋（飛機等待），但會放進 <paramref name="pawns"/>。</summary>
        public static AcceptanceReport Check(Map map, IntVec3 origin, float heading, GateCorridorSpec spec,
            List<IntVec3> blockers, List<Pawn> pawns = null, Thing ignore = null)
        {
            blockers.Clear();
            pawns?.Clear();
            if (map == null || spec == null) { return "FFF.Aerocraft.Gate.NoMap".Translate(); }
            List<IntVec3> ground = new List<IntVec3>(), climb = new List<IntVec3>(), outside = new List<IntVec3>();
            Cells(map, origin, heading, spec, ground, climb, outside);
            if (outside.Count > 0) { return "FFF.Aerocraft.Gate.OutOfBounds".Translate(); }
            for (int i = 0; i < ground.Count; i++)
            {
                // 垂直閘門是柱狀淨空：只有屋頂、樹與高的東西會擋（地面上停著的飛機、低矮設施不算）。
                if (spec.vertical ? BlocksClimb(map, ground[i], spec, ignore) : BlocksGround(map, ground[i], ignore)) { blockers.Add(ground[i]); }
                if (pawns != null) { CollectPawns(map, ground[i], pawns); }
            }
            for (int i = 0; i < climb.Count; i++)
            {
                if (BlocksClimb(map, climb[i], spec, ignore)) { blockers.Add(climb[i]); }
            }
            return blockers.Count == 0 ? AcceptanceReport.WasAccepted : (AcceptanceReport)"FFF.Aerocraft.Gate.Blocked".Translate(blockers.Count);
        }

        private static void CollectPawns(Map map, IntVec3 c, List<Pawn> into)
        {
            List<Thing> things = c.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                if (things[i] is Pawn p && !into.Contains(p)) { into.Add(p); }
            }
        }

        private static readonly List<IntVec3> drawGround = new List<IntVec3>();
        private static readonly List<IntVec3> drawClimb = new List<IntVec3>();
        private static readonly List<IntVec3> drawBlockers = new List<IntVec3>();

        /// <summary>畫出範圍（滑跑段實線色、爬升段淡色），需要時把擋路的格子標紅。</summary>
        public static void Draw(Map map, IntVec3 origin, float heading, GateCorridorSpec spec, bool withBlockers, Thing ignore = null)
        {
            if (map == null || spec == null || map != Find.CurrentMap) { return; }
            Cells(map, origin, heading, spec, drawGround, drawClimb);
            if (drawGround.Count > 0) { GenDraw.DrawFieldEdges(drawGround, CorridorColor); }
            if (drawClimb.Count > 0) { GenDraw.DrawFieldEdges(drawClimb, ClimbColor); }
            if (!withBlockers) { return; }
            Check(map, origin, heading, spec, drawBlockers, ignore: ignore);
            if (drawBlockers.Count > 0) { GenDraw.DrawFieldEdges(drawBlockers, BlockerColor); }
        }
    }

    /// <summary>
    /// 地圖邊閘門：沒有跑道的機體從地圖邊進出（例：從地圖外直接進入盤旋或離開）。原點是從地圖中心沿方位射到邊緣、往內縮一格的格子；
    /// 高空進出，不做淨空檢查。
    /// </summary>
    public sealed class EdgeGate : IAirGate
    {
        private static readonly GateCorridorSpec EdgeSpec = new GateCorridorSpec { length = 0f, climbLength = 0f, width = 1f };

        public Map Map { get; }
        public IntVec3 Origin { get; }
        public float OutboundHeading { get; }
        public float InboundHeading => (OutboundHeading + 180f) % 360f;
        public Thing Parent => null;
        public AirGateKind Kind => AirGateKind.Both;
        public GateCorridorSpec Corridor => EdgeSpec;

        private EdgeGate(Map map, IntVec3 origin, float outbound)
        {
            Map = map;
            Origin = origin;
            OutboundHeading = outbound;
        }

        /// <summary>朝 <paramref name="heading"/> 離開地圖（或從反方向進來）的邊緣閘門。</summary>
        public static EdgeGate ForHeading(Map map, float heading)
        {
            heading = (heading % 360f + 360f) % 360f;
            Vector3 center = map.Center.ToVector3Shifted();
            Vector3 edge = MissileMapEntryUtility.InsetFromEdge(map.Size, MissileMapEntryUtility.EdgePoint(map.Size, center, heading), 1f);
            IntVec3 cell = edge.ToIntVec3().ClampInsideMap(map);
            return new EdgeGate(map, cell, heading);
        }

        public bool Accepts(Thing aircraft, out string reason)
        {
            reason = null;
            return true;
        }

        public AcceptanceReport CheckClear(out List<IntVec3> blockers)
        {
            blockers = new List<IntVec3>();
            return AcceptanceReport.WasAccepted;
        }

        public void DrawCorridor(bool withBlockers)
        {
            if (Map != Find.CurrentMap) { return; }
            Vector3 from = Origin.ToVector3Shifted();
            Vector3 to = from - MissileMapEntryUtility.HeadingVector(OutboundHeading) * 8f;
            GenDraw.DrawLineBetween(to, from, SimpleColor.Cyan);
            GenDraw.DrawTargetHighlight(new LocalTargetInfo(Origin));
        }
    }
}
