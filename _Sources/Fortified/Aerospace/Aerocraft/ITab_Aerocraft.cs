using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 機體資料與整補指定（發射架、飛機建築與機體物品都顯示）：每個掛點的目前掛載與「指定」，指定改了殖民者就照著卸下、掛彈、裝砲莢。
    /// 版面照原版檢視頁（<see cref="ITab_Pawn_Gear"/>）：10 px 邊距、ListSeparator 分段、28 px 圖示列、滑鼠反白。
    /// 排列：油量與磨損 → 掛點（唯一能操作的部分）→ 飛行資料。
    /// </summary>
    public class ITab_Aerocraft : ITab
    {
        private const float Width = 440f;
        private const float MaxHeight = 480f;
        private const float Padding = 10f;
        /// <summary>頂端留給關閉鈕的高度（同原版檢視頁）。</summary>
        private const float TopPadding = 20f;
        private const float SlotRowHeight = 32f;
        private const float OrderButtonWidth = 170f;
        private const float StatRowHeight = 24f;
        private const float BarLabelX = 32f;
        private const float BarX = 112f;

        private Vector2 scroll;
        private float contentHeight = 360f;

        public ITab_Aerocraft()
        {
            size = new Vector2(Width, MaxHeight);
            labelKey = "FFF.Aerocraft.Tab";
        }

        private Thing Target => SelThing;

        private CompAerocraft Comp => SelThing?.TryGetComp<CompAerocraft>() ?? AerocraftRefit.CompOf(SelThing);

        public override bool IsVisible => Comp != null;

        protected override void UpdateSize()
        {
            base.UpdateSize();
            size = new Vector2(Width, Mathf.Min(contentHeight + TopPadding + Padding * 2f, MaxHeight));
        }

        protected override void FillTab()
        {
            CompAerocraft comp = Comp;
            if (comp == null) { return; }
            Rect outer = new Rect(0f, TopPadding, size.x, size.y - TopPadding).ContractedBy(Padding);
            bool scrolls = contentHeight > outer.height + 0.5f;
            Rect view = new Rect(0f, 0f, outer.width - (scrolls ? AerospaceUI.ScrollbarWidth : 0f), contentHeight);
            Text.Font = GameFont.Small;
            Widgets.BeginScrollView(outer, ref scroll, view);
            float y = 0f;
            DrawHeader(comp, view.width, ref y);
            DrawStatus(comp, view.width, ref y);
            DrawHardpoints(comp, view.width, ref y);
            DrawFlightData(comp, view.width, ref y);
            if (Event.current.type == EventType.Layout) { contentHeight = y; }
            Widgets.EndScrollView();
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
        }

        private static void DrawHeader(CompAerocraft comp, float width, ref float y)
        {
            const float icon = 44f;
            AerospaceUI.FittedIcon(new Rect(0f, y, icon, icon), comp.parent);
            Rect text = new Rect(icon + 10f, y, width - icon - 40f, 22f);
            Widgets.Label(text, comp.AerocraftName.Truncate(text.width));
            if (comp.Ext != null)
            {
                GUI.color = AerospaceUI.Muted;
                Widgets.Label(new Rect(text.x, y + 22f, text.width, 22f), ("FFF.Aerocraft.Kind." + comp.Ext.kind).Translate());
                GUI.color = Color.white;
            }
            Widgets.InfoCardButton(width - 24f, y, comp.parent);
            y += icon + AerospaceUI.Gap;
        }

        private static void DrawStatus(CompAerocraft comp, float width, ref float y)
        {
            AerocraftExtension ext = comp.Ext;
            AerocraftState s = comp.State;
            IAerocraftFuelTank tank = comp.Tank;
            Rect bar = BarRow(width, ref y, AerocraftTex.SupplyFuel, "FFF.Aerocraft.FuelLabel".Translate(), tank.Capacity > 0f ? tank.Fuel / tank.Capacity : 0f,
                AerocraftTex.FuelBar, tank.Fuel.ToString("0.#") + " / " + tank.Capacity.ToString("0.#"));
            if (ext != null && ext.fuelReserveFactor > 0f)
            {
                // 返航保留量的刻度。
                GUI.color = AerospaceUI.Warning;
                Widgets.DrawLineVertical(bar.x + bar.width * ext.fuelReserveFactor, bar.y, bar.height);
                GUI.color = Color.white;
                TooltipHandler.TipRegion(bar, "FFF.Aerocraft.FuelTip".Translate(ext.fuelReserveFactor.ToStringPercent()));
            }

            float fault = AerocraftTuningDef.Current.WearFaultChance(s.wear);
            BarRow(width, ref y, AerocraftTex.SupplyRepair, "FFF.Aerocraft.Wear".Translate(), s.wear,
                fault > 0f ? AerocraftTex.DangerBar : AerocraftTex.WearBar, s.wear.ToStringPercent());
            if (fault > 0f) { NoteRow(width, ref y, "FFF.Aerocraft.Refit.FaultChance".Translate(fault.ToStringPercent()), AerospaceUI.Error); }
            if (s.overhaulRequested) { NoteRow(width, ref y, "FFF.Aerocraft.Refit.OverhaulPending".Translate(), AerospaceUI.Warning); }
        }

        /// <summary>圖示＋名稱＋原版樣式的量條。回傳量條的內框。</summary>
        private static Rect BarRow(float width, ref float y, Texture2D icon, string label, float percent, Texture2D fill, string value)
        {
            const float height = 26f;
            GUI.DrawTexture(new Rect(0f, y + 1f, 24f, 24f), icon, ScaleMode.ScaleToFit);
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(BarLabelX, y, BarX - BarLabelX, height), label);
            Text.Anchor = TextAnchor.UpperLeft;
            Rect inner = AerospaceUI.Bar(new Rect(BarX, y, width - BarX, height), percent, fill, value);
            y += height + 4f;
            return inner;
        }

        private static void NoteRow(float width, ref float y, string text, Color color)
        {
            float h = Text.CalcHeight(text, width - BarX);
            GUI.color = color;
            Widgets.Label(new Rect(BarX, y, width - BarX, h), text);
            GUI.color = Color.white;
            y += h;
        }

        private void DrawHardpoints(CompAerocraft comp, float width, ref float y)
        {
            AerocraftExtension ext = comp.Ext;
            int slots = ext?.HardpointCount ?? 0;
            if (slots == 0) { return; }
            y += AerospaceUI.Gap;
            float top = y;
            Widgets.ListSeparator(ref y, width, "FFF.Aerocraft.Hardpoints".Translate(comp.State.hardpoints.Count(h => !h.Empty), slots));
            GUI.color = AerospaceUI.Muted;
            Widgets.Label(new Rect(width - OrderButtonWidth, top + 3f, OrderButtonWidth, 22f), "FFF.Aerocraft.Refit.OrderHeader".Translate());
            GUI.color = Color.white;

            bool editable = Target != null && Target.Spawned && Target.Faction == Faction.OfPlayer;
            if (editable) { DrawLoadoutRow(comp, new Rect(0f, y, width, LoadoutButtonHeight), ref y); }
            for (int i = 0; i < slots; i++)
            {
                DrawSlot(comp, i, new Rect(0f, y, width, SlotRowHeight), editable);
                y += SlotRowHeight;
            }

            if (!ext.HardpointsUnlocked)
            {
                string locked = "FFF.Aerocraft.Arm.NeedsResearch".Translate(ext.hardpointResearch.LabelCap);
                float h = Text.CalcHeight(locked, width);
                GUI.color = AerospaceUI.Warning;
                Widgets.Label(new Rect(0f, y, width, h), locked);
                GUI.color = Color.white;
                y += h;
            }
        }

        // ---------------- 掛載組合（預設組合＋Config/FFF_AerocraftLoadouts） ----------------

        private const float LoadoutButtonHeight = 24f;
        private const float LoadoutButtonWidth = 110f;

        private void DrawLoadoutRow(CompAerocraft comp, Rect row, ref float y)
        {
            Rect load = new Rect(row.xMax - LoadoutButtonWidth, row.y, LoadoutButtonWidth, LoadoutButtonHeight);
            Rect save = new Rect(load.x - AerospaceUI.Gap / 2f - LoadoutButtonWidth, row.y, LoadoutButtonWidth, LoadoutButtonHeight);
            if (Widgets.ButtonText(save, "FFF.Aerocraft.Loadout.Save".Translate())) { SaveLoadout(comp); }
            TooltipHandler.TipRegion(save, "FFF.Aerocraft.Loadout.SaveTip".Translate());
            if (Widgets.ButtonText(load, "FFF.Aerocraft.Loadout.Load".Translate())) { OpenLoadoutMenu(comp); }
            TooltipHandler.TipRegion(load, "FFF.Aerocraft.Loadout.LoadTip".Translate());
            y += LoadoutButtonHeight + 4f;
        }

        private static void SaveLoadout(CompAerocraft comp)
        {
            Find.WindowStack.Add(new Dialog_NameMissileDesign(string.Empty, name =>
            {
                AerocraftLoadoutBlueprint bp = AerocraftLoadoutBlueprint.From(comp, name);
                void DoSave()
                {
                    if (AerocraftLoadoutDatabase.Save(bp, out string error))
                    {
                        Messages.Message("FFF.Aerocraft.Loadout.Saved".Translate(bp.name), MessageTypeDefOf.TaskCompletion, historical: false);
                    }
                    else
                    {
                        Messages.Message("FFF.Aerocraft.Loadout.SaveFailed".Translate(error), MessageTypeDefOf.RejectInput, historical: false);
                    }
                }
                if (AerocraftLoadoutDatabase.Find(comp.parent.def, name) != null)
                {
                    Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("FFF.Aerocraft.Loadout.Overwrite".Translate(name), DoSave, destructive: true));
                }
                else
                {
                    DoSave();
                }
            }));
        }

        private void OpenLoadoutMenu(CompAerocraft comp)
        {
            ThingDef airframe = comp.parent.def;
            var options = new List<FloatMenuOption>();
            foreach (AerocraftLoadout l in comp.Ext?.loadouts ?? new List<AerocraftLoadout>())
            {
                if (l == null) { continue; }
                AerocraftLoadout pick = l;
                options.Add(new FloatMenuOption("FFF.Aerocraft.Loadout.Default".Translate(l.label.CapitalizeFirst()), () => ChooseTargets(comp, pick.label.CapitalizeFirst(), pick.slots)));
            }
            List<AerocraftLoadoutBlueprint> saved = AerocraftLoadoutDatabase.For(airframe).ToList();
            foreach (AerocraftLoadoutBlueprint bp in saved)
            {
                AerocraftLoadoutBlueprint pick = bp;
                options.Add(new FloatMenuOption(bp.name, () => ChooseTargets(comp, pick.name, pick.ToSlots())));
            }
            if (options.Count == 0)
            {
                options.Add(new FloatMenuOption("FFF.Aerocraft.Loadout.None".Translate(), null));
            }
            if (saved.Count > 0)
            {
                options.Add(new FloatMenuOption("FFF.Aerocraft.Loadout.Delete".Translate(), () => OpenDeleteMenu(saved)));
            }
            Find.WindowStack.Add(new FloatMenu(options));
        }

        private static void OpenDeleteMenu(List<AerocraftLoadoutBlueprint> saved)
        {
            var options = new List<FloatMenuOption>();
            foreach (AerocraftLoadoutBlueprint bp in saved)
            {
                AerocraftLoadoutBlueprint pick = bp;
                options.Add(new FloatMenuOption(bp.name, () => Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                    "FFF.Aerocraft.Loadout.DeleteConfirm".Translate(pick.name), () => AerocraftLoadoutDatabase.Delete(pick), destructive: true))));
            }
            Find.WindowStack.Add(new FloatMenu(options));
        }

        /// <summary>套用到這架，或本圖所有同型的玩家飛機。</summary>
        private void ChooseTargets(CompAerocraft comp, string name, List<AerocraftLoadoutSlot> slots)
        {
            List<CompAerocraft> sameType = SameTypeOnMap(comp);
            if (sameType.Count <= 1)
            {
                ApplyLoadout(new List<CompAerocraft> { comp }, name, slots);
                return;
            }
            Find.WindowStack.Add(new FloatMenu(new List<FloatMenuOption>
            {
                new FloatMenuOption("FFF.Aerocraft.Loadout.ApplyThis".Translate(), () => ApplyLoadout(new List<CompAerocraft> { comp }, name, slots)),
                new FloatMenuOption("FFF.Aerocraft.Loadout.ApplyAll".Translate(sameType.Count), () => ApplyLoadout(sameType, name, slots)),
            }));
        }

        private static void ApplyLoadout(List<CompAerocraft> comps, string name, List<AerocraftLoadoutSlot> slots)
        {
            int skipped = 0;
            foreach (CompAerocraft c in comps)
            {
                AerocraftLoadouts.Apply(c, slots, out int s);
                skipped = Math.Max(skipped, s);
            }
            string target = comps.Count == 1 ? comps[0].AerocraftName : "FFF.Aerocraft.Loadout.AllCount".Translate(comps.Count).ToString();
            if (skipped > 0)
            {
                Messages.Message("FFF.Aerocraft.Loadout.AppliedPartial".Translate(name, target, skipped), MessageTypeDefOf.CautionInput, historical: false);
            }
            else
            {
                Messages.Message("FFF.Aerocraft.Loadout.Applied".Translate(name, target), MessageTypeDefOf.SilentInput, historical: false);
            }
        }

        /// <summary>本圖玩家的同型飛機（停放的、地上的、發射架上的）。</summary>
        private List<CompAerocraft> SameTypeOnMap(CompAerocraft comp)
        {
            var list = new List<CompAerocraft> { comp };
            Map map = Target?.MapHeld;
            if (map == null) { return list; }
            foreach (Thing t in map.listerThings.AllThings)
            {
                if (t.Faction != Faction.OfPlayer && t.def.category == ThingCategory.Building) { continue; }
                CompAerocraft c = t.TryGetComp<CompAerocraft>() ?? AerocraftRefit.CompOf(t);
                if (c == null || c == comp || c.parent.def != comp.parent.def || list.Contains(c)) { continue; }
                if (c.State.faction != null && c.State.faction != Faction.OfPlayer) { continue; }
                list.Add(c);
            }
            return list;
        }

        private void DrawSlot(CompAerocraft comp, int slot, Rect row, bool editable)
        {
            Widgets.DrawHighlightIfMouseover(row);
            AerocraftHardpoint pod = AerocraftHardpoints.PodAt(comp, slot);
            Thing store = AerocraftHardpoints.StoreAt(comp, slot);
            bool empty = pod == null && store == null;

            Text.Anchor = TextAnchor.MiddleLeft;
            GUI.color = AerospaceUI.Muted;
            Widgets.Label(new Rect(row.x + 4f, row.y, 18f, row.height), (slot + 1).ToString());
            GUI.color = Color.white;

            Rect icon = new Rect(row.x + 22f, row.y + 2f, 28f, 28f);
            if (store != null) { AerospaceUI.FittedIcon(icon, store); }
            else if (pod?.pod.itemDef != null) { Widgets.ThingIcon(icon, pod.pod.itemDef, scale: 1f / Mathf.Max(1f, GenUI.IconDrawScale(pod.pod.itemDef))); }

            Rect label = new Rect(icon.xMax + 6f, row.y, row.width - OrderButtonWidth - icon.xMax - 12f, row.height);
            string content = pod != null ? pod.pod.LabelCap.ToString() + " (" + AerocraftHardpoints.PodStatus(pod) + ")"
                : store != null ? store.LabelCap : "FFF.Aerocraft.Empty".Translate().ToString();
            bool mismatch = AerocraftRefit.Mismatched(comp, slot);
            if (mismatch) { content = "FFF.Aerocraft.Refit.Unloading".Translate(content); }
            GUI.color = mismatch ? AerospaceUI.Warning : empty ? AerospaceUI.Muted : Color.white;
            Widgets.Label(label, content.Truncate(label.width));
            GUI.color = Color.white;
            if (!empty) { TooltipHandler.TipRegion(label, content); }

            Rect button = new Rect(row.xMax - OrderButtonWidth, row.y + 2f, OrderButtonWidth, row.height - 4f);
            string order = (AerocraftRefit.OrderFor(Target, comp, slot) ?? new AerocraftSlotOrder()).Label;
            string shown = order.Truncate(button.width - 12f);
            TooltipHandler.TipRegion(button, order + "\n\n" + "FFF.Aerocraft.Refit.OrderTip".Translate());
            if (!editable)
            {
                GUI.color = AerospaceUI.Muted;
                Widgets.Label(button, shown);
                GUI.color = Color.white;
            }
            Text.Anchor = TextAnchor.UpperLeft;
            if (editable && Widgets.ButtonText(button, shown)) { OpenOrderMenu(comp, slot); }
        }

        private static void DrawFlightData(CompAerocraft comp, float width, ref float y)
        {
            AerocraftExtension ext = comp.Ext;
            AerocraftState s = comp.State;
            y += AerospaceUI.Gap;
            Widgets.ListSeparator(ref y, width, "FFF.Aerocraft.FlightData".Translate());
            if (ext != null)
            {
                if (ext.fuelPerTile > 0f)
                {
                    float usable = Mathf.Max(0f, comp.Tank.Fuel - comp.Tank.Capacity * ext.fuelReserveFactor);
                    StatRow(width, ref y, "FFF.Aerocraft.Range".Translate(), "FFF.Aerocraft.RangeValue".Translate((usable / ext.fuelPerTile).ToString("0.#")), "FFF.Aerocraft.RangeTip".Translate());
                }
                StatRow(width, ref y, "FFF.Aerocraft.Speed".Translate(), "FFF.Aerocraft.SpeedValue".Translate((GenDate.TicksPerDay / ext.worldTicksPerTile).ToString("0")));
                StatRow(width, ref y, "FFF.Aerocraft.Altitude".Translate(), "FFF.Aerocraft.AltitudeValue".Translate(ext.altitude.ToString("0")));
            }
            StatRow(width, ref y, "FFF.Aerocraft.Home".Translate(), s.home?.LabelCap ?? "FFF.Aerocraft.None".Translate().ToString());
            StatRow(width, ref y, "FFF.Aerocraft.Sorties".Translate(), s.sorties.ToString());
        }

        private static void StatRow(float width, ref float y, string label, string value, string tip = null)
        {
            Rect row = new Rect(0f, y, width, StatRowHeight);
            Widgets.DrawHighlightIfMouseover(row);
            float half = width / 2f;
            Text.Anchor = TextAnchor.MiddleLeft;
            GUI.color = AerospaceUI.Muted;
            Widgets.Label(new Rect(4f, y, half - 4f, StatRowHeight), label);
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.MiddleRight;
            Widgets.Label(new Rect(half, y, half - 4f, StatRowHeight), value.Truncate(half - 4f));
            Text.Anchor = TextAnchor.UpperLeft;
            if (tip != null) { TooltipHandler.TipRegion(row, tip); }
            y += StatRowHeight;
        }

        private void OpenOrderMenu(CompAerocraft comp, int slot)
        {
            AerocraftHardpointSpec spec = AerocraftHardpoints.SpecFor(comp.Ext, slot);
            if (spec == null) { return; }
            List<FloatMenuOption> options = new List<FloatMenuOption>
            {
                new FloatMenuOption(new AerocraftSlotOrder().Label, () => comp.State.SetOrder(slot, AerocraftSlotOrderKind.Keep)),
                new FloatMenuOption("FFF.Aerocraft.Refit.OrderEmpty".Translate(), () => comp.State.SetOrder(slot, AerocraftSlotOrderKind.Empty)),
            };
            if (spec.AcceptsMissiles)
            {
                bool unlocked = comp.Ext.HardpointsUnlocked;
                string locked = unlocked ? "" : " (" + "FFF.Aerocraft.Arm.NeedsResearch".Translate(comp.Ext.hardpointResearch.LabelCap) + ")";
                Action any = () => comp.State.SetOrder(slot, AerocraftSlotOrderKind.AnyStrike);
                options.Add(new FloatMenuOption("FFF.Aerocraft.Arm.Any".Translate() + locked, unlocked ? any : null));
                foreach (IGrouping<string, Thing> g in AerocraftHardpoints.AvailableOnMap(Target.MapHeld).GroupBy(AerocraftHardpoints.GroupKey))
                {
                    Thing sample = g.First();
                    MissileBodyDef body = MissileItemExtension.BodyOf(sample);
                    if (!spec.Accepts(body)) { continue; }
                    string key = g.Key;
                    string label = AerocraftHardpoints.GroupLabel(sample);
                    Action pick = () => comp.State.SetOrder(slot, AerocraftSlotOrderKind.Missile, key, label);
                    options.Add(new FloatMenuOption(label + " ×" + g.Count() + locked, unlocked ? pick : null, sample.def));
                }
            }
            if (spec.acceptsPods)
            {
                foreach (AerocraftWeaponPodDef pod in comp.Ext.podOptions)
                {
                    AerocraftWeaponPodDef p = pod;
                    Action pick = () => comp.State.SetOrder(slot, AerocraftSlotOrderKind.Pod, pod: p);
                    options.Add(p.itemDef == null ? new FloatMenuOption(p.LabelCap, pick)
                        : new FloatMenuOption(p.LabelCap + " (" + "FFF.Aerocraft.Refit.PodNeedsItem".Translate(p.itemDef.label) + ")", pick, p.itemDef));
                }
            }
            Find.WindowStack.Add(new FloatMenu(options));
        }
    }
}
