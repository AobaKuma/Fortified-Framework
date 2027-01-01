using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 太空平台邊緣貼圖的接縫修正。原版 SectionLayer_TerrainEdges 以完整 0~1 UV 逐格貼邊緣貼圖，
    /// 原版貼圖（asset bundle）不會在邊界混色；mod 的 PNG 由 ModContentLoader 載入時維持 Unity 預設的 Repeat 環繞，
    /// 雙線性 / 三線性取樣在 u=0、u=1 會混入另一側的像素——例如 Edge_Left 最左欄透明、最右欄不透明，
    /// 與 Edge_Right 相鄰處就出現一條半透明細縫。這裡把非官方地形的邊緣貼圖改為 Clamp。
    /// 主地板貼圖要跨格平鋪，不處理。
    ///
    /// <para>只用路徑找貼圖，找不到就略過，不經過 <c>SpaceEdgeGraphicData.GetMaterial</c>：
    /// 原版 NaturalTerrainBase 的 spaceEdgeGraphicData 雖然標了 MayRequire Odyssey，但 XML 載入器只在 Def 欄位與清單項目檢查 MayRequire，
    /// 所以沒有 Odyssey 時，繼承它的 mod 地形仍帶著小行星貼圖的路徑，建立材質就會報找不到貼圖的紅字。</para>
    /// </summary>
    [StaticConstructorOnStartup]
    public static class PlatformEdgeTextureFix
    {
        static PlatformEdgeTextureFix()
        {
            Apply();
        }

        /// <summary>重新載入 Def 後由 <see cref="DefReloadHook"/> 再執行一次。</summary>
        internal static void Apply()
        {
            // 大多數 mod 地形共用原版的同一組路徑，去重後每張貼圖只找一次
            HashSet<string> paths = new HashSet<string>();
            foreach (TerrainDef def in DefDatabase<TerrainDef>.AllDefsListForReading)
            {
                TerrainDef.SpaceEdgeGraphicData edge = def.spaceEdgeGraphicData;
                if (edge == null || def.modContentPack == null || def.modContentPack.IsOfficialMod)
                {
                    continue;
                }
                paths.Add(edge.OShapeTexPath);
                paths.Add(edge.UShapeTexPath);
                paths.Add(edge.CornerInnerTexPath);
                paths.Add(edge.CornerOuterTexPath);
                paths.Add(edge.FlatTexPath);
                paths.Add(edge.LoopLeftTexPath);
                paths.Add(edge.LoopRightTexPath);
                paths.Add(edge.LoopSingleTexPath);
                if (edge.LoopTexPaths != null)
                {
                    paths.UnionWith(edge.LoopTexPaths);
                }
            }

            foreach (string path in paths)
            {
                if (path.NullOrEmpty())
                {
                    continue;
                }
                Texture2D tex = ContentFinder<Texture2D>.Get(path, reportFailure: false);
                if (tex != null && tex.wrapMode != TextureWrapMode.Clamp)
                {
                    tex.wrapMode = TextureWrapMode.Clamp;
                }
            }
        }
    }
}
