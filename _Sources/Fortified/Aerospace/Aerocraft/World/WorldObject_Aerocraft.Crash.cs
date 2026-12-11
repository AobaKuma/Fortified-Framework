using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 在有地圖的格上墜毀（docs §5.5、§5.8）：被擊落或油盡時，站點上空（或所在格有地圖）就在地圖上生成攔截殘骸特效與殘骸，
    /// 掛點上沒射出的飛彈有機率殉爆（威力同 <see cref="CompMissileCookOff"/>）。自毀不經這裡。
    /// </summary>
    public partial class WorldObject_Aerocraft
    {
        private static readonly CompProperties_MissileCookOff CrashCookOffProps = new CompProperties_MissileCookOff();
        private static readonly List<MissileConfig> tmpCrashConfigs = new List<MissileConfig>();

        /// <summary>墜毀時要落在哪張地圖：站點上空的站點地圖，否則所在格上已有的地圖。</summary>
        private Map CrashMap()
        {
            Map site = SiteMap;
            if (site != null) { return site; }
            List<Map> maps = Find.Maps;
            for (int i = 0; i < maps.Count; i++)
            {
                if (maps[i].Tile == Tile) { return maps[i]; }
            }
            return null;
        }

        /// <summary>在地圖上墜毀；所在格沒有地圖時什麼都不做。之後由呼叫者 <see cref="Lose"/>。</summary>
        private void CrashOnMap()
        {
            Map map = CrashMap();
            Thing airframe = Airframe;
            if (map == null || airframe == null) { return; }

            float heading = OverSite ? siteHeading : Rand.Range(0f, 360f);
            int radius = Mathf.Max(1, Mathf.RoundToInt(Mathf.Min(map.Size.x, map.Size.z) * 0.35f));
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, radius, c => c.Standable(map), out IntVec3 cell)) { cell = map.Center; }

            int seed = Gen.HashCombineInt(ID, Find.TickManager.TicksGame);
            InterceptEventData data = InterceptEventData.Build(null, cell, map.Size, map.Center, terminal: true, aimCell: cell, approach: 1f,
                sound: null, seed: seed, p: InterceptDebrisPhysics.Default, headingOverride: heading);
            IntVec3 debris = MapComponent_InterceptEffects.Trigger(map, data);
            IntVec3 wreckCell = debris.IsValid && debris.InBounds(map) ? debris : cell;

            ThingDef wreckDef = Ext?.wreckDef ?? ThingDefOf.ChunkSlagSteel;
            Thing wreck = ThingMaker.MakeThing(wreckDef, wreckDef.MadeFromStuff ? GenStuff.DefaultStuffFor(wreckDef) : null);
            GenPlace.TryPlaceThing(wreck, wreckCell, map, ThingPlaceMode.Near);

            bool cookedOff = false;
            tmpCrashConfigs.Clear();
            ThingOwner stores = Comp?.Stores;
            if (stores != null)
            {
                for (int i = 0; i < stores.Count; i++)
                {
                    MissileConfig cfg = MissileItemExtension.ConfigFor(stores[i]);
                    for (int n = 0; n < stores[i].stackCount; n++) { tmpCrashConfigs.Add(cfg); }
                }
            }
            if (tmpCrashConfigs.Count > 0 && Rand.Chance(AerocraftTuningDef.Current.crashCookOffChance))
            {
                MissileCookOffYield yield = MissileCookOffYield.Compute(tmpCrashConfigs, CrashCookOffProps);
                if (yield.radius > 0f)
                {
                    yield.Detonate(wreckCell, map, null, CrashCookOffProps);
                    cookedOff = true;
                }
            }
            tmpCrashConfigs.Clear();

            if (Faction == Faction.OfPlayer || map.IsPlayerHome)
            {
                Messages.Message((cookedOff ? "FFF.Aerocraft.World.CrashedCookOff" : "FFF.Aerocraft.World.Crashed").Translate(Label, map.Parent?.LabelCap ?? "?"),
                    new TargetInfo(wreckCell, map), MessageTypeDefOf.NegativeEvent, historical: false);
            }
            AerocraftEvents.RaiseCrashedOnMap(this, map, wreckCell, cookedOff);
        }
    }
}
