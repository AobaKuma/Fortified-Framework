using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 逆重船起飛時，建築型平台的無人機只在平台會隨船離開時才列入待登船名單。
    /// 背包型、機兵型平台與失去平台的無人機沿用原版規則。
    /// 必須在加入名單前判斷：原版加入後會立刻中斷工作，機械體當場就領到登船工作，
    /// 事後再移除會跳出「無法登船」訊息。
    /// </summary>
    [HarmonyPatch(typeof(RitualBehaviorWorker_GravshipLaunch), nameof(RitualBehaviorWorker_GravshipLaunch.TryExecuteOn))]
    internal static class Patch_DroneGravshipBoarding
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo isColonyMech = AccessTools.PropertyGetter(typeof(Pawn), nameof(Pawn.IsColonyMech));
            bool patched = false;
            foreach (CodeInstruction instruction in instructions)
            {
                if (!instruction.Calls(isColonyMech))
                {
                    yield return instruction;
                    continue;
                }
                patched = true;
                // pawn.IsColonyMech → ShouldBoard(pawn, target)
                yield return CodeInstruction.LoadArgument(1).MoveLabelsFrom(instruction);
                yield return CodeInstruction.Call(typeof(Patch_DroneGravshipBoarding), nameof(ShouldBoard));
            }
            if (!patched)
            {
                Log.Warning("[Fortified] Gravship launch: IsColonyMech check not found; drones will board regardless of their platform.");
            }
        }

        private static bool ShouldBoard(Pawn pawn, TargetInfo target)
        {
            if (!pawn.IsColonyMech) return false;
            if (!pawn.TryGetComp<CompDrone>(out var drone) || !drone.HasPlatform || drone.Platform is not Building platform) return true;
            Building_GravEngine engine = target.Thing?.TryGetComp<CompPilotConsole>()?.engine;
            return engine == null || engine.OnValidSubstructure(platform);
        }
    }
}
