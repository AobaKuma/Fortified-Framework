using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 建築面板只在特定地圖顯示這個藍圖（2026-11-30，原本是海上平台與平台支柱各自寫死的判斷）。
    /// 掛在 BuildableDef（ThingDef 或 TerrainDef）的 modExtensions，搭配 <see cref="PlaceWorker_VisibleOnMaps"/>。
    /// <para>下面任一條件符合就顯示（OR）；全部沒填等於不限制。開發者模式（god mode）照原版一律顯示。
    /// 只影響建築面板，不擋放置：要擋放置請在自己的 PlaceWorker 檢查（例如支撐範圍）。</para>
    /// <code>
    /// &lt;li Class="Fortified.BuildVisibleOnMapsExtension"&gt;
    ///   &lt;mapGenerators&gt;&lt;li&gt;MyMod_PlatformLevel&lt;/li&gt;&lt;/mapGenerators&gt;
    ///   &lt;mapParentClasses&gt;&lt;li&gt;MyMod.WorldObject_SeaSite&lt;/li&gt;&lt;/mapParentClasses&gt;
    ///   &lt;mapGeneratorExtensions&gt;&lt;li&gt;Fortified.SeaPlatformMapExtension&lt;/li&gt;&lt;/mapGeneratorExtensions&gt;
    /// &lt;/li&gt;
    /// </code>
    /// </summary>
    public class BuildVisibleOnMapsExtension : DefModExtension
    {
        /// <summary>地圖的生成器（<see cref="Map.generatorDef"/>）是其中之一。口袋地圖也算（它的生成器就是口袋地圖的 MapGeneratorDef）。</summary>
        public List<MapGeneratorDef> mapGenerators;

        /// <summary>地圖的生成器掛了其中一種 DefModExtension（例如 <c>Fortified.SeaPlatformMapExtension</c>）。</summary>
        public List<Type> mapGeneratorExtensions;

        /// <summary>地圖的父物件（<see cref="Map.Parent"/>）的 WorldObjectDef 是其中之一。</summary>
        public List<WorldObjectDef> mapParents;

        /// <summary>地圖的父物件是其中一種類別（或子類別），例如 <c>MyMod.WorldObject_SeaSite</c>。</summary>
        public List<Type> mapParentClasses;

        /// <summary>地圖所在的星球圖層是其中之一（例如只在軌道或某個水下圖層顯示）。</summary>
        public List<PlanetLayerDef> planetLayers;

        public bool HasAnyCondition => !mapGenerators.NullOrEmpty() || !mapGeneratorExtensions.NullOrEmpty() || !mapParents.NullOrEmpty()
                                       || !mapParentClasses.NullOrEmpty() || !planetLayers.NullOrEmpty();

        /// <summary>這張地圖符合任一條件（沒有任何條件時一律 true；沒有地圖時 false）。</summary>
        public bool Allows(Map map)
        {
            if (!HasAnyCondition)
            {
                return true;
            }
            if (map == null)
            {
                return false;
            }
            MapGeneratorDef gen = map.generatorDef;
            if (gen != null && mapGenerators != null && mapGenerators.Contains(gen))
            {
                return true;
            }
            if (gen?.modExtensions != null && mapGeneratorExtensions != null)
            {
                foreach (DefModExtension e in gen.modExtensions)
                {
                    for (int i = 0; i < mapGeneratorExtensions.Count; i++)
                    {
                        if (mapGeneratorExtensions[i] != null && mapGeneratorExtensions[i].IsInstanceOfType(e))
                        {
                            return true;
                        }
                    }
                }
            }
            MapParent parent = map.Parent;
            if (parent != null && mapParents != null && mapParents.Contains(parent.def))
            {
                return true;
            }
            if (parent != null && mapParentClasses != null)
            {
                for (int i = 0; i < mapParentClasses.Count; i++)
                {
                    if (mapParentClasses[i] != null && mapParentClasses[i].IsInstanceOfType(parent))
                    {
                        return true;
                    }
                }
            }
            if (planetLayers != null && map.Tile.Valid && planetLayers.Contains(map.Tile.LayerDef))
            {
                return true;
            }
            return false;
        }

        public override IEnumerable<string> ConfigErrors()
        {
            foreach (string e in base.ConfigErrors())
            {
                yield return e;
            }
            if (mapGeneratorExtensions != null)
            {
                foreach (Type t in mapGeneratorExtensions)
                {
                    if (t == null || !typeof(DefModExtension).IsAssignableFrom(t))
                    {
                        yield return $"mapGeneratorExtensions entry {t} is not a DefModExtension type";
                    }
                }
            }
            if (mapParentClasses != null)
            {
                foreach (Type t in mapParentClasses)
                {
                    if (t == null || !typeof(MapParent).IsAssignableFrom(t))
                    {
                        yield return $"mapParentClasses entry {t} is not a MapParent type";
                    }
                }
            }
        }
    }

    /// <summary>建築面板顯示判斷的共用入口（其他 PlaceWorker 也可以直接呼叫）。</summary>
    public static class BuildVisibilityUtility
    {
        /// <summary>這個藍圖在 <paramref name="map"/> 的建築面板要不要顯示：沒掛 <see cref="BuildVisibleOnMapsExtension"/> 時回傳 <paramref name="fallback"/>。</summary>
        public static bool VisibleOn(BuildableDef def, Map map, bool fallback = true)
        {
            BuildVisibleOnMapsExtension ext = def?.GetModExtension<BuildVisibleOnMapsExtension>();
            return ext == null ? fallback : ext.Allows(map);
        }
    }

    /// <summary>
    /// 建築面板只在符合 <see cref="BuildVisibleOnMapsExtension"/> 的地圖（目前看的地圖）顯示。
    /// 沒掛擴充時不限制（並在設定錯誤裡提醒）。
    /// </summary>
    public class PlaceWorker_VisibleOnMaps : PlaceWorker
    {
        public override bool IsBuildDesignatorVisible(BuildableDef def)
        {
            return BuildVisibilityUtility.VisibleOn(def, Find.CurrentMap);
        }
    }

    /// <summary>掛了 <see cref="PlaceWorker_VisibleOnMaps"/> 卻沒有 <see cref="BuildVisibleOnMapsExtension"/> 的 Def：啟動時警告一次。</summary>
    [StaticConstructorOnStartup]
    public static class BuildVisibilityConfigCheck
    {
        static BuildVisibilityConfigCheck()
        {
            foreach (ThingDef def in DefDatabase<ThingDef>.AllDefs)
            {
                // 原版自動產生的藍圖與施工框架會複製 placeWorkers、不複製 modExtensions；建築面板只看建築本體，不檢查它們。
                if (def.entityDefToBuild == null)
                {
                    Check(def);
                }
            }
            foreach (BuildableDef def in DefDatabase<TerrainDef>.AllDefs)
            {
                Check(def);
            }
        }

        private static void Check(BuildableDef def)
        {
            if (def.placeWorkers == null || !def.placeWorkers.Contains(typeof(PlaceWorker_VisibleOnMaps)))
            {
                return;
            }
            if (!def.HasModExtension<BuildVisibleOnMapsExtension>())
            {
                Log.Warning($"[Fortified] {def.defName} uses PlaceWorker_VisibleOnMaps but has no BuildVisibleOnMapsExtension; it is shown on every map.");
            }
        }
    }
}
