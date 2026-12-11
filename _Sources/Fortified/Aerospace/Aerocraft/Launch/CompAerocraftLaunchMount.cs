using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace Fortified
{
    public class CompProperties_AerocraftLaunchMount : CompProperties
    {
        public CompProperties_AerocraftLaunchMount()
        {
            compClass = typeof(CompAerocraftLaunchMount);
        }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string e in base.ConfigErrors(parentDef)) { yield return e; }
            if (!typeof(Building_MissileRack).IsAssignableFrom(parentDef.thingClass)) { yield return "CompAerocraftLaunchMount needs a Building_MissileRack parent"; }
            if (parentDef.GetCompProperties<CompProperties_AirGate>() == null) { yield return "CompAerocraftLaunchMount needs a CompAirGate (Launch) on the same def"; }
        }
    }

    /// <summary>
    /// 既有導彈發射架兼做 UAV 發射點（docs/固定翼UAV_出擊回收_實作計畫.md §5.1.1）：架的容器也能放一架發射架型機體
    /// （放 UAV 時佔掉容量，不能同時放飛彈；儲存篩選要允許機體物品）。出擊、失聯行為、大修、油槽轉油、整補與維修都跟專用發射架一樣。
    /// </summary>
    public class CompAerocraftLaunchMount : ThingComp, IAerocraftLaunchMount
    {
        private CompPowerTrader powerInt;
        private CompRefuelable refuelInt;

        private CompPowerTrader Power => powerInt ??= parent.GetComp<CompPowerTrader>();
        private CompRefuelable Refuel => refuelInt ??= parent.GetComp<CompRefuelable>();

        public Thing Parent => parent;
        public ThingOwner HeldContainer => (parent as IThingHolder)?.GetDirectlyHeldThings();
        public Rot4 LaunchRotation => MissileRackUtility.LaunchRotationOf(parent);
        public IntVec3 LaunchCell => parent.Position;

        /// <summary>架上的機體；沒有（或放的是飛彈）為 null。</summary>
        public Thing Airframe => HeldContainer?.FirstOrDefault(t => t.TryGetComp<CompAerocraft>() != null);

        public CompAerocraft AirframeComp => Airframe?.TryGetComp<CompAerocraft>();

        public bool CanLaunch(out string reason)
        {
            reason = null;
            if (!parent.Spawned) { reason = "FFF.Aerocraft.Gate.NoMap".Translate(); return false; }
            if (Power != null && !Power.PowerOn) { reason = "NoPower".Translate(); return false; }
            if (parent.IsBrokenDown()) { reason = "BrokenDown".Translate(); return false; }
            return true;
        }

        public override void CompTickInterval(int delta)
        {
            base.CompTickInterval(delta);
            if (parent.IsHashIntervalTick(250, delta)) { AerocraftRefit.TransferFuel(Refuel, AirframeComp); }
        }

        public override IEnumerable<Gizmo> CompGetGizmosExtra()
        {
            foreach (Gizmo g in base.CompGetGizmosExtra()) { yield return g; }
            if (parent.Faction != Faction.OfPlayer) { yield break; }
            Thing airframe = Airframe;
            if (airframe == null) { yield break; }
            yield return AerocraftSortie.LaunchCommand(this, airframe);
            CompAerocraft ac = AirframeComp;
            yield return AerocraftLink.LinkLossCommand(ac.State);
            if (AerocraftRefit.OverhaulCommand(parent, ac) is Gizmo overhaul) { yield return overhaul; }
        }

        public override string CompInspectStringExtra()
        {
            CompAerocraft comp = AirframeComp;
            return comp == null ? null : comp.AerocraftName + ": " + comp.CompInspectStringExtra();
        }
    }
}
