using System.Collections.Generic;
using Fortified;
using Vehicles;
using Verse;

namespace FortifiedVF
{
    /// <summary>
    /// 導彈發射車（TEL，P3-1）：沿用出貨的發射軌（<see cref="CompMissileLauncher_Rail"/>）——選靶、打擊規劃、波次、導引通道、
    /// 升空與世界航跡都是同一套，打擊規劃把它當一般發射平台。差別只有兩點：
    /// <list type="bullet">
    /// <item>導彈放在載具貨艙；貨艙裡只有符合 <see cref="CompProperties_VehicleMissileLauncher.missiles"/> 篩選的物品算彈藥
    /// （沒設篩選時，帶導彈設定的物品才算），所以鋼鐵、食物不會被當成導彈。</item>
    /// <item>只在部署時能發射（<see cref="CompVehicleDeployment"/>）。</item>
    /// </list>
    /// </summary>
    public class CompProperties_VehicleMissileLauncher : CompProperties_MissileRailLauncher
    {
        /// <summary>貨艙裡哪些物品算導彈（與彈架的儲存篩選同格式）。</summary>
        public ThingFilter missiles;

        public CompProperties_VehicleMissileLauncher() { compClass = typeof(CompVehicleMissileLauncher); }

        public override void ResolveReferences(ThingDef parentDef)
        {
            base.ResolveReferences(parentDef);
            missiles?.ResolveReferences();
        }

        public bool IsMissile(Thing thing)
        {
            if (thing == null) { return false; }
            if (missiles != null) { return missiles.Allows(thing); }
            return thing.TryGetComp<CompMissileConfig>() != null || thing.def.HasModExtension<MissileItemExtension>();
        }
    }

    public class CompVehicleMissileLauncher : CompMissileLauncher_Rail
    {
        private CompProperties_VehicleMissileLauncher VehicleProps => (CompProperties_VehicleMissileLauncher)props;

        protected override ThingOwner HeldContainer => (parent as VehiclePawn)?.inventory?.innerContainer;

        protected override bool IsStrikeRound(Thing thing) => VehicleProps.IsMissile(thing) && base.IsStrikeRound(thing);

        public override bool Active => base.Active && CompVehicleDeployment.IsDeployed(parent);
    }
}
