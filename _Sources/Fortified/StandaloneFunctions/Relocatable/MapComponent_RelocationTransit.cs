using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Fortified
{
    /// <summary>一筆推移中的建築：誰在推、最後在哪、要去哪。<see cref="carrier"/> 為 null = 中斷，等人接手。</summary>
    public class RelocationEntry : IExposable
    {
        public Thing building;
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

        public bool Interrupted => carrier == null;

        public void ExposeData()
        {
            Scribe_References.Look(ref building, "building");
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

        /// <summary>正在推東西的人與速度倍率（移動成本補丁查這裡）。</summary>
        internal static readonly Dictionary<Pawn, float> CarrierSpeed = new Dictionary<Pawn, float>();

        public MapComponent_RelocationTransit(Map map) : base(map)
        {
            held = new ThingOwner<Thing>(this);
        }

        public IReadOnlyList<RelocationEntry> Entries => entries;
        public IReadOnlyList<CompRelocatable> Orders => orders;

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
            if (e == null || !entries.Contains(e) || !e.Interrupted) { return false; }
            e.carrier = pawn;
            CarrierSpeed[pawn] = e.building.TryGetComp<CompRelocatable>()?.Props.moveSpeedFactor ?? 1f;
            return true;
        }

        /// <summary>推的人放手（工作中斷）：建築停在原地等人接手。</summary>
        public void Release(RelocationEntry e)
        {
            if (e == null || e.carrier == null) { return; }
            CarrierSpeed.Remove(e.carrier);
            if (e.carrier.Spawned && e.carrier.Map == map) { e.lastCell = e.carrier.Position; }
            e.carrier = null;
        }

        /// <summary>
        /// 放下：目標合法就放在目標；不合法（被別的東西佔了）就在目標附近找最近的合法位置（同朝向）。都不行時保留在保管中，回傳 false。
        /// </summary>
        public bool Place(RelocationEntry e, out IntVec3 placedAt)
        {
            placedAt = IntVec3.Invalid;
            if (e == null || !entries.Contains(e)) { return false; }
            CompRelocatable comp = e.building.TryGetComp<CompRelocatable>();
            IntVec3 cell = e.targetCell;
            if (!CanPlace(e, cell, e.targetRot))
            {
                cell = IntVec3.Invalid;
                foreach (IntVec3 c in GenRadial.RadialCellsAround(e.targetCell, 8f, false))
                {
                    if (CanPlace(e, c, e.targetRot)) { cell = c; break; }
                }
                if (!cell.IsValid) { return false; }
            }
            Pawn carrier = e.carrier;
            if (!ExclusiveCustody.Release(e.building, map, cell, e.targetRot, out _)) { return false; }
            entries.Remove(e);
            if (carrier != null) { CarrierSpeed.Remove(carrier); }
            comp?.Notify_Placed();
            placedAt = cell;
            return true;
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
            for (int i = 0; i < entries.Count; i++)
            {
                RelocationEntry e = entries[i];
                Pawn p = e.carrier;
                if (p == null) { continue; }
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
            center.y = 0f;
            Vector3 toPuller = puller - center;
            if (toPuller.MagnitudeHorizontal() > reach)
            {
                center = puller - toPuller.normalized * reach;
            }
            if (toPuller.MagnitudeHorizontal() > 0.05f)
            {
                float step = 360f / Mathf.Max(1, props.towDirections);
                float want = toPuller.AngleFlat();
                if (Mathf.Abs(Mathf.DeltaAngle(e.drawAngle, want)) > step * 0.5f + 5f)
                {
                    e.drawAngle = Mathf.Repeat(Mathf.Round(want / step) * step, 360f);
                }
            }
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
                entries ??= new List<RelocationEntry>();
                entries.RemoveAll(e => e?.building == null || !held.Contains(e.building));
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
                    if (es[i].Interrupted) { culprits.Add(new GlobalTargetInfo(es[i].lastCell, maps[m])); }
                }
            }
            return AlertReport.CulpritsAre(culprits);
        }
    }
}
