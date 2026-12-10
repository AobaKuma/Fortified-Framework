using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 建立並發射一枚通用「來襲導彈」世界物件。
    /// <paramref name="target"/>：鎖定的目標（供終端更新追蹤）；null 表示打擊固定 tile。
    /// </summary>
    public static class IncomingMissileUtility
    {
        /// <summary>呼叫端沒指定世界物件 Def 時用的預設（<see cref="AirDefenseTuningDef.defaultIncomingWorldObject"/>）。</summary>
        public static WorldObjectDef DefaultWorldObjectDef => AirDefenseTuningDef.Current.defaultIncomingWorldObject;

        /// <summary>呼叫端與彈體都沒指定抵達 skyfaller 時用的預設（<see cref="AirDefenseTuningDef.defaultIncomingMissile"/>）。</summary>
        public static ThingDef DefaultIncomingDef => AirDefenseTuningDef.Current.defaultIncomingMissile;

        public static WorldObject_IncomingMissile Launch(
            PlanetTile source,
            PlanetTile destination,
            MissileConfig config,
            Faction attacker,
            ThingDef incomingDef = null,
            WorldObjectDef worldObjectDef = null,
            MapParent target = null,
            int maxRange = 0)
        {
            WorldObject_IncomingMissile wo = Make(source, destination, config, attacker, incomingDef, worldObjectDef, target, maxRange);
            if (wo != null) { Find.WorldObjects.Add(wo); }
            return wo;
        }

        /// <summary>
        /// 同 <see cref="Launch"/>，但不加入世界：交給地圖上的離場彈，飛出地圖邊緣時才加入
        /// （<see cref="Projectile_MissileLaunch.worldObject"/>）。
        /// </summary>
        public static WorldObject_IncomingMissile Make(
            PlanetTile source,
            PlanetTile destination,
            MissileConfig config,
            Faction attacker,
            ThingDef incomingDef = null,
            WorldObjectDef worldObjectDef = null,
            MapParent target = null,
            int maxRange = 0)
        {
            WorldObjectDef woDef = worldObjectDef ?? DefaultWorldObjectDef;
            if (woDef == null)
            {
                Log.Error("[Fortified] No incoming-missile WorldObjectDef: pass one, or set defaultIncomingWorldObject on the AirDefenseTuningDef.");
                return null;
            }

            WorldObject_IncomingMissile wo = (WorldObject_IncomingMissile)WorldObjectMaker.MakeWorldObject(woDef);
            wo.Tile = source;
            wo.destinationTile = destination;
            wo.config = config;
            wo.targetParent = target;
            wo.incomingSkyfaller = incomingDef
                ?? (config != null && config.body != null ? config.body.incomingSkyfaller : null)
                ?? DefaultIncomingDef;
            if (attacker != null) { wo.SetFaction(attacker); }
            wo.LimitRange(maxRange);
            return wo;
        }
    }
}
