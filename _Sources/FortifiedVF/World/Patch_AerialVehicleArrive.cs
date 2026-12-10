using Fortified;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Vehicles.World;
using Verse;

namespace FortifiedVF
{
    /// <summary>
    /// VF 載具飛完最後一個航段時（<see cref="AerialVehicleInFlight.ArriveAtTile"/>，在執行抵達動作之前）
    /// 向防空網路回報抵達：發出 TrackArrived 事件、把受襲通報交給 NPC 防空警戒（與飛彈抵達相同）。
    /// 只回報對目的地陣營不友善的載具：友軍的貿易、拜訪航班不算受襲。
    /// </summary>
    [HarmonyPatch(typeof(AerialVehicleInFlight), nameof(AerialVehicleInFlight.ArriveAtTile))]
    [HarmonyPatchCategory(VFCompatBootstrap.PatchCategory)]
    public static class Patch_AerialVehicleArrive
    {
        [HarmonyPrefix]
        public static void Prefix(AerialVehicleInFlight __instance, PlanetTile tile)
        {
            if (!AerialVehicleTrackProvider.IsTrackable(__instance) || __instance.flightPath.Count != 1) { return; }
            AerialVehicleAirTrack track = AerialVehicleTrackProvider.Instance.TrackFor(__instance);
            Faction targetFaction = track.TargetParent?.Faction ?? Find.WorldObjects.MapParentAt(tile)?.Faction;
            if (targetFaction == null || AirDefenseAlertPolicy.IsFriendly(targetFaction, track.Attacker)) { return; }
            WorldComponent_AirDefenseNetwork.ReportArrival(track);
        }
    }
}
