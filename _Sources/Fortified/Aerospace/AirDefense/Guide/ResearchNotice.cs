using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 掛在 <see cref="ResearchProjectDef"/> 上的內容提醒：研究頁的提示框、第一次開始研究前的確認視窗，
    /// 以及沒經過確認視窗（起始科技、其他模組直接完成）時補發的信函。文字由使用的模組提供。
    /// </summary>
    public class ResearchNoticeExtension : DefModExtension
    {
        /// <summary>研究頁提示框的翻譯鍵。</summary>
        public string bannerKey;

        /// <summary>確認視窗的標題與內文；有內文才會確認與補信。</summary>
        public string confirmTitleKey;
        public string confirmTextKey;

        /// <summary>補通知信函：標題，以及內文（{0} = 研究名稱）。</summary>
        public string letterLabelKey;
        public string letterTextKey;

        /// <summary>只是開始研究、還能改選時，附在信函最後的一句。</summary>
        public string letterStartedKey;

        public bool NeedsConfirmation => !confirmTextKey.NullOrEmpty();

        public override IEnumerable<string> ConfigErrors()
        {
            foreach (string e in base.ConfigErrors()) { yield return e; }
            if (NeedsConfirmation && letterTextKey.NullOrEmpty()) { yield return "ResearchNoticeExtension: confirmTextKey needs letterTextKey (used when the project is not started from the research tab)."; }
        }

        public static ResearchNoticeExtension Of(ResearchProjectDef project) => project?.GetModExtension<ResearchNoticeExtension>();
    }

    /// <summary>研究頁右側：說明之後的提示框。</summary>
    [HarmonyPatch(typeof(MainTabWindow_Research), "DrawProjectPrimaryInfo")]
    [HarmonyPatchCategory(FFF_AerospaceFeatures.MissilePatches)]
    public static class Patch_ResearchNotice_Banner
    {
        private static readonly Color Fill = new Color(0.32f, 0.24f, 0.08f, 0.55f);

        [HarmonyPostfix]
        public static void Postfix(Rect rect, ref float y, ResearchProjectDef ___selectedProject)
        {
            string key = ResearchNoticeExtension.Of(___selectedProject)?.bannerKey;
            if (key.NullOrEmpty()) { return; }
            string text = key.Translate();
            float width = rect.width - 8f;
            float height = Text.CalcHeight(text, width - AerospaceUI.Gap * 2f) + AerospaceUI.Gap * 2f;
            y += AerospaceUI.Gap;
            Rect box = new Rect(0f, y, width, height);
            Widgets.DrawBoxSolidWithOutline(box, Fill, AerospaceUI.Warning);
            Widgets.Label(box.ContractedBy(AerospaceUI.Gap), text);
            y += height + AerospaceUI.Gap;
        }
    }

    /// <summary>第一次按「開始研究」：先確認，再交回原方法（原版的缺少文化迷因確認照常出現）。</summary>
    [HarmonyPatch(typeof(MainTabWindow_Research), "AttemptBeginResearch")]
    [HarmonyPatchCategory(FFF_AerospaceFeatures.MissilePatches)]
    public static class Patch_ResearchNotice_Confirm
    {
        [HarmonyPrefix]
        public static bool Prefix(MainTabWindow_Research __instance, ResearchProjectDef projectToStart, bool __runOriginal)
        {
            GameComponent_AirDefenseGuide guide = GameComponent_AirDefenseGuide.Current;
            ResearchNoticeExtension notice = ResearchNoticeExtension.Of(projectToStart);
            if (!__runOriginal || guide == null || notice == null || !notice.NeedsConfirmation || guide.Acknowledged(projectToStart)) { return __runOriginal; }
            Find.WindowStack.Add(new Dialog_MessageBox(notice.confirmTextKey.Translate(),
                "FFF.ResearchNotice.Start".Translate(), () =>
                {
                    guide.Acknowledge(projectToStart);
                    AccessTools.Method(typeof(MainTabWindow_Research), "AttemptBeginResearch").Invoke(__instance, new object[] { projectToStart });
                },
                "FFF.ResearchNotice.NotNow".Translate(), null,
                notice.confirmTitleKey.NullOrEmpty() ? null : notice.confirmTitleKey.Translate().ToString()));
            return false;
        }
    }

    /// <summary>沒經過確認視窗就開始（第三方研究介面、開發工具）。</summary>
    [HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.SetCurrentProject))]
    [HarmonyPatchCategory(FFF_AerospaceFeatures.MissilePatches)]
    public static class Patch_ResearchNotice_Started
    {
        [HarmonyPostfix]
        public static void Postfix(ResearchProjectDef proj) => GameComponent_AirDefenseGuide.Current?.Notify_Research(proj, finished: false);
    }

    /// <summary>研究完成（含連帶完成的前置）：補通知，並記下完成時間供站點事件的緩衝期使用。</summary>
    [HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.FinishProject))]
    [HarmonyPatchCategory(FFF_AerospaceFeatures.MissilePatches)]
    public static class Patch_ResearchNotice_Finished
    {
        [HarmonyPostfix]
        public static void Postfix(ResearchProjectDef proj) => GameComponent_AirDefenseGuide.Current?.Notify_Research(proj, finished: true);
    }
}
