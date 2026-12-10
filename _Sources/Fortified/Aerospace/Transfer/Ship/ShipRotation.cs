using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 船體旋轉的純計算（2026-11-30 從 DepthRim 的 DockingMath 移來）：以 <c>pivot</c> 為中心順時針轉 90° 的倍數。
    /// </summary>
    public static class ShipRotationMath
    {
        public static int Normalize(int turns) => ((turns % 4) + 4) % 4;

        /// <summary>格子 <paramref name="c"/> 以 <paramref name="pivot"/> 為中心順時針轉 <paramref name="turns"/> 次後的位置。</summary>
        public static IntVec3 RotateCell(IntVec3 c, IntVec3 pivot, int turns)
        {
            int dx = c.x - pivot.x;
            int dz = c.z - pivot.z;
            switch (Normalize(turns))
            {
                case 1: return new IntVec3(pivot.x + dz, 0, pivot.z - dx);
                case 2: return new IntVec3(pivot.x - dx, 0, pivot.z - dz);
                case 3: return new IntVec3(pivot.x - dz, 0, pivot.z + dx);
                default: return c;
            }
        }

        public static Rot4 RotateRot(Rot4 rot, int turns)
        {
            return new Rot4((rot.AsInt + Normalize(turns)) % 4);
        }

        public static List<IntVec3> RotateCells(IEnumerable<IntVec3> cells, IntVec3 pivot, int turns)
        {
            List<IntVec3> list = new List<IntVec3>();
            foreach (IntVec3 c in cells)
            {
                list.Add(RotateCell(c, pivot, turns));
            }
            return list;
        }

        /// <summary>旋轉中心：外框的中心格。</summary>
        public static IntVec3 Pivot(IEnumerable<IntVec3> cells) => CellRect.FromCellList(cells).CenterCell;

        /// <summary>
        /// 多格東西旋轉後的新位置：原本佔的矩形整塊轉過去，再找出新朝向下佔同一塊矩形的位置。
        /// 朝向比照原版逆重船（Gravship.GetPlacementValues）：能轉的跟著轉；不能轉的方形東西朝向不變（只搬位置）；
        /// 不能轉的非方形東西照樣改朝向（原版對非方形建築也是這樣），否則佔的矩形對不上。因此任何東西都轉得過去。
        /// </summary>
        public static bool RotatedPlacement(IntVec3 pos, Rot4 rot, IntVec2 size, bool rotatable, IntVec3 pivot, int turns, out IntVec3 newPos, out Rot4 newRot)
        {
            turns = Normalize(turns);
            newPos = pos;
            newRot = rot;
            if (turns == 0)
            {
                return true;
            }
            bool square = size.x == size.z;
            newRot = rotatable || !square ? RotateRot(rot, turns) : rot;
            CellRect before = GenAdj.OccupiedRect(pos, rot, size);
            IntVec3 a = RotateCell(new IntVec3(before.minX, 0, before.minZ), pivot, turns);
            IntVec3 b = RotateCell(new IntVec3(before.maxX, 0, before.maxZ), pivot, turns);
            CellRect target = CellRect.FromLimits(Mathf.Min(a.x, b.x), Mathf.Min(a.z, b.z), Mathf.Max(a.x, b.x), Mathf.Max(a.z, b.z));
            IntVec3 guess = RotateCell(pos, pivot, turns);
            for (int dx = -2; dx <= 2; dx++)
            {
                for (int dz = -2; dz <= 2; dz++)
                {
                    IntVec3 p = new IntVec3(guess.x + dx, 0, guess.z + dz);
                    if (GenAdj.OccupiedRect(p, newRot, size).Equals(target))
                    {
                        newPos = p;
                        return true;
                    }
                }
            }
            return false;
        }
    }

    /// <summary>
    /// 在同一張地圖上把一具活的船體原地旋轉 90° 的倍數（2026-11-30 從 DepthRim 的 HullRotator 移來；轉移艦降落時旋轉用它）：
    /// <list type="bullet">
    /// <item>地形（底層、地基、頂層）、屋頂逐格座標變換；舊位置鋪回這張地圖的虛空（<see cref="TransferEnvironment.VoidTerrain(Map)"/>）。</item>
    /// <item>東西（建築、物品、Pawn、藍圖、框架，以及掛在船體牆上的附掛物）先全部移出地圖（建築用 <see cref="DestroyMode.WillReplace"/>：
    /// 結構樁連結、施工單、材料原樣保留），再放到轉過的位置；朝向比照原版逆重船（見 <see cref="ShipRotationMath.RotatedPlacement"/>），任何東西都能轉 90°。</item>
    /// <item>儲存區、種植區等區域逐格搬；船上的指派（拆除、採收等）取消。</item>
    /// <item>其他模組的逐格資料（例如 DepthRim 的艙室水位與艙壓）由 <see cref="HullRotated"/> 事件照對應的格子搬。</item>
    /// </list>
    /// 只在不會撞到別的東西的地圖上用（船自己的船體地圖：虛空上只有這具船體）。
    /// </summary>
    public static class ShipRotationUtility
    {
        /// <summary>一次旋轉：地圖、舊格 → 新格的對應、轉了幾次。</summary>
        public readonly struct HullRotation
        {
            public readonly Map map;
            public readonly IReadOnlyDictionary<IntVec3, IntVec3> mapping;
            public readonly int turns;

            public HullRotation(Map map, IReadOnlyDictionary<IntVec3, IntVec3> mapping, int turns)
            {
                this.map = map;
                this.mapping = mapping;
                this.turns = turns;
            }
        }

        /// <summary>船體轉好、東西都放回去之後呼叫：其他模組照 <see cref="HullRotation.mapping"/> 搬自己的逐格資料。訂閱前先 <c>-=</c> 一次。</summary>
        public static event Action<HullRotation> HullRotated;

        /// <summary>
        /// 這具船體轉 <paramref name="turns"/> 次能不能轉，回傳擋住的東西（可以轉時 null）。
        /// 比照原版逆重船後非方形又不能轉的建築也會改朝向（<see cref="ShipRotationMath.RotatedPlacement"/>），已經沒有東西會擋；保留給既有呼叫端。
        /// </summary>
        public static Thing Blocker(Map map, ICollection<IntVec3> cells, int turns)
        {
            return null;
        }

        /// <summary>
        /// 船體以 <paramref name="pivot"/> 轉 <paramref name="turns"/> 次之後要再平移多少才完全落在地圖內（含附掛物格）。
        /// 原版逆重船存的是相對座標、放到目的地時才轉，不會有出界問題；這裡在船體地圖上原地轉，靠平移達到同樣效果。
        /// 已經在界內時回傳 <see cref="IntVec3.Zero"/>；地圖放不下時回傳 false。
        /// </summary>
        public static bool FitShift(Map map, IEnumerable<IntVec3> cells, IntVec3 pivot, int turns, out IntVec3 shift)
        {
            shift = IntVec3.Zero;
            List<IntVec3> rotated = ShipRotationMath.RotateCells(cells, pivot, turns);
            if (rotated.Count == 0)
            {
                return true;
            }
            CellRect r = CellRect.FromCellList(rotated);
            // 留一格邊：地圖最外圈不能蓋東西
            int minX = 1, minZ = 1, maxX = map.Size.x - 2, maxZ = map.Size.z - 2;
            if (r.Width > maxX - minX + 1 || r.Height > maxZ - minZ + 1)
            {
                return false;
            }
            int dx = r.minX < minX ? minX - r.minX : r.maxX > maxX ? maxX - r.maxX : 0;
            int dz = r.minZ < minZ ? minZ - r.minZ : r.maxZ > maxZ ? maxZ - r.maxZ : 0;
            shift = new IntVec3(dx, 0, dz);
            return true;
        }

        /// <summary>格子上的東西，加上掛在這些東西上的附掛物（附掛物跟著牆走，格子可能在船體外側）。</summary>
        private static List<Thing> ThingsOn(Map map, ICollection<IntVec3> cells)
        {
            HashSet<Thing> seen = new HashSet<Thing>();
            List<Thing> list = new List<Thing>();
            foreach (IntVec3 c in cells)
            {
                if (!c.InBounds(map))
                {
                    continue;
                }
                foreach (Thing t in c.GetThingList(map))
                {
                    if (seen.Add(t))
                    {
                        list.Add(t);
                    }
                }
            }
            int count = list.Count;
            for (int i = 0; i < count; i++)
            {
                if (list[i].def.category != ThingCategory.Building)
                {
                    continue;
                }
                foreach (Thing a in GenConstruct.GetAttachedBuildings(list[i]))
                {
                    if (a.Spawned && seen.Add(a))
                    {
                        list.Add(a);
                    }
                }
            }
            return list;
        }

        private struct CellData
        {
            public TerrainDef top;
            public TerrainDef under;
            public TerrainDef foundation;
            public RoofDef roof;
            public Zone zone;
        }

        /// <summary>
        /// 以 <paramref name="pivot"/> 為中心順時針轉 <paramref name="turns"/> 次。回傳轉好後的船體格（失敗時 null，什麼都不動）。
        /// <paramref name="cells"/> 是船體格（地形會搬的格子）；附掛物自動跟著。
        /// </summary>
        public static HashSet<IntVec3> Rotate(Map map, ICollection<IntVec3> cells, IntVec3 pivot, int turns)
        {
            return Rotate(map, cells, pivot, turns, IntVec3.Zero);
        }

        /// <summary>同上，轉完再整體平移 <paramref name="shift"/>（見 <see cref="FitShift"/>）。</summary>
        public static HashSet<IntVec3> Rotate(Map map, ICollection<IntVec3> cells, IntVec3 pivot, int turns, IntVec3 shift)
        {
            turns = ShipRotationMath.Normalize(turns);
            HashSet<IntVec3> source = new HashSet<IntVec3>(cells);
            if (turns == 0 && shift == IntVec3.Zero)
            {
                return source;
            }
            Dictionary<IntVec3, IntVec3> mapping = source.ToDictionary(c => c, c => ShipRotationMath.RotateCell(c, pivot, turns) + shift);
            if (mapping.Values.Any(c => !c.InBounds(map)))
            {
                return null;
            }
            if (Blocker(map, source, turns) != null)
            {
                return null;
            }

            // 東西：先算好新位置，任何一個放不下就整個放棄
            List<Thing> things = ThingsOn(map, source);
            Dictionary<Thing, (IntVec3 pos, Rot4 rot)> placements = new Dictionary<Thing, (IntVec3, Rot4)>();
            foreach (Thing t in things)
            {
                IntVec2 size = t is Pawn ? IntVec2.One : t.def.size;
                bool rotatable = t is Pawn || t.def.rotatable;
                if (!ShipRotationMath.RotatedPlacement(t.Position, t.Rotation, size, rotatable, pivot, turns, out IntVec3 pos, out Rot4 rot) || !(pos + shift).InBounds(map))
                {
                    return null;
                }
                placements[t] = (pos + shift, rot);
            }

            // 逐格資料
            TerrainGrid tg = map.terrainGrid;
            Dictionary<IntVec3, CellData> data = new Dictionary<IntVec3, CellData>();
            foreach (IntVec3 c in source)
            {
                data[c] = new CellData
                {
                    top = tg.TopTerrainAt(c),
                    under = tg.UnderTerrainAt(c),
                    foundation = tg.FoundationAt(c),
                    roof = map.roofGrid.RoofAt(c),
                    zone = map.zoneManager.ZoneAt(c),
                };
                foreach (Designation d in map.designationManager.AllDesignationsAt(c).ToList())
                {
                    map.designationManager.RemoveDesignation(d);
                }
            }
            foreach (Thing t in things)
            {
                map.designationManager.RemoveAllDesignationsOn(t);
            }

            // 移出東西：Pawn 先移出，再重新收集其他東西——Pawn 移出時會放下搬運中的東西，放下的堆會和地上的同種堆合併，
            // 先收集的清單裡就會有已經被併掉（銷毀）的堆。其他用 WillReplace，結構樁的連結不會斷。
            Dictionary<Pawn, bool> drafted = new Dictionary<Pawn, bool>();
            foreach (Pawn p in things.OfType<Pawn>().Where(p => p.Spawned).ToList())
            {
                drafted[p] = p.Drafted;
                // 放回之前仍算在信徒數內（見 TransferPawnsInTransit）
                TransferPawnsInTransit.Add(p);
                p.DeSpawn();
            }
            List<Thing> pawnsMoved = things.Where(t => t is Pawn).ToList();
            things = ThingsOn(map, source).Where(t => !(t is Pawn)).ToList();
            foreach (Thing t in things)
            {
                if (!placements.ContainsKey(t)
                    && ShipRotationMath.RotatedPlacement(t.Position, t.Rotation, t.def.size, t.def.rotatable, pivot, turns, out IntVec3 pos, out Rot4 rot))
                {
                    // Pawn 放下的東西（1×1 物品，一定轉得過去）
                    placements[t] = (pos + shift, rot);
                }
            }
            things = things.Where(t => placements.ContainsKey(t)).ToList();
            foreach (Thing t in things)
            {
                if (!t.Destroyed && t.Spawned)
                {
                    t.DeSpawn(DestroyMode.WillReplace);
                }
            }
            things.AddRange(pawnsMoved);

            // 清空舊格、鋪新格（底層 → 地基 → 頂層，和 ShipSeparationUtility 搬船體的順序一樣）
            TerrainDef empty = TransferEnvironment.VoidTerrain(map);
            foreach (IntVec3 c in source)
            {
                map.roofGrid.SetRoof(c, null);
                if (tg.FoundationAt(c) != null)
                {
                    tg.RemoveFoundation(c, doLeavings: false);
                }
                tg.SetTerrain(c, empty);
            }
            foreach (KeyValuePair<IntVec3, IntVec3> kv in mapping)
            {
                CellData d = data[kv.Key];
                IntVec3 to = kv.Value;
                TerrainDef baseTerrain = d.under ?? d.top;
                if (baseTerrain != null && baseTerrain != empty)
                {
                    tg.SetTerrain(to, baseTerrain);
                }
                if (d.foundation != null)
                {
                    tg.SetFoundation(to, d.foundation);
                }
                if (d.under != null && d.top != null)
                {
                    tg.SetTerrain(to, d.top);
                }
                if (d.roof != null)
                {
                    map.roofGrid.SetRoof(to, d.roof);
                }
            }
            MoveZones(map, source, data, mapping);

            // 放回東西：建築先放（地板、電線等），附掛物在牆之後，Pawn 最後
            foreach (Thing t in things.OrderBy(t => t is Pawn ? 3 : t.def.building?.isAttachment == true ? 1 : t.def.category == ThingCategory.Building ? 0 : 2))
            {
                if (t.Destroyed || t.Spawned)
                {
                    continue;
                }
                (IntVec3 pos, Rot4 rot) = placements[t];
                GenSpawn.Spawn(t, pos, map, rot, WipeMode.Vanish, respawningAfterLoad: false);
                if (t is Pawn p && drafted.TryGetValue(p, out bool wasDrafted) && wasDrafted && p.drafter != null)
                {
                    p.drafter.Drafted = true;
                }
            }
            TransferPawnsInTransit.Clear();

            MapComponent_PileNetwork.For(map)?.MarkDirty();
            if (HullRotated != null)
            {
                HullRotation rotation = new HullRotation(map, mapping, turns);
                foreach (Action<HullRotation> handler in HullRotated.GetInvocationList())
                {
                    try
                    {
                        handler(rotation);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("[Fortified] Exception in HullRotated handler: " + ex);
                    }
                }
            }
            return new HashSet<IntVec3>(mapping.Values);
        }

        /// <summary>
        /// 區域逐格搬到新位置。原版的區域少到零格就會被刪掉，新舊位置又會重疊，所以分幾輪：
        /// 先把空著的新格加進去，再拿掉不要的舊格（每個區域至少留一格），重複到沒有變化；最後把殘留的舊格拿掉。
        /// </summary>
        private static void MoveZones(Map map, HashSet<IntVec3> source, Dictionary<IntVec3, CellData> data, Dictionary<IntVec3, IntVec3> mapping)
        {
            Dictionary<Zone, HashSet<IntVec3>> targets = new Dictionary<Zone, HashSet<IntVec3>>();
            foreach (KeyValuePair<IntVec3, CellData> kv in data)
            {
                if (kv.Value.zone == null)
                {
                    continue;
                }
                if (!targets.TryGetValue(kv.Value.zone, out HashSet<IntVec3> set))
                {
                    set = new HashSet<IntVec3>();
                    targets[kv.Value.zone] = set;
                }
                set.Add(mapping[kv.Key]);
            }
            for (int pass = 0; pass < 6; pass++)
            {
                bool changed = false;
                foreach (KeyValuePair<Zone, HashSet<IntVec3>> kv in targets)
                {
                    foreach (IntVec3 t in kv.Value)
                    {
                        if (map.zoneManager.ZoneAt(t) == null)
                        {
                            kv.Key.AddCell(t);
                            changed = true;
                        }
                    }
                }
                foreach (KeyValuePair<Zone, HashSet<IntVec3>> kv in targets)
                {
                    foreach (IntVec3 s in kv.Key.Cells.Where(c => source.Contains(c) && !kv.Value.Contains(c)).ToList())
                    {
                        if (kv.Key.Cells.Count > 1)
                        {
                            kv.Key.RemoveCell(s);
                            changed = true;
                        }
                    }
                }
                if (!changed)
                {
                    break;
                }
            }
            foreach (KeyValuePair<Zone, HashSet<IntVec3>> kv in targets)
            {
                foreach (IntVec3 s in kv.Key.Cells.Where(c => source.Contains(c) && !kv.Value.Contains(c)).ToList())
                {
                    kv.Key.RemoveCell(s);
                }
            }
        }
    }
}
