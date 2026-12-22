using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace Fortified
{
    /// <summary>
    /// 放棄轉移船離開後留下的地點。原版的放棄指令（<see cref="AbandonComp"/>）只掛在地表據點上，
    /// 軌道據點（SpaceSettlement）、太空地圖與任務地點都沒有；上面還有人、玩家據點、GravEngine 或 GravAnchor 時，
    /// 地圖也不會自行移除。這裡補上同樣的指令，移除流程沿用原版 <see cref="MapParent.Abandon"/>。
    /// </summary>
    [StaticConstructorOnStartup]
    public static class TransferSiteAbandonUtility
    {
        private static readonly Texture2D AbandonCommandTex = ContentFinder<Texture2D>.Get("UI/Commands/AbandonHome");

        /// <summary>可以起飛的圖層上、由玩家佔有或有轉移船離開過的地圖。轉移船本身有自己的指令，除外。</summary>
        public static bool CanShowCommand(MapParent site)
        {
            if (site == null || site is WorldObject_TransferShip || site is PocketMapParent || !site.Tile.Valid || !site.HasMap
                || !TransferEnvironment.AllowsTransfer(site.Tile.LayerDef))
            {
                return false;
            }
            return site.Faction == Faction.OfPlayer || site.Map.IsPlayerHome
                || (MapComponent_PileNetwork.For(site.Map)?.transferShipDeparted ?? false);
        }

        public static Command AbandonCommand(MapParent site)
        {
            Command_Action command = new Command_Action
            {
                defaultLabel = TransferText.Key("FFF.Transfer.Site.Abandon", site).Translate(),
                defaultDesc = TransferText.Key("FFF.Transfer.Site.AbandonDesc", site).Translate(),
                icon = AbandonCommandTex,
                Order = 3000f,
                action = delegate
                {
                    Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(ConfirmText(site), delegate { Abandon(site); }, destructive: true));
                }
            };
            if (SettlementAbandonUtility.AllColonistsThere(site))
            {
                command.Disable("CommandAbandonHomeFailAllColonistsThere".Translate());
            }
            else if (TransporterUtility.IncomingTransporterPreventingMapRemoval(site.Map))
            {
                // 太空中沒有地圖可降落的運輸艙會連人一起消失
                command.Disable(TransferText.Key("FFF.Transfer.Site.AbandonIncoming", site).Translate());
            }
            return command;
        }

        /// <summary>確認視窗：會被留下的人（含囚犯與口袋地圖）、心情影響、會受影響的任務、原本要降落到這裡的轉移船。</summary>
        public static string ConfirmText(MapParent site)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(TransferText.Key("FFF.Transfer.Site.AbandonConfirm", site).Translate(site.Label));

            List<Pawn> pawns = PawnsLost(site.Map);
            AppendList(sb, TransferText.Key("FFF.Transfer.Letter.LeftBehind", site), pawns
                .Where(p => p.Faction == Faction.OfPlayer || p.IsPrisonerOfColony || p.IsSlaveOfColony)
                .OrderByDescending(p => p.IsColonist).Select(p => p.LabelCap));
            AppendList(sb, TransferText.Key("FFF.Transfer.Site.AbandonQuests", site), Find.QuestManager.QuestsListForReading
                .Where(q => q.State == QuestState.Ongoing && !q.hidden && q.QuestLookTargets.Contains(site)).Select(q => q.name));
            AppendList(sb, TransferText.Key("FFF.Transfer.Site.AbandonShips", site), Find.WorldObjects.AllWorldObjects
                .OfType<WorldObject_TransferShip>().Where(s => s.landingTarget == site.Tile).Select(s => s.Label));

            PawnDiedOrDownedThoughtsUtility.BuildMoodThoughtsListString(pawns, PawnDiedOrDownedThoughtsKind.Banished, sb, null,
                "\n\n" + "ConfirmAbandonHomeNegativeThoughts_Everyone".Translate(), "ConfirmAbandonHomeNegativeThoughts");
            return sb.ToString();
        }

        public static void Abandon(MapParent site)
        {
            // 確認視窗開著時地圖可能已自行移除
            if (site.Destroyed || !site.HasMap)
            {
                return;
            }
            if (site is Settlement && site.Faction != Faction.OfPlayer)
            {
                // 其他派系的據點不會因為玩家離開而消失：比照原版 Settlement.ShouldRemoveMapNow，只移除地圖
                Current.Game.DeinitAndRemoveMap(site.Map, notifyPlayer: true);
            }
            else
            {
                site.Abandon(wasGravshipLaunch: false);
            }
            SoundDefOf.Tick_High.PlayOneShotOnCamera();
            Find.GameEnder.CheckOrUpdateGameOver();
        }

        private static List<Pawn> PawnsLost(Map map)
        {
            List<Pawn> pawns = map.mapPawns.AllPawns.ToList();
            foreach (Map pocket in map.ChildPocketMaps)
            {
                if (pocket.generatorDef.pocketMapProperties.destroyOnParentMapAbandoned)
                {
                    pawns.AddRange(pocket.mapPawns.AllPawns);
                }
            }
            return pawns;
        }

        private static void AppendList(StringBuilder sb, string headerKey, IEnumerable<string> lines)
        {
            List<string> list = lines.ToList();
            if (list.Count > 0)
            {
                sb.AppendLine().AppendLine();
                sb.Append(headerKey.Translate()).AppendLine();
                sb.Append(list.ToLineList("  - "));
            }
        }
    }

    /// <summary>在世界地圖上選取地點時加上放棄指令（<see cref="TransferSiteAbandonUtility"/>）。</summary>
    [HarmonyPatch(typeof(MapParent), nameof(MapParent.GetGizmos))]
    [HarmonyPatchCategory(FFF_AerospaceFeatures.TransferPatches)]
    public static class Patch_MapParent_GetGizmos_AbandonSite
    {
        [HarmonyPostfix]
        public static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result, MapParent __instance)
        {
            foreach (Gizmo g in __result)
            {
                yield return g;
            }
            if (TransferSiteAbandonUtility.CanShowCommand(__instance))
            {
                yield return TransferSiteAbandonUtility.AbandonCommand(__instance);
            }
        }
    }

    /// <summary>
    /// 其他模組（例如 Vanilla Gravship Expanded）會把原版放棄元件加到太空地點上：這些地點只留
    /// <see cref="TransferSiteAbandonUtility"/> 的指令，不重複；原版的在沒有人留下時不確認就放棄，也不擋正在飛來的運輸艙。
    /// 轉移船也繼承到這個元件：只留船自己的指令（飛行中或船上還有殖民者時不能放棄）。
    /// </summary>
    [HarmonyPatch(typeof(AbandonComp), nameof(AbandonComp.GetGizmos))]
    [HarmonyPatchCategory(FFF_AerospaceFeatures.TransferPatches)]
    public static class Patch_AbandonComp_GetGizmos_SpaceSite
    {
        [HarmonyPostfix]
        public static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result, AbandonComp __instance)
        {
            MapParent site = __instance.parent as MapParent;
            return site is WorldObject_TransferShip || TransferSiteAbandonUtility.CanShowCommand(site) ? Enumerable.Empty<Gizmo>() : __result;
        }
    }
}
