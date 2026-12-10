using Fortified;

namespace FortifiedVF
{
    /// <summary>
    /// 雷達車（P3-1）：沿用出貨搜索雷達的欄位與計算（<see cref="CompSearchRadar"/>，所以警報、電子戰、戰情室都把它當一般雷達），
    /// 只在載具部署時運作（<see cref="CompVehicleDeployment"/>）。
    /// </summary>
    public class CompProperties_VehicleSearchRadar : CompProperties_SearchRadar
    {
        public CompProperties_VehicleSearchRadar() { compClass = typeof(CompVehicleSearchRadar); }
    }

    public class CompVehicleSearchRadar : CompSearchRadar
    {
        public override bool Active => base.Active && CompVehicleDeployment.IsDeployed(parent);

        /// <summary>收起時不發射，反輻射彈也看不到。</summary>
        public override bool ActiveForSeeker => base.ActiveForSeeker && CompVehicleDeployment.IsDeployed(parent);
    }
}
