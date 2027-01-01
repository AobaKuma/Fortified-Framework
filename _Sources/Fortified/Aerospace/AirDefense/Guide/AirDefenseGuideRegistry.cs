using System.Collections.Generic;
using System.Linq;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 防空教學用的查詢表：建議項目的配方、能做它的工作臺，以及所有攔截彈。載入 Def 時建好，遊戲中只查表。
    /// 由 <see cref="AirDefenseGuideDef.ResolveReferences"/> 觸發而不是靜態建構子：切換語言會重新載入所有 Def，
    /// 靜態建構子卻不會再執行，表裡會留著舊的 Def。沒有教學 Def 時不建表。
    /// </summary>
    public static class AirDefenseGuideRegistry
    {
        private static readonly Dictionary<ThingDef, RecipeDef> recipeByProduct = new Dictionary<ThingDef, RecipeDef>();
        private static readonly Dictionary<RecipeDef, List<ThingDef>> usersByRecipe = new Dictionary<RecipeDef, List<ThingDef>>();
        private static readonly List<ThingDef> noUsers = new List<ThingDef>();

        /// <summary>能當攔截彈的物品。</summary>
        public static List<ThingDef> Interceptors { get; private set; } = new List<ThingDef>();

        /// <summary>製造 <paramref name="def"/> 的配方；不是教學列出的製造品時為 null。</summary>
        public static RecipeDef RecipeFor(ThingDef def) => def != null && recipeByProduct.TryGetValue(def, out RecipeDef recipe) ? recipe : null;

        /// <summary>能做這個配方的工作臺；不是教學用到的配方時為空。</summary>
        public static List<ThingDef> UsersOf(RecipeDef recipe) => recipe != null && usersByRecipe.TryGetValue(recipe, out List<ThingDef> users) ? users : noUsers;

        /// <summary>
        /// 排在所有靜態建構子之後建表：<see cref="RecipeInheritanceUtility"/>、<see cref="BrokenRecipeProductGuard"/>
        /// 與其他模組會在那時增減工作臺的配方。Def 解析時靜態建構子還沒排入佇列，所以要再排一次才會落在它們後面。
        /// </summary>
        internal static void QueueRebuild()
            => LongEventHandler.ExecuteWhenFinished(() => LongEventHandler.ExecuteWhenFinished(Rebuild));

        private static void Rebuild()
        {
            recipeByProduct.Clear();
            usersByRecipe.Clear();

            HashSet<ThingDef> products = new HashSet<ThingDef>();
            foreach (AirDefenseGuideDef guide in DefDatabase<AirDefenseGuideDef>.AllDefsListForReading)
            {
                products.UnionWith(guide.suggestions.Where(s => s.things != null).SelectMany(s => s.things).Where(t => t != null && !t.BuildableByPlayer));
            }
            foreach (RecipeDef recipe in DefDatabase<RecipeDef>.AllDefsListForReading)
            {
                ThingDef product = recipe.ProducedThingDef;
                if (product == null || !products.Contains(product) || recipeByProduct.ContainsKey(product)) { continue; }
                List<ThingDef> users = recipe.AllRecipeUsers.Distinct().ToList();
                if (users.Count == 0) { continue; }
                recipeByProduct.Add(product, recipe);
                usersByRecipe.Add(recipe, users);
            }

            Interceptors = DefDatabase<ThingDef>.AllDefsListForReading
                .Where(d => d.category == ThingCategory.Item && MissileRoleExtension.RoleOf(d) != MissileRole.Strike).ToList();
        }
    }
}
