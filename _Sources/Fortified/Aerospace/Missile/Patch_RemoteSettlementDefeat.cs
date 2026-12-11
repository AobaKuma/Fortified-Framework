using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 從遠方（導彈、無人機）打垮聚落：地圖上沒有殖民者，原版 <see cref="SettlementDefeatUtility.CheckDefeated"/> 仍從空名單挑人記「突襲成功」而報錯。
    /// 沒有殖民者時挑出 null，並略過這筆紀錄。
    /// </summary>
    [HarmonyPatch(typeof(SettlementDefeatUtility), nameof(SettlementDefeatUtility.CheckDefeated))]
    public static class Patch_RemoteSettlementDefeat
    {
        [HarmonyTranspiler]
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (CodeInstruction i in instructions)
            {
                if (i.opcode == OpCodes.Call && i.operand is System.Reflection.MethodInfo m && m.DeclaringType == typeof(GenCollection) && m.Name == nameof(GenCollection.RandomElement) && m.ReturnType == typeof(Pawn))
                {
                    i.operand = AccessTools.Method(typeof(Patch_RemoteSettlementDefeat), nameof(RandomOrNull));
                }
                yield return i;
            }
        }

        public static Pawn RandomOrNull(IEnumerable<Pawn> pawns) => pawns.TryRandomElement(out Pawn p) ? p : null;
    }

    [HarmonyPatch(typeof(TaleRecorder), nameof(TaleRecorder.RecordTale))]
    public static class Patch_RemoteSettlementDefeat_Tale
    {
        [HarmonyPrefix]
        public static bool Prefix(TaleDef def, object[] args, ref Tale __result)
        {
            if (def != TaleDefOf.CaravanAssaultSuccessful || (args != null && args.Length > 0 && args[0] != null)) { return true; }
            __result = null;
            return false;
        }
    }
}
