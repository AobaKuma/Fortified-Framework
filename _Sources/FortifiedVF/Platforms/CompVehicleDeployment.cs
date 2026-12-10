using System.Collections.Generic;
using Fortified;
using RimWorld;
using UnityEngine;
using Vehicles;
using Verse;

namespace FortifiedVF
{
    /// <summary>
    /// 載具防空平台的「部署／收起」狀態（P3-3）。雷達車、防空車的 comp 只在部署時運作。
    /// <list type="bullet">
    /// <item>玩家載具：停住且引擎關閉（未徵召）時按「部署」，經過 <see cref="CompProperties_VehicleDeployment.deployTicks"/> 後完成；
    /// 部署（含部署中）期間不能徵召、不能下移動命令，要先收起。收起立即生效。</item>
    /// <item>若指定 <see cref="CompProperties_VehicleDeployment.operatorRole"/>，該角色沒人時視為未部署。</item>
    /// <item>NPC 載具沒有人按按鈕：沒在移動就算部署（VF 的 NPC 載具一直是徵召狀態，不能用它判斷）。</item>
    /// </list>
    /// </summary>
    public class CompProperties_VehicleDeployment : CompProperties
    {
        public int deployTicks = 600;

        /// <summary>需要有人的角色（VF role key）；空白表示不需要。</summary>
        public string operatorRole;

        public CompProperties_VehicleDeployment() { compClass = typeof(CompVehicleDeployment); }
    }

    /// <remarks>
    /// 是 <see cref="ThingComp"/> 而不是 VF 的 <c>VehicleComp</c>：FFF 常排在 VF 前面載入，FortifiedVF 的型別若繼承 VF 的型別，
    /// 載入組件時解析不到基底類別，整個 FortifiedVF 都會被拒絕（2026-12-10 自動測試）。徵召限制改由
    /// <see cref="Patch_VehicleCanDraft"/> 套在 <c>VehiclePawn.CanDraft</c> 上；玩家載具要徵召才能下移動命令，所以也擋住了移動。
    /// </remarks>
    public class CompVehicleDeployment : ThingComp
    {
        private bool deploying;

        /// <summary>部署完成的 tick；收起時為 -1。</summary>
        private int deployedAt = -1;

        public CompProperties_VehicleDeployment Props => (CompProperties_VehicleDeployment)props;

        private bool PlayerControlled => parent.Faction != null && parent.Faction.IsPlayer;

        /// <summary>玩家按過部署（部署中或已部署）。</summary>
        public bool Ordered => deploying;

        public bool Deploying => deploying && Find.TickManager.TicksGame < deployedAt;

        /// <summary>防空裝置可運作的部署狀態。</summary>
        public bool Deployed
        {
            get
            {
                if (!(parent is VehiclePawn vehicle) || !vehicle.Spawned) { return false; }
                if (!OperatorPresent(vehicle)) { return false; }
                // VF 讓 NPC 載具一直保持徵召（引擎開著），所以只看有沒有在移動。
                if (!PlayerControlled) { return !(vehicle.vehiclePather?.Moving ?? false); }
                return deploying && Find.TickManager.TicksGame >= deployedAt;
            }
        }

        private bool OperatorPresent(VehiclePawn vehicle)
        {
            if (Props.operatorRole.NullOrEmpty()) { return true; }
            VehicleRoleHandler handler = vehicle.GetHandler(Props.operatorRole);
            return handler != null && handler.thingOwner.Count > 0;
        }

        /// <summary><paramref name="thing"/> 上的防空裝置能否運作：有部署 comp 看它，沒有就看載具是否停著。</summary>
        public static bool IsDeployed(Thing thing)
        {
            if (!(thing is VehiclePawn vehicle) || !vehicle.Spawned) { return false; }
            CompVehicleDeployment comp = vehicle.GetComp<CompVehicleDeployment>();
            if (comp != null) { return comp.Deployed; }
            return !(vehicle.vehiclePather?.Moving ?? false);
        }

        public AcceptanceReport CanDeploy()
        {
            if (!(parent is VehiclePawn vehicle) || !vehicle.Spawned) { return false; }
            if (vehicle.Drafted || (vehicle.vehiclePather?.Moving ?? false)) { return "FFF.VF.DeployNeedsStop".Translate(); }
            if (!OperatorPresent(vehicle)) { return "FFF.VF.DeployNeedsOperator".Translate(RoleLabel(vehicle)); }
            return true;
        }

        public void Deploy()
        {
            if (deploying || !CanDeploy().Accepted) { return; }
            deploying = true;
            deployedAt = Find.TickManager.TicksGame + Mathf.Max(0, Props.deployTicks);
            WorldComponent_AirDefenseNetwork.Current?.MarkNodesDirty();
        }

        public void Stow()
        {
            if (!deploying) { return; }
            deploying = false;
            deployedAt = -1;
            WorldComponent_AirDefenseNetwork.Current?.MarkNodesDirty();
        }

        /// <summary>徵召限制：部署（含部署中）的玩家載具不能徵召。</summary>
        public AcceptanceReport CanDraft()
            => PlayerControlled && deploying ? "FFF.VF.DeployedCannotMove".Translate() : AcceptanceReport.WasAccepted;

        public override IEnumerable<Gizmo> CompGetGizmosExtra()
        {
            foreach (Gizmo g in base.CompGetGizmosExtra()) { yield return g; }
            if (!PlayerControlled) { yield break; }
            if (!deploying)
            {
                AcceptanceReport can = CanDeploy();
                Command_Action deploy = new Command_Action
                {
                    defaultLabel = "FFF.VF.Deploy".Translate(),
                    defaultDesc = "FFF.VF.DeployDesc".Translate(Props.deployTicks.ToStringTicksToPeriod()),
                    icon = TexCommand.Install,
                    action = Deploy,
                };
                if (!can.Accepted) { deploy.Disable(can.Reason); }
                yield return deploy;
            }
            else
            {
                yield return new Command_Action
                {
                    defaultLabel = "FFF.VF.Stow".Translate(),
                    defaultDesc = "FFF.VF.StowDesc".Translate(),
                    icon = TexCommand.Install,
                    action = Stow,
                };
            }
        }

        public override string CompInspectStringExtra()
        {
            if (!(parent is VehiclePawn vehicle)) { return null; }
            string state = Deployed ? "FFF.VF.StateDeployed".Translate()
                : Deploying ? "FFF.VF.StateDeploying".Translate((deployedAt - Find.TickManager.TicksGame).ToStringTicksToPeriod())
                : "FFF.VF.StateStowed".Translate();
            if (deploying && !OperatorPresent(vehicle)) { state += " (" + "FFF.VF.DeployNeedsOperator".Translate(RoleLabel(vehicle)) + ")"; }
            return state;
        }

        private string RoleLabel(VehiclePawn vehicle)
            => vehicle.GetHandler(Props.operatorRole)?.role.label ?? Props.operatorRole;

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Values.Look(ref deploying, "fffDeploying");
            Scribe_Values.Look(ref deployedAt, "fffDeployedAt", -1);
        }
    }
}
