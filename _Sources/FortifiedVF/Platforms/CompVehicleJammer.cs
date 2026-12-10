using Fortified;

namespace FortifiedVF
{
    /// <summary>
    /// 電子戰車（P3-1）：沿用出貨的干擾站（<see cref="CompJammer"/>：世界層干擾圈、導引破壞、通訊台停用、戰情室與反輻射目標），
    /// 只在載具部署時運作（<see cref="CompVehicleDeployment"/>）。干擾圈以載具所在地圖的 tile 為中心，與干擾站相同。
    /// </summary>
    public class CompProperties_VehicleJammer : CompProperties_Jammer
    {
        public CompProperties_VehicleJammer() { compClass = typeof(CompVehicleJammer); }
    }

    public class CompVehicleJammer : CompJammer
    {
        public override bool Active => base.Active && CompVehicleDeployment.IsDeployed(parent);

        /// <summary>收起時不發射，反輻射彈也看不到。</summary>
        public override bool ActiveForSeeker => base.ActiveForSeeker && CompVehicleDeployment.IsDeployed(parent);
    }
}
