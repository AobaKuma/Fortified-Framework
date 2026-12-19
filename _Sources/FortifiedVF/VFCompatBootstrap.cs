using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Fortified;
using HarmonyLib;
using Vehicles;
using Vehicles.World;
using Verse;

namespace FortifiedVF
{
    /// <summary>
    /// Vehicle Framework 相容層的啟動：只在飛彈／防空功能（<see cref="FFF_AerospaceFeatures.Missiles"/>）啟用時
    /// 註冊航跡來源、封鎖處理器並掛上本組件的補丁（分類 <see cref="PatchCategory"/>）。
    /// 用到的 VF 私有成員先檢查；VF 改版找不到時只記一行警告、停用整個相容層，不影響遊戲其他部分。
    /// </summary>
    [StaticConstructorOnStartup]
    public static class VFCompatBootstrap
    {
        public const string PatchCategory = "FFF.VF";

        /// <summary>相容層是否已啟用（功能開啟且 VF 的成員都找得到）。</summary>
        public static bool Active { get; private set; }

        static VFCompatBootstrap()
        {
            // 功能開關由 Fortified 的 HarmonyEntry 決定；靜態建構子的順序不固定，先確保它跑過。
            RuntimeHelpers.RunClassConstructor(typeof(HarmonyEntry).TypeHandle);
            if (!FFF_FeatureRegistry.IsEnabled(FFF_AerospaceFeatures.Missiles)) { return; }

            string missing = MissingMember();
            if (missing != null)
            {
                Log.Warning($"[Fortified] Vehicle Framework compatibility disabled: member {missing} not found (Vehicle Framework version changed?).");
                return;
            }

            try
            {
                new Harmony("Fortified.VF").PatchCategory(Assembly.GetExecutingAssembly(), PatchCategory);
            }
            catch (Exception ex)
            {
                Log.Error($"[Fortified] Vehicle Framework compatibility patches failed: {ex}");
                return;
            }
            AirDefenseExtensions.AddProvider(AerialVehicleTrackProvider.Instance);
            BlockadeHitUtility.RegisterTarget(AerialVehicleBlockadeTarget.Instance);
            AirCombatEvents.AddListener(NeutralOverflight.Instance);
            AirPayloadAdapters.Register(VehicleSkyfallerPayloadAdapter.Instance);
            MissileDirectDamage.Override = VehicleDirectDamage.Apply;
            MissileDirectDamage.IsVehicle = VehicleDirectDamage.IsVehicle;
            Active = true;
            Log.Message("[Fortified] Vehicle Framework air defense compatibility active.");
        }

        /// <summary>找不到的成員名稱；全部都在時回傳 null。</summary>
        private static string MissingMember()
        {
            if (AccessTools.Field(typeof(AerialVehicleInFlight), "speedPctPerTick") == null) { return "AerialVehicleInFlight.speedPctPerTick"; }
            if (AccessTools.Field(typeof(AerialVehicleInFlight), "transition") == null) { return "AerialVehicleInFlight.transition"; }
            if (AccessTools.Field(typeof(BaseWorldTargeter), "origin") == null) { return "BaseWorldTargeter.origin"; }
            if (AccessTools.Method(typeof(AerialVehicleInFlight), nameof(AerialVehicleInFlight.ArriveAtTile)) == null) { return "AerialVehicleInFlight.ArriveAtTile"; }
            if (AccessTools.Method(typeof(LaunchTargeter), nameof(LaunchTargeter.TargeterOnGUI)) == null) { return "LaunchTargeter.TargeterOnGUI"; }
            return null;
        }
    }
}
