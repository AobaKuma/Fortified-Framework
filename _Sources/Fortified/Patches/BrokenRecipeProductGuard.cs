using System;
using System.Collections.Generic;
using HarmonyLib;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 清除配方中解析不到的產物（缺前置模組、DLC 或模組未適配新版時，thingDef 會是 null）。
    /// 原版 ResearchProjectDef.UnlockedDefs 會直接取用 product.thingDef.label，一個壞配方就足以讓研究介面與 FinishProject 崩潰。
    /// 例外發生在原版 getter 內部，Postfix 攔不到，因此在啟動時修正資料並指出來源模組。
    /// </summary>
    [StaticConstructorOnStartup]
    public static class BrokenRecipeProductGuard
    {
        private static readonly AccessTools.FieldRef<ThingDef, List<RecipeDef>> AllRecipesCachedField =
            AccessTools.FieldRefAccess<ThingDef, List<RecipeDef>>("allRecipesCached");

        static BrokenRecipeProductGuard()
        {
            try
            {
                Sanitize();
            }
            catch (Exception ex)
            {
                Log.Error($"[FFF] BrokenRecipeProductGuard failed: {ex}");
            }
        }

        /// <summary>重新載入 Def 後由 <see cref="DefReloadHook"/> 再執行一次。</summary>
        internal static void Sanitize()
        {
            List<string> report = new List<string>();
            HashSet<RecipeDef> disabled = new HashSet<RecipeDef>();
            foreach (RecipeDef recipe in DefDatabase<RecipeDef>.AllDefsListForReading)
            {
                if (recipe.products == null || recipe.products.RemoveAll(p => p?.thingDef == null) == 0) { continue; }

                // 只靠產物起作用的配方若已沒有產物，留著只會白白消耗材料；手術等自訂 worker 的配方保留。
                bool disable = recipe.products.Count == 0 && recipe.specialProducts.NullOrEmpty()
                    && recipe.workerClass == typeof(RecipeWorker);
                if (disable) { disabled.Add(recipe); }
                report.Add($"  - {recipe.defName} ({recipe.modContentPack?.Name ?? "unknown mod"})"
                    + (disable ? " [no products left, removed from workbenches]" : ""));
            }
            if (report.Count == 0) { return; }

            if (disabled.Count > 0) { RemoveFromWorkbenches(disabled); }
            Log.Warning("[FFF] Removed unresolved (null) products from the recipes below; they would crash the research screen. "
                + "This is usually caused by a missing dependency/DLC or an outdated mod, not by FFF. "
                + "See the earlier \"Could not resolve cross-reference\" errors for the missing items.\n"
                + string.Join("\n", report));
        }

        private static void RemoveFromWorkbenches(HashSet<RecipeDef> disabled)
        {
            foreach (RecipeDef recipe in disabled) { recipe.recipeUsers = null; }
            foreach (ThingDef def in DefDatabase<ThingDef>.AllDefsListForReading)
            {
                def.recipes?.RemoveAll(disabled.Contains);
                AllRecipesCachedField(def) = null;
            }
        }
    }
}
