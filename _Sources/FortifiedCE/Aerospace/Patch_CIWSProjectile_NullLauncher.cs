using CombatExtended;
using HarmonyLib;

namespace FortifiedCE
{
    /// <summary>
    /// CE 的 VerbCIWSProjectile.IsFriendlyTo 直接呼叫 <c>thing.launcher.HostileTo(Caster)</c>，砲彈沒有發射者時會 NRE，
    /// 近防砲那一輪找目標就整個中斷。會遇到 null 的情況：發射的砲塔已被摧毀（FFF 的世界砲擊、CE 的 TravelingShell），
    /// 或砲彈在空中時存讀檔（ProjectileCE.ExposeData 會把已摧毀的發射者清掉）。
    /// 沒有發射者就無法判斷敵我，視為非敵對、不攔截。
    /// CE 17.8 起砲彈會記住發射者的派系（LauncherFaction），自己就能處理 null：有這個屬性時不掛修補。
    /// </summary>
    [HarmonyPatch(typeof(VerbCIWSProjectile), "IsFriendlyTo")]
    public static class Patch_CIWSProjectile_NullLauncher
    {
        public static bool Prepare() => AccessTools.Property(typeof(ProjectileCE), "LauncherFaction") == null;

        public static bool Prefix(ProjectileCE thing, ref bool __result)
        {
            if (thing?.launcher != null) { return true; }
            __result = true;
            return false;
        }
    }
}
