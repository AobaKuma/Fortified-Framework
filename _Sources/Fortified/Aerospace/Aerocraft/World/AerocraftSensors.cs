using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 機載感測器（docs §5.3.1、§5.9）：在空、資料鏈在線、有 <see cref="AerocraftExtension.sensorRangeTiles"/> 的飛行器，
    /// 在防空網路的偵測掃描裡當作臨時、無地圖的偵測點。只負責「看見」：寫入陣營情報與玩家介面的代表探測者，
    /// 不產生陣地節點、不提供火力。地面節點能不能接戰照原規則（資料鏈：同陣營本次掃描看到即可）。
    /// </summary>
    public static class AerocraftSensors
    {
        /// <summary>有沒有任何會偵測的飛行器在空：有就讓網路照常掃描（否則沒有地面節點時網路會休眠，UAV 什麼都看不到）。</summary>
        public static bool AnyActive
        {
            get
            {
                WorldComponent_Aerocraft comp = WorldComponent_Aerocraft.Current;
                if (comp == null) { return false; }
                var list = comp.Airborne;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].SensorActive) { return true; }
                }
                return false;
            }
        }

        /// <summary>這架飛行器對 <paramref name="track"/> 的偵測距離（世界格；含隱身與機體位置的干擾）。</summary>
        public static float RangeFor(WorldObject_Aerocraft eye, IAirDefenseTrack track)
        {
            AerocraftExtension ext = eye.Ext;
            if (ext == null || ext.sensorRangeTiles <= 0f) { return 0f; }
            float range = MissileWorldMotion.DetectionRange(ext.sensorRangeTiles, 0, track.TargetProps);
            return range * EWEnvironment.DetectionFactor(EWEnvironment.JamAt(eye.PositionAt(0), eye.Faction));
        }

        /// <summary>
        /// 讓在空的飛行器觀測 <paramref name="track"/>：每個看見它的陣營都記一筆情報。回傳代表探測者
        /// （玩家優先，其次最近），沒有人看見時回傳 null。<paramref name="nodeFaction"/> 是地面節點已選出的代表陣營：
        /// 玩家已由地面看見時不會被取代。
        /// </summary>
        public static WorldObject_Aerocraft Observe(IAirDefenseTrack track, int now, Faction nodeFaction)
        {
            WorldComponent_Aerocraft comp = WorldComponent_Aerocraft.Current;
            if (comp == null || track?.Self == null) { return null; }
            var list = comp.Airborne;
            if (list.Count == 0) { return null; }
            WorldObject_Aerocraft best = null;
            float bestDistance = float.MaxValue;
            Vector3 pos = track.PositionAt(0);
            for (int i = 0; i < list.Count; i++)
            {
                WorldObject_Aerocraft eye = list[i];
                if (!eye.SensorActive || eye == track.Self || eye.Faction == null) { continue; }
                if (track.Attacker == null || AirDefenseAlertPolicy.IsFriendly(eye.Faction, track.Attacker)) { continue; }
                float distance = MissileWorldUtility.SurfaceTilesBetween(eye.PositionAt(0), pos);
                if (distance > RangeFor(eye, track)) { continue; }
                AirDefenseObservation observation = track.State.ObservationOf(eye.Faction, create: true);
                bool firstSight = observation.firstSeenTick < 0;
                if (firstSight) { observation.firstSeenTick = now; }
                observation.lastSeenTick = now;
                observation.lastPosition = pos;
                observation.knownDestination = track.Destination;
                if (firstSight) { AirDefenseHooks.WorldEvent(AirCombatEventKind.TrackDetected, track, eye.Faction, null, effector: eye.Airframe); }
                int rank = eye.Faction.IsPlayer ? 1 : 0;
                int bestRank = best == null ? -1 : best.Faction.IsPlayer ? 1 : 0;
                if (rank > bestRank || (rank == bestRank && distance < bestDistance)) { best = eye; bestDistance = distance; }
            }
            if (best == null) { return null; }
            // 地面已有代表探測者：只有玩家的 UAV 能取代非玩家的節點（玩家介面要顯示玩家看見的）。
            if (nodeFaction != null && (nodeFaction.IsPlayer || !best.Faction.IsPlayer)) { return null; }
            return best;
        }
    }
}
