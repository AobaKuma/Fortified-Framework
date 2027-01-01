using System;
using HarmonyLib;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 切換語言會重新載入所有 Def，但靜態建構子不會再執行：在裡面改過的 Def、建好的表都要重做一次。
    /// 遊戲每次載入 Def 都會呼叫 CallAll；第一次載入時這個補丁才剛掛上，由各自的靜態建構子處理，之後的載入由這裡處理。
    /// 這裡呼叫的方法都必須能重複執行。
    /// </summary>
    [HarmonyPatch(typeof(StaticConstructorOnStartupUtility), nameof(StaticConstructorOnStartupUtility.CallAll))]
    internal static class DefReloadHook
    {
        // 直接執行而不排入佇列：防空教學的查詢表（AirDefenseGuideRegistry，1.7）已經排在佇列裡，配方要在它之前改完。
        private static void Postfix()
        {
            Run(BrokenRecipeProductGuard.Sanitize);
            Run(RecipeInheritanceUtility.Apply);
            Run(WeaponTagUtil.Rebuild);
            Run(ModificationProfileDatabase.Rebuild);
            Run(Patch_ReplaceBuilding.RebuildCache);
            Run(DefInjection_CompPaintable.InjectOverlays);
#if RW_1_7
            Run(VacstoneRemovalSetup.Apply);
            Run(SectionLayer_AngledHull.Rebuild);
            Run(PlatformEdgeTextureFix.Apply);
            Run(InterceptFxMaterials.Apply);
#endif
        }

        /// <summary>一項出錯只記錄，不影響其他項目與遊戲後續的載入步驟。</summary>
        private static void Run(Action action)
        {
            try { action(); }
            catch (Exception ex) { Log.Error($"[FFF] {action.Method.DeclaringType?.Name}.{action.Method.Name} failed after reloading defs: {ex}"); }
        }
    }
}
