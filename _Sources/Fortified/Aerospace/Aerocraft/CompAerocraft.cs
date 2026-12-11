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
        }
    }

    /// <summary>
    /// 機體的資料（名稱、油量、掛點、出擊次數、磨損、母基地）。資料跟著機體走：地圖上、發射架裡、世界物件裡都是同一份。
    /// 掛載物保管在這個元件的容器裡（<see cref="IThingHolder"/>），掛點只記參照。
    /// </summary>
    public class CompAerocraft : ThingComp, IThingHolder
    {
        private AerocraftState state;
        private ThingOwner<Thing> stores;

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
                // 機體 Def 改了油箱容量時跟著調整。
                AerocraftExtension ext = Ext;
                if (ext != null && !Mathf.Approximately(state.tank.capacity, ext.fuelCapacity))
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
            sb.Append("FFF.Aerocraft.Fuel".Translate(s.tank.fuel.ToString("0.#"), s.tank.capacity.ToString("0.#")));
            int hardpoints = Ext?.HardpointCount ?? 0;
            if (hardpoints > 0) { sb.AppendLine().Append("FFF.Aerocraft.Hardpoints".Translate(s.hardpoints.Count(h => h.store != null), hardpoints)); }
            return sb.ToString();
        }
    }

    /// <summary>機體資料（唯讀）。</summary>
    public class ITab_Aerocraft : ITab
    {
        private static readonly Vector2 WinSize = new Vector2(420f, 360f);

        public ITab_Aerocraft()
        {
            size = WinSize;
            labelKey = "FFF.Aerocraft.Tab";
        }

        private CompAerocraft Comp => SelThing?.TryGetComp<CompAerocraft>();

        public override bool IsVisible => Comp != null;

        protected override void FillTab()
        {
            CompAerocraft comp = Comp;
            if (comp == null) { return; }
            AerocraftState s = comp.State;
            AerocraftExtension ext = comp.Ext;
            Rect rect = new Rect(0f, 0f, WinSize.x, WinSize.y).ContractedBy(12f);
            Listing_Standard list = new Listing_Standard();
            list.Begin(rect);
            Text.Font = GameFont.Medium;
            list.Label(comp.AerocraftName);
            Text.Font = GameFont.Small;
            list.GapLine();
            if (ext != null)
            {
                list.Label("FFF.Aerocraft.Kind".Translate(("FFF.Aerocraft.Kind." + ext.kind).Translate()));
                list.Label("FFF.Aerocraft.Speed".Translate(ext.worldTicksPerTile.ToString("0")));
                list.Label("FFF.Aerocraft.Altitude".Translate(ext.altitude.ToString("0")));
            }
            list.Label("FFF.Aerocraft.Fuel".Translate(s.tank.fuel.ToString("0.#"), s.tank.capacity.ToString("0.#")));
            if (ext != null && ext.fuelPerTile > 0f)
            {
                float usable = Mathf.Max(0f, s.tank.fuel - s.tank.capacity * ext.fuelReserveFactor);
                list.Label("FFF.Aerocraft.Range".Translate((usable / ext.fuelPerTile).ToString("0.#")));
            }
            list.Label("FFF.Aerocraft.Hitpoints".Translate(comp.parent.HitPoints, comp.parent.MaxHitPoints));
            list.Label("FFF.Aerocraft.Sorties".Translate(s.sorties));
            list.Label("FFF.Aerocraft.Wear".Translate(s.wear.ToStringPercent()));
            list.Label("FFF.Aerocraft.Home".Translate(s.home?.LabelCap ?? (TaggedString)"FFF.Aerocraft.None".Translate()));
            list.GapLine();
            int slots = ext?.HardpointCount ?? 0;
            list.Label("FFF.Aerocraft.Hardpoints".Translate(s.hardpoints.Count(h => h.store != null), slots));
            for (int i = 0; i < slots; i++)
            {
                AerocraftHardpoint h = s.hardpoints.Find(x => x.slot == i);
                list.Label("  " + (i + 1) + ". " + (h?.store?.LabelCap ?? "FFF.Aerocraft.Empty".Translate()));
            }
            list.End();
        }
    }
}
