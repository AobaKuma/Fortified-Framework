using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace Fortified
{
    /// <summary>可收放臨時橋的設定（掛在 ThingDef 上，thingClass 用 <see cref="Building_RetractableBridge"/>）。</summary>
    public class RetractableBridgeExtension : DefModExtension
    {
        /// <summary>最多跨過幾格空隙。</summary>
        public int maxReach = 8;

        /// <summary>展開或收起一格要幾 tick。</summary>
        public int ticksPerCell = 20;

        /// <summary>展開時鋪的橋面：地基層地形，必須掛 <see cref="TemporaryDeckExtension"/>。</summary>
        public TerrainDef deckTerrain;

        public override IEnumerable<string> ConfigErrors()
        {
            foreach (string e in base.ConfigErrors())
            {
                yield return e;
            }
            if (deckTerrain == null || !deckTerrain.isFoundation || !TemporaryDeck.Is(deckTerrain))
            {
                yield return "deckTerrain must be a foundation terrain with TemporaryDeckExtension";
            }
            if (maxReach < 1 || ticksPerCell < 1)
            {
                yield return "maxReach and ticksPerCell must be positive";
            }
        }
    }

    /// <summary>掛在 TerrainDef 上：這種地基是臨時橋面，不算船體（否則橋接上的兩邊會被當成同一艘船）。</summary>
    public class TemporaryDeckExtension : DefModExtension
    {
    }

    public static class TemporaryDeck
    {
        public static bool Is(TerrainDef def)
        {
            return def != null && def.isFoundation && def.HasModExtension<TemporaryDeckExtension>();
        }

        /// <summary>這一格的地形；上面鋪著臨時橋面時回傳橋面底下的地形。</summary>
        public static TerrainDef TerrainUnder(Map map, IntVec3 c)
        {
            TerrainGrid tg = map.terrainGrid;
            return Is(tg.FoundationAt(c)) ? tg.TopTerrainAt(c) : tg.TerrainAt(c);
        }
    }

    public enum RetractableBridgeState
    {
        Retracted,
        Extending,
        Extended,
        Retracting
    }

    /// <summary>
    /// 可收放的臨時橋（作法參考 DepthRim 的舷梯）：蓋在平台或船體邊緣、朝向空隙（虛空、高空或水面）。
    /// 展開時往前逐格鋪臨時橋面，碰到對岸就接上；收起時從遠端逐格拆掉。
    /// <list type="bullet">
    /// <item>收起時有人在橋上就等他離開；物品移回橋座旁。</item>
    /// <item>對岸不見了、橋面被拆，或橋座本身被拆走時，整段橋立刻收回，橋上的人與物品拉回橋座旁。</item>
    /// <item>橋座所在的轉移船進入起飛倒數時自動收起；轉移船或原版逆重船降落後接得到對岸就自動展開（<see cref="AutoExtend"/>）。</item>
    /// </list>
    /// </summary>
    public class Building_RetractableBridge : Building
    {
        /// <summary>展開後每隔幾 tick 檢查一次對岸還在不在。</summary>
        private const int CheckInterval = 60;

        /// <summary>有人擋著時，隔幾 tick 再試著收一次。</summary>
        private const int BlockedRetryTicks = 30;

        private static readonly Color UnreachedColor = ColorLibrary.Yellow;

        private static readonly List<IntVec3> tmpSpan = new List<IntVec3>();

        private static readonly List<IntVec3> tmpLanding = new List<IntVec3>();

        private RetractableBridgeState state;

        /// <summary>這次展開要鋪的格子（由近到遠）。</summary>
        private List<IntVec3> span = new List<IntVec3>();

        /// <summary>已經鋪好幾格（span 的前幾格）。</summary>
        private int laid;

        private int nextStepTick;

        private bool autoExtend = true;

        public RetractableBridgeState State => state;

        public int LaidCells => laid;

        public IReadOnlyList<IntVec3> Span => span;

        /// <summary>隨轉移船或逆重船降落後自動展開。</summary>
        public bool AutoExtend
        {
            get => autoExtend;
            set => autoExtend = value;
        }

        public RetractableBridgeExtension Ext => def.GetModExtension<RetractableBridgeExtension>();

        /// <summary>對岸接上的那一格；沒有展開時為 Invalid。</summary>
        public IntVec3 Landing => span.Count > 0 ? span[span.Count - 1] + Rotation.FacingCell : IntVec3.Invalid;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref state, "state", RetractableBridgeState.Retracted);
            Scribe_Collections.Look(ref span, "span", LookMode.Value);
            Scribe_Values.Look(ref laid, "laid", 0);
            Scribe_Values.Look(ref nextStepTick, "nextStepTick", 0);
            Scribe_Values.Look(ref autoExtend, "autoExtend", true);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && span == null)
            {
                span = new List<IntVec3>();
            }
        }

        // ── 展開與收起 ───────────────────────────────────────────────────────

        public bool CanExtend(out string reason)
        {
            reason = null;
            if (state == RetractableBridgeState.Extended || state == RetractableBridgeState.Extending)
            {
                reason = "FFF.Bridge.AlreadyExtended".Translate();
                return false;
            }
            if (RetractableBridgeUtility.OnDepartingShip(this))
            {
                reason = "FFF.Bridge.LockedDuringLaunch".Translate();
                return false;
            }
            if (!RetractableBridgeUtility.TryFindSpan(Position, Rotation, Map, Ext.maxReach, tmpSpan, out _))
            {
                reason = "FFF.Bridge.NoLanding".Translate(Ext.maxReach);
                return false;
            }
            return true;
        }

        public bool Extend()
        {
            // 收到一半改成展開：已經鋪好的格子保留
            if (state == RetractableBridgeState.Retracting && laid > 0 && StillValid() && !RetractableBridgeUtility.OnDepartingShip(this))
            {
                state = RetractableBridgeState.Extending;
                nextStepTick = Find.TickManager.TicksGame + Ext.ticksPerCell;
                return true;
            }
            if (!CanExtend(out string reason))
            {
                Messages.Message(reason, this, MessageTypeDefOf.RejectInput, historical: false);
                return false;
            }
            Collapse(null);
            RetractableBridgeUtility.TryFindSpan(Position, Rotation, Map, Ext.maxReach, span, out _);
            state = RetractableBridgeState.Extending;
            nextStepTick = Find.TickManager.TicksGame;
            return true;
        }

        public void Retract()
        {
            if (state == RetractableBridgeState.Retracted || state == RetractableBridgeState.Retracting)
            {
                return;
            }
            state = RetractableBridgeState.Retracting;
            nextStepTick = Find.TickManager.TicksGame + Ext.ticksPerCell;
        }

        protected override void Tick()
        {
            base.Tick();
            if (!Spawned || state == RetractableBridgeState.Retracted)
            {
                return;
            }
            if (state == RetractableBridgeState.Extended)
            {
                if (this.IsHashIntervalTick(CheckInterval) && !StillValid())
                {
                    Messages.Message("FFF.Bridge.Collapsed".Translate(LabelCap), this, MessageTypeDefOf.NegativeEvent, historical: false);
                    Collapse(null);
                }
                return;
            }
            int now = Find.TickManager.TicksGame;
            if (now < nextStepTick)
            {
                return;
            }
            nextStepTick = now + Ext.ticksPerCell;
            if (state == RetractableBridgeState.Extending)
            {
                StepExtend();
            }
            else
            {
                StepRetract(now);
            }
        }

        /// <summary>已鋪的格子都還是自己的橋面，而且對岸還在。</summary>
        private bool StillValid()
        {
            for (int i = 0; i < laid; i++)
            {
                if (Map.terrainGrid.FoundationAt(span[i]) != Ext.deckTerrain)
                {
                    return false;
                }
            }
            return span.Count > 0 && RetractableBridgeUtility.IsLanding(Landing, Map);
        }

        private void StepExtend()
        {
            IntVec3 c = laid < span.Count ? span[laid] : IntVec3.Invalid;
            if (!StillValid() || (c.IsValid && !RetractableBridgeUtility.IsGap(c, Map)))
            {
                Messages.Message("FFF.Bridge.Interrupted".Translate(LabelCap), this, MessageTypeDefOf.NegativeEvent, historical: false);
                Retract();
                return;
            }
            if (c.IsValid)
            {
                Map.terrainGrid.SetFoundation(c, Ext.deckTerrain);
                laid++;
                SoundDefOf.Building_Complete.PlayOneShot(new TargetInfo(c, Map));
            }
            if (laid >= span.Count)
            {
                state = RetractableBridgeState.Extended;
                Messages.Message("FFF.Bridge.Connected".Translate(LabelCap), this, MessageTypeDefOf.PositiveEvent, historical: false);
            }
        }

        private void StepRetract(int now)
        {
            if (laid > 0)
            {
                IntVec3 c = span[laid - 1];
                if (Map.terrainGrid.FoundationAt(c) == Ext.deckTerrain)
                {
                    if (PawnOn(c) != null)
                    {
                        nextStepTick = now + BlockedRetryTicks;
                        return;
                    }
                    MoveItemsOff(c, null);
                    RemoveDeck(c);
                }
                laid--;
            }
            if (laid <= 0)
            {
                Reset();
            }
        }

        private void Reset()
        {
            laid = 0;
            span.Clear();
            state = RetractableBridgeState.Retracted;
        }

        /// <summary>
        /// 立刻收回整段橋；橋上的人與物品拉回橋座旁。
        /// <paramref name="refuge"/> 限定可以退到哪些格子（船體分離時用，讓人退到會留下的那一側）；null = 不限。
        /// </summary>
        public void Collapse(System.Predicate<IntVec3> refuge)
        {
            if (laid > 0 && Map != null)
            {
                HashSet<IntVec3> deck = new HashSet<IntVec3>();
                for (int i = 0; i < laid; i++)
                {
                    if (Map.terrainGrid.FoundationAt(span[i]) == Ext.deckTerrain || RetractableBridgeUtility.IsGap(span[i], Map))
                    {
                        deck.Add(span[i]);
                    }
                }
                System.Predicate<IntVec3> safe = x => !deck.Contains(x) && (refuge == null || refuge(x));
                foreach (Pawn p in new List<Pawn>(Map.mapPawns.AllPawnsSpawned))
                {
                    if (deck.Contains(p.Position))
                    {
                        PullBack(p, safe);
                    }
                    else if (p.pather != null && p.pather.Moving && deck.Contains(p.pather.nextCell))
                    {
                        p.pather.StopDead();
                    }
                }
                foreach (IntVec3 c in deck)
                {
                    MoveItemsOff(c, safe);
                    if (Map.terrainGrid.FoundationAt(c) == Ext.deckTerrain)
                    {
                        RemoveDeck(c);
                    }
                }
            }
            Reset();
        }

        private void RemoveDeck(IntVec3 c)
        {
            Map.zoneManager.ZoneAt(c)?.RemoveCell(c);
            Map.terrainGrid.RemoveFoundation(c, doLeavings: false);
        }

        /// <summary>站在這一格、或正要踏進這一格的人。</summary>
        private Pawn PawnOn(IntVec3 c)
        {
            IReadOnlyList<Pawn> pawns = Map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p.Position == c || (p.pather != null && p.pather.Moving && p.pather.nextCell == c))
                {
                    return p;
                }
            }
            return null;
        }

        private void PullBack(Pawn pawn, System.Predicate<IntVec3> safe)
        {
            Map map = Map;
            System.Predicate<IntVec3> standable = x => safe(x) && x.Standable(map) && !RetractableBridgeUtility.IsGap(x, map);
            IntVec3 cell = standable(Position) ? Position : IntVec3.Invalid;
            if (!cell.IsValid && !CellFinder.TryFindRandomCellNear(Position, map, 4, standable, out cell)
                && !CellFinder.TryFindRandomCellNear(Position, map, 30, standable, out cell)
                && !CellFinderLoose.TryGetRandomCellWith(standable, map, 1000, out cell))
            {
                return;
            }
            pawn.pather?.StopDead();
            pawn.Position = cell;
            pawn.Notify_Teleported();
        }

        private void MoveItemsOff(IntVec3 c, System.Predicate<IntVec3> safe)
        {
            Map map = Map;
            foreach (Thing t in new List<Thing>(c.GetThingList(map)))
            {
                if (t.def.category != ThingCategory.Item || t.Destroyed)
                {
                    continue;
                }
                t.DeSpawn();
                if (!GenPlace.TryPlaceThing(t, Position, map, ThingPlaceMode.Near, null,
                    x => !span.Contains(x) && !RetractableBridgeUtility.IsGap(x, map) && (safe == null || safe(x))))
                {
                    t.Destroy();
                }
            }
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            // 原版逆重船起飛時，底板上的格子馬上會變成虛空，人要退到不會被帶走的地方
            Map map = Map;
            Collapse(GravshipUtility.generatingGravship ? x => map.terrainGrid.FoundationAt(x)?.IsSubstructure != true : null);
            base.DeSpawn(mode);
        }

        // ── 顯示 ─────────────────────────────────────────────────────────────

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo g in base.GetGizmos())
            {
                yield return g;
            }
            if (Faction != Faction.OfPlayer)
            {
                yield break;
            }
            if (state == RetractableBridgeState.Retracted || state == RetractableBridgeState.Retracting)
            {
                Command_Action extend = new Command_Action
                {
                    defaultLabel = "FFF.Bridge.Extend".Translate(),
                    defaultDesc = "FFF.Bridge.ExtendDesc".Translate(Ext.maxReach),
                    icon = TexCommand.Install,
                    action = () => Extend()
                };
                if (!CanExtend(out string reason))
                {
                    extend.Disable(reason);
                }
                yield return extend;
            }
            else
            {
                yield return new Command_Action
                {
                    defaultLabel = "FFF.Bridge.Retract".Translate(),
                    defaultDesc = "FFF.Bridge.RetractDesc".Translate(),
                    icon = TexCommand.ClearPrioritizedWork,
                    action = Retract
                };
            }
            yield return new Command_Toggle
            {
                defaultLabel = "FFF.Bridge.AutoExtend".Translate(),
                defaultDesc = "FFF.Bridge.AutoExtendDesc".Translate(),
                icon = def.uiIcon,
                isActive = () => autoExtend,
                toggleAction = () => autoExtend = !autoExtend
            };
        }

        public override string GetInspectString()
        {
            string s = base.GetInspectString();
            string line = ("FFF.Bridge.State." + state).Translate(laid, span.Count);
            if (state == RetractableBridgeState.Retracting && laid > 0 && PawnOn(span[laid - 1]) is Pawn p)
            {
                line += "\n" + "FFF.Bridge.WaitingFor".Translate(p.LabelShort, p);
            }
            return s.NullOrEmpty() ? line : s + "\n" + line;
        }

        public override void DrawExtraSelectionOverlays()
        {
            base.DrawExtraSelectionOverlays();
            if (state == RetractableBridgeState.Retracted)
            {
                DrawReach(Position, Rotation, Map, Ext.maxReach);
            }
            else
            {
                GenDraw.DrawFieldEdges(span, RetractableBridgeUtility.SpanColor);
            }
        }

        /// <summary>畫出從這裡展開的範圍：接得到時是橋面與對岸那一格，接不到時是黃色的最遠範圍。</summary>
        public static void DrawReach(IntVec3 pos, Rot4 rot, Map map, int maxReach)
        {
            if (RetractableBridgeUtility.TryFindSpan(pos, rot, map, maxReach, tmpSpan, out IntVec3 landing))
            {
                tmpLanding.Clear();
                tmpLanding.Add(landing);
                GenDraw.DrawFieldEdges(tmpSpan, RetractableBridgeUtility.SpanColor);
                GenDraw.DrawFieldEdges(tmpLanding, RetractableBridgeUtility.LandingColor);
            }
            else
            {
                GenDraw.DrawFieldEdges(tmpSpan, UnreachedColor);
            }
        }
    }

    /// <summary>正前方必須是空隙。放置時畫出展開範圍；現在接不到對岸也可以蓋（船可能晚點才來）。</summary>
    public class PlaceWorker_RetractableBridge : PlaceWorker
    {
        public override AcceptanceReport AllowsPlacing(BuildableDef checkingDef, IntVec3 loc, Rot4 rot, Map map, Thing thingToIgnore = null, Thing thing = null)
        {
            IntVec3 front = loc + rot.FacingCell;
            // 前方已鋪橋面：通常是自己展開中（例如重建藍圖），不擋
            if (!front.InBounds(map) || (!RetractableBridgeUtility.IsGap(front, map) && !TemporaryDeck.Is(map.terrainGrid.FoundationAt(front))))
            {
                return "FFF.Bridge.MustFaceGap".Translate();
            }
            return true;
        }

        public override void DrawGhost(ThingDef def, IntVec3 center, Rot4 rot, Color ghostCol, Thing thing = null)
        {
            Map map = Find.CurrentMap;
            RetractableBridgeExtension ext = def.GetModExtension<RetractableBridgeExtension>();
            if (map != null && ext != null && center.InBounds(map))
            {
                Building_RetractableBridge.DrawReach(center, rot, map, ext.maxReach);
            }
        }
    }
}
