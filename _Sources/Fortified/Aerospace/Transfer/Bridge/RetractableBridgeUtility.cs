using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>臨時橋（<see cref="Building_RetractableBridge"/>）的跨距計算、降落選位預覽，以及船體分離 / 降落時的收放。</summary>
    public static class RetractableBridgeUtility
    {
        public static readonly Color SpanColor = Color.cyan;

        public static readonly Color LandingColor = Color.green;

        // ── 跨距 ─────────────────────────────────────────────────────────────

        /// <summary>能鋪橋面的空隙：這張地圖的虛空（太空、高空）或水面，上面沒有地基與建築。</summary>
        public static bool IsGap(IntVec3 c, Map map)
        {
            if (!c.InBounds(map) || map.terrainGrid.FoundationAt(c) != null || map.terrainGrid.UnderTerrainAt(c) != null)
            {
                return false;
            }
            TerrainDef terrain = map.terrainGrid.TerrainAt(c);
            return (terrain == TransferEnvironment.VoidTerrain(map) || terrain.IsWater) && c.GetEdifice(map) == null;
        }

        /// <summary>能當對岸：走得上去，而且不是空隙或別座橋的橋面。</summary>
        public static bool IsLanding(IntVec3 c, Map map)
        {
            return c.InBounds(map) && !IsGap(c, map) && !TemporaryDeck.Is(map.terrainGrid.FoundationAt(c)) && c.Walkable(map);
        }

        /// <summary>從 <paramref name="pos"/> 朝 <paramref name="rot"/> 看，現在能不能接到對岸。</summary>
        public static bool TryFindSpan(IntVec3 pos, Rot4 rot, Map map, int maxReach, List<IntVec3> span, out IntVec3 landing)
        {
            return TryFindSpan(pos, rot.FacingCell, maxReach, c => IsGap(c, map), c => IsLanding(c, map), span, out landing);
        }

        /// <summary>
        /// 從 <paramref name="origin"/> 往 <paramref name="step"/> 方向數：先是 1 到 <paramref name="maxReach"/> 格連續的空隙，
        /// 接著第一格必須是對岸。<paramref name="span"/> 是由近到遠的空隙格；接不到時也會留下數到的空隙格，供顯示用。
        /// </summary>
        public static bool TryFindSpan(IntVec3 origin, IntVec3 step, int maxReach, Func<IntVec3, bool> isGap, Func<IntVec3, bool> isLanding, List<IntVec3> span, out IntVec3 landing)
        {
            span.Clear();
            landing = IntVec3.Invalid;
            IntVec3 c = origin + step;
            while (span.Count < maxReach && isGap(c))
            {
                span.Add(c);
                c += step;
            }
            if (span.Count == 0 || !isLanding(c))
            {
                return false;
            }
            landing = c;
            return true;
        }

        private static List<Building_RetractableBridge> BridgesOn(Map map)
        {
            List<Building_RetractableBridge> list = new List<Building_RetractableBridge>();
            if (map != null)
            {
                list.AddRange(map.listerBuildings.AllBuildingsColonistOfClass<Building_RetractableBridge>());
            }
            return list;
        }

        // ── 降落選位預覽 ─────────────────────────────────────────────────────

        /// <summary>選位當下的一次預覽：船停在這裡時，哪些橋面會鋪出來、接到哪裡。</summary>
        public class LandingPreview
        {
            /// <summary>接得到對岸的橋面格。</summary>
            public readonly List<IntVec3> spanCells = new List<IntVec3>();

            /// <summary>對岸接上的格子。</summary>
            public readonly List<IntVec3> landingCells = new List<IntVec3>();

            /// <summary>接不到對岸的橋能伸到的範圍。</summary>
            public readonly List<IntVec3> unreachedCells = new List<IntVec3>();

            /// <summary>船上有幾座橋、其中幾座接得到。</summary>
            public int shipBridges;

            public int connected;

            public void Clear()
            {
                spanCells.Clear();
                landingCells.Clear();
                unreachedCells.Clear();
                shipBridges = 0;
                connected = 0;
            }

            public void Draw()
            {
                GenDraw.DrawFieldEdges(unreachedCells, ColorLibrary.Yellow);
                GenDraw.DrawFieldEdges(spanCells, SpanColor);
                GenDraw.DrawFieldEdges(landingCells, LandingColor);
            }
        }

        /// <summary>
        /// 算出船以 <paramref name="pivot"/> 轉 <paramref name="turns"/> 次、再平移 <paramref name="offset"/> 停到 <paramref name="dest"/> 時每座橋的展開範圍。
        /// 船上的橋接到目的地才算接上；目的地上已收起的橋若能接到這艘船，也一併列出。
        /// </summary>
        /// <param name="hull">轉好、尚未平移的船體格。</param>
        public static void BuildLandingPreview(Map shipMap, Map dest, HashSet<IntVec3> hull, IntVec3 pivot, int turns, IntVec3 offset, LandingPreview preview)
        {
            preview.Clear();
            Func<IntVec3, bool> inHull = c => hull.Contains(c - offset);
            Func<IntVec3, bool> gap = c => !inHull(c) && IsGap(c, dest);
            List<IntVec3> span = new List<IntVec3>();
            foreach (Building_RetractableBridge bridge in BridgesOn(shipMap))
            {
                preview.shipBridges++;
                IntVec3 pos = ShipRotationMath.RotateCell(bridge.Position, pivot, turns) + offset;
                Rot4 rot = ShipRotationMath.RotateRot(bridge.Rotation, turns);
                if (TryFindSpan(pos, rot.FacingCell, bridge.Ext.maxReach, gap, c => !inHull(c) && IsLanding(c, dest), span, out IntVec3 landing))
                {
                    preview.connected++;
                    preview.spanCells.AddRange(span);
                    preview.landingCells.Add(landing);
                }
                else
                {
                    preview.unreachedCells.AddRange(span);
                }
            }
            foreach (Building_RetractableBridge bridge in BridgesOn(dest))
            {
                if (bridge.State == RetractableBridgeState.Retracted && !inHull(bridge.Position)
                    && TryFindSpan(bridge.Position, bridge.Rotation.FacingCell, bridge.Ext.maxReach, gap, c => inHull(c) && WalkableOnShip(c), span, out IntVec3 landing))
                {
                    preview.spanCells.AddRange(span);
                    preview.landingCells.Add(landing);
                }
            }

            bool WalkableOnShip(IntVec3 c)
            {
                IntVec3 onShip = ShipRotationMath.RotateCell(c - offset, pivot, -turns);
                return onShip.InBounds(shipMap) && onShip.Walkable(shipMap);
            }
        }

        // ── 起飛與降落 ───────────────────────────────────────────────────────

        /// <summary>這座橋在一艘起飛倒數中的轉移船上。</summary>
        public static bool OnDepartingShip(Building_RetractableBridge bridge)
        {
            MapComponent_PileNetwork piles = MapComponent_PileNetwork.For(bridge.MapHeld);
            if (piles == null)
            {
                return false;
            }
            List<CompTransferConsole> consoles = piles.Consoles;
            for (int i = 0; i < consoles.Count; i++)
            {
                if (consoles[i].State == TransferConsoleState.Countdown && consoles[i].Network?.Footprint.Contains(bridge.Position) == true)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>起飛倒數開始：船上的橋逐格收起。分離時還沒收完的由 <see cref="CollapseTouching"/> 處理。</summary>
        public static void RetractAll(Map map, ICollection<IntVec3> hull)
        {
            foreach (Building_RetractableBridge bridge in BridgesOn(map))
            {
                if (hull.Contains(bridge.Position))
                {
                    bridge.Retract();
                }
            }
        }

        /// <summary>
        /// 船體即將搬離這張地圖：橋座、橋面或對岸在船體上的橋立刻收回。
        /// 橋上的人退到橋座那一側（橋座在船上就上船，否則留在原地）。
        /// </summary>
        public static void CollapseTouching(Map map, ICollection<IntVec3> hull)
        {
            foreach (Building_RetractableBridge bridge in BridgesOn(map))
            {
                if (bridge.State == RetractableBridgeState.Retracted)
                {
                    continue;
                }
                bool onHull = hull.Contains(bridge.Position);
                bool touches = onHull || hull.Contains(bridge.Landing);
                for (int i = 0; i < bridge.LaidCells && !touches; i++)
                {
                    touches = hull.Contains(bridge.Span[i]);
                }
                if (touches)
                {
                    bridge.Collapse(c => hull.Contains(c) == onHull);
                }
            }
        }

        /// <summary>降落完成：船上設成自動展開、而且接得到船外的橋開始展開。</summary>
        public static void ExtendAfterLanding(Map map, ICollection<IntVec3> landedHull)
        {
            List<IntVec3> span = new List<IntVec3>();
            foreach (Building_RetractableBridge bridge in BridgesOn(map))
            {
                if (bridge.AutoExtend && bridge.State == RetractableBridgeState.Retracted && landedHull.Contains(bridge.Position)
                    && TryFindSpan(bridge.Position, bridge.Rotation, map, bridge.Ext.maxReach, span, out IntVec3 landing) && !landedHull.Contains(landing))
                {
                    bridge.Extend();
                }
            }
        }
    }
}
