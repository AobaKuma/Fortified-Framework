using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>右側提示「防空系統：3/6」，點擊開啟 <see cref="Dialog_AirDefenseGuide"/>。</summary>
    [FFF_Feature(FFF_AerospaceFeatures.Missiles)]
    public class Alert_AirDefenseGuide : Alert
    {
        public Alert_AirDefenseGuide() { defaultPriority = AlertPriority.Medium; }

        private static bool Showing
        {
            get
            {
                Map map = Find.CurrentMap;
                GameComponent_AirDefenseGuide guide = GameComponent_AirDefenseGuide.Current;
                return map != null && map.IsPlayerHome && guide != null && !guide.Completed && !guide.hidden
                    && FFF_AerospaceMod.Settings.airDefenseGuide && AirDefenseGuideDef.Active != null;
            }
        }

        public override AlertReport GetReport() => Showing ? AlertReport.Active : AlertReport.Inactive;

        public override string GetLabel()
        {
            if (Find.CurrentMap == null) { return base.GetLabel(); }
            AirDefenseReadiness state = AirDefenseReadiness.For(Find.CurrentMap);
            return "FFF.BVR.Guide.Alert".Translate(state.DoneCount, state.steps.Count);
        }

        public override TaggedString GetExplanation()
        {
            AirDefenseReadiness state = AirDefenseReadiness.For(Find.CurrentMap);
            return string.Join("\n", state.steps.Select(s => (s.done ? "  ✓ " : "  – ") + s.Label + (s.done ? "" : "：" + s.detail)))
                + "\n\n" + "FFF.BVR.Guide.AlertHint".Translate();
        }

        protected override void OnClick() => Dialog_AirDefenseGuide.Open(Find.CurrentMap);
    }

    /// <summary>防空進度面板：六個步驟各自的現況、缺什麼、下一步按鈕，以及建議的第一套配置。不暫停遊戲、不擋地圖操作。</summary>
    public class Dialog_AirDefenseGuide : Window
    {
        private readonly Map map;
        private Vector2 scroll;
        private float viewHeight = 600f;

        public Dialog_AirDefenseGuide(Map map)
        {
            this.map = map;
            doCloseX = true;
            draggable = true;
            resizeable = true;
            preventCameraMotion = false;
            closeOnAccept = false;
        }

        public override Vector2 InitialSize => new Vector2(640f, Mathf.Min(720f, UI.screenHeight - 80f));

        public static void Open(Map map)
        {
            if (map == null || AirDefenseGuideDef.Active == null || map.GetComponent<MapComponent_AirDefense>() == null) { return; }
            Find.WindowStack.TryRemove(typeof(Dialog_AirDefenseGuide), false);
            Find.WindowStack.Add(new Dialog_AirDefenseGuide(map));
        }

        public override void DoWindowContents(Rect inRect)
        {
            AirDefenseGuideDef guide = AirDefenseGuideDef.Active;
            if (guide == null || !Find.Maps.Contains(map)) { Close(false); return; }
            AirDefenseReadiness state = AirDefenseReadiness.For(map);

            Text.Font = GameFont.Medium;
            Rect title = new Rect(inRect.x, inRect.y, inRect.width - 30f, 34f);
            Widgets.Label(title, "FFF.BVR.Guide.Title".Translate(state.DoneCount, state.steps.Count));
            Text.Font = GameFont.Small;

            GameComponent_AirDefenseGuide saved = GameComponent_AirDefenseGuide.Current;
            Rect footer = new Rect(inRect.x, inRect.yMax - AerospaceUI.ButtonHeight, inRect.width, AerospaceUI.ButtonHeight);
            if (!saved.Completed)
            {
                string hide = "FFF.BVR.Guide.Hide".Translate();
                Widgets.CheckboxLabeled(new Rect(footer.x, footer.y + 4f, Mathf.Min(footer.width, Text.CalcSize(hide).x + 40f), 26f), hide, ref saved.hidden);
            }

            Rect outer = new Rect(inRect.x, title.yMax + AerospaceUI.Gap, inRect.width, footer.y - title.yMax - AerospaceUI.Gap * 2f);
            Rect view = new Rect(0f, 0f, outer.width - AerospaceUI.ScrollbarWidth, viewHeight);
            Widgets.BeginScrollView(outer, ref scroll, view);
            float y = Paragraph(view.width, 0f, "FFF.BVR.Guide.Intro".Translate(), AerospaceUI.Muted) + AerospaceUI.Gap;
            for (int i = 0; i < state.steps.Count; i++) { y = StepRow(view.width, y, i + 1, state.steps[i]); }
            y = Kit(view.width, y + AerospaceUI.Gap, guide);
            viewHeight = y + AerospaceUI.Gap;
            Widgets.EndScrollView();
        }

        private static float Paragraph(float width, float y, string text, Color color, float x = 0f)
        {
            float height = Text.CalcHeight(text, width - x);
            GUI.color = color;
            Widgets.Label(new Rect(x, y, width - x, height), text);
            GUI.color = Color.white;
            return y + height;
        }

        private float StepRow(float width, float y, int number, AirDefenseStepState step)
        {
            const float icon = 24f;
            const float buttonWidth = 170f;
            float left = icon + AerospaceUI.Gap * 2f;
            float textWidth = width - AerospaceUI.Gap - (step.action != null ? buttonWidth + AerospaceUI.Gap : 0f);
            float height = AerospaceUI.Gap * 2f + Text.LineHeight + Text.CalcHeight(step.detail, textWidth - left)
                + Text.CalcHeight(step.Description, textWidth - left) + 4f;
            Rect row = new Rect(0f, y, width, height);
            Widgets.DrawBoxSolid(row, step.done ? new Color(0.2f, 0.35f, 0.2f, 0.25f) : new Color(1f, 1f, 1f, 0.05f));

            GUI.DrawTexture(new Rect(AerospaceUI.Gap, y + AerospaceUI.Gap, icon, icon), step.done ? Widgets.CheckboxOnTex : Widgets.CheckboxOffTex);
            float line = y + AerospaceUI.Gap;
            line = Paragraph(textWidth, line, number + ". " + step.Label, Color.white, left);
            line = Paragraph(textWidth, line, step.detail, step.done ? AerospaceUI.Success : AerospaceUI.Warning, left) + 4f;
            Paragraph(textWidth, line, step.Description, AerospaceUI.Muted, left);

            if (step.action != null)
            {
                float buttonHeight = Mathf.Max(AerospaceUI.ButtonHeight, Text.CalcHeight(step.actionLabel, buttonWidth - 12f) + 8f);
                Rect button = new Rect(width - buttonWidth - AerospaceUI.Gap, y + AerospaceUI.Gap, buttonWidth, buttonHeight);
                if (Widgets.ButtonText(button, step.actionLabel))
                {
                    if (Find.CurrentMap != map) { CameraJumper.TryJump(map.Center, map); }
                    step.action();
                }
            }
            return y + height + 4f;
        }

        // ---------------------------------------------------------------- 建議配置

        private float Kit(float width, float y, AirDefenseGuideDef guide)
        {
            if (guide.kit.NullOrEmpty()) { return y; }
            y = Paragraph(width, y, "FFF.BVR.Guide.Kit".Translate(), Color.white) + 4f;
            Dictionary<ThingDef, int> cost = new Dictionary<ThingDef, int>();
            Dictionary<string, int> stuff = new Dictionary<string, int>();
            float power = 0f;
            int crew = 0;
            foreach (ThingDefCountClass entry in guide.kit)
            {
                ThingDef def = entry.thingDef;
                int have = CountOf(def);
                Rect row = new Rect(0f, y, width, AerospaceUI.RowHeight);
                Widgets.DrawHighlightIfMouseover(row);
                GUI.DrawTexture(new Rect(AerospaceUI.Gap, y + 2f, 24f, 24f), def.uiIcon, ScaleMode.ScaleToFit);
                Widgets.InfoCardButton(width - 28f, y + 2f, def);
                Text.Anchor = TextAnchor.MiddleLeft;
                Widgets.Label(new Rect(40f, y, width - 180f, row.height), def.LabelCap);
                Text.Anchor = TextAnchor.MiddleRight;
                GUI.color = have >= entry.count ? AerospaceUI.Success : Color.white;
                Widgets.Label(new Rect(width - 140f, y, 104f, row.height), have + " / " + entry.count);
                GUI.color = Color.white;
                Text.Anchor = TextAnchor.UpperLeft;
                y += row.height;

                foreach (ThingDefCountClass c in def.CostList ?? new List<ThingDefCountClass>())
                {
                    cost[c.thingDef] = cost.GetValueOrDefault(c.thingDef) + c.count * entry.count;
                }
                if (def.MadeFromStuff && def.CostStuffCount > 0)
                {
                    string category = def.stuffCategories.Select(s => s.LabelCap.ToString()).ToCommaListOr();
                    stuff[category] = stuff.GetValueOrDefault(category) + def.CostStuffCount * entry.count;
                }
                power += (def.GetCompProperties<CompProperties_Power>()?.PowerConsumption ?? 0f) * entry.count;
                if (def.HasComp(typeof(CompMannable))) { crew += entry.count; }
            }
            string total = cost.OrderByDescending(c => c.Value).Select(c => c.Key.LabelCap + " " + c.Value)
                .Concat(stuff.Select(s => "FFF.BVR.Guide.AnyStuff".Translate(s.Key, s.Value).ToString())).ToCommaList();
            return Paragraph(width, y + 4f, "FFF.BVR.Guide.KitTotal".Translate(total, power.ToString("0"), crew), AerospaceUI.Muted);
        }

        private int CountOf(ThingDef def)
        {
            if (def.category == ThingCategory.Building) { return map.listerBuildings.AllBuildingsColonistOfDef(def).Count; }
            int count = map.listerThings.ThingsOfDef(def).Where(t => t.Spawned && !t.IsForbidden(Faction.OfPlayer)).Sum(t => t.stackCount);
            IReadOnlyList<IMissileRack> racks = MapComponent_MissileRacks.For(map)?.Racks;
            for (int i = 0; racks != null && i < racks.Count; i++)
            {
                if (racks[i].RackThing?.Faction == Faction.OfPlayer) { count += racks[i].HeldThings.Where(t => t.def == def).Sum(t => t.stackCount); }
            }
            return count;
        }
    }
}
