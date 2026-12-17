using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Fortified
{
    /// <summary>一筆搬運現在做到哪。</summary>
    public enum RigStage
    {
        /// <summary>載著（或徒手推著）要搬的建築。</summary>
        Loaded,
        /// <summary>拖著空車去找建築。</summary>
        Fetching,
        /// <summary>拖著空車去停放。</summary>
        Returning,
    }

    /// <summary>一筆推移中的建築：誰在推、最後在哪、要去哪。<see cref="carrier"/> 為 null = 中斷，等人接手。</summary>
    public class RelocationEntry : IExposable
    {
        /// <summary>主體，不會是 null：載運時是要搬的建築，拖空車時是拖車本身。</summary>
        public Thing building;
        /// <summary>載著 <see cref="building"/> 的拖車；null = 徒手，或主體本身就是拖車。</summary>
        public Thing cart;
        public RigStage stage;
        /// <summary>到了目標卻放不下：騰出空間之前不再派人。</summary>
        public bool blocked;
        private int nextRoomCheckTick;
        public Pawn carrier;
        public IntVec3 lastCell;
        public IntVec3 originCell;
        public Rot4 originRot;
        public IntVec3 targetCell;
        public Rot4 targetRot;
        /// <summary>純繪製：平滑跟隨的位置。</summary>
        public Vector3 drawPos;
        /// <summary>純繪製：拖行時正面的方位角（0 = 北、順時針）；NaN = 還沒開始。</summary>
        public float drawAngle = float.NaN;
        /// <summary>純繪製：載著建築時，車自己的位置與方位角。</summary>
        public Vector3 cartPos;
        public float cartAngle = float.NaN;
        internal float nextTurn, cartNextTurn;

        public bool Interrupted => carrier == null;
        public bool EmptyCart => stage != RigStage.Loaded;

        /// <summary>blocked 時每隔一段時間才重查一次有沒有空間（不存檔）。</summary>
        internal bool RoomCheckDue()
        {
            int now = Find.TickManager.TicksGame;
            if (now < nextRoomCheckTick) { return false; }
            nextRoomCheckTick = now + 120;
            return true;
        }

        /// <summary>這一筆用到的拖車；徒手時為 null。</summary>
        public Thing CartThing => EmptyCart ? building : cart;

        public void ExposeData()
        {
            Scribe_References.Look(ref building, "building");
            Scribe_References.Look(ref cart, "cart");
            Scribe_Values.Look(ref stage, "stage", RigStage.Loaded);
            Scribe_Values.Look(ref blocked, "blocked");
            Scribe_References.Look(ref carrier, "carrier");
            Scribe_Values.Look(ref lastCell, "lastCell");
            Scribe_Values.Look(ref originCell, "originCell");
            Scribe_Values.Look(ref originRot, "originRot");
            Scribe_Values.Look(ref targetCell, "targetCell");
            Scribe_Values.Look(ref targetRot, "targetRot");
        }
    }

    /// <summary>
    /// 保管推移中的建築（docs 固定翼UAV §5.10）。建築用 <see cref="DestroyMode.WillReplace"/> 離開地面，內容物、元件、耐久、名稱都留在原物件上；
    /// 這裡在推的人身後畫出它。推的人倒地、被徵召、工作取消或讀檔時不在 → 建築停在最後的位置（<see cref="RelocationEntry.Interrupted"/>），
    /// 發 Alert，任何會搬運的人都可以接手推往原目標。也記錄地圖上待推移的命令（畫目標虛影、給 WorkGiver 掃描）。
    /// </summary>
    [FFF_Feature(RelocationFeature.DefName)]
    public class MapComponent_RelocationTransit : MapComponent, IExclusiveHolder
    {
        private ThingOwner<Thing> held;
        private List<RelocationEntry> entries = new List<RelocationEntry>();
        private readonly List<CompRelocatable> orders = new List<CompRelocatable>();
        private readonly List<CompTowCart> carts = new List<CompTowCart>();
        private readonly List<CompTowCartSpot> spots = new List<CompTowCartSpot>();

        /// <summary>正在推東西的人與速度倍率（移動成本補丁查這裡）。</summary>
        internal static readonly Dictionary<Pawn, float> CarrierSpeed = new Dictionary<Pawn, float>();

        public MapComponent_RelocationTransit(Map map) : base(map)
        {
            held = new ThingOwner<Thing>(this);
        }

        public IReadOnlyList<RelocationEntry> Entries => entries;
        public IReadOnlyList<CompRelocatable> Orders => orders;
        /// <summary>停在地圖上的拖車（不含保管中的）。</summary>
        public IReadOnlyList<CompTowCart> Carts => carts;
        public IReadOnlyList<CompTowCartSpot> Spots => spots;

        public string CustodyLabel => "relocation transit (" + map + ")";

        public bool IsCarrying(Thing building) => EntryFor(building) != null;

        public RelocationEntry EntryFor(Thing building)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].building == building) { return entries[i]; }
            }
            return null;
        }

        public RelocationEntry EntryCarriedBy(Pawn pawn)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].carrier == pawn) { return entries[i]; }
            }
            return null;
        }

        internal void RegisterOrder(CompRelocatable comp)
        {
            if (comp != null && !orders.Contains(comp)) { orders.Add(comp); }
        }

        internal void DeregisterOrder(CompRelocatable comp) => orders.Remove(comp);

        internal void RegisterCart(CompTowCart cart)
        {
            if (!carts.Contains(cart)) { carts.Add(cart); }
        }

        internal void DeregisterCart(CompTowCart cart) => carts.Remove(cart);

        internal void RegisterSpot(CompTowCartSpot spot)
        {
            if (!spots.Contains(spot)) { spots.Add(spot); }
        }

        internal void DeregisterSpot(CompTowCartSpot spot) => spots.Remove(spot);

        /// <summary>有沒有待執行或進行中的搬移要放到這塊地上（<paramref name="except"/> 自己的不算）。</summary>
        public bool TargetedByOrder(CellRect rect, Thing except = null)
        {
            for (int i = 0; i < orders.Count; i++)
            {
                CompRelocatable c = orders[i];
                if (c.parent != except && c.HasOrder && GenAdj.OccupiedRect(c.TargetCell, c.TargetRot, c.parent.def.size).Overlaps(rect)) { return true; }
            }
            for (int i = 0; i < entries.Count; i++)
            {
                RelocationEntry e = entries[i];
                if (e.building != null && e.building != except && GenAdj.OccupiedRect(e.targetCell, e.targetRot, e.building.def.size).Overlaps(rect)) { return true; }
            }
            return false;
        }

        // ── 拿起與放下 ─────────────────────────────────────────────────────

        /// <summary>拆固定完成：建築離開地面，由 <paramref name="pawn"/> 推著走。</summary>
        public bool PickUp(Thing building, Pawn pawn, out string reason)
        {
            reason = null;
            CompRelocatable comp = building.TryGetComp<CompRelocatable>();
            if (comp == null || !comp.HasOrder) { reason = "no order"; return false; }
            RelocationEntry e = new RelocationEntry
            {
                building = building, carrier = pawn, lastCell = pawn.Position, originCell = building.Position, originRot = building.Rotation,
                targetCell = comp.TargetCell, targetRot = comp.TargetRot, drawPos = building.TrueCenter(),
            };
            entries.Add(e);
            if (!ExclusiveCustody.Transfer(building, this, out reason))
            {
                entries.Remove(e);
                return false;
            }
            CarrierSpeed[pawn] = comp.Props.moveSpeedFactor;
            return true;
        }

        /// <summary>接手一筆中斷的推移。</summary>
        public bool Resume(RelocationEntry e, Pawn pawn)
        {
            if (e == null || !entries.Contains(e) || !e.Interrupted || e.EmptyCart) { return false; }
            e.carrier = pawn;
            SetSpeed(e);
            return true;
        }

        private static void SetSpeed(RelocationEntry e)
        {
            if (e.carrier == null) { return; }
            CompProperties_TowCart cart = e.CartThing?.TryGetComp<CompTowCart>()?.Props;
            CarrierSpeed[e.carrier] = cart != null
                ? (e.EmptyCart ? cart.emptySpeedFactor : cart.loadedSpeedFactor)
                : e.building.TryGetComp<CompRelocatable>()?.Props.moveSpeedFactor ?? 1f;
        }

        // ── 拖車 ───────────────────────────────────────────────────────────

        /// <summary>取車：拖車離開停放處，由 <paramref name="pawn"/> 拖著走。</summary>
        public bool FetchCart(CompTowCart cart, Pawn pawn, out string reason)
        {
            reason = null;
            if (cart == null || !cart.parent.Spawned) { reason = "cart is not on the map"; return false; }
            Thing t = cart.parent;
            RelocationEntry e = new RelocationEntry
            {
                building = t, stage = RigStage.Fetching, carrier = pawn, lastCell = pawn.Position, originCell = t.Position, originRot = t.Rotation,
                targetCell = IntVec3.Invalid, targetRot = t.Rotation, drawPos = t.TrueCenter(),
            };
            bool wasAway = cart.NeedsReturn;
            entries.Add(e);
            cart.Notify_Taken();
            if (!ExclusiveCustody.Transfer(t, this, out reason))
            {
                entries.Remove(e);
                if (!wasAway) { cart.Notify_Settled(); }
                return false;
            }
            SetSpeed(e);
            return true;
        }

        /// <summary>手上的空車接著去搬下一座。</summary>
        internal void FetchNext(RelocationEntry e)
        {
            e.stage = RigStage.Fetching;
            e.targetCell = IntVec3.Invalid;
            SetSpeed(e);
        }

        /// <summary>把建築裝上正在拖的空車：這一筆的主體從拖車換成建築。</summary>
        public bool Load(RelocationEntry e, Thing building, out string reason)
        {
            reason = null;
            if (e == null || !entries.Contains(e) || !e.EmptyCart) { reason = "no empty cart"; return false; }
            CompRelocatable comp = building.TryGetComp<CompRelocatable>();
            if (comp == null || !comp.HasOrder || !building.Spawned) { reason = "no order"; return false; }
            Thing cart = e.building;
            RigStage before = e.stage;
            IntVec3 cell = building.Position;
            Rot4 rot = building.Rotation;
            Vector3 center = building.TrueCenter();
            // 先換主體：建築離開地面時會問 IsCarrying，決定要不要保留命令。
            e.building = building;
            e.cart = cart;
            e.stage = RigStage.Loaded;
            if (!ExclusiveCustody.Transfer(building, this, out reason))
            {
                e.building = cart;
                e.cart = null;
                e.stage = before;
                return false;
            }
            e.originCell = cell;
            e.originRot = rot;
            e.targetCell = comp.TargetCell;
            e.targetRot = comp.TargetRot;
            e.cartPos = e.drawPos;
            e.cartAngle = e.drawAngle;
            e.drawPos = center;
            e.drawAngle = float.NaN;
            SetSpeed(e);
            return true;
        }

        /// <summary>
        /// 決定空車停哪裡，寫進這一筆的目標：最近的空停放點 → 這趟取車的位置 → 那附近 → 拉的人附近。
        /// 回傳選到的停放點（給工作保留）；不是停放點時為 null。完全沒地方時目標為 Invalid。
        /// </summary>
        public Thing ChooseParking(RelocationEntry e, Pawn pawn)
        {
            e.stage = RigStage.Returning;
            e.targetCell = IntVec3.Invalid;
            SetSpeed(e);
            CompTowCart cart = e.building.TryGetComp<CompTowCart>();
            CompTowCartSpot best = null;
            IntVec3 bestCell = IntVec3.Invalid;
            float bestDist = float.MaxValue;
            for (int i = 0; i < spots.Count; i++)
            {
                CompTowCartSpot s = spots[i];
                float d = s.parent.Position.DistanceToSquared(pawn.Position);
                if (d >= bestDist || !s.CanParkNow(cart, out IntVec3 cell, pawn)) { continue; }
                if (TowCartFinder.ShouldKeepClear(map, GenAdj.OccupiedRect(cell, s.parent.Rotation, e.building.def.size))) { continue; }
                if (!pawn.CanReach(s.parent, PathEndMode.Touch, Danger.Deadly)) { continue; }
                best = s;
                bestCell = cell;
                bestDist = d;
            }
            if (best != null)
            {
                e.targetCell = bestCell;
                e.targetRot = best.parent.Rotation;
                return best.parent;
            }
            if (cart != null && cart.HomeCell.IsValid && pawn.CanReach(cart.HomeCell, PathEndMode.Touch, Danger.Deadly))
            {
                e.targetRot = cart.HomeRot;
                // 原位置本來就停著它，不套用淨空規則。
                e.targetCell = CanPark(e, cart.HomeCell, cart.HomeRot, keepClear: false) ? cart.HomeCell : ParkCellNear(e, cart.HomeCell, cart.HomeRot, 8f, pawn);
            }
            if (!e.targetCell.IsValid)
            {
                e.targetRot = e.originRot;
                e.targetCell = ParkCellNear(e, pawn.Position, e.targetRot, 20f, pawn);
            }
            return null;
        }

        private bool CanPark(RelocationEntry e, IntVec3 cell, Rot4 rot, bool keepClear)
        {
            if (!CanPlace(e, cell, rot)) { return false; }
            CellRect rect = GenAdj.OccupiedRect(cell, rot, e.building.def.size);
            return !TargetedByOrder(rect, e.building) && !(keepClear && TowCartFinder.ShouldKeepClear(map, rect));
        }

        private IntVec3 ParkCellNear(RelocationEntry e, IntVec3 center, Rot4 rot, float radius, Pawn pawn = null)
        {
            foreach (IntVec3 c in GenRadial.RadialCellsAround(center, radius, true))
            {
                if (!CanPark(e, c, rot, keepClear: true)) { continue; }
                if (pawn != null
                    ? pawn.CanReach(c, PathEndMode.Touch, Danger.Deadly)
                    : map.reachability.CanReach(center, c, PathEndMode.Touch, TraverseParms.For(TraverseMode.PassDoors))) { return c; }
            }
            return IntVec3.Invalid;
        }

        /// <summary>把空車停到 <see cref="ChooseParking"/> 選的位置；那裡已經不能停時回傳 false，車仍在手上。</summary>
        public bool Park(RelocationEntry e)
        {
            if (e == null || !entries.Contains(e) || !e.EmptyCart || !e.targetCell.IsValid || !CanPark(e, e.targetCell, e.targetRot, keepClear: false)) { return false; }
            return SetDown(e, e.targetCell, e.targetRot, settled: true);
        }

        /// <summary>中斷的空車就近落地，留著「待歸位」標記。沒有地方時留在保管中，稍後再試。</summary>
        private bool DropCart(RelocationEntry e)
        {
            IntVec3 cell = ParkCellNear(e, e.lastCell, e.originRot, 12f);
            if (!cell.IsValid || !SetDown(e, cell, e.originRot, settled: false)) { return false; }
            e.building.TryGetComp<CompTowCart>()?.Notify_Dropped();
            return true;
        }

        private bool SetDown(RelocationEntry e, IntVec3 cell, Rot4 rot, bool settled)
        {
            Thing t = e.building;
            if (!ExclusiveCustody.Release(t, map, cell, rot, out _)) { return false; }
            entries.Remove(e);
            if (e.carrier != null) { CarrierSpeed.Remove(e.carrier); }
            if (settled) { t.TryGetComp<CompTowCart>()?.Notify_Settled(); }
            return true;
        }

        /// <summary>推的人放手（工作中斷）：建築停在原地等人接手；空車直接就近落地。</summary>
        public void Release(RelocationEntry e)
        {
            if (e == null || e.carrier == null) { return; }
            CarrierSpeed.Remove(e.carrier);
            if (e.carrier.Spawned && e.carrier.Map == map) { e.lastCell = e.carrier.Position; }
            e.carrier = null;
            if (e.EmptyCart) { DropCart(e); }
        }

        /// <summary>
        /// 放下：目標合法就放在目標；不合法（被別的東西佔了）就在目標附近找最近的合法位置（同朝向）。都不行時保留在保管中，回傳 false。
        /// </summary>
        public bool Place(RelocationEntry e, out IntVec3 placedAt)
        {
            placedAt = IntVec3.Invalid;
            if (e == null || !entries.Contains(e) || e.EmptyCart) { return false; }
            CompRelocatable comp = e.building.TryGetComp<CompRelocatable>();
            IntVec3 cell = PlaceCellFor(e);
            if (!cell.IsValid) { e.blocked = true; return false; }
            e.blocked = false;
            Pawn carrier = e.carrier;
            if (!ExclusiveCustody.Release(e.building, map, cell, e.targetRot, out _)) { return false; }
            comp?.Notify_Placed();
            placedAt = cell;
            if (e.cart != null)
            {
                // 建築落地，這一筆變回空車。
                if (e.cartPos != Vector3.zero)
                {
                    e.drawPos = e.cartPos;
                    e.drawAngle = e.cartAngle;
                }
                e.building = e.cart;
                e.cart = null;
                e.stage = RigStage.Returning;
                e.originRot = e.targetRot;
                e.targetCell = IntVec3.Invalid;
                SetSpeed(e);
                return true;
            }
            entries.Remove(e);
            if (carrier != null) { CarrierSpeed.Remove(carrier); }
            e.building.TryGetComp<CompTowCart>()?.Notify_Settled();
            return true;
        }

        /// <summary>目標，或目標附近最近的合法位置；都不行 = Invalid。</summary>
        private IntVec3 PlaceCellFor(RelocationEntry e)
        {
            foreach (IntVec3 c in GenRadial.RadialCellsAround(e.targetCell, 8f, true))
            {
                if (CanPlace(e, c, e.targetRot)) { return c; }
            }
            return IntVec3.Invalid;
        }

        /// <summary>中斷的這一筆現在值不值得派人接手：上次放不下的，要等目標附近有空間。</summary>
        public bool WorthResuming(RelocationEntry e)
        {
            if (!e.Interrupted || e.EmptyCart) { return false; }
            if (!e.blocked) { return true; }
            if (e.RoomCheckDue() && PlaceCellFor(e).IsValid) { e.blocked = false; }
            return !e.blocked;
        }

        private bool CanPlace(RelocationEntry e, IntVec3 cell, Rot4 rot)
        {
            if (!cell.InBounds(map)) { return false; }
            return GenConstruct.CanPlaceBlueprintAt_NewTemp(e.building.def, cell, rot, map, false, null, e.building, e.building.Stuff).Accepted;
        }

        // ── 時間與繪製 ─────────────────────────────────────────────────────

        public override void MapComponentTick()
        {
            if (entries.Count == 0) { return; }
            // 倒著走：空車落地會移除那一筆。
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                RelocationEntry e = entries[i];
                Pawn p = e.carrier;
                if (p == null)
                {
                    // 讀檔後，或中斷當下沒地方放的空車。
                    if (e.EmptyCart && Find.TickManager.TicksGame % 60 == 0) { DropCart(e); }
                    continue;
                }
                // 推的人不在、倒地、或已經不在推這筆：視為中斷。
                if (!p.Spawned || p.Map != map || p.Downed || p.Dead || !(p.jobs?.curDriver is JobDriver_Relocate d) || d.Entry != e)
                {
                    Release(e);
                    continue;
                }
                e.lastCell = p.Position;
            }
        }

        /// <summary>搬運中的建築畫在其他建築與物品之上、站立的人之下。</summary>
        private static float MovingAltitude => AltitudeLayer.LayingPawn.AltitudeFor();

        public override void MapComponentUpdate()
        {
            if (map != Find.CurrentMap) { return; }
            for (int i = 0; i < entries.Count; i++)
            {
                RelocationEntry e = entries[i];
                Thing b = e.building;
                if (b == null) { continue; }
                if (e.CartThing != null && (e.cart != null || !e.Interrupted))
                {
                    TowCartRenderer.DrawRig(e, e.carrier != null && e.carrier.Spawned ? e.carrier.DrawPos : (Vector3?)null);
                    continue;
                }
                Vector3 want;
                Rot4 rot;
                CompProperties_Relocatable props = b.TryGetComp<CompRelocatable>()?.Props;
                if (props != null && props.carryStyle == RelocationCarryStyle.Tow && e.carrier != null && e.carrier.Spawned)
                {
                    DrawTowed(e, b, props);
                    continue;
                }
                if (e.carrier != null && e.carrier.Spawned)
                {
                    // 建築在推的人前方（朝移動方向），像原版推東西。
                    rot = e.carrier.Rotation;
                    float reach = Mathf.Max(b.def.size.x, b.def.size.z) * 0.5f + 0.4f;
                    want = e.carrier.DrawPos + rot.FacingCell.ToVector3() * reach;
                    rot = e.originRot;
                }
                else
                {
                    want = e.lastCell.ToVector3Shifted();
                    rot = e.originRot;
                }
                e.drawPos = e.drawPos == Vector3.zero ? want : Vector3.Lerp(e.drawPos, want, Mathf.Clamp01(Time.deltaTime * 6f));
                Vector3 loc = e.drawPos;
                loc.y = MovingAltitude;
                b.Graphic?.Draw(loc, rot, b);
                if (e.Interrupted)
                {
                    GenDraw.DrawFieldEdges(new List<IntVec3>(GenAdj.OccupiedRect(e.lastCell, rot, b.def.size).Cells), Color.yellow);
                }
            }
            for (int i = 0; i < orders.Count; i++)
            {
                CompRelocatable c = orders[i];
                if (c.HasOrder && c.parent.Spawned) { DrawTarget(c.parent, c.TargetCell, c.TargetRot); }
            }
            for (int i = 0; i < entries.Count; i++)
            {
                RelocationEntry e = entries[i];
                if (e.building != null) { DrawTarget(e.building, e.targetCell, e.targetRot); }
            }
        }

        /// <summary>
        /// 拖行：拉的人在前面，建築中心保持在拉的人後方固定距離（拖車約束：沿「建築中心 → 拉的人」的連線收回），
        /// 正面朝向拉的人，朝向取 <see cref="CompProperties_Relocatable.towDirections"/> 個方向中最接近的一個（離開目前方向超過半格再加一點才換，避免在邊界來回跳）。
        /// </summary>
        private static void DrawTowed(RelocationEntry e, Thing b, CompProperties_Relocatable props)
        {
            Vector3 puller = e.carrier.DrawPos;
            puller.y = 0f;
            float reach = Mathf.Max(b.def.size.x, b.def.size.z) * 0.5f + 0.6f;
            if (float.IsNaN(e.drawAngle)) { e.drawAngle = e.originRot.AsAngle; }
            if (e.drawPos == Vector3.zero)
            {
                // 讀檔後：從拉的人正後方接著拖
                e.drawPos = puller - MissileMapEntryUtility.HeadingVector(e.drawAngle) * reach;
            }
            Vector3 center = e.drawPos;
            TowKinematics.Step(ref center, ref e.drawAngle, puller, reach, Mathf.Max(1, props.towDirections));
            e.drawPos = center;
            Vector3 loc = center;
            loc.y = MovingAltitude;
            b.Graphic?.Draw(loc, Rot4.North, b, e.drawAngle);
        }

        /// <summary>目標位置的半透明虛影。</summary>
        public static void DrawTarget(Thing building, IntVec3 cell, Rot4 rot)
        {
            if (!cell.IsValid) { return; }
            GhostDrawer.DrawGhostThing(cell, rot, building.def, null, Designator_Place.CanPlaceColor, AltitudeLayer.Blueprint, building, drawPlaceWorkers: false, building.Stuff);
        }

        // ── 保管與存檔 ─────────────────────────────────────────────────────

        public ThingOwner GetDirectlyHeldThings() => held;

        public void GetChildHolders(List<IThingHolder> outChildren) => ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, held);

        public IThingHolder ParentHolder => map;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref held, "held", this);
            Scribe_Collections.Look(ref entries, "entries", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                held ??= new ThingOwner<Thing>(this);
                CarrierSpeed.Clear(); // 讀檔後沒有人在推
                entries ??= new List<RelocationEntry>();
                entries.RemoveAll(e => e == null);
                for (int i = 0; i < entries.Count; i++)
                {
                    RelocationEntry e = entries[i];
                    if (e.cart != null && !held.Contains(e.cart)) { e.cart = null; }
                    if ((e.building == null || !held.Contains(e.building)) && e.cart != null)
                    {
                        // 載的建築不見了（例：模組移除），車不能跟著消失。
                        e.building = e.cart;
                        e.cart = null;
                        e.stage = RigStage.Returning;
                    }
                }
                entries.RemoveAll(e => e.building == null || !held.Contains(e.building));
                // 讀檔時工作不一定接得回來：一律視為中斷，由 WorkGiver 重新接手。
                for (int i = 0; i < entries.Count; i++) { entries[i].carrier = null; }
            }
        }

        public override void MapRemoved()
        {
            base.MapRemoved();
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].carrier != null) { CarrierSpeed.Remove(entries[i].carrier); }
            }
        }
    }

    /// <summary>推著建築走時移動變慢：成本除以建築的 <see cref="CompProperties_Relocatable.moveSpeedFactor"/>。</summary>
    [HarmonyPatchCategory(RelocationFeature.HarmonyCategory)]
    [HarmonyPatch(typeof(Pawn_PathFollower), "CostToMoveIntoCell", new[] { typeof(Pawn), typeof(IntVec3) })]
    public static class Patch_RelocationMoveCost
    {
        public static void Postfix(Pawn pawn, ref float __result)
        {
            if (MapComponent_RelocationTransit.CarrierSpeed.Count > 0 && MapComponent_RelocationTransit.CarrierSpeed.TryGetValue(pawn, out float f) && f > 0f)
            {
                __result /= f;
            }
        }
    }

    public static class RelocationFeature
    {
        public const string DefName = "FFF_Feature_Relocatable";
        public const string HarmonyCategory = "FFF.Relocatable";
    }

    /// <summary>推移中斷：建築停在路上等人接手。</summary>
    [FFF_Feature(RelocationFeature.DefName)]
    public class Alert_RelocationInterrupted : Alert
    {
        private readonly List<GlobalTargetInfo> culprits = new List<GlobalTargetInfo>();

        public Alert_RelocationInterrupted()
        {
            defaultLabel = "FFF.Relocate.AlertLabel".Translate();
            defaultPriority = AlertPriority.Medium;
        }

        public override TaggedString GetExplanation() => "FFF.Relocate.AlertDesc".Translate();

        public override AlertReport GetReport()
        {
            culprits.Clear();
            List<Map> maps = Find.Maps;
            for (int m = 0; m < maps.Count; m++)
            {
                MapComponent_RelocationTransit t = maps[m].GetComponent<MapComponent_RelocationTransit>();
                if (t == null) { continue; }
                IReadOnlyList<RelocationEntry> es = t.Entries;
                for (int i = 0; i < es.Count; i++)
                {
                    if (es[i].Interrupted && !es[i].EmptyCart) { culprits.Add(new GlobalTargetInfo(es[i].lastCell, maps[m])); }
                }
            }
            return AlertReport.CulpritsAre(culprits);
        }
    }
}
