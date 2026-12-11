using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Fortified
{
    public class CompProperties_MissileRunwayLauncher : CompProperties_MissileRailLauncher
    {
        public CompProperties_MissileRunwayLauncher()
        {
            compClass = typeof(CompMissileLauncher_Runway);
        }
    }

    /// <summary>
    /// 跑道頭上的巡飛彈發射：彈放在跑道頭的 <see cref="CompMissileRackStorage"/> 裡（殖民者從儲存架裝填，同其他發射平台），
    /// 打擊規劃照一般對地發射平台排程。發射時不升空，而是播彈體 <see cref="MissileBodyDef.runwayTakeoff"/> 指定的
    /// 跑道起飛動畫（<see cref="AerocraftTakeoffRun"/>）：推油門、滑行、離地、飛出地圖後才交給世界航跡。
    /// 只收有 <see cref="MissileBodyDef.runwayTakeoff"/> 的彈；跑道頭上停著飛機、跑道還有起飛中的機體或淨空區有人時不發。
    /// </summary>
    public class CompMissileLauncher_Runway : CompMissileLauncher_Rail, IStrikeLaunchSource
    {
        private Building_AerocraftRunwayHead Head => parent as Building_AerocraftRunwayHead;

        /// <summary>這枚彈的跑道起飛動畫；沒有時不能從跑道頭發射。</summary>
        public static ThingDef TakeoffDefOf(MissileConfig config) => config?.body?.runwayTakeoff;

        protected override bool IsStrikeRound(Thing thing)
            => base.IsStrikeRound(thing) && TakeoffDefOf(MissileItemExtension.ConfigFor(thing)) != null;

        public override bool Active => base.Active && Head != null && Head.MunitionLaunchBlockedReason(false) == null;

        // 淨空區有人只延後佇列裡的這一枚（留在本波等補射），不算平台失效。
        bool IStrikeLaunchSource.QueuedLaunchBlocked(int now, bool salvoContinuation)
            => !Active || (!salvoContinuation && OnCooldown(now)) || Head.MunitionLaunchBlockedReason(true) != null;

        public override int DepartureTicksFor(MissileConfig config, PlanetTile target)
        {
            ThingDef takeoff = TakeoffDefOf(config);
            return takeoff != null ? AerocraftTakeoffRun.EstimateTicks(takeoff, null) : base.DepartureTicksFor(config, target);
        }

        public override int LaunchDeparture(WorldObject worldObject, ThingDef launchDef, PlanetTile targetTile, Thing round = null)
        {
            Building_AerocraftRunwayHead head = Head;
            ThingDef takeoff = TakeoffDefOf((worldObject as WorldObject_OutgoingMissile)?.config ?? MissileItemExtension.ConfigFor(round));
            if (takeoff == null || head == null || !head.Spawned)
            {
                return base.LaunchDeparture(worldObject, launchDef, targetTile, round);
            }
            float? heading = MissileProjectileMaker.DepartureHeading(head.Map.Tile, targetTile);
            AerocraftTakeoffRun.Begin(takeoff, head.Map, round?.def ?? launchDef, head.Position, head.Rotation, worldObject, heading);
            return Find.TickManager.TicksGame;
        }

        public override string CompInspectStringExtra()
        {
            string s = base.CompInspectStringExtra();
            if (!HasAmmo || Head == null) { return s; }
            string reason = Head.MunitionLaunchBlockedReason(true);
            if (reason == null) { return s; }
            string line = "FFF.Aerocraft.Runway.MunitionWaiting".Translate(reason);
            return s.NullOrEmpty() ? line : s + "\n" + line;
        }
    }
}
