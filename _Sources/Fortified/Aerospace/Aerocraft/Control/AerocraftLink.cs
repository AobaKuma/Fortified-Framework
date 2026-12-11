using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>失聯行為：資料鏈中斷超過寬限時間後，機體自己做的事。</summary>
    public enum AerocraftLinkLossBehavior
    {
        ReturnHome,
        Loiter,
        SelfDestruct,
    }

    public class CompProperties_AerocraftGroundStation : CompProperties
    {
        /// <summary>資料鏈距離（世界格）；乘上機體的 <see cref="AerocraftExtension.linkRangeTiles"/>。</summary>
        public float linkRangeTiles = 6f;

        /// <summary>同時控制的機體數。</summary>
        public int channels = 2;

        public CompProperties_AerocraftGroundStation()
        {
            compClass = typeof(CompAerocraftGroundStation);
        }
    }

    /// <summary>地面控制站：提供資料鏈距離與控制通道。需要電力、沒有故障時才在線。</summary>
    public class CompAerocraftGroundStation : ThingComp
    {
        private CompPowerTrader power;
        private CompFlickable flick;

        public CompProperties_AerocraftGroundStation Props => (CompProperties_AerocraftGroundStation)props;

        public bool Online => parent.Spawned && (power == null || power.PowerOn) && (flick == null || flick.SwitchIsOn) && !parent.IsBrokenDown();

        public PlanetTile Tile => parent.Map?.Tile ?? PlanetTile.Invalid;

        public override void PostSpawnSetup(bool respawningAfterLoad)
        {
            base.PostSpawnSetup(respawningAfterLoad);
            power = parent.GetComp<CompPowerTrader>();
            flick = parent.GetComp<CompFlickable>();
            AerocraftLink.Register(this);
        }

        public override void PostDeSpawn(Map map, DestroyMode mode = DestroyMode.Vanish)
        {
            base.PostDeSpawn(map, mode);
            AerocraftLink.Deregister(this);
        }

        /// <summary>考慮干擾後的實際距離（世界格）。</summary>
        public float EffectiveRange(float aircraftFactor) => Props.linkRangeTiles * Mathf.Max(0f, aircraftFactor)
            * EWEnvironment.DetectionFactor(EWEnvironment.JamAt(MissileWorldUtility.TileCenter(Tile), parent.Faction));

        public override string CompInspectStringExtra()
        {
            Faction f = parent.Faction;
            string s = "FFF.Aerocraft.Link.StationInfo".Translate(Props.linkRangeTiles.ToString("0.#"), Props.channels);
            if (f != null) { s += "\n" + "FFF.Aerocraft.Link.Channels".Translate(AerocraftLink.ChannelsUsed(f), AerocraftLink.ChannelsTotal(f)); }
            float jam = EWEnvironment.JamAt(MissileWorldUtility.TileCenter(Tile), f);
            if (jam > 0f) { s += "\n" + "FFF.Aerocraft.Link.Jammed".Translate(jam.ToStringPercent()); }
            return s;
        }
    }

    /// <summary>
    /// 資料鏈與控制通道（docs §5.8）。只管玩家陣營：NPC 的飛行器（之後的 P8）一律視為在線。
    /// 控制站登記在這裡（不存檔，生成時登記）；讀檔換世界時清掉。
    /// </summary>
    public static class AerocraftLink
    {
        private static readonly List<CompAerocraftGroundStation> stations = new List<CompAerocraftGroundStation>();
        private static Game owner;
        private static readonly HashSet<Map> stationMaps = new HashSet<Map>();

        private static List<CompAerocraftGroundStation> Stations
        {
            get
            {
                if (owner != Current.Game) { stations.Clear(); owner = Current.Game; }
                return stations;
            }
        }

        internal static void Register(CompAerocraftGroundStation station)
        {
            if (!Stations.Contains(station)) { Stations.Add(station); }
        }

        internal static void Deregister(CompAerocraftGroundStation station) => Stations.Remove(station);

        /// <summary>這個陣營的飛行器是否受資料鏈限制。</summary>
        public static bool Applies(Faction faction) => faction != null && faction.IsPlayer;

        public static IEnumerable<CompAerocraftGroundStation> OnlineStations(Faction faction)
        {
            List<CompAerocraftGroundStation> list = Stations;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                CompAerocraftGroundStation s = list[i];
                if (s.parent.Destroyed || !s.parent.Spawned) { list.RemoveAt(i); continue; }
                if (s.parent.Faction == faction && s.Online) { yield return s; }
            }
        }

        /// <summary>控制通道總數：在線控制站的通道，加上與控制站同地圖、通電的戰情終端各 +1。</summary>
        public static int ChannelsTotal(Faction faction)
        {
            int total = 0;
            HashSet<Map> maps = stationMaps;
            maps.Clear();
            foreach (CompAerocraftGroundStation s in OnlineStations(faction))
            {
                total += Mathf.Max(0, s.Props.channels);
                maps.Add(s.parent.Map);
            }
            foreach (Map map in maps)
            {
                foreach (Building b in map.listerBuildings.allBuildingsColonist)
                {
                    CompWarRoomConsole console = b.GetComp<CompWarRoomConsole>();
                    if (console != null && b.Faction == faction && console.PowerOK) { total++; }
                }
            }
            return total;
        }

        /// <summary>佔用中的通道：這個陣營在空中的飛行器。</summary>
        public static int ChannelsUsed(Faction faction)
        {
            int used = 0;
            WorldComponent_Aerocraft comp = WorldComponent_Aerocraft.Current;
            if (comp == null) { return 0; }
            foreach (WorldObject_Aerocraft a in comp.Airborne)
            {
                if (a.Faction == faction) { used++; }
            }
            return used;
        }

        /// <summary>能不能再派一架從 <paramref name="tile"/> 出擊：有在線控制站涵蓋該格，且還有空通道。</summary>
        public static bool CanControlNew(Faction faction, PlanetTile tile, AerocraftExtension ext, out string reason)
        {
            reason = null;
            if (!Applies(faction)) { return true; }
            if (ChannelsUsed(faction) >= ChannelsTotal(faction))
            {
                reason = ChannelsTotal(faction) == 0 ? "FFF.Aerocraft.Link.NoStation".Translate() : "FFF.Aerocraft.Link.NoChannel".Translate();
                return false;
            }
            if (!InRange(faction, MissileWorldUtility.TileCenter(tile), ext, out _, out _))
            {
                reason = "FFF.Aerocraft.Link.NoStationInRange".Translate();
                return false;
            }
            return true;
        }

        /// <summary>
        /// <paramref name="pos"/> 是否在任一在線控制站的資料鏈內（含干擾）；<paramref name="distance"/>／<paramref name="range"/> 是最近的那座。
        /// 機體所在位置的干擾也會縮短距離。
        /// </summary>
        public static bool InRange(Faction faction, Vector3 pos, AerocraftExtension ext, out float distance, out float range)
            => InRange(faction, pos, ext, null, out distance, out range, out _);

        /// <summary>
        /// 同 <see cref="InRange(Faction, Vector3, AerocraftExtension, out float, out float)"/>，再加上中繼：不在任何控制站範圍內時，
        /// 找一架在空中、直接連上控制站、掛著中繼莢艙的同陣營機體（不是 <paramref name="self"/>），在它的中繼距離內也算在線（只算一跳）。
        /// 經中繼時 <paramref name="relay"/> 是那架機體，<paramref name="distance"/>／<paramref name="range"/> 是到它的距離與中繼距離。
        /// </summary>
        public static bool InRange(Faction faction, Vector3 pos, AerocraftExtension ext, WorldObject_Aerocraft self, out float distance, out float range, out WorldObject_Aerocraft relay)
        {
            relay = null;
            if (StationInRange(faction, pos, ext, out distance, out range)) { return true; }
            WorldComponent_Aerocraft world = WorldComponent_Aerocraft.Current;
            if (world == null) { return false; }
            float jam = EWEnvironment.DetectionFactor(EWEnvironment.JamAt(pos, faction));
            foreach (WorldObject_Aerocraft r in world.Airborne)
            {
                if (r == self || r.Faction != faction || r.LinkLost) { continue; }
                float relayRange = AerocraftHardpoints.RelayRange(r.Comp) * jam;
                if (relayRange <= 0f) { continue; }
                Vector3 at = r.PositionAt(0);
                if (!StationInRange(faction, at, r.Ext, out _, out _)) { continue; }
                float d = MissileWorldUtility.SurfaceTilesBetween(at, pos);
                if (d > relayRange || (relay != null && d >= distance)) { continue; }
                relay = r;
                distance = d;
                range = relayRange;
            }
            return relay != null;
        }

        private static bool StationInRange(Faction faction, Vector3 pos, AerocraftExtension ext, out float distance, out float range)
        {
            distance = float.MaxValue;
            range = 0f;
            float factor = (ext?.linkRangeTiles ?? 1f) * EWEnvironment.DetectionFactor(EWEnvironment.JamAt(pos, faction));
            bool ok = false;
            foreach (CompAerocraftGroundStation s in OnlineStations(faction))
            {
                float d = MissileWorldUtility.SurfaceTilesBetween(MissileWorldUtility.TileCenter(s.Tile), pos);
                float r = s.EffectiveRange(factor);
                if (d <= r) { ok = true; }
                if (d - r < distance - range) { distance = d; range = r; }
            }
            return ok;
        }

        /// <summary>切換失聯行為的指令（發射架上的機體、世界上的飛行器共用）。</summary>
        public static Command_Action LinkLossCommand(AerocraftState state)
        {
            return new Command_Action
            {
                defaultLabel = "FFF.Aerocraft.Link.Behavior".Translate(("FFF.Aerocraft.Link.Behavior." + state.linkLoss).Translate()),
                defaultDesc = "FFF.Aerocraft.Link.BehaviorDesc".Translate(),
                icon = state.linkLoss switch
                {
                    AerocraftLinkLossBehavior.ReturnHome => AerocraftTex.BlockedHeadBack,
                    AerocraftLinkLossBehavior.SelfDestruct => AerocraftTex.BlockedSelfCrush,
                    _ => AerocraftTex.BlockedCircle,
                },
                action = () =>
                {
                    int n = System.Enum.GetValues(typeof(AerocraftLinkLossBehavior)).Length;
                    state.linkLoss = (AerocraftLinkLossBehavior)(((int)state.linkLoss + 1) % n);
                },
            };
        }

        /// <summary>世界地圖上畫出這個陣營所有在線控制站的資料鏈圈。</summary>
        public static void DrawRings(Faction faction, AerocraftExtension ext)
        {
            float factor = ext?.linkRangeTiles ?? 1f;
            foreach (CompAerocraftGroundStation s in OnlineStations(faction))
            {
                int r = Mathf.FloorToInt(s.EffectiveRange(factor));
                if (r > 0 && s.Tile.Valid) { GenDraw.DrawWorldRadiusRing(s.Tile, r); }
            }
            WorldComponent_Aerocraft world = WorldComponent_Aerocraft.Current;
            if (world == null) { return; }
            foreach (WorldObject_Aerocraft a in world.Airborne)
            {
                int r = Mathf.FloorToInt(AerocraftHardpoints.RelayRange(a.Comp));
                if (r > 0 && a.Faction == faction && !a.LinkLost && a.Tile.Valid) { GenDraw.DrawWorldRadiusRing(a.Tile, r); }
            }
        }
    }
}
