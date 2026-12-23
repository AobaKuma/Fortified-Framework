using RimWorld;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 常駐顯示玩家當前地圖上所有 BVR 裝置（搜索雷達、火控雷達、發射架、CIWS）的即時狀態，
    /// 開頭是一行結論：攔截鏈能不能運作、斷在哪一環。點擊打開防空進度面板。
    /// 只要玩家在當前地圖持有任一 BVR 裝置即啟動；與 <see cref="Alert_IncomingAirThreat"/> 完全獨立，
    /// 無論是否有來襲目標，系統狀態始終可見。
    /// </summary>
    [FFF_Feature(FFF_AerospaceFeatures.Missiles)]
    public class Alert_AirDefenseStatus : Alert
    {
        private static MapComponent_AirDefense PlayerComp()
        {
            Map map = Find.CurrentMap;
            if (map == null) { return null; }
            MapComponent_AirDefense comp = map.GetComponent<MapComponent_AirDefense>();
            if (comp == null) { return null; }
            return AirDefenseReadiness.AnyDevice(comp) ? comp : null;
        }

        public override string GetLabel() => "FFF.Alert.BVRStatus.Label".Translate();

        public override AlertReport GetReport()
            => PlayerComp() != null ? AlertReport.Active : AlertReport.Inactive;

        public override TaggedString GetExplanation()
        {
            MapComponent_AirDefense comp = PlayerComp();
            if (comp == null) { return base.GetExplanation(); }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine(AirDefenseReadiness.For(comp.map).Conclusion()).AppendLine();

            // ---- 搜索雷達 ----
            sb.AppendLine("FFF.Alert.BVRStatus.SearchRadars".Translate());
            bool anySearch = false;
            foreach (CompSearchRadar r in comp.searchRadars)
            {
                if (r.parent.Faction != Faction.OfPlayer) { continue; }
                anySearch = true;
                TaggedString status = r.Active
                    ? "FFF.BVR.Online".Translate()
                    : "FFF.BVR.Offline".Translate();
                sb.AppendLine("FFF.Alert.BVRStatus.SearchRadar.Line".Translate(
                    r.parent.LabelShort,
                    r.Props.searchDistance,
                    r.Props.antiStealthLevel,
                    r.Props.powerLevel,
                    status));
            }
            if (!anySearch)
            {
                sb.AppendLine("FFF.Alert.BVRStatus.None".Translate());
            }

            // ---- 火控雷達 ----
            sb.AppendLine();
            sb.AppendLine("FFF.Alert.BVRStatus.FireControlRadars".Translate());
            bool anyFC = false;
            int totalChannels = 0;
            foreach (CompFireControlRadar fc in comp.fireControlRadars)
            {
                if (fc.parent.Faction != Faction.OfPlayer) { continue; }
                anyFC = true;
                if (fc.Active) { totalChannels += fc.Props.maxTargets; }
                TaggedString status = fc.Active
                    ? "FFF.BVR.Online".Translate()
                    : "FFF.BVR.Offline".Translate();
                sb.AppendLine("FFF.Alert.BVRStatus.FireControl.Line".Translate(
                    fc.parent.LabelShort,
                    fc.Props.maxTargets,
                    fc.Props.powerLevel,
                    status));
            }
            if (!anyFC)
            {
                sb.AppendLine("FFF.Alert.BVRStatus.None".Translate());
            }
            else if (totalChannels > 0)
            {
                sb.AppendLine("FFF.Alert.BVRStatus.FireControl.Occupied".Translate(
                    comp.Channels.Occupied(Faction.OfPlayer), totalChannels));
            }

            // ---- 發射架與末端防空 ----
            sb.AppendLine().AppendLine("FFF.Alert.BVRStatus.Launchers".Translate());
            AppendDevices(sb, comp.launchers.Where(l => l.Props.CanIntercept), l => l.Active, l => l.HasAmmo);
            sb.AppendLine().AppendLine("FFF.Alert.BVRStatus.CIWS".Translate());
            AppendDevices(sb, comp.ciwsTurrets, c => c.CanEngage, c => c.HasAmmo);
            sb.AppendLine();

            sb.AppendLine("FFF.BVR.World.ChannelBreakdown".Translate(
                comp.Channels.Artillery(Faction.OfPlayer), comp.Channels.Local(Faction.OfPlayer),
                comp.Channels.World(Faction.OfPlayer), comp.Channels.Strike(Faction.OfPlayer), comp.Channels.Free(Faction.OfPlayer)));
            return sb.ToString().TrimEnd();
        }

        private static void AppendDevices<T>(StringBuilder sb, IEnumerable<T> devices, Func<T, bool> online, Func<T, bool> loaded) where T : CompAirDefenseDevice
        {
            bool any = false;
            foreach (T device in devices)
            {
                if (device.parent.Faction != Faction.OfPlayer) { continue; }
                any = true;
                string status = !loaded(device) ? "FFF.BVR.Guide.NoAmmo" : online(device) ? "FFF.BVR.Online" : "FFF.BVR.Offline";
                sb.AppendLine("  · " + device.parent.LabelShort + "  [" + status.Translate() + "]");
            }
            if (!any) { sb.AppendLine("FFF.Alert.BVRStatus.None".Translate()); }
        }

        protected override void OnClick() => Dialog_AirDefenseGuide.Open(Find.CurrentMap);
    }
}
