using System.Collections.Generic;
using CombatExtended;
using Fortified;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace FortifiedCE
{
    /// <summary>
    /// 飛越世界地圖的砲彈在防空網路裡的樣子：看得到、會預警，不能攔截（落地後交給 CE 近防砲）。
    /// 等速沿大圓飛行；高度是拋物線，只影響畫出來的弧線，偵測一律用頂點高度。
    /// </summary>
    public abstract class ShellAirTrack : IAirTrack
    {
        /// <summary>投射物 def 沒有 <see cref="AirTargetExtension"/> 時的砲彈特徵：比導彈小、飛得高。</summary>
        private static readonly AirTargetExtension DefaultProps = new AirTargetExtension { distanceLevel = 0.8f, speed = 20f, altitude = 5000f };

        public abstract WorldObject Self { get; }
        public abstract Faction Attacker { get; }
        public abstract PlanetTile Origin { get; }
        public abstract PlanetTile Destination { get; }
        protected abstract ThingDef Shell { get; }

        /// <summary>目前飛完的比例（0–1）與每 tick 前進的比例。</summary>
        protected abstract float Progress { get; }
        protected abstract float ProgressPerTick { get; }

        public bool IsShell => true;
        public bool MayBeEngagedBy(Faction defender) => false;
        public void Notify_Intercepted(Faction by) { }

        public AirTrackSignature Signature => (Shell?.GetModExtension<AirTargetExtension>() ?? DefaultProps).Signature;

        private Vector3 Start => Find.WorldGrid.GetTileCenter(Origin);
        private Vector3 End => Find.WorldGrid.GetTileCenter(Destination);

        public float AngularSpeed => Vector3.Angle(Start, End) * Mathf.Deg2Rad * ProgressPerTick;

        public int TicksToArrival => Mathf.Max(1, Mathf.CeilToInt((1f - Mathf.Clamp01(Progress)) / ProgressPerTick));

        private float ProgressAt(int ticksAhead) => Mathf.Clamp01(Progress + ProgressPerTick * Mathf.Max(0, ticksAhead));

        public Vector3 PositionAt(int ticksAhead) => Vector3.Slerp(Start, End, ProgressAt(ticksAhead));

        public float AltitudeAt(int ticksAhead)
        {
            float p = ProgressAt(ticksAhead);
            return Signature.altitude * 4f * p * (1f - p);
        }
    }

    /// <summary>CE 的世界砲彈（玩家的 CE 火砲、據點的還擊）。</summary>
    public sealed class CETravelingShellTrack : ShellAirTrack
    {
        private readonly TravelingShell shell;
        private readonly PlanetTile origin, destination;
        private int tiles = -1;

        public CETravelingShellTrack(TravelingShell shell)
        {
            this.shell = shell;
            origin = shell.StartTile;
            destination = shell.DestinationTile;
        }

        public override WorldObject Self => shell;
        public override Faction Attacker => shell.Faction;
        public override PlanetTile Origin => origin;
        public override PlanetTile Destination => destination;
        protected override ThingDef Shell => shell.shellDef;

        /// <summary>
        /// 總格數：與 <see cref="TravelingThing.TryTravel"/> 相同的算法（取整數）。相鄰的格子可能是 0，
        /// 這時 CE 的 TraveledPtc 在起點是 NaN，砲彈下一 tick 就抵達。
        /// </summary>
        private int Tiles
        {
            get
            {
                if (tiles < 0)
                {
                    PlanetLayer layer = Origin.Layer == Destination.Layer ? Origin.Layer : Find.WorldGrid.Surface;
                    tiles = (int)layer.ApproxDistanceInTiles(Origin, Destination);
                }
                return tiles;
            }
        }

        protected override float Progress
        {
            get
            {
                float traveled = shell.TraveledPtc;
                return float.IsNaN(traveled) ? 0f : traveled;
            }
        }

        protected override float ProgressPerTick => Tiles <= 0 ? 1f : Mathf.Clamp(shell.TilesPerTick / Tiles, 1e-6f, 1f);

        /// <summary>還在飛的砲彈。瞬間命中的光束沒有可追蹤的飛行過程。</summary>
        public static bool Trackable(TravelingShell shell)
            => !shell.Destroyed && shell.shellDef?.projectile is ProjectilePropertiesCE props && props.shellingProps != null && !props.isInstant;
    }

    /// <summary>FFF 超視距火砲的世界砲彈。</summary>
    public sealed class ArtilleryStrikeTrack : ShellAirTrack
    {
        private readonly WorldObject_ArtilleryStrike strike;

        public ArtilleryStrikeTrack(WorldObject_ArtilleryStrike strike) { this.strike = strike; }

        public override WorldObject Self => strike;
        public override Faction Attacker => strike.attackerFaction;
        public override PlanetTile Origin => strike.InitialTile;
        public override PlanetTile Destination => strike.destinationTile;
        protected override ThingDef Shell => strike.projectileDef;
        protected override float Progress => strike.TraveledPct;
        protected override float ProgressPerTick => Mathf.Clamp(strike.TraveledPctPerTick, 1e-6f, 1f);

        public static bool Trackable(WorldObject_ArtilleryStrike strike)
            => !strike.Destroyed;
    }

    /// <summary>把世界上在飛的砲彈交給防空網路。由 <see cref="CECompatBootstrap"/> 註冊，所以只在有 CE 時存在。</summary>
    public sealed class ShellTrackProvider : AirTrackProvider
    {
        private readonly Dictionary<WorldObject, IAirTrack> tracks = new Dictionary<WorldObject, IAirTrack>();
        private readonly List<WorldObject> gone = new List<WorldObject>();

        public static bool IsShell(WorldObject o) => o is TravelingShell || o is WorldObject_ArtilleryStrike;

        public override void CollectTracks(List<IAirTrack> into)
        {
            List<WorldObject> objects = Find.WorldObjects.AllWorldObjects;
            int found = 0;
            for (int i = 0; i < objects.Count; i++)
            {
                IAirTrack track = TrackFor(objects[i]);
                if (track == null) { continue; }
                into.Add(track);
                found++;
            }
            if (tracks.Count <= found) { return; }
            gone.Clear();
            foreach (WorldObject o in tracks.Keys)
            {
                if (o.Destroyed || !objects.Contains(o)) { gone.Add(o); }
            }
            for (int i = 0; i < gone.Count; i++) { tracks.Remove(gone[i]); }
        }

        private IAirTrack TrackFor(WorldObject o)
        {
            if (!IsShell(o)) { return null; }
            bool trackable = o is TravelingShell shell ? CETravelingShellTrack.Trackable(shell) : ArtilleryStrikeTrack.Trackable((WorldObject_ArtilleryStrike)o);
            if (!trackable) { return null; }
            if (!tracks.TryGetValue(o, out IAirTrack track))
            {
                track = o is TravelingShell ce ? new CETravelingShellTrack(ce) : (IAirTrack)new ArtilleryStrikeTrack((WorldObject_ArtilleryStrike)o);
                if (!track.Origin.Valid || !track.Destination.Valid) { return null; }
                tracks[o] = track;
            }
            return track;
        }
    }

    /// <summary>
    /// 砲彈一加入世界就喚醒雷達網路：它只飛幾秒，等不到長週期檢查。CE 是先加入世界、之後才填彈種與目的地，
    /// 這裡只登記物件，網路到下一個掃描 tick 才讀它。
    /// </summary>
    [HarmonyPatch(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Add))]
    public static class Patch_ShellTrackAdded
    {
        public static void Postfix(WorldObject o)
        {
            if (ShellTrackProvider.IsShell(o)) { WorldComponent_AirDefenseNetwork.Current?.NotifyTrackChanged(o); }
        }
    }
}
