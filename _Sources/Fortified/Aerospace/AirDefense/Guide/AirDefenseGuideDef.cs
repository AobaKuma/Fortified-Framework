using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace Fortified
{
    /// <summary>第一套防空的六個步驟（docs: BVR內容鎖與防空教學_設計規劃.md §4.2）。</summary>
    public enum AirDefenseStep
    {
        Terminal,
        Warning,
        Interceptor,
        FireControl,
        Launcher,
        Crew,
    }

    /// <summary>某一步建議蓋（或製造）的東西。依序挑第一個研究已完成的；都沒完成時挑研究量最少的。</summary>
    public class AirDefenseGuideSuggestion
    {
        public AirDefenseStep step;
        public List<ThingDef> things = new List<ThingDef>();
    }

    /// <summary>
    /// 防空教學的內容，由使用飛彈功能的模組提供；沒有這種 Def 時整個教學（提示、面板、命中檢討）都不出現。
    /// 判定讀現場狀態，不綁定這裡列的建築：任何模組的雷達與發射架都算數。
    /// </summary>
    public class AirDefenseGuideDef : Def
    {
        /// <summary>完成這項研究後才開始教學。</summary>
        public ResearchProjectDef entryResearch;

        public List<AirDefenseGuideSuggestion> suggestions = new List<AirDefenseGuideSuggestion>();

        /// <summary>建議的第一套配置；面板會列出已有數量、總材料、電力與人力。</summary>
        public List<ThingDefCountClass> kit = new List<ThingDefCountClass>();

        /// <summary>目前生效的教學：入口研究已完成的第一個；沒有則為 null。</summary>
        public static AirDefenseGuideDef Active
        {
            get
            {
                if (Current.Game == null) { return null; }
                List<AirDefenseGuideDef> defs = DefDatabase<AirDefenseGuideDef>.AllDefsListForReading;
                for (int i = 0; i < defs.Count; i++)
                {
                    if (defs[i].entryResearch == null || defs[i].entryResearch.IsFinished) { return defs[i]; }
                }
                return null;
            }
        }

        public ThingDef SuggestionFor(AirDefenseStep step)
        {
            List<ThingDef> things = suggestions.FirstOrDefault(s => s.step == step)?.things;
            return things.NullOrEmpty() ? null : things.MinBy(t => MissingResearch(t).Sum(p => p.CostApparent - p.ProgressApparent));
        }

        // ---------------------------------------------------------------- 研究推導

        private static readonly Dictionary<ThingDef, RecipeDef> recipeByProduct = new Dictionary<ThingDef, RecipeDef>();
        private static readonly Dictionary<RecipeDef, List<ThingDef>> usersByRecipe = new Dictionary<RecipeDef, List<ThingDef>>();

        /// <summary>製造 <paramref name="def"/> 的配方；不是製造品時為 null。遊戲開始後配方不變，查過一次就記住。</summary>
        public static RecipeDef RecipeFor(ThingDef def)
        {
            if (!recipeByProduct.TryGetValue(def, out RecipeDef recipe))
            {
                recipe = DefDatabase<RecipeDef>.AllDefsListForReading.FirstOrDefault(r => r.ProducedThingDef == def && UsersOf(r).Count > 0);
                recipeByProduct[def] = recipe;
            }
            return recipe;
        }

        /// <summary>
        /// 能做這個配方的工作臺。原版的 <see cref="RecipeDef.AllRecipeUsers"/> 每次列舉都掃過全部 ThingDef，
        /// 提示每隔幾十幀就要判定一次，所以只掃一次。
        /// </summary>
        public static List<ThingDef> UsersOf(RecipeDef recipe)
        {
            if (!usersByRecipe.TryGetValue(recipe, out List<ThingDef> users))
            {
                users = recipe.AllRecipeUsers.Distinct().ToList();
                usersByRecipe[recipe] = users;
            }
            return users;
        }

        /// <summary>
        /// 要取得這樣東西還缺的研究，前置在前。製造品包含配方研究，以及研究量最少的那座工作台：改科技樹不必改教學。
        /// </summary>
        public static List<ResearchProjectDef> MissingResearch(ThingDef def)
        {
            List<ResearchProjectDef> missing = new List<ResearchProjectDef>();
            RecipeDef recipe = def.BuildableByPlayer ? null : RecipeFor(def);
            if (recipe == null)
            {
                Collect(def.researchPrerequisites, missing);
                return missing;
            }
            if (recipe.researchPrerequisite != null) { Collect(recipe.researchPrerequisite, missing); }
            Collect(recipe.researchPrerequisites, missing);
            ThingDef bench = BenchFor(recipe);
            if (bench != null) { Collect(bench.researchPrerequisites, missing); }
            return missing;
        }

        /// <summary>配方可用的工作台中，還缺的研究量最少的一座。</summary>
        public static ThingDef BenchFor(RecipeDef recipe)
        {
            ThingDef best = null;
            float bestCost = float.MaxValue;
            foreach (ThingDef user in UsersOf(recipe))
            {
                if (!user.BuildableByPlayer) { continue; }
                List<ResearchProjectDef> missing = new List<ResearchProjectDef>();
                Collect(user.researchPrerequisites, missing);
                float cost = missing.Sum(p => p.CostApparent);
                if (cost < bestCost) { best = user; bestCost = cost; }
            }
            return best;
        }

        private static void Collect(List<ResearchProjectDef> projects, List<ResearchProjectDef> into)
        {
            if (projects == null) { return; }
            foreach (ResearchProjectDef project in projects) { Collect(project, into); }
        }

        private static void Collect(ResearchProjectDef project, List<ResearchProjectDef> into)
        {
            if (project == null || project.IsFinished || into.Contains(project)) { return; }
            Collect(project.prerequisites, into);
            Collect(project.hiddenPrerequisites, into);
            into.Add(project);
        }

        public override IEnumerable<string> ConfigErrors()
        {
            foreach (string e in base.ConfigErrors()) { yield return e; }
            if (entryResearch == null) { yield return "AirDefenseGuideDef has no entryResearch: the guide would show from the first day."; }
        }
    }
}
