using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 標記由 <see cref="SectionLayer_AngledHull"/> 補斜角的牆。每種牆各自指定斜角貼圖；
    /// 只有 <see cref="texPathPrefix"/> 相同的牆會互相接成斜角（不同牆種之間維持直角）。
    /// </summary>
    public class AngledHullExtension : DefModExtension
    {
        /// <summary>
        /// 斜角貼圖路徑前綴，後面接 northwest／northeast／southwest／southeast 與 Partial_northwest… 共 8 張（2×2 格）。
        /// 預設是原版重力船的斜角船體貼圖（Odyssey 資源）。
        /// </summary>
        public string texPathPrefix = "Things/Building/Linked/GravshipHull/AngledGravshipHull_";

        /// <summary>
        /// 這套貼圖有沒有 NW／NE 類的 _Linked／_Diag 變體（缺口旁較低那段牆往下接牆／斜接牆時改用）。原版重力船的沒有。
        /// </summary>
        public bool lowerVariants = false;

        /// <summary>
        /// 算作「平台」的地形承重類型。直角 L 形轉角只補在平台外（船外那一側），平台上的房間內角維持直角。
        /// 留空時用 FFF_Platform。
        /// </summary>
        public List<TerrainAffordanceDef> platformAffordances;

        /// <summary>為 true 時，只有構成斜角的牆都蓋在平台上才補斜角；平台外的同種牆一律是一般直角牆。</summary>
        public bool onlyOnPlatform = false;

        public bool IsPlatform(IntVec3 c, Map map)
        {
            TerrainGrid grid = map.terrainGrid;
            return HasPlatformAffordance(grid.FoundationAt(c)) || HasPlatformAffordance(grid.UnderTerrainAt(c)) || HasPlatformAffordance(grid.TopTerrainAt(c));
        }

        private bool HasPlatformAffordance(TerrainDef terrain)
        {
            List<TerrainAffordanceDef> affordances = terrain?.affordances;
            if (affordances == null)
            {
                return false;
            }
            if (platformAffordances.NullOrEmpty())
            {
                return FFF_AerospaceDefOf.FFF_Platform != null && affordances.Contains(FFF_AerospaceDefOf.FFF_Platform);
            }
            for (int i = 0; i < platformAffordances.Count; i++)
            {
                if (affordances.Contains(platformAffordances[i]))
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// 船體牆的斜角補全，照原版 SectionLayer_GravshipHull 的做法：在空的缺口格上，以 2×2 格的斜角貼圖蓋過相鄰兩段牆的端點。
    /// 原版只認 ThingDefOf.GravshipHull，這層改認掛了 <see cref="AngledHullExtension"/> 的牆，貼圖與平台條件由各牆的擴充決定
    /// （源自 DMSE 平台船體與 DepthRim 抗壓水密牆各自的斜角層，2026-12 合併移入 FFF）。
    /// - 斜接（兩段牆只以斜角相接）：兩側缺口格都補，內外兩面都成為斜牆。
    /// - 直角 L 形轉角：只在平台外的缺口格補，房間內角維持直角。
    /// 只影響繪製：房間與氣密以正交相鄰判定，斜角相接的牆本來就是封閉的。
    /// 沒有任何牆掛擴充時 Regenerate 直接返回，所以不掛功能開關。
    /// </summary>
    [StaticConstructorOnStartup]
    public class SectionLayer_AngledHull : SectionLayer
    {
        private enum CornerType
        {
            None,
            Corner_NW,
            Corner_NE,
            Corner_SW,
            Corner_SE,
            Diagonal_NW,
            Diagonal_NE,
            Diagonal_SW,
            Diagonal_SE
        }

        private enum Lower
        {
            None,
            Linked,
            Diag
        }

        private static readonly Vector2[] UVs =
        {
            new Vector2(0f, 0f),
            new Vector2(0f, 1f),
            new Vector2(1f, 1f),
            new Vector2(1f, 0f)
        };

        private const float CornerScale = 2f;

        private static readonly string[] TexNames =
        {
            null,
            "northwest",
            "northeast",
            "southwest",
            "southeast",
            "Partial_northwest",
            "Partial_northeast",
            "Partial_southwest",
            "Partial_southeast"
        };

        private static readonly string[] LowerSuffix = { "", "_Linked", "_Diag" };

        private static readonly float CornerAltitude = AltitudeLayer.BuildingOnTop.AltitudeFor();

        // 與原版相同的順序：N, E, S, W, NW, NE, SE, SW
        private static readonly IntVec3[] Directions =
        {
            IntVec3.North,
            IntVec3.East,
            IntVec3.South,
            IntVec3.West,
            IntVec3.North + IntVec3.West,
            IntVec3.North + IntVec3.East,
            IntVec3.South + IntVec3.East,
            IntVec3.South + IntVec3.West
        };

        private static readonly int[] ColorSourceOrder = { 0, 2, 1, 3 };

        private static readonly bool[] tmpChecks = new bool[Directions.Length];

        private static readonly List<AngledHullExtension> tmpCandidates = new List<AngledHullExtension>(4);

        // 貼圖前綴 -> [CornerType, Lower]；貼圖缺漏（例如未啟用 Odyssey 時的原版貼圖）的整組不放進來
        private static readonly Dictionary<string, Material[,]> matsByPrefix = new Dictionary<string, Material[,]>();

        // 依 ThingDef.index 查擴充，省掉每格掃 modExtensions
        private static AngledHullExtension[] extByDefIndex;

        // 材質必須在主執行緒載入：由 [StaticConstructorOnStartup] 於啟動時建立（排在上面的欄位初始化之後）
        static SectionLayer_AngledHull()
        {
            Rebuild();
        }

        /// <summary>重新載入 Def 後由 <see cref="DefReloadHook"/> 再執行一次。</summary>
        internal static void Rebuild()
        {
            matsByPrefix.Clear();
            extByDefIndex = new AngledHullExtension[DefDatabase<ThingDef>.DefCount];
            foreach (ThingDef def in DefDatabase<ThingDef>.AllDefsListForReading)
            {
                AngledHullExtension ext = def.GetModExtension<AngledHullExtension>();
                if (ext == null || ext.texPathPrefix.NullOrEmpty())
                {
                    continue;
                }
                if (!matsByPrefix.ContainsKey(ext.texPathPrefix))
                {
                    Material[,] mats = LoadMaterials(ext);
                    if (mats == null)
                    {
                        Log.Warning($"[FFF] AngledHullExtension on {def.defName}: angled textures '{ext.texPathPrefix}*' not found, corners not drawn.");
                        continue;
                    }
                    matsByPrefix[ext.texPathPrefix] = mats;
                }
                extByDefIndex[def.index] = ext;
            }
        }

        public SectionLayer_AngledHull(Section section)
            : base(section)
        {
            relevantChangeTypes = (ulong)MapMeshFlagDefOf.Buildings | (ulong)MapMeshFlagDefOf.Terrain | (ulong)MapMeshFlagDefOf.Things | (ulong)MapMeshFlagDefOf.Roofs;
        }

        public override void Regenerate()
        {
            ClearSubMeshes(MeshParts.All);
            if (matsByPrefix.Count == 0)
            {
                return;
            }
            Map map = Map;
            foreach (IntVec3 cell in section.CellRect)
            {
                if (ShouldDrawCornerPiece(cell, map, out CornerType cornerType, out AngledHullExtension ext, out Color color))
                {
                    Material mat = matsByPrefix[ext.texPathPrefix][(int)cornerType, (int)LowerOf(cell, cornerType, ext, map)];
                    AddQuad(mat, cell + GetOffset(cornerType), color, IsCornerIndoorMasked(cell, cornerType, map));
                }
            }
            FinalizeMesh(MeshParts.All);
        }

        private static Material[,] LoadMaterials(AngledHullExtension ext)
        {
            Material[,] result = new Material[TexNames.Length, LowerSuffix.Length];
            for (int i = 1; i < TexNames.Length; i++)
            {
                bool hasLower = ext.lowerVariants && (i == (int)CornerType.Corner_NW || i == (int)CornerType.Corner_NE
                                                      || i == (int)CornerType.Diagonal_NW || i == (int)CornerType.Diagonal_NE);
                for (int j = 0; j < LowerSuffix.Length; j++)
                {
                    if (j != 0 && !hasLower)
                    {
                        result[i, j] = result[i, 0];
                        continue;
                    }
                    string path = ext.texPathPrefix + TexNames[i] + LowerSuffix[j];
                    if (ContentFinder<Texture2D>.Get(path, reportFailure: false) == null)
                    {
                        return null;
                    }
                    result[i, j] = MaterialPool.MatFrom(path, ShaderDatabase.CutoutOverlay);
                }
            }
            return result;
        }

        /// <summary>這格的建築若是掛了斜角擴充（且貼圖有載入）的牆，傳回它的擴充。</summary>
        public static AngledHullExtension HullExtensionAt(IntVec3 c, Map map)
        {
            Building edifice = c.GetEdificeSafe(map);
            if (edifice == null)
            {
                return null;
            }
            int index = edifice.def.index;
            if (index < extByDefIndex.Length)
            {
                return extByDefIndex[index];
            }
            // 啟動後才加入 DefDatabase 的 ThingDef（其他模組執行期產生的定義），index 超出建表時的長度
            return ExtensionForLateDef(edifice.def);
        }

        private static AngledHullExtension ExtensionForLateDef(ThingDef def)
        {
            AngledHullExtension ext = def.GetModExtension<AngledHullExtension>();
            return ext != null && !ext.texPathPrefix.NullOrEmpty() && matsByPrefix.ContainsKey(ext.texPathPrefix) ? ext : null;
        }

        /// <summary>同一組斜角貼圖（前綴相同）的牆。</summary>
        private static bool IsHull(IntVec3 c, AngledHullExtension group, Map map)
        {
            AngledHullExtension ext = HullExtensionAt(c, map);
            return ext != null && (ext == group || ext.texPathPrefix == group.texPathPrefix);
        }

        /// <summary>NW/NE 類：缺口旁邊、位置較低的那段牆（NW 是西邊、NE 是東邊）往下接著什麼。</summary>
        private static Lower LowerOf(IntVec3 pos, CornerType cornerType, AngledHullExtension ext, Map map)
        {
            if (!ext.lowerVariants)
            {
                return Lower.None;
            }
            IntVec3 side;
            switch (cornerType)
            {
                case CornerType.Corner_NW:
                case CornerType.Diagonal_NW:
                    side = IntVec3.West;
                    break;
                case CornerType.Corner_NE:
                case CornerType.Diagonal_NE:
                    side = IntVec3.East;
                    break;
                default:
                    return Lower.None;
            }
            IntVec3 lower = pos + side;
            if (IsHull(lower + IntVec3.South, ext, map))
            {
                return Lower.Linked;
            }
            return IsHull(lower + IntVec3.South + side, ext, map) ? Lower.Diag : Lower.None;
        }

        // 2×2 貼圖的左下角相對缺口格的位置
        private static IntVec3 GetOffset(CornerType cornerType)
        {
            switch (cornerType)
            {
                case CornerType.Corner_NW:
                case CornerType.Diagonal_NW:
                    return new IntVec3(-1, 0, 0);
                case CornerType.Corner_SE:
                case CornerType.Diagonal_SE:
                    return new IntVec3(0, 0, -1);
                case CornerType.Corner_SW:
                case CornerType.Diagonal_SW:
                    return new IntVec3(-1, 0, -1);
                default:
                    return IntVec3.Zero;
            }
        }

        private static bool ShouldDrawCornerPiece(IntVec3 pos, Map map, out CornerType cornerType, out AngledHullExtension ext, out Color color)
        {
            cornerType = CornerType.None;
            ext = null;
            color = Color.white;
            if (pos.GetEdifice(map) != null)
            {
                return false;
            }
            // 缺口四周可能是不同牆種：逐一以各牆種為一組判斷（通常只有一種）
            tmpCandidates.Clear();
            for (int i = 0; i < 4; i++)
            {
                AngledHullExtension candidate = HullExtensionAt(pos + Directions[i], map);
                if (candidate != null && !tmpCandidates.Contains(candidate))
                {
                    tmpCandidates.Add(candidate);
                }
            }
            for (int c = 0; c < tmpCandidates.Count; c++)
            {
                if (TryCornerFor(pos, map, tmpCandidates[c], out cornerType, out color))
                {
                    ext = tmpCandidates[c];
                    return true;
                }
            }
            return false;
        }

        private static bool TryCornerFor(IntVec3 pos, Map map, AngledHullExtension group, out CornerType cornerType, out Color color)
        {
            cornerType = CornerType.None;
            color = Color.white;
            for (int i = 0; i < Directions.Length; i++)
            {
                tmpChecks[i] = IsHull(pos + Directions[i], group, map);
            }
            // a、b：構成這個斜角的兩段正交相鄰牆
            int a, b;
            if (tmpChecks[0] && tmpChecks[3] && !tmpChecks[2] && !tmpChecks[1])
            {
                cornerType = tmpChecks[4] ? CornerType.Corner_NW : CornerType.Diagonal_NW;
                a = 0; b = 3;
            }
            else if (tmpChecks[0] && tmpChecks[1] && !tmpChecks[2] && !tmpChecks[3])
            {
                cornerType = tmpChecks[5] ? CornerType.Corner_NE : CornerType.Diagonal_NE;
                a = 0; b = 1;
            }
            else if (tmpChecks[2] && tmpChecks[1] && !tmpChecks[0] && !tmpChecks[3])
            {
                cornerType = tmpChecks[6] ? CornerType.Corner_SE : CornerType.Diagonal_SE;
                a = 2; b = 1;
            }
            else if (tmpChecks[2] && tmpChecks[3] && !tmpChecks[0] && !tmpChecks[1])
            {
                cornerType = tmpChecks[7] ? CornerType.Corner_SW : CornerType.Diagonal_SW;
                a = 2; b = 3;
            }
            else
            {
                return false;
            }
            // 平台限定的牆：構成斜角的兩段牆都要在平台上
            if (group.onlyOnPlatform && (!group.IsPlatform(pos + Directions[a], map) || !group.IsPlatform(pos + Directions[b], map)))
            {
                cornerType = CornerType.None;
                return false;
            }
            // 直角 L 形轉角只補在平台外（船外那一側），房間內角維持直角
            if (cornerType < CornerType.Diagonal_NW && group.IsPlatform(pos, map))
            {
                cornerType = CornerType.None;
                return false;
            }
            // 顏色取自相鄰的牆（材料染色），順序同原版：先南北、再東西
            foreach (int i in ColorSourceOrder)
            {
                if (tmpChecks[i])
                {
                    color = (pos + Directions[i]).GetEdificeSafe(map).DrawColor;
                    break;
                }
            }
            return true;
        }

        private static bool IsCornerIndoorMasked(IntVec3 c, CornerType cornerType, Map map)
        {
            switch (cornerType)
            {
                case CornerType.Corner_NE:
                case CornerType.Diagonal_NE:
                    return (c + IntVec3.North).Roofed(map) || (c + IntVec3.East).Roofed(map);
                case CornerType.Corner_NW:
                case CornerType.Diagonal_NW:
                    return (c + IntVec3.North).Roofed(map) || (c + IntVec3.West).Roofed(map);
                case CornerType.Corner_SE:
                case CornerType.Diagonal_SE:
                    return (c + IntVec3.South).Roofed(map) || (c + IntVec3.East).Roofed(map);
                case CornerType.Corner_SW:
                case CornerType.Diagonal_SW:
                    return (c + IntVec3.South).Roofed(map) || (c + IntVec3.West).Roofed(map);
                default:
                    return false;
            }
        }

        private void AddQuad(Material mat, IntVec3 c, Color color, bool addIndoorMask)
        {
            AddQuad(GetSubMesh(mat), c.ToVector3(), color);
            if (addIndoorMask)
            {
                Material indoorMat = MaterialPool.MatFrom(mat.mainTexture as Texture2D, ShaderDatabase.IndoorMaskMasked, mat.color);
                AddQuad(GetSubMesh(indoorMat), c.ToVector3(), color);
            }
        }

        private static void AddQuad(LayerSubMesh sm, Vector3 c, Color color)
        {
            int count = sm.verts.Count;
            for (int i = 0; i < 4; i++)
            {
                sm.verts.Add(new Vector3(c.x + UVs[i].x * CornerScale, CornerAltitude, c.z + UVs[i].y * CornerScale));
                sm.uvs.Add(UVs[i]);
                sm.colors.Add(color);
            }
            sm.tris.Add(count);
            sm.tris.Add(count + 1);
            sm.tris.Add(count + 2);
            sm.tris.Add(count);
            sm.tris.Add(count + 2);
            sm.tris.Add(count + 3);
        }
    }
}
