using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 內容提醒與防空教學的存檔狀態：已確認的研究、研究完成時間、教學是否完成或關閉、是否寄過命中檢討。
    /// 刻意不用學習輔助的進度（<see cref="PlayerKnowledgeDatabase"/>）：那是跨存檔共用的。
    /// </summary>
    [FFF_Feature(FFF_AerospaceFeatures.Missiles)]
    public class GameComponent_AirDefenseGuide : GameComponent
    {
        private const int CheckIntervalTicks = 120;

        private List<ResearchProjectDef> acknowledged = new List<ResearchProjectDef>();
        private Dictionary<ResearchProjectDef, int> finishedTicks = new Dictionary<ResearchProjectDef, int>();
        private bool initialized;
        private bool completed;
        private bool hitReviewed;

        /// <summary>玩家在這個存檔關掉了進度提示（面板仍可從防空裝置打開）。</summary>
        public bool hidden;

        // 不存檔。
        private bool adoptedSave;
        private readonly List<ResearchProjectDef> pendingNotices = new List<ResearchProjectDef>();
        private readonly HashSet<string> taught = new HashSet<string>();

        public GameComponent_AirDefenseGuide(Game game) { }

        public static GameComponent_AirDefenseGuide Current => Verse.Current.Game?.GetComponent<GameComponent_AirDefenseGuide>();

        public bool Completed => completed;

        // ---------------------------------------------------------------- 內容提醒

        public bool Acknowledged(ResearchProjectDef project) => acknowledged.Contains(project);

        public void Acknowledge(ResearchProjectDef project)
        {
            if (project != null && !acknowledged.Contains(project)) { acknowledged.Add(project); }
        }

        public void Notify_Research(ResearchProjectDef project, bool finished)
        {
            if (project == null || Verse.Current.ProgramState != ProgramState.Playing) { return; }
            if (finished) { finishedTicks.TryAdd(project, Find.TickManager.TicksGame); }
            ResearchNoticeExtension notice = ResearchNoticeExtension.Of(project);
            if (notice == null || !notice.NeedsConfirmation || Acknowledged(project)) { return; }
            Acknowledge(project);
            pendingNotices.Add(project);
        }

        /// <summary>
        /// 研究完成後過了幾天；沒有記錄（起始科技、加入本功能前就完成）視為很久以前。
        /// </summary>
        public static float DaysSinceFinished(ResearchProjectDef project)
        {
            GameComponent_AirDefenseGuide guide = Current;
            return guide != null && project != null && guide.finishedTicks.TryGetValue(project, out int tick)
                ? (Find.TickManager.TicksGame - tick) / (float)GenDate.TicksPerDay
                : float.MaxValue;
        }

        /// <summary>同一次操作連帶完成的多項研究合併成一封信。</summary>
        private void SendPendingNotices()
        {
            if (pendingNotices.Count == 0) { return; }
            List<ResearchProjectDef> projects = pendingNotices.ToList();
            pendingNotices.Clear();
            // 前置在前：信函用最早那項（入口）的文字。
            ResearchNoticeExtension notice = ResearchNoticeExtension.Of(projects[0]);
            TaggedString text = notice.letterTextKey.Translate(projects.Select(p => p.LabelCap.ToString()).ToCommaList());
            if (!notice.letterStartedKey.NullOrEmpty() && projects.All(p => !p.IsFinished)) { text += "\n\n" + notice.letterStartedKey.Translate(); }
            Find.LetterStack.ReceiveLetter(notice.letterLabelKey.NullOrEmpty() ? projects[0].LabelCap : notice.letterLabelKey.Translate(),
                text, LetterDefOf.NeutralEvent);
        }

        private static IEnumerable<ResearchProjectDef> ConfirmedProjects
            => DefDatabase<ResearchProjectDef>.AllDefsListForReading.Where(p => ResearchNoticeExtension.Of(p)?.NeedsConfirmation == true);

        public override void StartedNewGame()
        {
            initialized = true;
            foreach (ResearchProjectDef project in ConfirmedProjects)
            {
                if (!project.IsFinished) { continue; }
                Acknowledge(project);
                pendingNotices.Add(project);
            }
        }

        public override void LoadedGame()
        {
            if (initialized) { return; }
            // 加入本功能前的存檔：已完成或研究到一半的都視為已經知道，不補發信函。
            initialized = true;
            adoptedSave = true;
            foreach (ResearchProjectDef project in ConfirmedProjects)
            {
                if (project.IsFinished || project.ProgressReal > 0f || Find.ResearchManager.IsCurrentProject(project)) { Acknowledge(project); }
            }
        }

        // ---------------------------------------------------------------- 教學

        public override void GameComponentUpdate() => SendPendingNotices();

        public override void GameComponentTick()
        {
            if (completed || Find.TickManager.TicksGame % CheckIntervalTicks != 0) { return; }
            AirDefenseGuideDef def = AirDefenseGuideDef.Active;
            if (def == null) { return; }
            List<Map> maps = Find.Maps;
            for (int i = 0; i < maps.Count; i++)
            {
                if (maps[i].IsPlayerHome) { CheckMap(maps[i]); }
                if (completed) { return; }
            }
            adoptedSave = false;
        }

        /// <summary>檢查一張家園地圖：觸發學習輔助條目，並在六步同時成立時結束教學。</summary>
        public void CheckMap(Map map)
        {
            AirDefenseReadiness state = AirDefenseReadiness.Evaluate(map);
            if (state.posts.Count > 0) { TeachOnce(ConceptTeachUtility.AirDefenseCrew); }
            if (state.HasLauncher && !state.Done(AirDefenseStep.Interceptor)) { TeachOnce(ConceptTeachUtility.InterceptorSupply); }

            bool equipped = state.steps.All(s => s.done || s.step == AirDefenseStep.Crew);
            if (equipped && (state.VacantPosts.Count == 0 || adoptedSave))
            {
                completed = true;
                ConceptTeachUtility.Learned(ConceptTeachUtility.FirstAirDefense);
                ConceptTeachUtility.Learned(ConceptTeachUtility.AirDefenseCrew);
                ConceptTeachUtility.Learned(ConceptTeachUtility.InterceptorSupply);
                if (!adoptedSave && !hidden)
                {
                    Messages.Message("FFF.BVR.Guide.Completed".Translate(), MessageTypeDefOf.PositiveEvent, false);
                }
            }
        }

        private void TeachOnce(string concept)
        {
            if (taught.Add(concept)) { ConceptTeachUtility.Teach(concept, OpportunityType.Important); }
        }

        /// <summary>
        /// 這個存檔第一次被敵方導彈擊中家園：說明是哪一環沒擋住。由落地的導彈在爆炸前呼叫
        /// （爆炸可能炸掉雷達；沒有末端防禦時導彈直接落地，不會經過防空事件流）。
        /// </summary>
        public void Notify_HomeHit(MissileConfig config, Map map, IntVec3 cell, Faction attacker)
        {
            if (config?.body?.decoy != null && config.body.decoy.inertImpact) { return; }
            if (hitReviewed || AirDefenseGuideDef.Active == null || map == null || !map.IsPlayerHome
                || attacker == null || attacker.IsPlayer || !attacker.HostileTo(Faction.OfPlayer)) { return; }
            hitReviewed = true;
            Find.LetterStack.ReceiveLetter("FFF.BVR.HitReview.Label".Translate(),
                "FFF.BVR.HitReview.Text".Translate(map.Parent.LabelCap, AirDefenseReadiness.HitReview(map)),
                LetterDefOf.NeutralEvent, new LookTargets(cell, map));
        }

        public override void ExposeData()
        {
            Scribe_Values.Look(ref initialized, "initialized");
            Scribe_Values.Look(ref completed, "completed");
            Scribe_Values.Look(ref hidden, "hidden");
            Scribe_Values.Look(ref hitReviewed, "hitReviewed");
            Scribe_Collections.Look(ref acknowledged, "acknowledged", LookMode.Def);
            Scribe_Collections.Look(ref finishedTicks, "finishedTicks", LookMode.Def, LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                acknowledged ??= new List<ResearchProjectDef>();
                acknowledged.RemoveAll(p => p == null);
                finishedTicks ??= new Dictionary<ResearchProjectDef, int>();
            }
        }
    }
}
