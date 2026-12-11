using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 在空的飛行器當波次打擊的發射源（docs/固定翼UAV_出擊回收_實作計畫.md §5.12.2）：候選是掛點上的打擊彈，
    /// 射程與飛行時間從飛行器當下所在格算，發射走 <see cref="WorldObject_Aerocraft.FireStore"/>（從空中出發，沒有升空段）。
    /// 需要中途導引的彈用飛行器自己的導引通道，不佔指揮台所在圖的火控；通道全滿時視同冷卻（留在本波等）。
    /// 彈道由機上解算，人工版指揮台不必計算。
    /// </summary>
    public partial class CompAerocraft : IStrikeLaunchSource
    {
        /// <summary>機體目前所在的飛行中世界物件；停在地圖上、發射架裡時為 null。</summary>
        public WorldObject_Aerocraft Craft => parent.ParentHolder is WorldObject_Aerocraft craft && craft.Airframe == parent ? craft : null;

        ThingWithComps IStrikeLaunchSource.Parent => parent;

        string IStrikeLaunchSource.Label => AerocraftName;

        /// <summary>這架所屬、還沒結束的出擊編組（§5.12.3）；沒有時為 null。</summary>
        public StrikeSortie Sortie => StrikeSorties.For(parent);

        /// <summary>還沒到發射點的出擊編組。</summary>
        private StrikeSortie PendingSortie => Sortie is StrikeSortie s && s.stage != SortieStage.OnStation ? s : null;

        /// <summary>起點：在空時是所在格；編組還沒起飛時是計畫的發射點。</summary>
        PlanetTile IStrikeLaunchSource.OriginTile
        {
            get
            {
                WorldObject_Aerocraft craft = Craft;
                if (craft != null && craft.Airborne && PendingSortie == null) { return craft.Tile; }
                return Sortie?.launchTile ?? craft?.Tile ?? PlanetTile.Invalid;
            }
        }

        /// <summary>在空、在線，有編組時要已到發射點：可以下令發射。</summary>
        public bool Active => Craft is WorldObject_Aerocraft craft && craft.Airborne && !craft.LinkLost && PendingSortie == null;

        /// <summary>掛點上的打擊彈，加上出擊編組還沒掛上的預定彈（含被保留的）。</summary>
        public IEnumerable<Thing> StrikeRounds
        {
            get
            {
                List<AerocraftHardpoint> hardpoints = State.hardpoints;
                for (int i = 0; i < hardpoints.Count; i++)
                {
                    Thing store = hardpoints[i].store;
                    if (store != null && !store.Destroyed && MissileRoleExtension.CanStrike(store)) { yield return store; }
                }
                StrikeSortie sortie = Sortie;
                if (sortie == null) { yield break; }
                foreach (Thing r in sortie.PlannedRounds)
                {
                    if (!OwnsMounted(r) && MissileRoleExtension.CanStrike(r)) { yield return r; }
                }
            }
        }

        /// <summary>這枚彈現在掛在這架的掛點上。</summary>
        public bool OwnsMounted(Thing round)
        {
            if (round == null || round.Destroyed) { return false; }
            List<AerocraftHardpoint> hardpoints = State.hardpoints;
            for (int i = 0; i < hardpoints.Count; i++)
            {
                if (ReferenceEquals(hardpoints[i].store, round)) { return true; }
            }
            return false;
        }

        /// <summary>導引通道全滿（編組還沒到位時不算：那是「平台未就緒」）。</summary>
        public bool OnCooldown(int now) => PendingSortie == null && Craft is WorldObject_Aerocraft craft && craft.GuidanceChannelsUsed >= craft.GuidanceChannelsTotal;

        /// <summary>導引通道空出的時間；編組還沒到位時是預估到位時間（時間軸用）。</summary>
        public int CooldownTicksRemaining(int now)
        {
            StrikeSortie pending = PendingSortie;
            if (pending != null) { return StrikeSorties.TicksUntilOnStation(pending); }
            return Craft?.TicksUntilGuidanceFree ?? 0;
        }

        /// <summary>同一波內各枚的間隔：讓導引通道輪得過來（每條通道佔 <see cref="AirDefenseTuningDef.strikeGuidanceTicks"/>）。</summary>
        public int SalvoIntervalTicks
        {
            get
            {
                int channels = Mathf.Max(1, AerocraftTuningDef.Current.maxSimultaneousGuidedPerAerocraft);
                return Mathf.CeilToInt(AirDefenseTuningDef.Current.strikeGuidanceTicks / (float)channels) + 1;
            }
        }

        public int CooldownTicksAfterLaunch => SalvoIntervalTicks;

        /// <summary>掛在掛點上，或是出擊編組的預定彈。</summary>
        public bool OwnsRound(Thing round)
        {
            if (OwnsMounted(round)) { return true; }
            return round != null && !round.Destroyed && Sortie?.Plans(round) == true;
        }

        public MissileConfig BuildFiringConfig(Thing round) => OwnsRound(round) ? MissileItemExtension.ConfigFor(round) : null;

        public int AimTicks => 0;

        public int DepartureTicksFor(MissileConfig config, PlanetTile target) => 0;

        int IStrikeLaunchSource.MapChannelCost(MissileConfig config) => 0;

        bool IStrikeLaunchSource.OnboardSolution => true;

        bool IStrikeLaunchSource.CanEngage(MissileConfig config, PlanetTile target, out string reason)
        {
            PlanetTile from = ((IStrikeLaunchSource)this).OriginTile;
            if (!from.Valid)
            {
                reason = "FFF.Aerocraft.Strike.NotAirborne".Translate();
                return false;
            }
            return WorldObject_Aerocraft.InAirLaunchRange(config, from, target, out reason);
        }

        bool IStrikeLaunchSource.QueuedLaunchBlocked(int now, bool salvoContinuation) => !Active || OnCooldown(now);

        WorldObject_OutgoingMissile IStrikeLaunchSource.TryLaunch(GlobalTargetInfo target, Thing round, bool salvoContinuation, out string reason)
        {
            WorldObject_Aerocraft craft = Craft;
            if (craft == null)
            {
                reason = "FFF.Aerocraft.Strike.NotAirborne".Translate();
                return null;
            }
            return craft.FireStore(round, target, out reason, ownReport: false);
        }
    }
}
