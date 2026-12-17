using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Fortified
{
    /// <summary>
    /// 建築或它的元件實作：正在作業（發射、起飛、裝填…）時不能推移，<paramref name="reason"/> 給玩家看。
    /// </summary>
    public interface IRelocationBlocker
    {
        bool BlocksRelocation(out string reason);
    }

    public enum RelocationCarryStyle
    {
        /// <summary>建築在推的人前方，保持原本方向。</summary>
        Push,
        /// <summary>推的人在前面拉拖桿，建築跟在後面、正面朝向拉的人，隨路線轉向（飛機、拖車）。</summary>
        Tow,
    }

    /// <summary>搬移時要不要用拖車（<see cref="CompTowCart"/>）。</summary>
    public enum TowCartUse
    {
        /// <summary>不用拖車，徒手推或拉。</summary>
        None,
        /// <summary>取車距離內有合用的車就用（在忙就等），沒有就徒手。</summary>
        Preferred,
        /// <summary>一定要有車。</summary>
        Required,
    }

    public class CompProperties_Relocatable : CompProperties
    {
        /// <summary>拆固定（開始推）的工作時間。</summary>
        public int workTicksPickup = 120;
        /// <summary>重新固定（放下）的工作時間。</summary>
        public int workTicksPlace = 180;
        /// <summary>推著走時的移動速度倍率（越小越慢）。</summary>
        public float moveSpeedFactor = 0.5f;
        public bool allowRotate = true;
        /// <summary>推的人需要的建造技能。</summary>
        public int minConstructionSkill;
        /// <summary>要完成這項研究才能推移；null = 不需要。</summary>
        public ResearchProjectDef researchPrerequisite;
        /// <summary>搬運時的畫法：推在前面（方向不變），或拖在後面（像拖車，隨搬運方向平滑轉向）。</summary>
        public RelocationCarryStyle carryStyle = RelocationCarryStyle.Push;
        /// <summary>拖行時的朝向分成幾個方向（8 = 每 45°）。</summary>
        public int towDirections = 8;
        /// <summary>要不要用拖車。</summary>
        public TowCartUse cartUse = TowCartUse.None;
        /// <summary>能用的拖車類別（<see cref="CompProperties_TowCart.tags"/>），任一符合即可。</summary>
        public List<string> cartTags = new List<string>();
        /// <summary>拖車噸位等級的下限。</summary>
        public int cartMinCapacity = 1;
        /// <summary>拖車離建築超過這個距離（格）就不取；Required 且沒有更近的車時例外。</summary>
        public float maxFetchDistance = 100f;

        public CompProperties_Relocatable()
        {
            compClass = typeof(CompRelocatable);
        }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string e in base.ConfigErrors(parentDef)) { yield return e; }
            if (parentDef.category != ThingCategory.Building) { yield return "CompRelocatable needs a building"; }
            if (moveSpeedFactor <= 0f) { yield return "moveSpeedFactor must be positive"; }
            if (cartUse != TowCartUse.None && cartTags.NullOrEmpty()) { yield return "cartUse is " + cartUse + " but cartTags is empty"; }
        }
    }

    /// <summary>
    /// 不可拆裝建築的推移（docs 固定翼UAV §5.10 Extra1）：玩家指定目標位置與朝向，殖民者走過去、拆固定、推著建築走到目標、重新固定。
    /// 放置規則與建造相同（<see cref="GenConstruct.CanPlaceBlueprintAt_NewTemp"/>，含所有 PlaceWorker，原位置當作空的）。
    /// 推的途中建築由 <see cref="MapComponent_RelocationTransit"/> 保管；中斷時停在原地等任何人接手，不會變成物品或消失。
    /// </summary>
    [StaticConstructorOnStartup]
    public class CompRelocatable : ThingComp
    {
        private bool hasOrder;
        private IntVec3 targetCell = IntVec3.Invalid;
        private Rot4 targetRot = Rot4.North;

        public CompProperties_Relocatable Props => (CompProperties_Relocatable)props;

        public bool HasOrder => hasOrder;
        public IntVec3 TargetCell => targetCell;
        public Rot4 TargetRot => targetRot;

        internal static readonly Texture2D RelocateIcon = ContentFinder<Texture2D>.Get("UI/Fortified/FFF_Relocate");
        private static readonly Texture2D CancelIcon = ContentFinder<Texture2D>.Get("UI/Designators/Cancel", false);

        /// <summary>現在能不能下推移命令（陣營、研究、結構連結、作業中）。</summary>
        public bool CanRelocateNow(out string reason)
        {
            reason = null;
            if (parent.Faction != Faction.OfPlayer) { reason = "FFF.Relocate.NotOurs".Translate(); return false; }
            if (Props.researchPrerequisite != null && !Props.researchPrerequisite.IsFinished)
            {
                reason = "FFF.Relocate.NeedsResearch".Translate(Props.researchPrerequisite.LabelCap);
                return false;
            }
            if (parent is Fortified.Structures.IFFF_StructureLinkable) { reason = "FFF.Relocate.Linked".Translate(); return false; }
            if (parent is IRelocationBlocker b && b.BlocksRelocation(out reason)) { return false; }
            List<ThingComp> comps = parent.AllComps;
            for (int i = 0; i < comps.Count; i++)
            {
                if (comps[i] is IRelocationBlocker cb && cb.BlocksRelocation(out reason)) { return false; }
            }
            return true;
        }

        /// <summary>目標位置合不合法：建造規則（原位置當作空的）、可以從原位置走到。</summary>
        public AcceptanceReport CanPlaceAt(IntVec3 cell, Rot4 rot, Map map)
        {
            if (map == null || !cell.InBounds(map)) { return "OutOfBounds".Translate(); }
            if (!Props.allowRotate && rot != parent.Rotation) { return "FFF.Relocate.NoRotate".Translate(); }
            // 停在目標上的那台車等一下會來拖這座建築，不算擋路（見 TowCartFinder.CartOnTarget）。
            Thing ownCart = TowCartFinder.CartOnTarget(this, cell, rot, map)?.parent;
            AcceptanceReport r = GenConstruct.CanPlaceBlueprintAt_NewTemp(parent.def, cell, rot, map, false, parent, parent, parent.Stuff,
                skipBlockingThing: ownCart == null ? null : t => t == ownCart);
            if (!r.Accepted) { return r; }
            if (parent.Spawned && parent.Map == map && !map.reachability.CanReach(parent.Position, cell, PathEndMode.Touch, TraverseParms.For(TraverseMode.PassDoors)))
            {
                return "NoPath".Translate();
            }
            return AcceptanceReport.WasAccepted;
        }

        public void SetOrder(IntVec3 cell, Rot4 rot)
        {
            hasOrder = true;
            targetCell = cell;
            targetRot = rot;
            parent.MapHeld?.GetComponent<MapComponent_RelocationTransit>()?.RegisterOrder(this);
        }

        public void CancelOrder()
        {
            if (!hasOrder) { return; }
            hasOrder = false;
            targetCell = IntVec3.Invalid;
            parent.MapHeld?.GetComponent<MapComponent_RelocationTransit>()?.DeregisterOrder(this);
        }

        /// <summary>搬移完成（由 <see cref="MapComponent_RelocationTransit"/> 呼叫）。</summary>
        internal void Notify_Placed() => CancelOrder(); // 落地時 PostSpawnSetup 又登記了一次，要一併移除

        public override IEnumerable<Gizmo> CompGetGizmosExtra()
        {
            foreach (Gizmo g in base.CompGetGizmosExtra()) { yield return g; }
            if (parent.Faction != Faction.OfPlayer || !parent.Spawned) { yield break; }
            Command_Action relocate = new Command_Action
            {
                defaultLabel = "FFF.Relocate.Command".Translate(),
                defaultDesc = "FFF.Relocate.CommandDesc".Translate(),
                icon = RelocateIcon,
                action = () => Find.DesignatorManager.Select(new Designator_Relocate(this)),
            };
            if (!CanRelocateNow(out string why)) { relocate.Disable(why); }
            yield return relocate;
            if (hasOrder)
            {
                yield return new Command_Action
                {
                    defaultLabel = "FFF.Relocate.Cancel".Translate(),
                    defaultDesc = "FFF.Relocate.CancelDesc".Translate(),
                    icon = CancelIcon,
                    action = CancelOrder,
                };
            }
        }

        public override void PostSpawnSetup(bool respawningAfterLoad)
        {
            base.PostSpawnSetup(respawningAfterLoad);
            if (hasOrder) { parent.Map.GetComponent<MapComponent_RelocationTransit>()?.RegisterOrder(this); }
        }

        public override void PostDeSpawn(Map map, DestroyMode mode = DestroyMode.Vanish)
        {
            base.PostDeSpawn(map, mode);
            MapComponent_RelocationTransit transit = map.GetComponent<MapComponent_RelocationTransit>();
            if (transit == null) { return; }
            // 被拿起時命令交給保管中的那一筆；其他原因離開地圖（拆除、摧毀）就取消。
            transit.DeregisterOrder(this);
            if (!transit.IsCarrying(parent))
            {
                hasOrder = false;
                targetCell = IntVec3.Invalid;
            }
        }

        public override void PostDrawExtraSelectionOverlays()
        {
            base.PostDrawExtraSelectionOverlays();
            if (!hasOrder || !parent.Spawned) { return; }
            GenDraw.DrawLineBetween(parent.TrueCenter(), GenThing.TrueCenter(targetCell, targetRot, parent.def.size, parent.def.Altitude), SimpleColor.White);
        }

        public override string CompInspectStringExtra()
        {
            if (!hasOrder) { return null; }
            string s = "FFF.Relocate.Pending".Translate(targetCell.ToString());
            string wait = TowCartFinder.WaitReason(TowCartFinder.Decide(null, this, out _));
            return wait == null ? s : s + "\n" + wait;
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Values.Look(ref hasOrder, "relocateOrder");
            Scribe_Values.Look(ref targetCell, "relocateTarget", IntVec3.Invalid);
            Scribe_Values.Look(ref targetRot, "relocateRot", Rot4.North);
        }
    }

    /// <summary>推移的目標選擇：照建造的放置模式（虛影、Q／E 旋轉、PlaceWorker 繪製），規則見 <see cref="CompRelocatable.CanPlaceAt"/>。</summary>
    public class Designator_Relocate : Designator_Place
    {
        private readonly CompRelocatable comp;

        public Designator_Relocate(CompRelocatable comp)
        {
            this.comp = comp;
            defaultLabel = "FFF.Relocate.Command".Translate();
            defaultDesc = "FFF.Relocate.CommandDesc".Translate();
            icon = CompRelocatable.RelocateIcon;
            useMouseIcon = true;
        }

        public override BuildableDef PlacingDef => comp.parent.def;
        public override ThingStyleDef ThingStyleDefForPreview => comp.parent.StyleDef;
        public override ThingDef StuffDef => comp.parent.Stuff;

        public override AcceptanceReport CanDesignateCell(IntVec3 c) => comp.CanPlaceAt(c, placingRot, Map);

        public override void DesignateSingleCell(IntVec3 c)
        {
            comp.SetOrder(c, placingRot);
            Find.DesignatorManager.Deselect();
        }

        public override void Selected()
        {
            placingRot = comp.parent.Rotation;
        }

        public override void SelectedProcessInput(Event ev)
        {
            if (comp.Props.allowRotate) { base.SelectedProcessInput(ev); }
        }

        public override void SelectedUpdate()
        {
            base.SelectedUpdate();
            if (comp.parent.Spawned)
            {
                GenDraw.DrawFieldEdges(new List<IntVec3>(comp.parent.OccupiedRect().Cells), Color.white);
            }
        }
    }
}
