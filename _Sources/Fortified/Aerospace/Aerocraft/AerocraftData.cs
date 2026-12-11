using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>起降方式。</summary>
    public enum AerocraftKind
    {
        /// <summary>發射架型：物品，從發射架彈射，回收網／傘降回收。</summary>
        Launched,
        /// <summary>跑道型：建築，跑道頭起降。</summary>
        Runway,
        /// <summary>垂直起降型：建築，起降墊或任何淨空的地面。</summary>
        Vtol,
    }

    public class AerocraftVtolSpec
    {
        /// <summary>每次垂直起降的固定耗油。</summary>
        public float verticalFuelCost = 5f;
        /// <summary>起降淨空半徑（格）。</summary>
        public float clearRadius = 2f;
    }

    public class AerocraftHardpointSpec
    {
        /// <summary>允許的彈體尺寸類別。</summary>
        public List<MissileSizeClassDef> sizeClasses = new List<MissileSizeClassDef>();
        public int count = 1;
        /// <summary>掛點貼圖位置（機體朝北時，相對中心）。</summary>
        public Vector2 drawOffset;
        /// <summary>可掛非導引武器（砲莢、炸彈架）。</summary>
        public bool acceptsPods;
    }

    /// <summary>機體數值（掛在機體 ThingDef 上，物品或建築都可）。docs/固定翼UAV_出擊回收_實作計畫.md §4.1。</summary>
    public class AerocraftExtension : DefModExtension
    {
        public AerocraftKind kind = AerocraftKind.Launched;
        public int takeoffRunCells;
        public int landingRunCells;
        public AerocraftVtolSpec vtol;

        /// <summary>世界巡航速度：每格 ticks（越小越快）。</summary>
        public float worldTicksPerTile = 400f;
        public float fuelCapacity = 40f;
        public float fuelPerTile = 1f;
        public float fuelPerDayLoiter = 15f;
        /// <summary>自動返航保留比例。</summary>
        public float fuelReserveFactor = 0.15f;

        public List<AerocraftHardpointSpec> hardpoints = new List<AerocraftHardpointSpec>();
        /// <summary>可以裝在接受砲莢的掛點上的非導引武器。</summary>
        public List<AerocraftWeaponPodDef> podOptions = new List<AerocraftWeaponPodDef>();
        public float maxTakeoffMass = -1f;

        /// <summary>巡航高度（公尺）。</summary>
        public float altitude = 3000f;
        /// <summary>雷達截面倍率（乘在距離等級上）。</summary>
        public float signature = 0.5f;
        /// <summary>機身本身的雷達特性；null = 預設值套上 <see cref="altitude"/>、<see cref="signature"/>。</summary>
        public AirTargetExtension targetProps;
        public int stealthLevel;

        public float sensorRangeTiles = 3f;
        public float linkRangeTiles = 1f;

        public ThingDef launchProjectile;
        /// <summary>
        /// 跑道型從跑道頭起飛時的動畫（thingClass <see cref="AerocraftTakeoffRun"/>，參數 <see cref="AerocraftTakeoffExtension"/>）：
        /// 推油門、滑行、離地爬升出圖，必要時通場；沒填時用 <see cref="launchProjectile"/>。
        /// </summary>
        public ThingDef takeoffRun;
        public ThingDef landingProjectile;
        public ThingDef parachuteProjectile;
        /// <summary>在地圖上墜毀時留下的殘骸；null = 鋼渣。</summary>
        public ThingDef wreckDef;
        public ThingDef passFlyBy;
        /// <summary>掛點飛彈離開掛點後的世界航跡（<see cref="WorldObject_OutgoingMissile"/>）；有掛點就必須指定。</summary>
        public WorldObjectDef missileWorldObjectDef;
        /// <summary>掛點要完成這項研究才能掛彈；null = 不需要。</summary>
        public ResearchProjectDef hardpointResearch;

        public bool HardpointsUnlocked => hardpointResearch == null || hardpointResearch.IsFinished;
        /// <summary>世界物件；null = FFF_Aerocraft。</summary>
        public WorldObjectDef worldObjectDef;

        public float wearPerSortie = 0.02f;
        public HoldFireClassDef holdFireClass;

        /// <summary>維修材料與每點耐久的用量（發射架型機體是物品，由 <see cref="WorkGiver_RepairAerocraft"/> 修；建築型用原版維修）。用量再乘 1＋磨損。</summary>
        public ThingDef repairMaterial;
        public float repairCostPerHP = 0.1f;
        /// <summary>大修（清掉磨損）的材料與數量；沒有材料 = 不能大修。</summary>
        public ThingDef overhaulMaterial;
        public int overhaulCount;

        public ThingDef RepairMaterial => repairMaterial ?? ThingDefOf.Steel;

        public int HardpointCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < hardpoints.Count; i++) { n += Mathf.Max(0, hardpoints[i].count); }
                return n;
            }
        }

        public static AerocraftExtension Of(ThingDef def) => def?.GetModExtension<AerocraftExtension>();

        private AirTargetExtension resolvedProps;

        /// <summary>機身的雷達特性（世界航跡用）。</summary>
        public AirTargetExtension TargetProps
        {
            get
            {
                if (resolvedProps != null) { return resolvedProps; }
                AirTargetExtension baseProps = targetProps ?? AirTargetExtension.Default;
                AirTrackSignature s = baseProps.Signature;
                if (targetProps == null)
                {
                    s.altitude = altitude;
                    s.distanceLevel *= signature;
                    s.stealthLevel = stealthLevel;
                    // 火控用的速度：導彈預設值對應世界速度 ticksPerTileAtSpeed1，比它慢的機體按比例降低（較好打）。
                    s.speed = Mathf.Max(0.1f, s.speed * AirDefenseTuningDef.Current.ticksPerTileAtSpeed1 / Mathf.Max(1f, worldTicksPerTile));
                }
                resolvedProps = baseProps.WithSignature(s);
                return resolvedProps;
            }
        }

        public override IEnumerable<string> ConfigErrors()
        {
            foreach (string e in base.ConfigErrors()) { yield return e; }
            if (worldTicksPerTile <= 0f || fuelCapacity <= 0f || fuelPerTile < 0f || fuelPerDayLoiter < 0f) { yield return "speed and fuel values must be positive"; }
            if (fuelReserveFactor < 0f || fuelReserveFactor >= 1f) { yield return "fuelReserveFactor must be in [0, 1)"; }
            if (kind == AerocraftKind.Vtol && vtol == null) { yield return "Vtol aerocraft needs a <vtol> block"; }
            if (kind == AerocraftKind.Runway && (takeoffRunCells <= 0 || landingRunCells <= 0)) { yield return "Runway aerocraft needs takeoffRunCells and landingRunCells"; }
            foreach (AerocraftHardpointSpec h in hardpoints)
            {
                if (h == null || h.count <= 0) { yield return "hardpoint count must be positive"; }
                else if (h.sizeClasses.NullOrEmpty() && !h.acceptsPods) { yield return "hardpoint accepts nothing"; }
                else if (h.sizeClasses.Any(c => c != null && !c.allowsAirLaunch)) { yield return "hardpoint lists a size class without allowsAirLaunch"; }
            }
            if (hardpoints.Any(h => h != null && !h.sizeClasses.NullOrEmpty()))
            {
                if (missileWorldObjectDef == null) { yield return "hardpoints need missileWorldObjectDef"; }
                else if (!typeof(WorldObject_OutgoingMissile).IsAssignableFrom(missileWorldObjectDef.worldObjectClass)) { yield return "missileWorldObjectDef must use WorldObject_OutgoingMissile"; }
            }
        }
    }

    /// <summary>機體的油箱（<see cref="CompAerocraft.Tank"/>）：機體有原版 CompRefuelable 時就是它，否則存在 <see cref="AerocraftState"/> 裡。</summary>
    public interface IAerocraftFuelTank
    {
        float Fuel { get; }
        float Capacity { get; }
        /// <summary>扣油，回傳實際扣掉的量。</summary>
        float Consume(float amount);
        /// <summary>加油，回傳實際加進去的量。</summary>
        float Refuel(float amount);
    }

    /// <summary>把機體上的原版 <see cref="RimWorld.CompRefuelable"/> 當油箱：容量是它的 fuelCapacity，殖民者照原版加油。</summary>
    public class AerocraftRefuelableTank : IAerocraftFuelTank
    {
        private readonly RimWorld.CompRefuelable comp;

        public AerocraftRefuelableTank(RimWorld.CompRefuelable comp) { this.comp = comp; }

        public float Fuel => comp.Fuel;
        public float Capacity => comp.Props.fuelCapacity;

        public float Consume(float amount)
        {
            float used = Mathf.Clamp(amount, 0f, comp.Fuel);
            if (used > 0f) { comp.ConsumeFuel(used); }
            return used;
        }

        public float Refuel(float amount)
        {
            float added = Mathf.Clamp(amount, 0f, Capacity - comp.Fuel);
            // 原版 Refuel 會乘上難度倍率；這裡加的是油箱單位，先除回去。
            if (added > 0f) { comp.Refuel(added / Mathf.Max(0.001f, comp.Props.FuelMultiplierCurrentDifficulty)); }
            return added;
        }
    }

    public class AerocraftFuelTank : IAerocraftFuelTank, IExposable
    {
        public float fuel;
        public float capacity;

        public float Fuel => fuel;
        public float Capacity => capacity;

        public float Consume(float amount)
        {
            float used = Mathf.Clamp(amount, 0f, fuel);
            fuel -= used;
            return used;
        }

        public float Refuel(float amount)
        {
            float added = Mathf.Clamp(amount, 0f, capacity - fuel);
            fuel += added;
            return added;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref fuel, "fuel");
            Scribe_Values.Look(ref capacity, "capacity");
        }
    }

    /// <summary>一個掛點目前掛的東西。掛載物本身保管在 <see cref="CompAerocraft"/> 的容器裡。</summary>
    public class AerocraftHardpoint : IExposable
    {
        public int slot;
        public Thing store;
        /// <summary>掛點上的砲莢／炸彈架（與 <see cref="store"/> 互斥）；<see cref="podPasses"/> 是剩下幾趟的彈藥。</summary>
        public AerocraftWeaponPodDef pod;
        public int podPasses;
        /// <summary>砲莢的物品（<see cref="AerocraftWeaponPodDef.itemDef"/>），保管在機體容器裡；拆下時還原。</summary>
        public Thing podItem;

        public bool Empty => (store == null || store.Destroyed) && pod == null;

        public void ExposeData()
        {
            Scribe_Values.Look(ref slot, "slot");
            Scribe_References.Look(ref store, "store");
            Scribe_Defs.Look(ref pod, "pod");
            Scribe_Values.Look(ref podPasses, "podPasses");
            Scribe_References.Look(ref podItem, "podItem");
        }
    }

    /// <summary>每個掛點的「指定」：整補工作照它掛彈、裝砲莢、卸下。</summary>
    public enum AerocraftSlotOrderKind
    {
        /// <summary>不指定：掛點不動（發射架上的機體改用發射架的「掛彈」設定）。</summary>
        Keep,
        /// <summary>卸下掛點上的東西，保持空著。</summary>
        Empty,
        /// <summary>任何相容的對地彈。</summary>
        AnyStrike,
        /// <summary>某一種彈（<see cref="AerocraftSlotOrder.groupKey"/>）。</summary>
        Missile,
        /// <summary>某一種砲莢（<see cref="AerocraftSlotOrder.pod"/>），並補滿彈藥。</summary>
        Pod,
    }

    public class AerocraftSlotOrder : IExposable
    {
        public int slot;
        public AerocraftSlotOrderKind kind;
        public string groupKey;
        public string groupLabel;
        public AerocraftWeaponPodDef pod;

        public string Label => kind switch
        {
            AerocraftSlotOrderKind.Empty => "FFF.Aerocraft.Refit.OrderEmpty".Translate().ToString(),
            AerocraftSlotOrderKind.AnyStrike => "FFF.Aerocraft.Arm.Any".Translate().ToString(),
            AerocraftSlotOrderKind.Missile => groupLabel ?? groupKey,
            AerocraftSlotOrderKind.Pod => pod?.LabelCap.ToString() ?? "?",
            _ => "FFF.Aerocraft.Refit.OrderKeep".Translate().ToString(),
        };

        public void ExposeData()
        {
            Scribe_Values.Look(ref slot, "slot");
            Scribe_Values.Look(ref kind, "kind");
            Scribe_Values.Look(ref groupKey, "groupKey");
            Scribe_Values.Look(ref groupLabel, "groupLabel");
            Scribe_Defs.Look(ref pod, "pod");
        }
    }

    /// <summary>機體狀態：跟著機體走（地圖上、發射架裡、世界上都一樣）。</summary>
    public class AerocraftState : IExposable
    {
        public string name;
        public AerocraftFuelTank tank = new AerocraftFuelTank();
        public List<AerocraftHardpoint> hardpoints = new List<AerocraftHardpoint>();
        public int sorties;
        /// <summary>累積磨損 0–1。</summary>
        public float wear;
        public Faction faction;
        /// <summary>母基地（返航目標）。</summary>
        public MapParent home;
        /// <summary>失聯行為（玩家可在發射架或世界上切換）。</summary>
        public AerocraftLinkLossBehavior linkLoss = AerocraftLinkLossBehavior.ReturnHome;
        /// <summary>每個掛點的指定（沒有記錄 = <see cref="AerocraftSlotOrderKind.Keep"/>）。</summary>
        public List<AerocraftSlotOrder> orders = new List<AerocraftSlotOrder>();
        /// <summary>玩家要求大修（清掉磨損）。</summary>
        public bool overhaulRequested;

        public IAerocraftFuelTank Tank => tank;

        public AerocraftSlotOrder OrderAt(int slot) => orders.Find(o => o.slot == slot);

        public void SetOrder(int slot, AerocraftSlotOrderKind kind, string groupKey = null, string groupLabel = null, AerocraftWeaponPodDef pod = null)
        {
            orders.RemoveAll(o => o.slot == slot);
            if (kind != AerocraftSlotOrderKind.Keep) { orders.Add(new AerocraftSlotOrder { slot = slot, kind = kind, groupKey = groupKey, groupLabel = groupLabel, pod = pod }); }
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref name, "name");
            Scribe_Deep.Look(ref tank, "tank");
            Scribe_Collections.Look(ref hardpoints, "hardpoints", LookMode.Deep);
            Scribe_Values.Look(ref sorties, "sorties");
            Scribe_Values.Look(ref wear, "wear");
            Scribe_References.Look(ref faction, "faction");
            Scribe_References.Look(ref home, "home");
            Scribe_Values.Look(ref linkLoss, "linkLoss", AerocraftLinkLossBehavior.ReturnHome);
            Scribe_Collections.Look(ref orders, "orders", LookMode.Deep);
            Scribe_Values.Look(ref overhaulRequested, "overhaulRequested");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                tank ??= new AerocraftFuelTank();
                hardpoints ??= new List<AerocraftHardpoint>();
                hardpoints.RemoveAll(h => h == null);
                orders ??= new List<AerocraftSlotOrder>();
                orders.RemoveAll(o => o == null || (o.kind == AerocraftSlotOrderKind.Pod && o.pod == null));
            }
        }
    }

    /// <summary>飛行器的全域調校（內容 mod 可覆寫 FFF_AerocraftTuning）。docs §4.3。</summary>
    public class AerocraftTuningDef : Def
    {
        public float airLaunchRangeFactor = 1f;
        /// <summary>空對空射程倍率（乘在彈體射程上，以會合點判定）。</summary>
        public float airToAirRangeFactor = 1f;
        /// <summary>空對空的基本命中率（再乘高度邊緣、速度、隱身與彈的命中係數）。</summary>
        public float airToAirHitChance = 0.8f;
        public int linkLostGraceTicks = 600;
        public bool autoRtbOnBingo = true;
        /// <summary>撞網回收時機體受損的機率與傷害。</summary>
        public float recoveryDamageChance = 0.25f;
        public IntRange recoveryDamageRange = new IntRange(2, 8);
        /// <summary>在有地圖的格上墜毀（被擊落、油盡）時，掛點上沒射出的飛彈殉爆的機率。</summary>
        public float crashCookOffChance = 0.5f;
        /// <summary>沒有可用跑道時迫降受的傷害。</summary>
        public IntRange emergencyLandingDamageRange = new IntRange(20, 60);
        /// <summary>跑道淨空區有人時復飛幾次後強制降落（人會被推開）。</summary>
        public int maxGoArounds = 3;
        public IntRange parachuteDamageRange = new IntRange(5, 20);
        public float crashChanceNoFuel = 1f;
        public int passCooldownTicks = 600;
        /// <summary>掃射後這段時間（<see cref="passCooldownTicks"/> 的倍數）內，世界層攔截這架飛行器的命中率乘 <see cref="passExposureFactor"/>。</summary>
        public float passExposureFactor = 1.25f;
        public float passExposureDurationFactor = 2f;
        /// <summary>在站點上空發射掛點飛彈時，導引頭的搜尋半徑（格）。</summary>
        public float overSiteSeekRadius = 10f;
        /// <summary>自由攻擊：多久找一次目標（ticks）。</summary>
        public int freeAttackIntervalTicks = 600;
        /// <summary>機體耐久低於這個比例時自動離開站點上空；負值 = 不自動離開。</summary>
        public float overSiteRetreatHealth = 0.3f;
        public int landingRetryTicks = 250;
        public float sortieStandoffFactor = 0.85f;
        public float worldLoiterOrbitRadius = 0.6f;
        /// <summary>每架飛行器同時導引的飛彈數（需要中途導引的彈，<see cref="MissileConfig.StrikeChannelCost"/> &gt; 0）。</summary>
        public int maxSimultaneousGuidedPerAerocraft = 1;
        /// <summary>世界航跡預測窗口上限（ticks）。</summary>
        public int predictionHorizonCap = 2500;
        /// <summary>世界層攔截命中一次扣掉的機體耐久比例（以最大耐久計）。</summary>
        public float worldHitDamageFraction = 0.6f;
        /// <summary>磨損超過這個值後起飛前可能故障（停飛，不受損）；故障率在磨損 100% 時到 <see cref="wearFaultChanceAtMax"/>。</summary>
        public float wearFaultStart = 0.5f;
        public float wearFaultChanceAtMax = 0.3f;
        /// <summary>掛彈、裝砲莢、補彈藥、卸下的作業時間（ticks）。</summary>
        public int refitTicks = 120;
        /// <summary>維修每點耐久的作業時間（ticks）；大修固定 <see cref="overhaulTicks"/>。</summary>
        public float repairTicksPerHP = 2f;
        public int overhaulTicks = 1200;

        /// <summary>這個磨損下起飛前故障的機率。</summary>
        public float WearFaultChance(float wear) => wear <= wearFaultStart ? 0f : wearFaultChanceAtMax * Mathf.Clamp01((wear - wearFaultStart) / Mathf.Max(0.01f, 1f - wearFaultStart));

        public static AerocraftTuningDef Current => DefDatabase<AerocraftTuningDef>.GetNamedSilentFail("FFF_AerocraftTuning") ?? fallback;
        private static readonly AerocraftTuningDef fallback = new AerocraftTuningDef();

        public override IEnumerable<string> ConfigErrors()
        {
            foreach (string e in base.ConfigErrors()) { yield return e; }
            if (predictionHorizonCap <= 0) { yield return "predictionHorizonCap must be positive"; }
            if (sortieStandoffFactor <= 0f || sortieStandoffFactor > 1f) { yield return "sortieStandoffFactor must be in (0, 1]"; }
        }
    }
}
