using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 開發分類不該顯示時，把建造指示器從 <see cref="DesignationCategoryDef.AllResolvedDesignators"/> 取出，需要時再放回。
    /// 只隱藏分頁與 <see cref="Designator_Build.Visible"/> 不夠：改寫建築選單的模組會自行列出這份清單，
    /// 而開發分類的建築多半沒有 costList，列得出來就能免費建造。
    /// 取消、拆除等特殊指示器留在原處。
    /// </summary>
    [StaticConstructorOnStartup]
    public static class DevCategoryDesignators
    {
        private static readonly List<Designator> withheld = new List<Designator>();

        // 目前清單的狀態；原版建立清單後一律是可用
        private static bool available = true;

        // 上帝模式仍要能使用（例如「複製」按鈕），與 Patch_Designator_Build_Visible 的條件一致
        private static bool ShouldBeAvailable =>
            DebugSettings.godMode || Patch_MainTabWindow_Architect_CacheDesPanels.ShowDevCategory;

        static DevCategoryDesignators()
        {
            Sync();
        }

        /// <summary>狀態沒變時只做一次比較，可以每幀呼叫。</summary>
        public static void Sync()
        {
            bool wanted = ShouldBeAvailable;
            if (wanted == available)
            {
                return;
            }
            DesignationCategoryDef category = DefDatabase<DesignationCategoryDef>.GetNamedSilentFail(
                Patch_MainTabWindow_Architect_CacheDesPanels.TargetCategoryDefName);
            if (category == null)
            {
                return;
            }

            List<Designator> list = category.AllResolvedDesignators;
            if (wanted)
            {
                list.AddRange(withheld);
                withheld.Clear();
            }
            else
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (IsBuild(list[i]))
                    {
                        withheld.Add(list[i]);
                    }
                }
                list.RemoveAll(IsBuild);
            }
            available = wanted;
            // 「複製」按鈕會快取查詢結果，包括查不到的
            BuildCopyCommandUtility.ClearCache();
        }

        /// <summary>原版重建了清單（例如切換語言）：先前取出的已作廢，重新套用。</summary>
        internal static void Notify_Resolved()
        {
            withheld.Clear();
            available = true;
            Sync();
        }

        private static bool IsBuild(Designator designator) => designator is Designator_Build || designator is Designator_Dropdown;
    }

    [HarmonyPatch(typeof(DesignationCategoryDef), "ResolveDesignators")]
    public static class Patch_DesignationCategoryDef_ResolveDesignators
    {
        public static void Postfix(DesignationCategoryDef __instance)
        {
            if (__instance.defName == Patch_MainTabWindow_Architect_CacheDesPanels.TargetCategoryDefName)
            {
                DevCategoryDesignators.Notify_Resolved();
            }
        }
    }

    // godMode 是欄位，沒有變更通知，只能輪詢。放在 Update 開頭，不會在介面列舉清單的途中改動它。
    [HarmonyPatch(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootUpdate))]
    public static class Patch_UIRoot_Play_UIRootUpdate
    {
        public static void Prefix() => DevCategoryDesignators.Sync();
    }
}
