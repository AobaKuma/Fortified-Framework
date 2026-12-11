using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>出擊編組的候選機體、閘門與預設計畫（§5.12.3）。</summary>
    public static class SortiePlanning
    {
        /// <summary>本圖停放、可以編組的 UAV：發射架型在地上、儲存彈架或發射架裡；跑道型與垂直起降型停在地圖上。沒有被任務保留、不在其他編組。</summary>
        public static List<Thing> ParkedAirframes(Map map)
        {
            var result = new List<Thing>();
            if (map == null) { return result; }
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver))
            {
                if (Eligible(t)) { result.Add(t); }
            }
            IReadOnlyList<IMissileRack> racks = MapComponent_MissileRacks.For(map)?.Racks;
            if (racks != null)
            {
                for (int i = 0; i < racks.Count; i++)
                {
                    Thing b = racks[i].RackThing;
                    if (b == null || !b.Spawned || b.Faction != Faction.OfPlayer) { continue; }
                    foreach (Thing t in racks[i].HeldThings) { if (Eligible(t) && !result.Contains(t)) { result.Add(t); } }
                }
            }
            foreach (Building_Aerocraft plane in map.listerBuildings.AllBuildingsColonistOfClass<Building_Aerocraft>())
            {
                if (Eligible(plane)) { result.Add(plane); }
            }
            return result;
        }

        private static bool Eligible(Thing t)
        {
            CompAerocraft comp = t.TryGetComp<CompAerocraft>();
            if (comp?.Ext == null || comp.Ext.HardpointCount == 0 || (comp.Ext.kind == AerocraftKind.Launched) == (t is Building_Aerocraft)) { return false; }
            if (comp.State.faction != null && comp.State.faction != Faction.OfPlayer) { return false; }
            if (t.Spawned && t.IsForbidden(Faction.OfPlayer)) { return false; }
            return !StrikeReservation.IsReservedAnywhere(t) && StrikeSorties.For(t) == null;
        }

        /// <summary>機體目前所在的起飛位置：發射架、跑道頭（機頭朝向不管，整備時會轉）或垂直起降位置。</summary>
        public static ThingWithComps CurrentMount(Thing airframe)
        {
            if (airframe is Building_Aerocraft plane)
            {
                if (!plane.Spawned) { return null; }
                if (AerocraftVtol.IsVtol(plane.def)) { return AerocraftVtol.SpotUnder(plane); }
                foreach (Thing t in plane.Position.GetThingList(plane.Map))
                {
                    if (t is Building_AerocraftRunwayHead head && head.ParkedAircraft == plane) { return head; }
                }
                return null;
            }
            if (!(airframe?.ParentHolder is Thing holder)) { return null; }
            ThingWithComps b = holder as ThingWithComps;
            return b is Building_AerocraftLauncher || b?.GetComp<CompAerocraftLaunchMount>() != null ? b : null;
        }

        /// <summary>這個位置能不能當這架的起飛位置（只看種類）。</summary>
        public static bool GateFits(Thing airframe, Thing gate)
        {
            if (gate == null) { return false; }
            if (!(airframe is Building_Aerocraft plane)) { return gate is Building_AerocraftLauncher || gate.TryGetComp<CompAerocraftLaunchMount>() != null; }
            if (AerocraftVtol.IsVtol(plane.def)) { return gate is Building_AerocraftVtolPad || gate is Building_AerocraftRunwayHead || gate is Building_AerocraftHangarPad; }
            return gate is Building_AerocraftRunwayHead;
        }

        /// <summary>
        /// 這架可用的起飛位置：機體已在某個起飛位置上時只有那一個；否則本圖空著、沒有被其他編組佔用的位置——
        /// 發射架型是儲存設定收這種機體的發射架；跑道型是跑道頭、垂直起降型是起降坪與跑道頭（都要推得過去），近的在前。
        /// </summary>
        public static List<ThingWithComps> Gates(Thing airframe, Map map, StrikeSortie self)
        {
            var result = new List<ThingWithComps>();
            ThingWithComps current = CurrentMount(airframe);
            if (current != null) { result.Add(current); return result; }
            HashSet<Thing> taken = new HashSet<Thing>(StrikeSorties.OnMap(map).Where(s => s != self).Select(s => (Thing)s.gate));
            if (airframe is Building_Aerocraft plane)
            {
                CompRelocatable reloc = plane.GetComp<CompRelocatable>();
                if (reloc == null || map == null) { return result; }
                bool vtol = AerocraftVtol.IsVtol(plane.def);
                foreach (Building b in map.listerBuildings.allBuildingsColonist)
                {
                    if (taken.Contains(b) || !(b is Building_AerocraftRunwayHead || (vtol && b is Building_AerocraftVtolPad))) { continue; }
                    if (AerocraftVtol.AircraftOn(b) != null) { continue; }
                    if (!reloc.CanPlaceAt(b.Position, vtol ? plane.Rotation : b.Rotation, map).Accepted) { continue; }
                    result.Add(b);
                }
                result.SortBy(b => (b.Position - plane.Position).LengthHorizontalSquared);
                return result;
            }
            IReadOnlyList<IMissileRack> racks = MapComponent_MissileRacks.For(map)?.Racks;
            if (racks == null) { return result; }
            for (int i = 0; i < racks.Count; i++)
            {
                if (!(racks[i].RackThing is ThingWithComps b) || !b.Spawned || b.Faction != Faction.OfPlayer || taken.Contains(b)) { continue; }
                if (!(b is Building_AerocraftLauncher) && b.GetComp<CompAerocraftLaunchMount>() == null) { continue; }
                if (racks[i].HeldThings.Count > 0) { continue; }
                StorageSettings settings = racks[i].GetStoreSettings();
                if (settings != null && !settings.AllowedToAccept(airframe)) { continue; }
                result.Add(b);
            }
            return result;
        }

        /// <summary>這枚飛彈的大小合不合這個掛點（不看掛點上有沒有東西）。</summary>
        public static bool Fits(CompAerocraft comp, Thing missile, int slot)
        {
            AerocraftHardpointSpec spec = AerocraftHardpoints.SpecFor(comp?.Ext, slot);
            MissileBodyDef body = MissileItemExtension.BodyOf(missile);
            return spec != null && comp.Ext.HardpointsUnlocked && !spec.sizeClasses.NullOrEmpty() && body?.sizeClass != null && body.sizeClass.allowsAirLaunch
                && spec.sizeClasses.Contains(body.sizeClass) && MissileRoleExtension.CanStrike(missile) && MissileItemExtension.ConfigFor(missile) != null;
        }

        /// <summary>本圖可以當預定彈的對地飛彈（沒被保留、沒排進其他編組）。</summary>
        public static List<Thing> FreeRounds(Map map, StrikeMission draft, StrikeSortie self)
        {
            HashSet<Thing> used = new HashSet<Thing>(StrikeSorties.OnMap(map).Concat(draft?.sorties ?? Enumerable.Empty<StrikeSortie>())
                .Where(s => s != self).SelectMany(s => s.PlannedRounds));
            return AerocraftHardpoints.AvailableOnMap(map)
                .Where(m => MissileRoleExtension.CanStrike(m) && !used.Contains(m) && !StrikeReservation.IsReservedAnywhere(m)).ToList();
        }

        /// <summary>計畫裡會用到的最短射程（現掛與預定的對地彈）；沒有時為 0。</summary>
        public static float PlanRange(StrikeSortie s)
        {
            CompAerocraft comp = s.Comp;
            var rounds = new List<Thing>();
            int slots = comp?.Ext?.HardpointCount ?? 0;
            for (int i = 0; i < slots; i++)
            {
                SortieLoad l = s.loads.Find(x => x.slot == i);
                Thing r = l != null ? l.round : AerocraftHardpoints.StoreAt(comp, i);
                if (r != null && MissileRoleExtension.CanStrike(r)) { rounds.Add(r); }
            }
            return rounds.Count == 0 ? 0f : rounds.Min(r => WorldObject_Aerocraft.AirLaunchRange(MissileItemExtension.ConfigFor(r)));
        }

        /// <summary>新編組的預設：目前的閘門（或第一座可用的）；空的飛彈掛點挑一枚相容的對地彈；整備完成即起飛、打完返航。</summary>
        public static StrikeSortie NewSortie(Thing airframe, Map map, StrikeMission draft)
        {
            var s = new StrikeSortie { airframe = (ThingWithComps)airframe };
            s.gate = Gates(airframe, map, s).FirstOrDefault();
            CompAerocraft comp = s.Comp;
            List<Thing> free = FreeRounds(map, draft, s);
            int slots = comp.Ext.HardpointCount;
            for (int i = 0; i < slots; i++)
            {
                if (AerocraftHardpoints.StoreAt(comp, i) != null || AerocraftHardpoints.PodAt(comp, i) != null) { continue; }
                Thing pick = free.FirstOrDefault(m => Fits(comp, m, i));
                if (pick == null) { continue; }
                s.loads.Add(new SortieLoad { slot = i, round = pick });
                free.Remove(pick);
            }
            s.launchTile = StrikeSorties.DefaultLaunchTile(map.Tile, draft.CurrentTargetTile, PlanRange(s));
            return s;
        }
    }

    /// <summary>
    /// 出擊編組視窗：起飛、掛載、任務三段（§5.12.3）。
    /// 照原版對話框：Medium 標題、ListSeparator 分段、底部 160×40 的取消（左）與確定（右）。
    /// </summary>
    public class Dialog_StrikeSortie : Window
    {
        private const float TitleHeight = 44f;
        private const float SeparatorHeight = 25f;
        private const float RowHeight = 28f;
        private const float RowStep = 32f;
        private const float NoteHeight = 26f;
        private const float LabelWidth = 130f;
        private const float ProblemHeight = 48f;
        private static readonly Vector2 ButtonSize = new Vector2(160f, 40f);

        private readonly StrikeMission draft;
        private readonly StrikeSortie sortie;
        private readonly Map map;
        private readonly bool isNew;
        private readonly Action onDone;

        public override Vector2 InitialSize
        {
            get
            {
                int slots = MissileSlots().Count;
                // 起飛 2 列、掛載 n 列、任務 3 列（發射點、打完後、油量）加一行說明。
                float content = TitleHeight + SectionHeight(2) + (slots > 0 ? SectionHeight(slots) : 0f) + SectionHeight(3) + NoteHeight;
                return new Vector2(560f, Mathf.Min(content + ProblemHeight + ButtonSize.y + AerospaceUI.Gap * 2f + Margin * 2f, UI.screenHeight));
            }
        }

        private static float SectionHeight(int rows) => AerospaceUI.Gap + SeparatorHeight + 4f + rows * RowStep;

        public Dialog_StrikeSortie(StrikeMission draft, StrikeSortie sortie, Map map, Action onDone)
        {
            this.draft = draft;
            this.sortie = sortie;
            this.map = map;
            this.onDone = onDone;
            isNew = !draft.sorties.Contains(sortie);
            forcePause = true;
            absorbInputAroundWindow = true;
            doCloseX = true;
            closeOnClickedOutside = false;
        }

        private CompAerocraft Comp => sortie.Comp;

        /// <summary>可以排飛彈的掛點（沒裝砲莢、掛點收飛彈）。</summary>
        private List<int> MissileSlots()
        {
            CompAerocraft comp = Comp;
            return Enumerable.Range(0, comp?.Ext?.HardpointCount ?? 0)
                .Where(i => AerocraftHardpoints.PodAt(comp, i) == null && AerocraftRefit.MissileSlot(comp, i)).ToList();
        }

        public override void DoWindowContents(Rect inRect)
        {
            float width = inRect.width;
            float y = 0f;
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, y, width - 30f, 36f), "FFF.Aerocraft.Plan.Title".Translate(sortie.Label));
            Text.Font = GameFont.Small;
            y += TitleHeight;

            Section(width, ref y, "FFF.Aerocraft.Plan.SectionTakeoff".Translate());
            Row(width, ref y, "FFF.Aerocraft.Plan.Gate".Translate(), sortie.gate?.LabelCap ?? "FFF.Aerocraft.None".Translate().ToString(), OpenGateMenu);
            Row(width, ref y, "FFF.Aerocraft.Plan.Timing".Translate(), TimingText(), OpenTimingMenu);

            List<int> slots = MissileSlots();
            if (slots.Count > 0)
            {
                Section(width, ref y, "FFF.Aerocraft.Plan.SectionLoadout".Translate());
                foreach (int i in slots)
                {
                    int slot = i;
                    Thing round = PlannedRound(slot);
                    if (round != null) { AerospaceUI.FittedIcon(new Rect(LabelWidth - RowHeight - 8f, y, RowHeight, RowHeight), round); }
                    Row(width, ref y, "FFF.Aerocraft.Plan.Slot".Translate(slot + 1), SlotText(slot), () => OpenSlotMenu(slot));
                }
            }

            Section(width, ref y, "FFF.Aerocraft.Plan.SectionMission".Translate());
            DrawLaunchPoint(width, ref y);
            Row(width, ref y, "FFF.Aerocraft.Plan.After".Translate(), ("FFF.Aerocraft.Plan.After." + sortie.afterAction).Translate(), OpenAfterMenu);
            DrawFuel(width, ref y);

            string problem = StrikeSorties.Validate(sortie, map);
            float bottom = inRect.height - ButtonSize.y;
            if (problem != null)
            {
                GUI.color = AerospaceUI.Error;
                Text.Anchor = TextAnchor.LowerLeft;
                Widgets.Label(new Rect(0f, bottom - AerospaceUI.Gap - ProblemHeight, width, ProblemHeight), problem);
                Text.Anchor = TextAnchor.UpperLeft;
                GUI.color = Color.white;
            }
            if (Widgets.ButtonText(new Rect(0f, bottom, ButtonSize.x, ButtonSize.y), (isNew ? "CancelButton" : "FFF.Aerocraft.Plan.Remove").Translate()))
            {
                if (!isNew) { draft.sorties.Remove(sortie); }
                Close();
            }
            if (problem != null) { GUI.color = AerospaceUI.Muted; }
            bool confirmed = Widgets.ButtonText(new Rect(width - ButtonSize.x, bottom, ButtonSize.x, ButtonSize.y), "FFF.Aerocraft.Plan.Confirm".Translate(), active: problem == null);
            GUI.color = Color.white;
            if (confirmed && problem == null)
            {
                Confirm();
            }
        }

        private void DrawLaunchPoint(float width, ref float y)
        {
            PlanetTile home = map.Tile;
            string point = sortie.launchTile == home ? "FFF.Aerocraft.Plan.PointHome".Translate()
                : "FFF.Aerocraft.Plan.PointAway".Translate(MissileWorldUtility.RangeDistance(home, sortie.launchTile).ToString("0.#"));
            Row(width, ref y, "FFF.Aerocraft.Plan.LaunchPoint".Translate(), point, PickLaunchPoint);

            float distance = MissileWorldUtility.RangeDistance(sortie.launchTile, draft.CurrentTargetTile);
            float range = SortiePlanning.PlanRange(sortie);
            bool tooFar = range > 0f && distance > range;
            string note = range <= 0f ? "FFF.Aerocraft.Plan.PointNoMissile".Translate(distance.ToString("0.#"))
                : (tooFar ? "FFF.Aerocraft.Plan.PointTooFar" : "FFF.Aerocraft.Plan.PointInfo").Translate(distance.ToString("0.#"), range.ToString("0.#"));
            GUI.color = tooFar || range <= 0f ? AerospaceUI.Warning : AerospaceUI.Muted;
            Widgets.Label(new Rect(LabelWidth, y - 2f, width - LabelWidth, 24f), note);
            GUI.color = Color.white;
            y += NoteHeight;
        }

        private void DrawFuel(float width, ref float y)
        {
            CompAerocraft comp = Comp;
            float needed = StrikeSorties.FuelNeeded(comp?.Ext, map.Tile, sortie.launchTile);
            float capacity = comp?.Tank.Capacity ?? 0f;
            float fuel = comp?.Tank.Fuel ?? 0f;
            RowLabel(y, "FFF.Aerocraft.FuelLabel".Translate());
            AerospaceUI.Bar(new Rect(LabelWidth, y, width - LabelWidth, RowHeight), capacity > 0f ? needed / capacity : 1f,
                needed > capacity ? AerocraftTex.DangerBar : AerocraftTex.FuelBar,
                "FFF.Aerocraft.Plan.Fuel".Translate(needed.ToString("0"), capacity.ToString("0"), fuel.ToString("0")));
            y += RowStep;
        }

        private void Confirm()
        {
            if (isNew) { draft.sorties.Add(sortie); }
            Close();
        }

        /// <summary>Enter 等同「確定」；計畫有問題時不動作。</summary>
        public override void OnAcceptKeyPressed()
        {
            Event.current.Use();
            if (StrikeSorties.Validate(sortie, map) == null) { Confirm(); }
        }

        public override void PostClose()
        {
            base.PostClose();
            onDone?.Invoke();
        }

        private static void Section(float width, ref float y, string label)
        {
            y += AerospaceUI.Gap;
            Widgets.ListSeparator(ref y, width, label);
            y += 4f;
        }

        private static void RowLabel(float y, string label)
        {
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(0f, y, LabelWidth, RowHeight), label);
            Text.Anchor = TextAnchor.UpperLeft;
        }

        private static void Row(float width, ref float y, string label, string value, Action onClick)
        {
            RowLabel(y, label);
            Rect button = new Rect(LabelWidth, y, width - LabelWidth, RowHeight);
            if (Widgets.ButtonText(button, value.Truncate(button.width - 16f))) { onClick(); }
            y += RowStep;
        }

        private void OpenGateMenu()
        {
            List<FloatMenuOption> opts = SortiePlanning.Gates(sortie.airframe, map, sortie)
                .Select(g => new FloatMenuOption(g.LabelCap + " (" + g.Position + ")", () => sortie.gate = g, g.def)).ToList();
            if (opts.Count == 0) { opts.Add(new FloatMenuOption("FFF.Aerocraft.Plan.NoGate".Translate(), null)); }
            Find.WindowStack.Add(new FloatMenu(opts));
        }

        private void OpenTimingMenu()
        {
            var opts = new List<FloatMenuOption>
            {
                new FloatMenuOption("FFF.Aerocraft.Plan.Timing.WhenReady".Translate(), () => sortie.timing = SortieLaunchTiming.WhenReady),
                new FloatMenuOption("FFF.Aerocraft.Plan.Timing.Manual".Translate(), () => sortie.timing = SortieLaunchTiming.Manual),
            };
            for (int w = 0; w < Mathf.Max(1, draft.waves.Count); w++)
            {
                int wave = w;
                opts.Add(new FloatMenuOption("FFF.Aerocraft.Plan.Timing.AfterWave".Translate(wave + 1), () => { sortie.timing = SortieLaunchTiming.AfterWave; sortie.afterWave = wave; }));
            }
            Find.WindowStack.Add(new FloatMenu(opts));
        }

        private void OpenAfterMenu()
        {
            Find.WindowStack.Add(new FloatMenu(Enum.GetValues(typeof(SortieAfterAction)).Cast<SortieAfterAction>()
                .Select(a => new FloatMenuOption(("FFF.Aerocraft.Plan.After." + a).Translate(), () => sortie.afterAction = a)).ToList()));
        }

        /// <summary>這個掛點出擊時會掛的飛彈：計畫指定的，沒指定時是現掛的。</summary>
        private Thing PlannedRound(int slot)
            => sortie.loads.Find(x => x.slot == slot) is SortieLoad l ? l.round : AerocraftHardpoints.StoreAt(Comp, slot);

        private string SlotText(int slot)
        {
            SortieLoad l = sortie.loads.Find(x => x.slot == slot);
            if (l == null)
            {
                Thing current = AerocraftHardpoints.StoreAt(Comp, slot);
                return current != null ? "FFF.Aerocraft.Plan.Keep".Translate(current.LabelShort).ToString() : "FFF.Aerocraft.Plan.KeepEmpty".Translate().ToString();
            }
            return l.round == null ? "FFF.Aerocraft.Plan.Empty".Translate().ToString() : AerocraftHardpoints.GroupLabel(l.round);
        }

        private void OpenSlotMenu(int slot)
        {
            CompAerocraft comp = Comp;
            var opts = new List<FloatMenuOption>
            {
                new FloatMenuOption(AerocraftHardpoints.StoreAt(comp, slot) is Thing cur ? "FFF.Aerocraft.Plan.Keep".Translate(cur.LabelShort) : "FFF.Aerocraft.Plan.KeepEmpty".Translate(),
                    () => sortie.loads.RemoveAll(x => x.slot == slot)),
                new FloatMenuOption("FFF.Aerocraft.Plan.Empty".Translate(), () => SetLoad(slot, null)),
            };
            IntVec3 near = sortie.gate?.Position ?? sortie.airframe.PositionHeld;
            List<Thing> free = SortiePlanning.FreeRounds(map, draft, sortie).Where(m => !sortie.Plans(m) && SortiePlanning.Fits(comp, m, slot)).ToList();
            foreach (IGrouping<string, Thing> g in free.GroupBy(AerocraftHardpoints.GroupKey))
            {
                Thing nearest = g.OrderBy(m => (m.PositionHeld - near).LengthHorizontalSquared).First();
                opts.Add(new FloatMenuOption(AerocraftHardpoints.GroupLabel(nearest) + " ×" + g.Count(), () => SetLoad(slot, nearest), nearest.def));
            }
            Find.WindowStack.Add(new FloatMenu(opts));
        }

        private void SetLoad(int slot, Thing round)
        {
            sortie.loads.RemoveAll(x => x.slot == slot);
            sortie.loads.Add(new SortieLoad { slot = slot, round = round });
        }

        private string TimingText() => sortie.timing switch
        {
            SortieLaunchTiming.AfterWave => "FFF.Aerocraft.Plan.Timing.AfterWave".Translate(sortie.afterWave + 1).ToString(),
            SortieLaunchTiming.Manual => "FFF.Aerocraft.Plan.Timing.Manual".Translate().ToString(),
            _ => "FFF.Aerocraft.Plan.Timing.WhenReady".Translate().ToString(),
        };

        /// <summary>發射點選單：母基地上空，或母基地到目標大圓上、目標落在射程的某個比例處。</summary>
        private void PickLaunchPoint()
        {
            PlanetTile home = map.Tile;
            PlanetTile target = draft.CurrentTargetTile;
            float range = SortiePlanning.PlanRange(sortie);
            var opts = new List<FloatMenuOption>
            {
                new FloatMenuOption("FFF.Aerocraft.Plan.PointHome".Translate(), () => sortie.launchTile = home),
            };
            foreach (float f in new[] { StrikeSorties.StandoffFactor, 0.7f, 0.5f })
            {
                float factor = f;
                PlanetTile tile = StrikeSorties.DefaultLaunchTile(home, target, range * factor / StrikeSorties.StandoffFactor);
                opts.Add(new FloatMenuOption("FFF.Aerocraft.Plan.PointStandoff".Translate(factor.ToStringPercent(),
                    MissileWorldUtility.RangeDistance(home, tile).ToString("0.#")), () => sortie.launchTile = tile));
            }
            Find.WindowStack.Add(new FloatMenu(opts));
        }
    }
}
