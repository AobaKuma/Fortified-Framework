using HarmonyLib;
using Vehicles;
using Verse;

namespace FortifiedVF
{
    /// <summary>部署中的防空載具不能徵召（<see cref="CompVehicleDeployment.CanDraft"/>）。</summary>
    [HarmonyPatch(typeof(VehiclePawn), nameof(VehiclePawn.CanDraft))]
    [HarmonyPatchCategory(VFCompatBootstrap.PatchCategory)]
    public static class Patch_VehicleCanDraft
    {
        [HarmonyPostfix]
        public static void Postfix(VehiclePawn __instance, ref AcceptanceReport __result)
        {
            if (!__result.Accepted) { return; }
            CompVehicleDeployment deployment = __instance.GetComp<CompVehicleDeployment>();
            if (deployment == null) { return; }
            AcceptanceReport report = deployment.CanDraft();
            if (!report.Accepted) { __result = report; }
        }
    }
}
