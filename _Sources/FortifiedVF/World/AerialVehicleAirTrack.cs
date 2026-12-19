using System.Collections.Generic;
using Fortified;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Vehicles;
using Vehicles.World;
using Verse;

namespace FortifiedVF
{
    /// <summary>
    /// 飛行中的 VF 載具（<see cref="AerialVehicleInFlight"/>），包裝成 BVR 的世界層航跡。
    /// VF 的航線是一串大圓航段（<see cref="FlightPath"/>），每個航段等速：目前航段從 <c>position</c> 以
    /// <c>transition</c> 插值到第一個節點；之後的航段以相同的角速度依序飛過其餘節點。
    /// 特徵（速度、高度、隱身）取自 VehicleDef 上的 <see cref="AirTargetExtension"/>，沒有時用預設值。
    /// </summary>
    public sealed class AerialVehicleAirTrack : IAirTrack
    {
        /// <summary>角速度未知（剛起飛、停在節點上）時當成這麼久才抵達，避免防空以為它即將落地。</summary>
        private const int UnknownArrivalTicks = 60000;

        private readonly AerialVehicleInFlight aerial;
        private float lastAngularSpeed;
        private PlanetTile lastDestination = PlanetTile.Invalid;
        private int routeRevision;

        // 一個 tick 內航線不會變：攔截求解反覆呼叫 PositionAt，航點與各航段弧長每 tick 只算一次。
        private int legsTick = -1;
        private int legsCount = -1;
        private PlanetTile legsDestination = PlanetTile.Invalid;
        private readonly List<Vector3> legEnds = new List<Vector3>();
        private readonly List<float> legArcs = new List<float>();
        private Vector3 legsStart;
        private float legsTotal;

        /// <summary>這個 tick 的航段（起點是目前位置）；同一 tick 再呼叫直接回傳快取。</summary>
        private void EnsureLegs()
        {
            int now = Find.TickManager?.TicksGame ?? 0;
            List<FlightNode> path = Nodes;
            int count = path?.Count ?? 0;
            PlanetTile destination = Destination;
            // 同一 tick 內重新規劃航線（節點數或終點變了）也要重算。
            if (legsTick == now && legsCount == count && legsDestination == destination) { return; }
            legsTick = now;
            legsCount = count;
            legsDestination = destination;
            legEnds.Clear();
            legArcs.Clear();
            legsTotal = 0f;
            legsStart = aerial.DrawPos;
            List<FlightNode> nodes = Nodes;
            if (nodes == null) { return; }
            Vector3 from = legsStart;
            for (int i = 0; i < nodes.Count; i++)
            {
                Vector3 to = nodes[i].GetCenter(aerial);
                float arc = Arc(from, to);
                legEnds.Add(to);
                legArcs.Add(arc);
                legsTotal += arc;
                from = to;
            }
        }

        public AerialVehicleAirTrack(AerialVehicleInFlight aerial) { this.aerial = aerial; }

        public AerialVehicleInFlight Aerial => aerial;

        public WorldObject Self => aerial;

        public Faction Attacker => aerial.Vehicle?.Faction ?? aerial.Faction;

        public PlanetTile Origin => aerial.Tile;

        private List<FlightNode> Nodes => aerial.flightPath?.Path;

        public PlanetTile Destination
        {
            get
            {
                List<FlightNode> nodes = Nodes;
                return nodes.NullOrEmpty() ? PlanetTile.Invalid : nodes[nodes.Count - 1].Tile;
            }
        }

        public MapParent TargetParent
        {
            get
            {
                List<FlightNode> nodes = Nodes;
                return nodes.NullOrEmpty() ? null : nodes[nodes.Count - 1].WorldObject as MapParent;
            }
        }

        public static AirTargetExtension PropsOf(VehiclePawn vehicle)
            => vehicle?.VehicleDef?.GetModExtension<AirTargetExtension>() ?? AirTargetExtension.Default;

        public AirTrackSignature Signature => PropsOf(aerial.Vehicle).Signature;

        /// <summary>目前航段的角速度（弧度／tick）；停在節點上（航段長度 0）時沿用上一次的值。</summary>
        public float AngularSpeed
        {
            get
            {
                List<FlightNode> nodes = Nodes;
                if (nodes.NullOrEmpty()) { return 0f; }
                float arc = Arc(aerial.position, nodes[0].GetCenter(aerial));
                float pct = VFReflection.SpeedPctPerTick(aerial);
                if (arc > 1e-6f && pct > 0f && pct < 1f) { lastAngularSpeed = arc * pct; }
                return lastAngularSpeed;
            }
        }

        public int TicksToArrival
        {
            get
            {
                float speed = AngularSpeed;
                if (speed <= 0f) { return UnknownArrivalTicks; }
                return Mathf.Clamp(Mathf.CeilToInt(RemainingArc() / speed), 1, UnknownArrivalTicks);
            }
        }

        /// <summary>目的地改變（重新規劃航線）時遞增：飛向舊會合點的攔截彈判定目標脫離。</summary>
        public int RouteRevision
        {
            get
            {
                PlanetTile destination = Destination;
                if (destination != lastDestination)
                {
                    if (lastDestination.Valid) { routeRevision++; }
                    lastDestination = destination;
                }
                return routeRevision;
            }
        }

        public float AltitudeAt(int ticksAhead) => Signature.altitude;

        public Vector3 PositionAt(int ticksAhead)
        {
            EnsureLegs();
            Vector3 from = legsStart;
            float speed = AngularSpeed;
            if (ticksAhead <= 0 || speed <= 0f || legEnds.Count == 0) { return from; }
            float left = speed * ticksAhead;
            for (int i = 0; i < legEnds.Count; i++)
            {
                Vector3 to = legEnds[i];
                float arc = legArcs[i];
                if (left <= arc) { return arc <= 1e-6f ? to : Vector3.Slerp(from, to, left / arc); }
                left -= arc;
                from = to;
            }
            return from;
        }

        /// <summary>從目前位置沿剩下的節點到終點的總弧長（弧度）。</summary>
        private float RemainingArc()
        {
            EnsureLegs();
            return legsTotal;
        }

        private static float Arc(Vector3 a, Vector3 b)
            => a == Vector3.zero || b == Vector3.zero ? 0f : Vector3.Angle(a, b) * Mathf.Deg2Rad;

        /// <summary>中立陣營只偵測並扣好感，不對玩家的飛行器開火（<see cref="NeutralOverflight"/>）。</summary>
        public bool MayBeEngagedBy(Faction defender) => !NeutralOverflight.Exempt(Attacker, defender);

        public void Notify_Intercepted(Faction by) => AerialVehicleHitUtility.ApplyHit(aerial, by);
    }
}
