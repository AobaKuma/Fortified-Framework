using CombatExtended;
using HarmonyLib;
using Verse;

namespace FortifiedCE
{
    /// <summary>
    /// CE 的 ProjectileCE_CIWS 每 tick 對 intendedTargetThing 呼叫 CanCollideWith，開頭就讀 <c>thing.Destroyed</c>。
    /// 近防砲彈在空中、目標已被摧毀時存檔，讀檔後目標變成 null，每 tick 都 NRE，直到那發彈離開地圖。
    /// 沒有目標就不會撞到東西：回傳 false，砲彈照常飛完。CE 17.8 起自己也這樣處理，這裡留給較舊的版本。
    /// </summary>
    [HarmonyPatch(typeof(ProjectileCE_CIWS), "CanCollideWith")]
    public static class Patch_ProjectileCIWS_NullTarget
    {
        public static bool Prefix(Thing thing, ref float dist, ref bool __result)
        {
            if (thing != null) { return true; }
            dist = 0f;
            __result = false;
            return false;
        }
    }
}
