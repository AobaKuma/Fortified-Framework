using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>一個步驟的現況。</summary>
    public class AirDefenseStepState
    {
        public AirDefenseStep step;
        public bool done;

        /// <summary>完成時是「有什麼」，未完成時是「缺什麼」。</summary>
        public string detail;

        /// <summary>面板上的按鈕；沒有可做的事時為 null。</summary>
        public string actionLabel;
        public Action action;

        public string Label => ("FFF.BVR.Guide." + step).Translate();
        public string Description => ("FFF.BVR.Guide." + step + "Desc").Translate();
    }

    /// <summary>
    /// 玩家在一張地圖上的防空現況：教學面板、狀態提示、警報與命中檢討共用同一份判定。
    /// 步驟 1–5 不看有沒有人操作（平時沒人站崗是正常的），要「現在能不能開火」用 <see cref="ChainProblem"/>。
    /// </summary>
    public class AirDefenseReadiness
    {
        public readonly Map map;
        public readonly List<AirDefenseStepState> steps = new List<AirDefenseStepState>();

        /// <summary>需要操作員的防空裝置。</summary>
        public readonly List<CompMannable> posts = new List<CompMannable>();

        private readonly MapComponent_AirDefense comp;
        private readonly List<CompMissileLauncher_Interceptor> launchers;

        private static AirDefenseReadiness cached;
        private static int cachedFrame = -1;

        private AirDefenseReadiness(Map map)
        {
            this.map = map;
            comp = map.GetComponent<MapComponent_AirDefense>();
            launchers = Mine(comp.launchers).Where(l => l.Props.CanIntercept).ToList();
        }

        /// <summary>介面用：約半秒更新一次。</summary>
        public static AirDefenseReadiness For(Map map)
        {
            if (cached == null || cached.map != map || Mathf.Abs(Time.frameCount - cachedFrame) > 30)
            {
                cached = Evaluate(map);
                cachedFrame = Time.frameCount;
            }
            return cached;
        }

        public static AirDefenseReadiness Evaluate(Map map)
        {
            AirDefenseReadiness state = new AirDefenseReadiness(map);
            state.Build();
            return state;
        }

        private static List<T> Mine<T>(IEnumerable<T> comps) where T : ThingComp
            => comps.Where(c => c.parent.Spawned && c.parent.Faction == Faction.OfPlayer).ToList();

        public bool Done(AirDefenseStep step) => steps.Any(s => s.step == step && s.done);
        public int DoneCount => steps.Count(s => s.done);
        public bool HasLauncher => launchers.Count > 0;
        public List<CompMannable> VacantPosts => posts.Where(p => p.parent.Spawned && !p.MannedNow).ToList();

        /// <summary>有任一種防空裝置（狀態提示的顯示條件）。</summary>
        public static bool AnyDevice(MapComponent_AirDefense comp)
            => comp != null && (comp.searchRadars.Any(PlayerOwned) || comp.fireControlRadars.Any(PlayerOwned)
                || comp.ciwsTurrets.Any(PlayerOwned) || comp.launchers.Any(l => l.Props.CanIntercept && PlayerOwned(l)));

        private static bool PlayerOwned(ThingComp c) => c.parent.Faction == Faction.OfPlayer;

        // ---------------------------------------------------------------- 六個步驟

        private void Build()
        {
            AirDefenseGuideDef guide = AirDefenseGuideDef.Active;
            List<CompTerminalCIWS> ciws = Mine(comp.ciwsTurrets);
            List<CompSearchRadar> search = Mine(comp.searchRadars);
            List<CompFireControlRadar> control = Mine(comp.fireControlRadars);

            // 沒有能用的 CIWS 時，其他模組註冊的末端武器（例如 CE 的近防砲）也算。
            Thing other = ciws.Any(c => c.CanEngage && c.HasAmmo) ? null : OtherTerminalWeapon();
            if (other != null) { Add(AirDefenseStep.Terminal, true, other.LabelShortCap); }
            else { Device(guide, AirDefenseStep.Terminal, ciws.Select(c => c.parent), t => Problem(t)
                ?? (t.GetComp<CompTerminalCIWS>().HasAmmo ? null : "FFF.BVR.Guide.NoAmmo".Translate().ToString())); }

            // 感測器也可能不是建築（例如 FortifiedVF 的雷達車）。
            Thing sensor = AirSensors.ActiveOn(map, Faction.OfPlayer).FirstOrDefault()?.Source;
            if (sensor != null && !(sensor is Building)) { Add(AirDefenseStep.Warning, true, sensor.LabelShortCap); }
            else { Device(guide, AirDefenseStep.Warning, search.Select(c => c.parent), Problem); }

            InterceptorStep(guide);
            Device(guide, AirDefenseStep.FireControl, control.Select(c => c.parent), Problem);
            Device(guide, AirDefenseStep.Launcher, launchers.Select(c => c.parent), t => Problem(t)
                ?? (t.GetComp<CompMissileLauncher_Interceptor>().HasAmmo ? null : "FFF.BVR.Guide.NotLoaded".Translate().ToString()));

            posts.AddRange(ciws.Select(c => c.parent).Concat(search.Select(c => c.parent)).Concat(control.Select(c => c.parent))
                .Concat(launchers.Select(c => c.parent)).Distinct().Select(t => t.GetComp<CompMannable>()).Where(m => m != null));
            CrewStep();
        }

        private AirDefenseStepState Add(AirDefenseStep step, bool done, string detail)
        {
            AirDefenseStepState state = new AirDefenseStepState { step = step, done = done, detail = detail };
            steps.Add(state);
            return state;
        }

        /// <summary>以裝置判定的步驟：任一座沒有問題就算完成。</summary>
        private void Device(AirDefenseGuideDef guide, AirDefenseStep step, IEnumerable<ThingWithComps> built, Func<ThingWithComps, string> problem)
        {
            ThingWithComps broken = null;
            string reason = null;
            foreach (ThingWithComps thing in built)
            {
                string why = problem(thing);
                if (why == null) { Add(step, true, thing.LabelShortCap); return; }
                if (broken == null) { broken = thing; reason = why; }
            }
            if (broken != null)
            {
                AirDefenseStepState state = Add(step, false, "FFF.BVR.Guide.NotReady".Translate(broken.LabelShortCap, reason));
                state.actionLabel = "FFF.BVR.Guide.Show".Translate();
                state.action = () => CameraJumper.TryJumpAndSelect(broken);
                return;
            }
            Suggest(Add(step, false, "FFF.BVR.Guide.NotBuilt".Translate()), guide?.SuggestionFor(step));
        }

        private void InterceptorStep(AirDefenseGuideDef guide)
        {
            Thing found = FindInterceptor();
            if (found != null) { Add(AirDefenseStep.Interceptor, true, found.LabelNoCount.CapitalizeFirst()); return; }
            AirDefenseStepState state = Add(AirDefenseStep.Interceptor, false, "FFF.BVR.Guide.NoInterceptor".Translate());
            ThingDef missile = guide?.SuggestionFor(AirDefenseStep.Interceptor);
            RecipeDef recipe = missile == null ? null : AirDefenseGuideDef.RecipeFor(missile);
            if (recipe == null || AirDefenseGuideDef.MissingResearch(missile).Count > 0) { Suggest(state, missile); return; }

            List<ThingDef> users = AirDefenseGuideDef.UsersOf(recipe);
            ThingDef benchDef = AirDefenseGuideDef.BenchFor(recipe);
            state.detail = "FFF.BVR.Guide.MakeAt".Translate(missile.LabelCap, users.Select(u => u.LabelCap.ToString()).Distinct().ToCommaListOr());
            Building bench = map.listerBuildings.allBuildingsColonist.FirstOrDefault(b => users.Contains(b.def));
            if (bench != null)
            {
                state.actionLabel = "FFF.BVR.Guide.Show".Translate();
                state.action = () => CameraJumper.TryJumpAndSelect(bench);
            }
            else if (benchDef != null) { OfferBuild(state, benchDef); }
        }

        /// <summary>地圖上可用的攔截彈，包含儲存架與發射架裡的。</summary>
        private Thing FindInterceptor()
        {
            IReadOnlyList<IMissileRack> racks = MapComponent_MissileRacks.For(map)?.Racks;
            for (int i = 0; racks != null && i < racks.Count; i++)
            {
                if (racks[i].RackThing?.Faction != Faction.OfPlayer) { continue; }
                Thing held = racks[i].HeldThings.FirstOrDefault(MissileRoleExtension.CanIntercept);
                if (held != null) { return held; }
            }
            foreach (ThingDef def in InterceptorDefs)
            {
                Thing item = map.listerThings.ThingsOfDef(def).FirstOrDefault(t => t.Spawned && !t.Fogged() && !t.IsForbidden(Faction.OfPlayer) && MissileRoleExtension.CanIntercept(t));
                if (item != null) { return item; }
            }
            return null;
        }

        private static List<ThingDef> interceptorDefs;
        private static List<ThingDef> InterceptorDefs => interceptorDefs ??= DefDatabase<ThingDef>.AllDefsListForReading
            .Where(d => d.category == ThingCategory.Item && MissileRoleExtension.RoleOf(d) != MissileRole.Strike).ToList();

        private void CrewStep()
        {
            // 前五步還沒齊時，沒有裝置需要人不算完成。
            bool equipped = steps.All(s => s.done);
            List<CompMannable> vacant = VacantPosts;
            AirDefenseStepState state;
            if (posts.Count == 0)
            {
                Add(AirDefenseStep.Crew, equipped, (equipped ? "FFF.BVR.Guide.CrewNone" : "FFF.BVR.Guide.CrewLater").Translate());
                return;
            }
            state = Add(AirDefenseStep.Crew, vacant.Count == 0 && equipped, vacant.Count == 0
                ? "FFF.BVR.Guide.CrewAll".Translate(posts.Count)
                : "FFF.BVR.Guide.CrewVacant".Translate(posts.Count, VacantList(vacant)));
            if (vacant.Count > 0)
            {
                state.actionLabel = "FFF.BVR.Guide.Show".Translate();
                state.action = () => CameraJumper.TryJumpAndSelect(vacant[0].parent);
            }
        }

        public static string VacantList(List<CompMannable> vacant)
            => vacant.GroupBy(p => p.parent.def).Select(g => g.Key.LabelCap.ToString() + (g.Count() > 1 ? " ×" + g.Count() : "")).ToCommaList();

        /// <summary>裝置不能用的原因，不看操作員；可用時為 null。</summary>
        private static string Problem(ThingWithComps thing)
        {
            if (CompAirDefenseDevice.IsReady(thing)) { return null; }
            if (thing.GetComp<CompBreakdownable>()?.BrokenDown == true) { return "FFF.BVR.Guide.Broken".Translate(); }
            if (thing.GetComp<CompFlickable>()?.SwitchIsOn == false || thing.GetComp<CompPowerThrottle>()?.IsStandby == true) { return "FFF.BVR.Guide.SwitchedOff".Translate(); }
            if (!CompBuiltInBattery.Powered(thing.GetComp<CompPowerTrader>(), thing.GetComp<CompBuiltInBattery>())) { return "FFF.BVR.Guide.NoPower".Translate(); }
            return "FFF.BVR.Offline".Translate();
        }

        // ---------------------------------------------------------------- 按鈕

        private static void Suggest(AirDefenseStepState state, ThingDef thing)
        {
            if (thing == null) { return; }
            List<ResearchProjectDef> missing = AirDefenseGuideDef.MissingResearch(thing);
            if (missing.Count == 0)
            {
                state.detail = "FFF.BVR.Guide.CanBuild".Translate(thing.LabelCap);
                OfferBuild(state, thing);
                return;
            }
            state.detail = "FFF.BVR.Guide.NeedsResearch".Translate(thing.LabelCap, missing.Select(p => p.LabelCap.ToString()).ToCommaList(),
                missing.Sum(p => p.CostApparent - p.ProgressApparent).ToString("N0"));
            ResearchProjectDef next = missing[0];
            state.actionLabel = "FFF.BVR.Guide.GoResearch".Translate();
            state.action = () =>
            {
                Find.MainTabsRoot.SetCurrentTab(MainButtonDefOf.Research);
                (MainButtonDefOf.Research.TabWindow as MainTabWindow_Research)?.Select(next);
            };
        }

        private static void OfferBuild(AirDefenseStepState state, ThingDef building)
        {
            if (!building.BuildableByPlayer || BuildCopyCommandUtility.FindAllowedDesignator(building) == null) { return; }
            state.actionLabel = "FFF.BVR.Guide.Build".Translate(building.LabelCap);
            // 與建造選單相同的入口：需要材料的建築會先開材料選單。
            state.action = () => BuildCopyCommandUtility.FindAllowedDesignator(building)?.ProcessInput(Event.current);
        }

        // ---------------------------------------------------------------- 現在的攔截鏈

        /// <summary>此刻中程攔截斷在哪一環（含無人操作）；沒有斷時為 null。</summary>
        public string ChainProblem()
        {
            if (!AirSensors.ActiveOn(map, Faction.OfPlayer).Any()) { return Broken(AirDefenseStep.Warning, Mine(comp.searchRadars)); }
            if (!Mine(comp.fireControlRadars).Any(r => r.Active)) { return Broken(AirDefenseStep.FireControl, Mine(comp.fireControlRadars)); }
            if (!launchers.Any(l => l.HasAmmo)) { return HasLauncher ? "FFF.BVR.Chain.NoAmmo".Translate() : "FFF.BVR.Chain.NoLauncher".Translate(); }
            if (!launchers.Any(l => l.Active)) { return Broken(AirDefenseStep.Launcher, launchers.Where(l => l.HasAmmo)); }
            return null;
        }

        private static string Broken(AirDefenseStep step, IEnumerable<ThingComp> built)
        {
            string name = ("FFF.BVR.Chain." + step).Translate();
            ThingWithComps first = built.FirstOrDefault()?.parent;
            // 沒有其他問題卻不能用：只差操作員。
            return first == null
                ? "FFF.BVR.Chain.Missing".Translate(name)
                : "FFF.BVR.Guide.NotReady".Translate(first.LabelShortCap, Problem(first) ?? "FFF.BVR.Guide.Unmanned".Translate().ToString());
        }

        private bool TerminalReady => Mine(comp.ciwsTurrets).Any(c => c.CanEngage && c.HasAmmo) || OtherTerminalWeapon() != null;

        /// <summary>玩家的、能參與末端防禦的註冊武器（<see cref="IMapAirEffector.TerminalWindowTicks"/> 大於 0）。</summary>
        private Thing OtherTerminalWeapon()
            => map.GetComponent<MapComponent_AirEffectors>()?.MapEffectors.FirstOrDefault(e => e.Source?.Spawned == true
                && e.Source.Faction == Faction.OfPlayer && e.TerminalWindowTicks > 0 && e.Operational)?.Source;

        /// <summary>狀態提示開頭的一行結論。</summary>
        public string Conclusion()
        {
            string problem = ChainProblem();
            string text = problem == null ? "FFF.BVR.Chain.Working".Translate().ToString() : "FFF.BVR.Chain.Broken".Translate(problem).ToString();
            return TerminalReady ? text : text + "\n" + "FFF.BVR.Chain.NoTerminal".Translate();
        }

        /// <summary>命中檢討：列出擊中當下斷掉的環節。</summary>
        public static string HitReview(Map map)
        {
            AirDefenseReadiness state = Evaluate(map);
            string problem = state.ChainProblem();
            StringBuilder text = new StringBuilder();
            text.Append("‧").Append(problem == null ? "FFF.BVR.HitReview.Leaked".Translate() : "FFF.BVR.Chain.Broken".Translate(problem));
            text.AppendLine().Append("‧").Append((state.TerminalReady ? "FFF.BVR.HitReview.TerminalMissed" : "FFF.BVR.Chain.NoTerminal").Translate());
            return text.ToString();
        }

        /// <summary>警報說明附加的「需要派人操作」；沒有空位時為 null。</summary>
        public static string VacantWarning(Map map)
        {
            if (map?.GetComponent<MapComponent_AirDefense>() == null) { return null; }
            List<CompMannable> vacant = For(map).VacantPosts;
            return vacant.Count == 0 ? null : "FFF.BVR.Guide.NeedsCrew".Translate(VacantList(vacant)).ToString();
        }

        /// <summary>站點信函附加的一句；沒有教學或已全部完成時為 null。</summary>
        public static string LetterStatus(Map map)
        {
            if (AirDefenseGuideDef.Active == null || map?.GetComponent<MapComponent_AirDefense>() == null) { return null; }
            AirDefenseReadiness state = Evaluate(map);
            if (state.steps.All(s => s.done || s.step == AirDefenseStep.Crew)) { return "FFF.BVR.Guide.LetterReady".Translate(map.Parent.LabelCap); }
            return "FFF.BVR.Guide.LetterMissing".Translate(map.Parent.LabelCap, state.DoneCount, state.steps.Count,
                state.steps.Where(s => !s.done).Select(s => s.Label).ToCommaList());
        }
    }
}
