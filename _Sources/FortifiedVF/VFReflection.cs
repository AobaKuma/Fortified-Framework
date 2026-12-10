using HarmonyLib;
using RimWorld.Planet;
using Vehicles;
using Vehicles.World;

namespace FortifiedVF
{
    /// <summary>VF 沒有公開、相容層又需要的成員。啟動時由 <see cref="VFCompatBootstrap"/> 先檢查（不能放在這裡：欄位的初始化會在找不到成員時直接拋例外）。</summary>
    internal static class VFReflection
    {
        /// <summary>目前航段每 tick 前進的比例（<c>transition</c> 的增量）。</summary>
        public static readonly AccessTools.FieldRef<AerialVehicleInFlight, float> SpeedPctPerTick =
            AccessTools.FieldRefAccess<AerialVehicleInFlight, float>("speedPctPerTick");

        /// <summary>目前航段已走的比例（0 = 在 <c>position</c>）；internal。</summary>
        public static readonly AccessTools.FieldRef<AerialVehicleInFlight, float> Transition =
            AccessTools.FieldRefAccess<AerialVehicleInFlight, float>("transition");

        /// <summary>起飛規劃的出發 tile（<c>BaseWorldTargeter.origin</c>，protected）。</summary>
        public static readonly AccessTools.FieldRef<BaseWorldTargeter, PlanetTile> TargeterOrigin =
            AccessTools.FieldRefAccess<BaseWorldTargeter, PlanetTile>("origin");
    }
}
