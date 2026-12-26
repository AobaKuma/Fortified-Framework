using CombatExtended;
using HarmonyLib;
using System.Xml;
using Verse;

namespace FortifiedCE
{
    /// <summary>
    /// 讀檔時把 CE 世界砲彈的發射者讀回來。CE 有把它寫進存檔（<c>launcher{loadingId}</c>），但讀取排在 CE_Scriber 的佇列裡，
    /// 只由 Game.ExposeData 執行，而讀檔走的是 Game.LoadGame，佇列沒執行就被清空：讀檔後 launcher 一律是 null，
    /// 落地時 ProjectileCE.Launch 拋 NRE、砲彈消失。這裡讀的是同一個節點，不改變存檔格式。
    /// </summary>
    [HarmonyPatch(typeof(TravelingShell), nameof(TravelingShell.ExposeData))]
    public static class Patch_TravelingShell_LoadLauncher
    {
        private const string Label = "fffLauncher";

        public static void Postfix(TravelingShell __instance)
        {
            if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                XmlNode node = Scribe.loader.curXmlParent;
                string id = node?["loadingId"]?.InnerText;
                string launcher = id.NullOrEmpty() ? null : node["launcher" + id]?.InnerText;
                Scribe.loader.crossRefs.loadIDs.RegisterLoadIDReadFromXml(launcher, typeof(Thing), Label);
            }
            else if (Scribe.mode == LoadSaveMode.ResolvingCrossRefs)
            {
                Thing launcher = Scribe.loader.crossRefs.TakeResolvedRef<Thing>(Label);
                if (launcher != null) { __instance.launcher = launcher; }
            }
        }
    }

    /// <summary>
    /// 沒有發射者的 CE 世界砲彈照樣落地。會遇到的情況：存檔前砲塔已被摧毀，或還擊的派系不是人形（CE 不給砲手，只記警告）。
    /// 有發射者時走 CE 原本的流程。
    /// </summary>
    [HarmonyPatch(typeof(TravelingShell), "LaunchProjectile")]
    public static class Patch_TravelingShell_NullLauncher
    {
        public static bool Prefix(TravelingShell __instance, IntVec3 __0, LocalTargetInfo __1, Map __2)
        {
            if (__instance.launcher != null) { return true; }
            CECombatCompat.LaunchIncoming(__instance.shellDef, __2, __0, __1.Cell,
                __instance.arrivedShotHeight, __instance.arrivedShotSpeed, null, __instance.Faction);
            return false;
        }
    }
}
