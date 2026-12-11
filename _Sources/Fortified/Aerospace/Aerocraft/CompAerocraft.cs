using System.Collections.Generic;
using System.Linq;
using System.Text;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    public class CompProperties_Aerocraft : CompProperties
    {
        /// <summary>新造的機體是否加滿油（工廠出廠狀態）。</summary>
        public bool startFueled = true;

        public CompProperties_Aerocraft()
        {
            compClass = typeof(CompAerocraft);
        }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string e in base.ConfigErrors(parentDef)) { yield return e; }
            AerocraftExtension ext = AerocraftExtension.Of(parentDef);
            if (ext == null) { yield return "CompAerocraft needs an AerocraftExtension on the same def"; }
            else if (ext.kind == AerocraftKind.Launched && parentDef.category != ThingCategory.Item) { yield return "Launched aerocraft must be an item"; }
            else if (ext.kind != AerocraftKind.Launched && parentDef.category != ThingCategory.Building) { yield return "Runway/Vtol aerocraft must be a building"; }
            else if (ext.kind == AerocraftKind.Vtol && ext.vtol == null) { yield return "Vtol aerocraft needs a vtol spec in its AerocraftExtension"; }
            CompProperties_Refuelable refuel = parentDef.GetCompProperties<CompProperties_Refuelable>();
            if (ext != null && refuel != null && !Mathf.Approximately(refuel.fuelCapacity, ext.fuelCapacity)) { yield return $"CompRefuelable fuelCapacity ({refuel.fuelCapacity}) is the aerocraft tank and must match AerocraftExtension.fuelCapacity ({ext.fuelCapacity})"; }
        }
    }

    /// <summary>
    /// 機體的資料（名稱、油量、掛點、出擊次數、磨損、母基地）。資料跟著機體走：地圖上、發射架裡、世界物件裡都是同一份。
    /// 掛載物保管在這個元件的容器裡（<see cref="IThingHolder"/>），掛點只記參照。
    /// </summary>
    public partial class CompAerocraft : ThingComp, IThingHolder
    {
        private AerocraftState state;
        private ThingOwner<Thing> stores;
        private CompRefuelable fuelCompInt;
        private bool fuelCompChecked;
        private AerocraftRefuelableTank refuelTank;

        public CompProperties_Aerocraft Props => (CompProperties_Aerocraft)props;
        public AerocraftExtension Ext => AerocraftExtension.Of(parent.def);

        public AerocraftState State
        {
            get
            {
                if (state == null) { state = NewState(); }
                return state;
            }
        }

        public ThingOwner Stores => stores ??= new ThingOwner<Thing>(this);

        /// <summary>機體上的原版燃料元件；有的話它就是油箱。</summary>
        public CompRefuelable FuelComp
        {
            get
            {
                if (!fuelCompChecked) { fuelCompInt = parent.GetComp<CompRefuelable>(); fuelCompChecked = true; }
                return fuelCompInt;
            }
        }

        /// <summary>機體油箱：有 <see cref="FuelComp"/> 時直接用它（殖民者照原版加油），否則用 <see cref="AerocraftState.tank"/>。</summary>
        public IAerocraftFuelTank Tank => FuelComp is CompRefuelable r ? (refuelTank ??= new AerocraftRefuelableTank(r)) : (IAerocraftFuelTank)State.tank;

        /// <summary>把油量設成指定值（夾在 0 到容量之間）。</summary>
        public void SetFuel(float amount)
        {
            IAerocraftFuelTank tank = Tank;
            tank.Consume(tank.Fuel);
            tank.Refuel(amount);
        }

        public string AerocraftName => State.name.NullOrEmpty() ? parent.LabelCap.ToString() : State.name;

        private AerocraftState NewState()
        {
            AerocraftExtension ext = Ext;
            AerocraftState s = new AerocraftState();
            float capacity = ext?.fuelCapacity ?? 0f;
            s.tank.capacity = capacity;
            s.tank.fuel = Props.startFueled ? capacity : 0f;
            return s;
        }

        public override void PostPostMake()
        {
            base.PostPostMake();
            state ??= NewState();
            if (FuelComp != null && Props.startFueled) { Tank.Refuel(Tank.Capacity); }
        }

        public override void PostSpawnSetup(bool respawningAfterLoad)
        {
            base.PostSpawnSetup(respawningAfterLoad);
            if (!respawningAfterLoad && State.faction == null && parent.Faction != null) { State.faction = parent.Faction; }
        }

        /// <summary>機體被銷毀時掛載物一起銷毀（墜毀、被擊落）。</summary>
        public override void PostDestroy(DestroyMode mode, Map previousMap)
        {
            base.PostDestroy(mode, previousMap);
            stores?.ClearAndDestroyContents();
        }

        public ThingOwner GetDirectlyHeldThings() => Stores;

        public void GetChildHolders(List<IThingHolder> outChildren) => ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, GetDirectlyHeldThings());

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Deep.Look(ref state, "aerocraftState");
            Scribe_Deep.Look(ref stores, "aerocraftStores", this);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                state ??= NewState();
                // 舊存檔：油存在機體資料裡，現在改由燃料元件保管，搬過去。
                if (FuelComp != null && state.tank.fuel > 0f)
                {
                    Tank.Refuel(state.tank.fuel);
                    state.tank.fuel = 0f;
                }
                // 機體 Def 改了油箱容量時跟著調整。
                AerocraftExtension ext = Ext;
                if (FuelComp == null && ext != null && !Mathf.Approximately(state.tank.capacity, ext.fuelCapacity))
                {
                    state.tank.capacity = ext.fuelCapacity;
                    state.tank.fuel = Mathf.Min(state.tank.fuel, ext.fuelCapacity);
                }
            }
        }

        public override string CompInspectStringExtra()
        {
            AerocraftState s = State;
            StringBuilder sb = new StringBuilder();
            // 有燃料元件時油量由它自己顯示。
            if (FuelComp == null) { sb.Append("FFF.Aerocraft.Fuel".Translate(Tank.Fuel.ToString("0.#"), Tank.Capacity.ToString("0.#"))); }
            int hardpoints = Ext?.HardpointCount ?? 0;
            if (hardpoints > 0) { if (sb.Length > 0) { sb.AppendLine(); } sb.Append("FFF.Aerocraft.Hardpoints".Translate(s.hardpoints.Count(h => h.store != null), hardpoints)); }
            return sb.ToString();
        }
    }
}
