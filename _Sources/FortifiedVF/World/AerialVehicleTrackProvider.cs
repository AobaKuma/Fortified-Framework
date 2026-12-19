using System.Collections.Generic;
using Fortified;
using RimWorld;
using RimWorld.Planet;
using Vehicles.World;
using Verse;

namespace FortifiedVF
{
    /// <summary>
    /// 把所有飛行中的 VF 載具交給防空網路。所有陣營都列出，敵我由防空節點自己判斷。
    /// 正在違反封鎖空域的載具不列：封鎖攔截已把它包成 <see cref="BlockadeViolatorTrack"/>，
    /// 同一個世界物件只能有一條航跡（防空網路依物件 ID 保存偵測與鎖定狀態）。
    /// 只掃 VF 的 VehicleWorldObjectsHolder.AerialVehicles，成本跟飛行中的載具數成正比，不跟據點數。
    /// 包裝物件依 ID 快取，保留航線版本（<see cref="AerialVehicleAirTrack.RouteRevision"/>）與上次的角速度。
    /// </summary>
    public sealed class AerialVehicleTrackProvider : AirTrackProvider
    {
        public static readonly AerialVehicleTrackProvider Instance = new AerialVehicleTrackProvider();

        private readonly Dictionary<int, AerialVehicleAirTrack> tracks = new Dictionary<int, AerialVehicleAirTrack>();
        private readonly HashSet<int> seen = new HashSet<int>();
        private readonly HashSet<int> violators = new HashSet<int>();
        private readonly List<int> stale = new List<int>();

        public override void CollectTracks(List<IAirTrack> into)
        {
            violators.Clear();
            IReadOnlyList<IAirTrack> blockade = WorldComponent_BlockadeInterception.Current?.Violators;
            if (blockade != null)
            {
                for (int i = 0; i < blockade.Count; i++)
                {
                    if (blockade[i].Self != null) { violators.Add(blockade[i].Self.ID); }
                }
            }

            seen.Clear();
            // VF 自己維護飛行中載具的清單（依加入順序，所有客戶端相同），只掃它；沒有這個元件時才掃全部世界物件。
            List<AerialVehicleInFlight> aerials = Find.World?.GetComponent<VehicleWorldObjectsHolder>()?.AerialVehicles;
            if (aerials != null)
            {
                for (int i = 0; i < aerials.Count; i++) { Consider(aerials[i], into); }
            }
            else
            {
                List<WorldObject> objects = Find.WorldObjects.AllWorldObjects;
                for (int i = 0; i < objects.Count; i++) { Consider(objects[i] as AerialVehicleInFlight, into); }
            }

            if (tracks.Count > seen.Count)
            {
                stale.Clear();
                foreach (int id in tracks.Keys)
                {
                    if (!seen.Contains(id)) { stale.Add(id); }
                }
                for (int i = 0; i < stale.Count; i++) { tracks.Remove(stale[i]); }
            }
        }

        private void Consider(AerialVehicleInFlight aerial, List<IAirTrack> into)
        {
            if (!IsTrackable(aerial) || !seen.Add(aerial.ID) || violators.Contains(aerial.ID)) { return; }
            if (!tracks.TryGetValue(aerial.ID, out AerialVehicleAirTrack track) || track.Aerial != aerial)
            {
                track = new AerialVehicleAirTrack(aerial);
                tracks[aerial.ID] = track;
            }
            into.Add(track);
        }

        /// <summary>正在世界地圖上飛、有航線、有陣營的 VF 載具。</summary>
        public static bool IsTrackable(AerialVehicleInFlight aerial)
            => aerial != null && !aerial.Destroyed && aerial.Vehicle != null && aerial.Vehicle.Faction != null
               && aerial.Vehicle.CompVehicleLauncher != null && aerial.Flying && !(aerial.flightPath?.Empty ?? true);

        /// <summary>這個世界物件目前的包裝（沒有時建立一個；抵達回報用）。</summary>
        public AerialVehicleAirTrack TrackFor(AerialVehicleInFlight aerial)
        {
            if (aerial == null) { return null; }
            if (!tracks.TryGetValue(aerial.ID, out AerialVehicleAirTrack track) || track.Aerial != aerial)
            {
                track = new AerialVehicleAirTrack(aerial);
                tracks[aerial.ID] = track;
            }
            return track;
        }
    }

    /// <summary>VF 載具違反封鎖空域時，由封鎖攔截接戰；命中規則與一般航跡相同。</summary>
    public sealed class AerialVehicleBlockadeTarget : IBlockadeTargetHandler
    {
        public static readonly AerialVehicleBlockadeTarget Instance = new AerialVehicleBlockadeTarget();

        public bool InFlight(WorldObject target)
            => target is AerialVehicleInFlight aerial && AerialVehicleTrackProvider.IsTrackable(aerial);

        /// <summary>中立陣營的封鎖圈對玩家的飛行器不開火：不算違規，改由一般航跡偵測並扣好感。</summary>
        public bool MayBeEngagedBy(WorldObject target, Faction defender)
            => !NeutralOverflight.Exempt((target as AerialVehicleInFlight)?.Vehicle?.Faction ?? target?.Faction, defender);

        public bool TryApplyHit(WorldObject target, Faction by)
        {
            if (!(target is AerialVehicleInFlight aerial)) { return false; }
            AerialVehicleHitUtility.ApplyHit(aerial, by);
            return true;
        }
    }
}
