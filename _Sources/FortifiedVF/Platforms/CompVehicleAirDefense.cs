using Fortified;
using RimWorld;
using Vehicles;
using Verse;
using Verse.Sound;

namespace FortifiedVF
{
    /// <summary>
    /// 防空車（P3-1）：地圖層的點防禦武器（<see cref="IMapAirEffector"/>），框架負責挑目標、擲骰、攔截特效。
    /// 只在部署時開火；每發有冷卻，設了 <see cref="CompProperties_VehicleAirDefense.ammoDef"/> 時從載具貨艙扣彈藥。
    /// 地圖上要有同陣營的感測器（雷達車也算），波次才會建立。
    /// </summary>
    public class CompProperties_VehicleAirDefense : CompProperties
    {
        public float hitChance = 0.5f;
        public int cooldownTicks = 180;
        public bool midcourse = true;
        public bool terminal = true;

        /// <summary>每發消耗的彈藥（放在載具貨艙）；null 表示不需要彈藥。</summary>
        public ThingDef ammoDef;
        public int ammoPerShot = 1;

        public SoundDef fireSound;

        public CompProperties_VehicleAirDefense() { compClass = typeof(CompVehicleAirDefense); }
    }

    /// <remarks><see cref="ThingComp"/> 而非 VF 的 VehicleComp，原因見 <see cref="CompVehicleDeployment"/>。</remarks>
    public class CompVehicleAirDefense : ThingComp, IMapAirEffector
    {
        private int nextShotTick;

        public CompProperties_VehicleAirDefense Props => (CompProperties_VehicleAirDefense)props;

        public Thing Source => parent;

        public int AmmoCount
        {
            get
            {
                if (Props.ammoDef == null) { return int.MaxValue; }
                return (parent as VehiclePawn)?.inventory?.innerContainer.TotalStackCountOfDef(Props.ammoDef) ?? 0;
            }
        }

        public bool HasAmmo => Props.ammoDef == null || AmmoCount >= Props.ammoPerShot;

        public bool CanFire(int now) => now >= nextShotTick && HasAmmo && CompVehicleDeployment.IsDeployed(parent);

        public bool CanEngage(MapAirEngagement engagement)
            => engagement.Phase == MapAirPhase.Terminal ? Props.terminal : Props.midcourse;

        public float HitChance(MapAirEngagement engagement) => Props.hitChance;

        public bool TryFire(MapAirEngagement engagement, int now)
        {
            if (!CanFire(now)) { return false; }
            if (Props.ammoDef != null && !ConsumeAmmo()) { return false; }
            nextShotTick = now + Props.cooldownTicks;
            // 有砲塔頭（CompVehicleTurretFacing）時轉向來襲物的落點，讓開火看得出方向。
            if (engagement.ImpactCell.IsValid) { TurretFacing.For(parent)?.ForceFaceTarget(engagement.ImpactCell.ToVector3Shifted(), 60); }
            Props.fireSound?.PlayOneShot(new TargetInfo(parent.Position, parent.Map));
            return true;
        }

        private bool ConsumeAmmo()
        {
            ThingOwner cargo = (parent as VehiclePawn)?.inventory?.innerContainer;
            if (cargo == null) { return false; }
            int left = Props.ammoPerShot;
            for (int i = cargo.Count - 1; i >= 0 && left > 0; i--)
            {
                Thing t = cargo[i];
                if (t.def != Props.ammoDef) { continue; }
                int take = System.Math.Min(left, t.stackCount);
                cargo.Take(t, take).Destroy();
                left -= take;
            }
            return left <= 0;
        }

        public override void PostSpawnSetup(bool respawningAfterLoad)
        {
            base.PostSpawnSetup(respawningAfterLoad);
            parent.Map?.GetComponent<MapComponent_AirEffectors>()?.RegisterAll(this);
        }

        public override void PostDeSpawn(Map map, DestroyMode mode = DestroyMode.Vanish)
        {
            base.PostDeSpawn(map, mode);
            map?.GetComponent<MapComponent_AirEffectors>()?.DeregisterAll(this);
        }

        public override string CompInspectStringExtra()
        {
            string ammo = Props.ammoDef == null ? null : "FFF.VF.AirDefenseAmmo".Translate(Props.ammoDef.LabelCap, AmmoCount);
            string state = CompVehicleDeployment.IsDeployed(parent) ? "FFF.BVR.Online".Translate() : "FFF.BVR.Offline".Translate();
            return "FFF.VF.AirDefenseState".Translate(state) + (ammo != null ? "\n" + ammo : "");
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Values.Look(ref nextShotTick, "fffNextShotTick");
        }
    }
}
