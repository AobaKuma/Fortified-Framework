using System.Collections.Generic;
using Verse;

namespace Fortified
{
    /// <summary>拖車與被搬建築的相對位置。</summary>
    public enum TowCartMount
    {
        /// <summary>建築架在車上（船架、平板車）。</summary>
        Carry,
        /// <summary>車在建築前方牽引（飛機牽引車）。</summary>
        Tug,
    }

    /// <summary>拖車（Plans/Relocation_TowCart.md）：停在地圖上的建築，搬移 <see cref="CompProperties_Relocatable.cartUse"/> 不是 None 的建築時由殖民者取用。</summary>
    public class CompProperties_TowCart : CompProperties
    {
        /// <summary>這台車能搬的類別，對應 <see cref="CompProperties_Relocatable.cartTags"/>，任一符合即可。</summary>
        public List<string> tags = new List<string>();
        /// <summary>噸位等級；能搬 <see cref="CompProperties_Relocatable.cartMinCapacity"/> 不超過此值的建築。</summary>
        public int capacity = 1;
        /// <summary>拖空車時的移動速度倍率。</summary>
        public float emptySpeedFactor = 0.9f;
        /// <summary>載著建築時的移動速度倍率（取代建築自己的 moveSpeedFactor）。</summary>
        public float loadedSpeedFactor = 0.7f;
        /// <summary>裝上與放下的工時倍率。</summary>
        public float workFactor = 1f;
        public TowCartMount mount = TowCartMount.Carry;
        public TowCartDrawProps draw = new TowCartDrawProps();

        public CompProperties_TowCart()
        {
            compClass = typeof(CompTowCart);
        }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string e in base.ConfigErrors(parentDef)) { yield return e; }
            if (!parentDef.IsEdifice()) { yield return "CompTowCart needs an edifice building"; }
            if (tags.NullOrEmpty()) { yield return "CompTowCart has no tags, so no building can use it"; }
            if (emptySpeedFactor <= 0f || loadedSpeedFactor <= 0f) { yield return "tow cart speed factors must be positive"; }
            if (draw == null) { yield return "draw must not be null"; }
            if (workFactor < 0f) { yield return "workFactor must not be negative"; }
        }
    }

    public class CompTowCart : ThingComp
    {
        private bool needsReturn;
        private IntVec3 homeCell = IntVec3.Invalid;
        private Rot4 homeRot = Rot4.North;
        /// <summary>這個 tick 之前不要派人送回（剛被中斷放下，避免同一人立刻又拖走）。不存檔。</summary>
        private int returnAfterTick;

        public CompProperties_TowCart Props => (CompProperties_TowCart)props;

        /// <summary>被取用後還沒歸位。</summary>
        public bool NeedsReturn => needsReturn;
        /// <summary>這趟出發前停的位置；沒有空停放點時送回這裡。</summary>
        public IntVec3 HomeCell => homeCell;
        public Rot4 HomeRot => homeRot;

        /// <summary>取車時（離開地面之前）呼叫：記住停放位置。中途被放下又取用時不改寫。</summary>
        internal void Notify_Taken()
        {
            if (needsReturn) { return; }
            needsReturn = true;
            homeCell = parent.Position;
            homeRot = parent.Rotation;
        }

        /// <summary>中途被放下：過一會才派人送回；其他搬移命令仍可馬上取用。</summary>
        internal void Notify_Dropped() => returnAfterTick = Find.TickManager.TicksGame + 300;

        /// <summary>該派人送回了。</summary>
        public bool ReturnDue => needsReturn && Find.TickManager.TicksGame >= returnAfterTick;

        /// <summary>停好了（歸位、玩家手動搬到別處、變成小包）。</summary>
        internal void Notify_Settled()
        {
            needsReturn = false;
            homeCell = IntVec3.Invalid;
        }

        /// <summary>類別與噸位是否符合這座建築的需求（不看距離與是否有人在用）。</summary>
        public bool CanTow(CompProperties_Relocatable load)
        {
            if (load == null || load.cartUse == TowCartUse.None || Props.capacity < load.cartMinCapacity) { return false; }
            return Props.tags.SharesElementWith(load.cartTags);
        }

        public override void PostSpawnSetup(bool respawningAfterLoad)
        {
            base.PostSpawnSetup(respawningAfterLoad);
            parent.Map.GetComponent<MapComponent_RelocationTransit>()?.RegisterCart(this);
        }

        public override void PostDeSpawn(Map map, DestroyMode mode = DestroyMode.Vanish)
        {
            base.PostDeSpawn(map, mode);
            MapComponent_RelocationTransit transit = map.GetComponent<MapComponent_RelocationTransit>();
            if (transit == null) { return; }
            transit.DeregisterCart(this);
            if (!transit.IsCarrying(parent)) { Notify_Settled(); }
        }

        public override string CompInspectStringExtra() => "FFF.TowCart.Capacity".Translate(Props.capacity);

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Values.Look(ref needsReturn, "towCartNeedsReturn");
            Scribe_Values.Look(ref homeCell, "towCartHome", IntVec3.Invalid);
            Scribe_Values.Look(ref homeRot, "towCartHomeRot", Rot4.North);
        }
    }
}
