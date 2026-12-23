using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 裝置內置電池：與同一建築的 <see cref="CompPowerTrader"/> 搭配。接上有電的電網時由電網供電並充電，
    /// 離網或電網沒電時改由電池供電（耗電量取 CompProperties_Power）。電量存在建築上，收起再部署不會重置。
    /// 建築需 tickerType Normal。
    /// </summary>
    public class CompProperties_BuiltInBattery : CompProperties
    {
        /// <summary>容量（Wd）。</summary>
        public float capacity = 60f;

        /// <summary>充電時額外從電網取用的功率（W）。</summary>
        public float chargeWatts = 400f;

        /// <summary>充電效率：取用的電有多少存進電池。</summary>
        public float efficiency = 0.5f;

        /// <summary>製作完成時的電量比例。</summary>
        public float initialCharge = 1f;

        public CompProperties_BuiltInBattery() { compClass = typeof(CompBuiltInBattery); }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string error in base.ConfigErrors(parentDef)) { yield return error; }
            if (capacity <= 0f) { yield return $"{parentDef.defName}: built-in battery needs capacity > 0"; }
            if (parentDef.tickerType != TickerType.Normal) { yield return $"{parentDef.defName}: built-in battery needs tickerType Normal"; }
            if (parentDef.GetCompProperties<CompProperties_Power>()?.compClass != typeof(CompPowerTrader))
            {
                yield return $"{parentDef.defName}: built-in battery needs a CompPowerTrader";
            }
        }
    }

    public class CompBuiltInBattery : ThingComp
    {
        private float stored;
        private CompPowerTrader power;
        private CompFlickable flickable;
        private CompBreakdownable breakdownable;
        private CompStunnable stunnable;
        private CompMannable mannable;

        public CompProperties_BuiltInBattery Props => (CompProperties_BuiltInBattery)props;

        public float Stored
        {
            get => stored;
            set => stored = Mathf.Clamp(value, 0f, Props.capacity);
        }

        public float StoredPct => stored / Props.capacity;
        public bool Full => stored >= Props.capacity;

        private bool OnGrid => power != null && power.PowerOn && power.PowerNet != null;

        /// <summary>電池目前能供電：已部署、離網、還有電，且沒有太陽閃焰之類讓電器失效的狀況。</summary>
        public bool Supplying => stored > 0f && parent.Spawned && !OnGrid
            && !parent.Map.gameConditionManager.ElectricityDisabled(parent.Map);

        /// <summary>由電池供電時的耗電（W）；沒有在供電或裝置沒有運作時為 0。</summary>
        public float BatteryDraw => Supplying && InUse ? power?.Props.PowerConsumption ?? 0f : 0f;

        /// <summary>裝置是否正在運作：關閉、故障、癱瘓或沒有人操作時不耗電池。</summary>
        private bool InUse => (flickable == null || flickable.SwitchIsOn)
            && (breakdownable == null || !breakdownable.BrokenDown)
            && (stunnable?.StunHandler == null || !stunnable.StunHandler.Stunned)
            && (mannable == null || mannable.MannedNow);

        /// <summary>電力判定的共用入口：不需要電、電網有電，或內置電池能供電。</summary>
        public static bool Powered(CompPowerTrader power, CompBuiltInBattery battery)
            => power == null || power.PowerOn || (battery != null && battery.Supplying);

        // Initialize 執行時排在後面的 comp 還沒建立，所以等全部建立後（製作完成、讀檔）才取。
        private void CacheComps()
        {
            power = parent.GetComp<CompPowerTrader>();
            flickable = parent.GetComp<CompFlickable>();
            breakdownable = parent.GetComp<CompBreakdownable>();
            stunnable = parent.GetComp<CompStunnable>();
            mannable = parent.GetComp<CompMannable>();
        }

        public override void PostPostMake()
        {
            base.PostPostMake();
            CacheComps();
            Stored = Props.capacity * Props.initialCharge;
        }

        public override void CompTick()
        {
            base.CompTick();
            if (!parent.Spawned || power == null) { return; }

            // 原版收起再放下時可能保留「有電」狀態；沒有電網就不算有電，否則電池永遠不會消耗。
            if (power.PowerOn && power.PowerNet == null) { power.PowerOn = false; }

            // 充電功率併入這座建築的電網耗電。
            float output = -(power.Props.PowerConsumption + (Full ? 0f : Props.chargeWatts));
            if (!Mathf.Approximately(power.powerOutputInt, output)) { power.PowerOutput = output; }

            if (OnGrid)
            {
                if (!Full) { Stored += Props.chargeWatts * Props.efficiency * CompPower.WattsToWattDaysPerTick; }
                return;
            }

            float draw = BatteryDraw;
            if (draw <= 0f) { return; }
            Stored -= draw * CompPower.WattsToWattDaysPerTick;
            if (stored <= 0f && parent.Faction == Faction.OfPlayer)
            {
                Messages.Message("FFF.BVR.Battery.Depleted".Translate(parent.def.LabelCap), parent, MessageTypeDefOf.NegativeEvent, historical: false);
            }
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            if (Scribe.mode == LoadSaveMode.LoadingVars) { CacheComps(); }
            Scribe_Values.Look(ref stored, "builtInBatteryStored", 0f);
        }

        /// <summary>收起時把電量寫在名稱後面，部署按鈕與物品清單都看得到。</summary>
        public override string TransformLabel(string label)
            => parent.Spawned ? label : label + " (" + StoredPct.ToStringPercent("0") + ")";

        public override string CompInspectStringExtra()
        {
            string charge = "FFF.BVR.Battery.Inspect".Translate(StoredPct.ToStringPercent("0"), HoursLeft.ToString("0.#"));
            if (!parent.Spawned) { return charge; }
            if (OnGrid) { return Full ? charge : charge + " - " + "FFF.BVR.Battery.Charging".Translate(); }
            return stored > 0f ? charge + " - " + "FFF.BVR.Battery.OnBattery".Translate() : charge + " - " + "FFF.BVR.Battery.Empty".Translate();
        }

        /// <summary>以目前電量能運作幾個遊戲小時。</summary>
        public float HoursLeft
        {
            get
            {
                float watts = power?.Props.PowerConsumption ?? 0f;
                return watts <= 0f ? 0f : stored / watts * GenDate.HoursPerDay;
            }
        }

        public override IEnumerable<Gizmo> CompGetGizmosExtra()
        {
            foreach (Gizmo gizmo in base.CompGetGizmosExtra()) { yield return gizmo; }
            if (!DebugSettings.ShowDevGizmos) { yield break; }
            yield return new Command_Action { defaultLabel = "DEV: Fill battery", action = () => Stored = Props.capacity };
            yield return new Command_Action { defaultLabel = "DEV: Empty battery", action = () => Stored = 0f };
        }
    }
}
