using System;
using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace Fortified
{
    public enum TowCartDecision
    {
        /// <summary>徒手搬。</summary>
        ByHand,
        /// <summary>去取車。</summary>
        UseCart,
        /// <summary>有合用的車但都在忙，等。</summary>
        WaitBusy,
        /// <summary>必須有車但沒有。</summary>
        NoCart,
    }

    /// <summary>搬移一座建築時怎麼用車（規則表見 Plans/Relocation_TowCart.md §3.1），以及拖車不該停的地方。</summary>
    public static class TowCartFinder
    {
        /// <summary>
        /// 其他系統登記「這塊地要淨空」的判斷（例：跑道淨空區），true = 拖車不要自動停在這裡。
        /// 只影響自動歸位；玩家手動搬移不受限。
        /// </summary>
        public static readonly List<Func<Map, CellRect, bool>> KeepClearRules = new List<Func<Map, CellRect, bool>>();

        public static bool ShouldKeepClear(Map map, CellRect rect)
        {
            for (int i = 0; i < KeepClearRules.Count; i++)
            {
                if (KeepClearRules[i](map, rect)) { return true; }
            }
            return false;
        }

        /// <summary>
        /// 這座建築現在該怎麼搬。<paramref name="pawn"/> 為 null 時只看地圖狀態（給檢視列顯示原因用）。
        /// 距離上限以拖車到建築計；不能用的車（禁用、走不到、待拆除）視為不存在，才不會等一台永遠來不了的車。
        /// </summary>
        public static TowCartDecision Decide(Pawn pawn, CompRelocatable load, out CompTowCart cart)
        {
            cart = null;
            CompProperties_Relocatable props = load.Props;
            if (props.cartUse == TowCartUse.None || !load.parent.Spawned) { return TowCartDecision.ByHand; }
            MapComponent_RelocationTransit transit = load.parent.Map.GetComponent<MapComponent_RelocationTransit>();
            if (transit == null) { return TowCartDecision.ByHand; }

            // 目標上停著合用的車：只能用那一台，別台來了也放不下。
            CompTowCart onTarget = load.HasOrder ? CartOnTarget(load, load.TargetCell, load.TargetRot, load.parent.Map, pawn) : null;
            if (onTarget != null)
            {
                if (Busy(onTarget, pawn)) { return TowCartDecision.WaitBusy; }
                cart = onTarget;
                return TowCartDecision.UseCart;
            }

            IntVec3 loadPos = load.parent.Position;
            CompTowCart near = null, far = null;
            float nearScore = float.MaxValue, farScore = float.MaxValue;
            bool nearBusy = false, farBusy = false;
            for (int i = 0; i < transit.Carts.Count; i++)
            {
                CompTowCart c = transit.Carts[i];
                if (c.parent == load.parent || !c.CanTow(props) || !Usable(c, load.parent, pawn)) { continue; }
                float dist = c.parent.Position.DistanceTo(loadPos);
                bool inRange = dist <= props.maxFetchDistance;
                if (Busy(c, pawn))
                {
                    if (inRange) { nearBusy = true; } else { farBusy = true; }
                    continue;
                }
                float score = dist + (pawn != null ? pawn.Position.DistanceTo(c.parent.Position) : 0f);
                if (inRange)
                {
                    if (score < nearScore) { near = c; nearScore = score; }
                }
                else if (score < farScore) { far = c; farScore = score; }
            }
            // 保管中的車（取車、載運、歸位、中斷待接手、玩家手動搬移中）都算在忙，以目前位置計距離。
            for (int i = 0; i < transit.Entries.Count; i++)
            {
                RelocationEntry e = transit.Entries[i];
                CompTowCart c = (e.CartThing ?? e.building)?.TryGetComp<CompTowCart>();
                if (c == null || !c.CanTow(props)) { continue; }
                if (e.lastCell.DistanceTo(loadPos) <= props.maxFetchDistance) { nearBusy = true; } else { farBusy = true; }
            }

            if (near != null) { cart = near; return TowCartDecision.UseCart; }
            if (nearBusy) { return TowCartDecision.WaitBusy; }
            if (props.cartUse == TowCartUse.Preferred) { return TowCartDecision.ByHand; }
            if (far != null) { cart = far; return TowCartDecision.UseCart; }
            return farBusy ? TowCartDecision.WaitBusy : TowCartDecision.NoCart;
        }

        /// <summary>停在這個目標位置上、而且能拖這座建築的車。目標上有兩台以上時回傳 null（取走一台也放不下）。</summary>
        public static CompTowCart CartOnTarget(CompRelocatable load, IntVec3 cell, Rot4 rot, Map map, Pawn pawn = null)
        {
            if (load.Props.cartUse == TowCartUse.None || !load.parent.Spawned) { return null; }
            MapComponent_RelocationTransit transit = map.GetComponent<MapComponent_RelocationTransit>();
            if (transit == null) { return null; }
            CellRect rect = GenAdj.OccupiedRect(cell, rot, load.parent.def.size);
            CompTowCart found = null;
            for (int i = 0; i < transit.Carts.Count; i++)
            {
                CompTowCart c = transit.Carts[i];
                if (c.parent == load.parent || !c.parent.OccupiedRect().Overlaps(rect)) { continue; }
                if (found != null) { return null; }
                found = c;
            }
            return found != null && found.CanTow(load.Props) && Usable(found, load.parent, pawn) ? found : null;
        }

        /// <summary>
        /// 手上有空車的人接下來可以順路搬哪一座：同一台車合用、離目前位置最近的命令；沒有，或這個人該去休息吃飯時為 null。
        /// </summary>
        public static CompRelocatable NextLoad(Pawn pawn, CompTowCart cart)
        {
            MapComponent_RelocationTransit transit = pawn.Map?.GetComponent<MapComponent_RelocationTransit>();
            if (transit == null || cart == null || transit.Orders.Count == 0 || ShouldStopWorking(pawn)) { return null; }
            CompRelocatable best = null;
            float bestDist = float.MaxValue;
            for (int i = 0; i < transit.Orders.Count; i++)
            {
                CompRelocatable c = transit.Orders[i];
                if (!cart.CanTow(c.Props) || !WorkGiver_Relocate.CanWorkOn(pawn, c)) { continue; }
                // 目標上停著別的車：要用那一台，這台去了也放不下。
                if (CartOnTarget(c, c.TargetCell, c.TargetRot, pawn.Map) != null) { continue; }
                float d = pawn.Position.DistanceTo(c.parent.Position);
                if (d >= bestDist) { continue; }
                // 超過取車距離：只有非用車不可、又沒有別的車可用的才去。
                if (d > c.Props.maxFetchDistance && (c.Props.cartUse != TowCartUse.Required || Decide(pawn, c, out _) == TowCartDecision.UseCart)) { continue; }
                best = c;
                bestDist = d;
            }
            return best;
        }

        /// <summary>餓了、累了、要治療、不是工作時段，或玩家排了別的工作：不再接下一單。</summary>
        private static bool ShouldStopWorking(Pawn pawn)
        {
            if (pawn.jobs.jobQueue.Count > 0) { return true; }
            if (pawn.needs?.food != null && pawn.needs.food.CurCategory >= HungerCategory.UrgentlyHungry) { return true; }
            if (pawn.needs?.rest != null && pawn.needs.rest.CurCategory >= RestCategory.VeryTired) { return true; }
            TimeAssignmentDef slot = pawn.timetable?.CurrentAssignment;
            if (slot != null && slot != TimeAssignmentDefOf.Anything && slot != TimeAssignmentDefOf.Work) { return true; }
            return HealthAIUtility.ShouldSeekMedicalRest(pawn);
        }

        /// <summary>可以派這個人把中途放下的空車送回。</summary>
        public static bool CanReturn(CompTowCart c, Pawn pawn)
            => c.ReturnDue && c.parent.Spawned && Usable(c, null, pawn) && !Busy(c, pawn);

        /// <summary>不能開工的原因（等車、缺車）；可以開工時為 null。</summary>
        public static string WaitReason(TowCartDecision decision)
        {
            switch (decision)
            {
                case TowCartDecision.WaitBusy: return "FFF.TowCart.WaitBusy".Translate();
                case TowCartDecision.NoCart: return "FFF.TowCart.NeedsCart".Translate();
                default: return null;
            }
        }

        private static bool Usable(CompTowCart c, Thing load, Pawn pawn)
        {
            Thing t = c.parent;
            Map map = t.Map;
            if (t.Faction != Faction.OfPlayer) { return false; }
            if (pawn != null ? t.IsForbidden(pawn) : t.IsForbidden(Faction.OfPlayer)) { return false; }
            if (map.designationManager.DesignationOn(t, DesignationDefOf.Deconstruct) != null || map.designationManager.DesignationOn(t, DesignationDefOf.Uninstall) != null) { return false; }
            if (InstallBlueprintUtility.ExistingBlueprintFor(t) != null) { return false; }
            return pawn != null
                ? pawn.CanReach(t, PathEndMode.Touch, Danger.Deadly)
                : map.reachability.CanReach(t.Position, load, PathEndMode.Touch, TraverseParms.For(TraverseMode.PassDoors));
        }

        /// <summary>有人要用，或玩家正要把它搬到別處。</summary>
        private static bool Busy(CompTowCart c, Pawn pawn)
        {
            if (c.parent.GetComp<CompRelocatable>()?.HasOrder == true) { return true; }
            return pawn != null ? !pawn.CanReserve(c.parent) : c.parent.Map.reservationManager.IsReservedByAnyoneOf(c.parent, Faction.OfPlayer);
        }
    }
}
