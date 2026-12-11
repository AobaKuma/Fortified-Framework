using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Fortified
{
    public class CompProperties_MissileRailLauncher : CompProperties
    {
        /// <summary>預設升空 def（thingClass 應為 DMSE.Projectile_MissileLaunch）：彈體沒有 launchProjectile 時使用。</summary>
        public ThingDef skyfaller;

        /// <summary>落點 incoming skyfaller（thingClass 應為 DMSE.MissileIncoming）。</summary>
        public ThingDef skyfallerIncoming;

        /// <summary>世界旅行物件（worldObjectClass 應為 DMSE.WorldObject_OutgoingMissile）。</summary>
        public WorldObjectDef worldObjectDef;

        /// <summary>當裝填的導彈物品無自身 CompMissileConfig 時，用此彈體建立發射設定。</summary>
        public MissileBodyDef missileBody;

        /// <summary>一次發射後的冷卻（tick）。</summary>
        public int launchCooldownTicks = 600;

        /// <summary>離場 skyfaller 生成於建築前方（沿朝向）的格數。</summary>
        public int launchForwardCells = 2;

        /// <summary>波次打擊時同一平台各枚的漣波發射間隔（tick）；冷卻在本平台最後一枚之後起算。</summary>
        public int salvoIntervalTicks = 30;

        public CompProperties_MissileRailLauncher()
        {
            compClass = typeof(CompMissileLauncher_Rail);
        }

        public override System.Collections.Generic.IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string e in base.ConfigErrors(parentDef)) { yield return e; }
            string launchError = MissileProjectileMaker.LaunchDefError(skyfaller, "skyfaller");
            if (launchError != null) { yield return launchError; }
        }
    }

    /// <summary>
    /// 巡飛彈發射軌：<see cref="CompMissileLauncher_WorldTargeting"/> 家族中彈藥以實體 Thing
    /// 存於 parent 容器（<see cref="Building_MissileRack"/>）的成員，由
    /// <see cref="CompMissileRackRenderer"/> 依建築朝向渲染；發射時取出該 Thing。
    ///
    /// 與 <see cref="CompMissileLauncher_Fueled"/> 的差異：彈藥來源是容器中的實體導彈，而非
    /// <see cref="CompRefuelable"/> 的抽象燃料。選靶／發射流程由中介類統一提供。
    ///
    /// 容器可能同時放著攔截彈（輕型發射箱與 SAM 共用彈艙）：只有可進攻的導彈
    /// （<see cref="MissileRoleExtension.CanStrike"/>）算本平台的彈藥。
    /// </summary>
    public class CompMissileLauncher_Rail : CompMissileLauncher_WorldTargeting
    {
        public CompProperties_MissileRailLauncher Props => (CompProperties_MissileRailLauncher)props;

        protected override int LaunchCooldownTicks => Props.launchCooldownTicks;

        protected override string CooldownScribeKey => "railLaunchCooldownUntil";

        public override int SalvoIntervalTicks => Props.salvoIntervalTicks;

        /// <summary>
        /// 放實體導彈的容器：預設是 parent 自己（<see cref="Building_MissileRack"/>）。
        /// 掛 <see cref="CompMissileRackStorage"/> 的建築（跑道頭）用 comp 的容器。
        /// 載具發射車（FortifiedVF）改成載具貨艙——原版 Pawn 的 <c>GetDirectlyHeldThings</c> 回 null。
        /// </summary>
        protected virtual ThingOwner HeldContainer =>
            parent.GetComp<CompMissileRackStorage>()?.HeldContainer ?? (parent as IThingHolder)?.GetDirectlyHeldThings();

        /// <summary>容器裡的物品是否算本平台的對地彈。彈架的儲存篩選只放得進導彈；共用貨艙的子類要再篩一次。</summary>
        protected virtual bool IsStrikeRound(Thing thing) => MissileRoleExtension.CanStrike(thing);

        public override IEnumerable<Thing> StrikeRounds
        {
            get
            {
                ThingOwner owner = HeldContainer;
                if (owner == null) { yield break; }
                for (int i = 0; i < owner.Count; i++)
                {
                    if (IsStrikeRound(owner[i])) { yield return owner[i]; }
                }
            }
        }

        private bool Holds(Thing round)
        {
            ThingOwner owner = HeldContainer;
            return round != null && owner != null && owner.Contains(round);
        }

        public override bool HasAmmo => StrikeRounds.Any();

        protected override string LoadedStatusText => null;

        protected override ThingDef LaunchSkyfallerDef => Props.skyfaller;

        protected override ThingDef IncomingSkyfallerDef => Props.skyfallerIncoming;

        protected override WorldObjectDef TravelWorldObjectDef => Props.worldObjectDef;

        protected override int LaunchForwardCells => Props.launchForwardCells;

        protected override string GizmoLabel => "ScorerLaunch".Translate();

        protected override string GizmoDesc => "ScorerLaunchDesc".Translate();

        protected override string NoAmmoDisableReason => "FFF.MissileLauncher.Rail.NoMissileLoaded".Translate();

        /// <summary>
        /// 建立發射設定：優先採用導彈物品自身的 CompMissileConfig，其次是物品宣告的彈體
        /// （<see cref="MissileItemExtension"/>，V1／白蟻等固定構型彈），最後才由 Props.missileBody 生成。
        /// 攔截彈不會被補成對地設定。
        /// </summary>
        public override MissileConfig BuildFiringConfig(Thing round)
        {
            if (!Holds(round) || !IsStrikeRound(round))
            {
                return null;
            }
            MissileConfig own = MissileItemExtension.ConfigFor(round);
            if (own != null)
            {
                return own;
            }
            if (Props.missileBody != null)
            {
                return MissileConfig.NewWithDefaults(Props.missileBody);
            }
            return null;
        }

        /// <summary>消耗指定的實體導彈。</summary>
        protected override void ConsumeAmmo(Thing round)
        {
            if (!Holds(round))
            {
                return;
            }
            MissileRackUtility.ConsumeOne(round);
        }
    }
}
