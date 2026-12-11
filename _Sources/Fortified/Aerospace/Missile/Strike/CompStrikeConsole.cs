using System.Collections.Generic;
using System.Linq;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    public class CompProperties_StrikeConsole : CompProperties
    {
        /// <summary>人工版：確認後需由會研究的殖民者在此完成彈道計算（§8-2）。</summary>
        public bool requiresComputation = false;

        /// <summary>人工版的基礎計算工作量（研究速度 1 的 tick 數）。</summary>
        public float computeWorkBase = 1500f;

        /// <summary>人工版每枚導彈的計算工作量。</summary>
        public float computeWorkPerRound = 400f;

        /// <summary>目標在另一圖層（地表 ↔ 軌道）時的工作量倍率。</summary>
        public float crossLayerWorkFactor = 1.5f;

        /// <summary>自動版的機器計算時間（tick）；指揮台不可運作時暫停。0 = 確認後立即就緒。</summary>
        public int autoComputeTicks = 300;

        public int maxWavesPerMission = 5;

        public int maxRoundsPerMission = 20;

        public int maxRoundsPerWave = 8;

        public CompProperties_StrikeConsole()
        {
            compClass = typeof(CompStrikeConsole);
        }
    }

    [StaticConstructorOnStartup]
    public static class StrikeTextures
    {
        /// <summary>取消打擊任務。</summary>
        public static readonly Texture2D CancelMission = ContentFinder<Texture2D>.Get("UI/Fortified/BVR/CancelMission");
        /// <summary>飛彈組裝台：取消訂單。</summary>
        public static readonly Texture2D CancelMissile = ContentFinder<Texture2D>.Get("UI/Fortified/BVR/CancelMissile");
        /// <summary>火砲：停止射擊。</summary>
        public static readonly Texture2D ArtilleryStop = ContentFinder<Texture2D>.Get("UI/Fortified/BVR/ArtilleryStop");
        /// <summary>單座發射架的發射鈕。</summary>
        public static readonly Texture2D Launch = ContentFinder<Texture2D>.Get("UI/Fortified/BVR/Launch");
        /// <summary>規劃波次打擊、開啟任務視窗。</summary>
        public static readonly Texture2D Schedule = ContentFinder<Texture2D>.Get("UI/Fortified/BVR/ScheduleSalvo");
        /// <summary>發射第一波。</summary>
        public static readonly Texture2D LaunchSalvo = ContentFinder<Texture2D>.Get("UI/Fortified/BVR/LaunchSalvo");
        /// <summary>發射後續各波。</summary>
        public static readonly Texture2D LaunchNextWave = ContentFinder<Texture2D>.Get("UI/Fortified/BVR/LaunchNextWave");
        /// <summary>飛彈組裝台：開啟組裝視窗。</summary>
        public static readonly Texture2D BuildMissile = ContentFinder<Texture2D>.Get("UI/Fortified/BVR/BuildMissile");
        /// <summary>火砲：選世界目標開火。</summary>
        public static readonly Texture2D ArtilleryFire = ContentFinder<Texture2D>.Get("UI/Fortified/BVR/Artillery_AimPosition");
        /// <summary>火砲射擊模式：校射。</summary>
        public static readonly Texture2D ArtilleryRanging = ContentFinder<Texture2D>.Get("UI/Fortified/BVR/Artillery_AimShot");
        /// <summary>火砲射擊模式：效力射。</summary>
        public static readonly Texture2D ArtilleryEffect = ContentFinder<Texture2D>.Get("UI/Fortified/BVR/Artillery_VolleyFire");
    }

    /// <summary>
    /// 打擊指揮台（docs/BVR_波次打擊規劃.md §3、§7、§8）：世界選靶 → 規劃視窗分配波次 → 確認後保留導彈並計算彈道 →
    /// 逐波發射。每枚發射前重驗，漣波發射由 <see cref="MapComponent_StrikePlanner"/> 的佇列執行，
    /// 排隊與升空後的導引期都占用火控通道（<see cref="FireChannelLedger.Strike"/>）。
    /// 可運作條件沿用 <see cref="CompAirDefenseDevice"/>（通電、開關、未損壞、未暈眩、需操作時有人操作）。
    /// </summary>
    public class CompStrikeConsole : CompAirDefenseDevice
    {
        public StrikeMission mission;

        public CompProperties_StrikeConsole Props => (CompProperties_StrikeConsole)props;

        private MapComponent_StrikePlanner Planner => parent.MapHeld?.GetComponent<MapComponent_StrikePlanner>();

        private Faction Side => parent.Faction;

        public int StrikeCapacity => Manager?.Channels.StrikeCapacity(Side) ?? 0;

        public int StrikeFree => Manager?.Channels.StrikeFree(Side) ?? 0;

        // ==================================================================
        //  規劃
        // ==================================================================

        public string CannotPlanReason()
        {
            if (!Active) { return "FFF.BVR.DeviceInactive".Translate(); }
            MapComponent_StrikePlanner planner = Planner;
            List<IStrikeLaunchSource> sources = StrikeLaunchSources.OnMap(parent.Map, Side).ToList();
            bool sorties = CanPlanSorties;
            if (planner == null || (!sources.Any(s => s.StrikeRounds.Any()) && !sorties))
            {
                return "FFF.Strike.NoStrikeRounds".Translate();
            }
            if (StrikeCapacity <= 0 && !sorties && !sources
                .SelectMany(s => s.StrikeRounds.Select(r => s.MapChannelCost(s.BuildFiringConfig(r))))
                .Any(cost => cost == 0))
            {
                return "FFF.Strike.NoFireControl".Translate();
            }
            return null;
        }

        /// <summary>本圖有在線的 UAV 控制站，也有停放、可以編組出擊的 UAV（§5.12.3）。</summary>
        public bool CanPlanSorties => AerocraftLink.Applies(Side) && AerocraftLink.OnlineStations(Side).Any(s => s.parent.Map == parent.Map)
            && SortiePlanning.ParkedAirframes(parent.Map).Count > 0;

        private static MapParent TargetParentAt(GlobalTargetInfo t)
        {
            return t.WorldObject as MapParent ?? Find.WorldObjects.MapParentAt(t.Tile);
        }

        /// <summary>選靶驗證，同發射平台：排除水域（上面有站點的除外）與已有非 MapParent 世界物件的 tile。</summary>
        private static bool CanTargetTile(GlobalTargetInfo t)
        {
            if (!t.IsValid || !t.Tile.Valid) { return false; }
            // 水域：只有站點在上面時可選（海上發射站、海上平台這類生成在水域 tile 的 MapParent）。
            if (t.Tile.Tile.PrimaryBiome.isWaterBiome && TargetParentAt(t) == null) { return false; }
            return !(Find.World.worldObjects.WorldObjectAt<WorldObject>(t.Tile) is WorldObject wo) || wo is MapParent;
        }

        private void CountReach(PlanetTile target, out int reachable, out int loaded)
        {
            List<StrikeCandidate> list = StrikeRoundUtility.Candidates(parent.Map, target, -1, out int elsewhere);
            reachable = list.Count(c => c.Assignable);
            loaded = list.Count + elsewhere;
        }

        public void BeginTargeting()
        {
            CameraJumper.TryJump(CameraJumper.GetWorldTarget(parent), CameraJumper.MovementMode.Pan);
            Find.WorldTargeter.BeginTargeting(t =>
            {
                if (!CanTargetTile(t)) { return false; }
                CountReach(t.Tile, out int reachable, out _);
                if (reachable == 0 && !CanPlanSorties)
                {
                    Messages.Message("FFF.Strike.NoRoundReaches".Translate(), MessageTypeDefOf.RejectInput, false);
                    return false;
                }
                OpenPlanner(t);
                return true;
            },
            canTargetTiles: true,
            mouseAttachment: CompLaunchable.TargeterMouseAttachment,
            closeWorldTabWhenFinished: true,
            onUpdate: null,
            extraLabelGetter: t =>
            {
                if (!t.IsValid || parent.Map == null) { return string.Empty; }
                CountReach(t.Tile, out int reachable, out int loaded);
                string label = "FFF.Strike.TargetLabel.Distance".Translate(
                    Mathf.RoundToInt(MissileWorldUtility.RangeDistance(parent.Map.Tile, t.Tile)))
                    + "\n" + "FFF.Strike.TargetLabel.Reach".Translate(reachable, loaded);
                if (TargetParentAt(t) == null) { label += "\n" + "FFF.MissileLauncher.NoTargetHere".Translate(); }
                return label;
            },
            canSelectTarget: null,
            originForClosest: null,
            showCancelButton: true);
        }

        private void OpenPlanner(GlobalTargetInfo t)
        {
            // 玩家第一次打開打擊規劃視窗：教學「打擊規劃」。
            ConceptTeachUtility.TeachStrikePlanning();
            MapParent site = TargetParentAt(t);
            var draft = new StrikeMission
            {
                targetTile = t.Tile,
                targetParent = site,
                targetedSite = site != null,
                state = StrikeMissionState.Planning,
                createdTick = Find.TickManager.TicksGame,
                name = StrikeMissionNamer.RandomName(),
            };
            draft.waves.Add(new StrikeWave());
            CameraJumper.TryJump(parent);
            Find.WindowStack.Add(new Dialog_StrikePlan(this, draft));
        }

        /// <summary>草稿能否確認；可以時回傳 null。</summary>
        public string ValidateDraft(StrikeMission draft)
        {
            foreach (StrikeSortie s in draft.sorties)
            {
                string bad = StrikeSorties.Validate(s, parent.Map);
                if (bad != null) { return "FFF.Aerocraft.Plan.SortieInvalid".Translate(s.Label, bad); }
            }
            int cap = StrikeCapacity;
            int rounds = draft.RoundCount;
            if (rounds == 0) { return "FFF.Strike.NoRoundsAssigned".Translate(); }
            if (rounds > Props.maxRoundsPerMission) { return "FFF.Strike.TooManyRounds".Translate(Props.maxRoundsPerMission); }
            if (draft.waves.Count(w => w.slots.Count > 0) > Props.maxWavesPerMission)
            {
                return "FFF.Strike.TooManyWaves".Translate(Props.maxWavesPerMission);
            }
            for (int i = 0; i < draft.waves.Count; i++)
            {
                if (draft.waves[i].slots.Count > Props.maxRoundsPerWave)
                {
                    return "FFF.Strike.WaveRoundLimit".Translate(Props.maxRoundsPerWave);
                }
                if (StrikeRoundUtility.PendingChannels(draft.waves[i]) > cap)
                {
                    return "FFF.Strike.WaveOverCap".Translate(i + 1, StrikeRoundUtility.PendingChannels(draft.waves[i]), cap);
                }
            }
            return null;
        }

        /// <summary>確認計畫：保留全部導彈、記下設定指紋，進入彈道計算（§8-3／§8-4）。</summary>
        public bool Commit(StrikeMission draft, out string reason)
        {
            reason = ValidateDraft(draft);
            MapComponent_StrikePlanner planner = Planner;
            if (reason == null && (planner == null || mission != null)) { reason = "FFF.BVR.DeviceInactive".Translate(); }
            if (reason != null) { return false; }

            draft.waves.RemoveAll(w => w.slots.Count == 0);
            draft.id = planner.NewMissionId();
            // 編組的預定彈要經編組才算在機體上：檢查期間把這份草稿當成目前的草稿
            StrikeMission previousDraft = StrikeSorties.draft;
            StrikeSorties.draft = draft;
            try
            {
                if (!CommitSlots(draft, planner, out reason)) { return false; }
                if (!StrikeSorties.Commit(draft, planner, out reason))
                {
                    planner.ReleaseAll(draft.id);
                    return false;
                }
            }
            finally
            {
                StrikeSorties.draft = previousDraft == draft ? null : previousDraft;
            }
            CommitMission(draft);
            return true;
        }

        private bool CommitSlots(StrikeMission draft, MapComponent_StrikePlanner planner, out string reason)
        {
            reason = null;
            foreach (StrikeSlot slot in draft.AllSlots)
            {
                IStrikeLaunchSource launcher = slot.Source;
                MissileConfig config = launcher?.BuildFiringConfig(slot.round);
                if (launcher == null || !launcher.OwnsRound(slot.round)
                    || !launcher.CanEngage(config, draft.CurrentTargetTile, out _))
                {
                    reason = "FFF.Strike.RoundUnavailable".Translate();
                }
                else if (!planner.TryReserve(slot.round, draft.id))
                {
                    reason = "FFF.Strike.RoundTaken".Translate();
                }
                if (reason != null)
                {
                    planner.ReleaseAll(draft.id);
                    return false;
                }
                slot.configHash = StrikeRoundUtility.ConfigHash(config);
                slot.state = StrikeSlotState.Pending;
                // 機載解算：飛行器自己算，不排進指揮台的彈道計算
                slot.solved = launcher.OnboardSolution;
            }
            return true;
        }

        private void CommitMission(StrikeMission draft)
        {
            int now = Find.TickManager.TicksGame;
            mission = draft;
            mission.state = StrikeMissionState.AwaitingComputation;
            mission.solutionTile = mission.CurrentTargetTile;
            if (Props.requiresComputation)
            {
                float factor = CrossLayer(mission) ? Props.crossLayerWorkFactor : 1f;
                mission.computeDoneTick = -1;
                mission.computeWorkDone = 0f;
                mission.computeBaseLeft = Props.computeWorkBase * factor;
                mission.computeCredit = 0f;
                mission.computePerRound = Props.computeWorkPerRound * factor;
                Messages.Message("FFF.Strike.Msg.ConfirmedManual".Translate(mission.Label, mission.RoundCount, mission.waves.Count,
                    parent.LabelShort), parent, MessageTypeDefOf.TaskCompletion, false);
                ApplyComputationProgress(0f);
            }
            else
            {
                mission.computeDoneTick = now + Mathf.Max(0, Props.autoComputeTicks);
                Messages.Message("FFF.Strike.Msg.Confirmed".Translate(mission.Label, mission.RoundCount, mission.waves.Count),
                    parent, MessageTypeDefOf.TaskCompletion, false);
                if (Props.autoComputeTicks <= 0) { FinishComputation(); }
            }
            // 全部機載解算（只有飛行器的彈）：不必等指揮台計算
            if (mission.state == StrikeMissionState.AwaitingComputation && !mission.UnsolvedOpen.Any()) { FinishComputation(); }
        }

        /// <summary>自動版到時、或開發者模式：全部彈道解完成。</summary>
        private void FinishComputation()
        {
            foreach (StrikeSlot slot in mission.AllSlots) { slot.solved = true; }
            mission.computeBaseLeft = 0f;
            mission.computeCredit = 0f;
            if (mission.state == StrikeMissionState.AwaitingComputation) { mission.state = StrikeMissionState.Ready; }
            Messages.Message("FFF.Strike.Msg.Ready".Translate(mission.Label), parent, MessageTypeDefOf.PositiveEvent, false);
        }

        // ---------------- 人工彈道計算（§8-2） ----------------

        private bool CrossLayer(StrikeMission m) => !MissileWorldUtility.SameLayer(parent.Map.Tile, m.CurrentTargetTile);

        /// <summary>某計畫的人工計算總工作量。</summary>
        public float WorkFor(StrikeMission m)
        {
            return StrikeComputation.TotalWork(Props.computeWorkBase, Props.computeWorkPerRound,
                CrossLayer(m) ? Props.crossLayerWorkFactor : 1f, m.RoundCount);
        }

        /// <summary>人工版且仍有未解的待發射導彈：WorkGiver 會派研究者來計算。</summary>
        public bool NeedsManualComputation => Props.requiresComputation && mission != null && mission.IsActive
            && mission.AllSlots.Any(s => s.Open && !s.solved);

        public float ComputeProgress
        {
            get
            {
                if (mission == null) { return 1f; }
                float total = mission.ComputeWorkTotal;
                return total <= 0f ? 1f : Mathf.Clamp01(mission.computeWorkDone / total);
            }
        }

        /// <summary>研究者每 tick 呼叫：累積工作量（研究速度 × tick），依波次順序逐枚解出。</summary>
        public void AddComputationWork(float amount)
        {
            if (!NeedsManualComputation || amount <= 0f) { return; }
            mission.computeWorkDone += amount;
            ApplyComputationProgress(amount);
        }

        /// <summary>投入工作量並依波次順序解出導彈；amount = 0 時只把已累積的工作量用在新加入的導彈上。</summary>
        private void ApplyComputationProgress(float amount)
        {
            List<StrikeSlot> unsolved = mission.UnsolvedOpen.ToList();
            if (unsolved.Count == 0) { return; }
            int solved = StrikeComputation.Advance(ref mission.computeBaseLeft, ref mission.computeCredit, amount,
                mission.computePerRound, unsolved.Count);
            if (solved == 0) { return; }
            HashSet<StrikeWave> pendingBefore = new HashSet<StrikeWave>(mission.waves.Where(w => w.slots.Any(s => s.Open && !s.solved)));
            for (int i = 0; i < solved; i++) { unsolved[i].solved = true; }
            bool allSolved = !mission.UnsolvedOpen.Any();
            for (int w = 0; w < mission.waves.Count; w++)
            {
                StrikeWave wave = mission.waves[w];
                if (!allSolved && pendingBefore.Contains(wave) && !wave.slots.Any(s => s.Open && !s.solved))
                {
                    Messages.Message("FFF.Strike.Msg.WaveSolved".Translate(mission.Label, w + 1), parent, MessageTypeDefOf.PositiveEvent, false);
                }
            }
            if (allSolved)
            {
                if (mission.state == StrikeMissionState.AwaitingComputation) { mission.state = StrikeMissionState.Ready; }
                Messages.Message("FFF.Strike.Msg.Ready".Translate(mission.Label), parent, MessageTypeDefOf.PositiveEvent, false);
            }
        }

        private string ComputingReason()
        {
            return Props.requiresComputation
                ? "FFF.Strike.ComputingManual".Translate(ComputeProgress.ToStringPercent())
                : "FFF.Strike.Computing".Translate(ComputeTicksLeft.ToStringTicksToPeriod());
        }

        /// <summary>每 60 ticks 由地圖管理器呼叫：計算進度、目標丟失。</summary>
        public void MissionTick(int now)
        {
            if (mission == null) { return; }
            if (mission.TargetLost)
            {
                CancelMission("FFF.Strike.Msg.TargetLost");
                return;
            }
            CheckTargetMoved(now);
            if (mission.sorties.Count > 0) { StrikeSorties.Tick(this, mission, Planner); }
            // 自動版：確認或調整波次後有未解的導彈就倒數（斷電時暫停）
            if (!Props.requiresComputation && mission.IsActive && mission.UnsolvedOpen.Any())
            {
                if (!Active) { mission.computeDoneTick += 60; }
                else if (now >= mission.computeDoneTick) { FinishComputation(); }
            }
            TryAutoFire();
        }

        public int ComputeTicksLeft => mission == null ? 0 : Mathf.Max(0, mission.computeDoneTick - Find.TickManager.TicksGame);

        /// <summary>
        /// 目標移動超過 <see cref="AirDefenseTuningDef.strikeRecomputeMoveTiles"/> 格：尚未發射的導彈彈道解作廢，
        /// 自動版重新倒數、人工版需研究者再算（P4）。
        /// </summary>
        private void CheckTargetMoved(int now)
        {
            if (!mission.IsActive) { return; }
            PlanetTile current = mission.CurrentTargetTile;
            if (!mission.solutionTile.Valid) { mission.solutionTile = current; return; }
            float threshold = AirDefenseTuningDef.Current.strikeRecomputeMoveTiles;
            if (threshold <= 0f || !current.Valid || current == mission.solutionTile) { return; }
            float moved = MissileWorldUtility.RangeDistance(mission.solutionTile, current);
            if (moved < threshold) { return; }
            List<StrikeSlot> stale = mission.AllSlots.Where(s => s.state == StrikeSlotState.Pending && s.solved
                && s.Source?.OnboardSolution != true).ToList();
            mission.solutionTile = current;
            if (stale.Count == 0) { return; }
            foreach (StrikeSlot slot in stale) { slot.solved = false; }
            if (!Props.requiresComputation) { mission.computeDoneTick = now + Mathf.Max(0, Props.autoComputeTicks); }
            if (mission.state == StrikeMissionState.Ready) { mission.state = StrikeMissionState.AwaitingComputation; }
            Messages.Message("FFF.Strike.Msg.TargetMoved".Translate(mission.Label, Mathf.RoundToInt(moved), stale.Count), parent,
                MessageTypeDefOf.CautionInput, false);
        }

        /// <summary>
        /// 定時發射（P4，§14-12）：下一波勾選了定時發射、現在就能整波發射，且依時間軸它會在前面各波最晚抵達之後
        /// （再加 <see cref="AirDefenseTuningDef.strikeArrivalSpacingTicks"/>）抵達時，自動發射。
        /// </summary>
        private void TryAutoFire()
        {
            if (mission == null || !mission.IsActive) { return; }
            int next = mission.NextWaveIndex;
            if (next < 0 || !mission.waves[next].autoFire || CannotFireReason(next, partial: false) != null) { return; }
            List<StrikePlanWave> plan = PlanTimeline(mission, mission.waves);
            int latest = -1;
            for (int i = 0; i < next; i++) { latest = Mathf.Max(latest, plan[i].arriveMax); }
            StrikePlanWave p = plan[next];
            if (latest >= 0 && p.arriveMin >= 0 && p.arriveMin < latest + AirDefenseTuningDef.Current.strikeArrivalSpacingTicks) { return; }
            Messages.Message("FFF.Strike.Msg.AutoFire".Translate(mission.Label, next + 1), parent, MessageTypeDefOf.NeutralEvent, false);
            FireWave(next, partial: false);
        }

        // ==================================================================
        //  時間軸（§2-3、§10-2、§10-3）
        // ==================================================================

        /// <summary>
        /// 估算各波最快的發射時刻與抵達區間：待發射的依通道與平台冷卻排程，已發射且仍在飛的取其實際 ETA。
        /// 用於規劃視窗的抵達預覽與執行視窗的「現在發射」提示。
        /// </summary>
        public List<StrikePlanWave> PlanTimeline(StrikeMission m, List<StrikeWave> waves)
        {
            int now = Find.TickManager.TicksGame;
            PlanetTile to = m.CurrentTargetTile;
            var input = new List<List<StrikePlanSlot>>();
            foreach (StrikeWave wave in waves)
            {
                var list = new List<StrikePlanSlot>();
                foreach (StrikeSlot slot in wave.slots)
                {
                    if (slot.state == StrikeSlotState.Skipped) { continue; }
                    IStrikeLaunchSource launcher = slot.Source;
                    if (slot.state == StrikeSlotState.Launched)
                    {
                        // 離場 skyfaller 還在地圖上時航跡尚未開始移動：抵達要從它離開地圖的時刻起算
                        int departs = slot.track != null && !slot.track.Spawned
                            ? Mathf.Max(now, Mathf.Max(slot.launchTick, slot.track.launchSpawnTick) + (launcher?.DepartureTicksFor(slot.track.config, slot.track.destinationTile) ?? 0)) : now;
                        list.Add(new StrikePlanSlot { launched = true, arrivalTick = slot.InFlight ? departs + slot.track.TicksToArrival : -1 });
                        continue;
                    }
                    // 升空後離場 skyfaller 飛出地圖才出現世界航跡，所以飛行時間要加上離場時間
                    MissileConfig slotConfig = launcher?.BuildFiringConfig(slot.round);
                    int flight = launcher != null
                        ? launcher.AimTicks + launcher.DepartureTicksFor(slotConfig, to) + StrikeRoundUtility.FlightTicks(slotConfig, launcher.OriginTile, to) : 0;
                    if (slot.state == StrikeSlotState.Queued)
                    {
                        list.Add(new StrikePlanSlot { launched = true, arrivalTick = now + 1 + flight });
                        continue;
                    }
                    list.Add(new StrikePlanSlot
                    {
                        launcher = slot.launcher,
                        flightTicks = flight,
                        channelCost = launcher?.MapChannelCost(slotConfig) ?? 1,
                        salvoInterval = launcher?.SalvoIntervalTicks ?? 0,
                        launchCooldown = launcher?.CooldownTicksAfterLaunch ?? 0,
                        readyTick = now + (launcher?.CooldownTicksRemaining(now) ?? 0),
                    });
                }
                input.Add(list);
            }
            AirDefenseTuningDef tuning = AirDefenseTuningDef.Current;
            IEnumerable<int> holds = Planner?.GuidanceReleaseTicks(Side) ?? Enumerable.Empty<int>();
            return StrikeTimeline.Simulate(input, StrikeCapacity, tuning.strikeGuidanceTicks,
                tuning.strikeArrivalSpacingTicks, now, holds);
        }

        // ==================================================================
        //  執行中調整波次（§10-3）
        // ==================================================================

        /// <summary>能否開始調整波次；發射佇列有東西時不行（佇列以波次／槽位索引指向導彈）。</summary>
        public string CannotAdjustReason()
        {
            if (mission == null || !mission.IsActive) { return "FFF.Strike.NotReady".Translate(); }
            if ((Planner?.QueuedCount(mission.id) ?? 0) > 0) { return "FFF.Strike.Adjust.Launching".Translate(); }
            return null;
        }

        /// <summary>調整用的波次副本：槽位物件沿用（已發射、略過的固定不動），波次清單是新的。</summary>
        public List<StrikeWave> AdjustmentCopy()
        {
            return mission.waves.Select(w => new StrikeWave { launchedTick = w.launchedTick, autoFire = w.autoFire, slots = new List<StrikeSlot>(w.slots) }).ToList();
        }

        public string ValidateAdjustment(List<StrikeWave> waves)
        {
            if (mission == null) { return "FFF.Strike.NotReady".Translate(); }
            int cap = StrikeCapacity;
            List<StrikeSlot> all = waves.SelectMany(w => w.slots).ToList();
            if (mission.AllSlots.Any(s => !s.Open && !all.Contains(s))) { return "FFF.Strike.Adjust.FixedRemoved".Translate(); }
            if (all.Count > Props.maxRoundsPerMission) { return "FFF.Strike.TooManyRounds".Translate(Props.maxRoundsPerMission); }
            if (waves.Count(w => w.slots.Count > 0) > Props.maxWavesPerMission) { return "FFF.Strike.TooManyWaves".Translate(Props.maxWavesPerMission); }
            if (all.Where(s => s.round != null).GroupBy(s => s.round).Any(g => g.Count() > 1)) { return "FFF.Strike.RoundTaken".Translate(); }
            for (int i = 0; i < waves.Count; i++)
            {
                if (waves[i].slots.Count > Props.maxRoundsPerWave)
                {
                    return "FFF.Strike.WaveRoundLimit".Translate(Props.maxRoundsPerWave);
                }
                int pending = StrikeRoundUtility.PendingChannels(waves[i]);
                if (pending > cap) { return "FFF.Strike.WaveOverCap".Translate(i + 1, pending, cap); }
            }
            return null;
        }

        /// <summary>
        /// 套用調整：保留新加入的導彈、釋放被移除的；在波次間移動的導彈沿用原本的彈道解，新加入的需要計算
        /// （人工版只增加剩餘工作量，自動版重新倒數）。
        /// </summary>
        public bool ApplyAdjustment(List<StrikeWave> waves, out string reason)
        {
            reason = CannotAdjustReason() ?? ValidateAdjustment(waves);
            MapComponent_StrikePlanner planner = Planner;
            if (reason == null && planner == null) { reason = "FFF.BVR.DeviceInactive".Translate(); }
            if (reason != null) { return false; }

            int now = Find.TickManager.TicksGame;
            var previous = new Dictionary<Thing, StrikeSlot>();
            foreach (StrikeSlot slot in mission.AllSlots.Where(s => s.state == StrikeSlotState.Pending && s.round != null)) { previous[slot.round] = slot; }
            var kept = new HashSet<Thing>();
            var added = new List<Thing>();
            foreach (StrikeSlot slot in waves.SelectMany(w => w.slots))
            {
                if (slot.state != StrikeSlotState.Pending) { continue; }
                if (slot.round != null && previous.TryGetValue(slot.round, out StrikeSlot old))
                {
                    if (!ReferenceEquals(old, slot))
                    {
                        slot.solved = old.solved;
                        slot.configHash = old.configHash;
                    }
                    kept.Add(slot.round);
                    continue;
                }
                IStrikeLaunchSource launcher = slot.Source;
                MissileConfig config = launcher?.BuildFiringConfig(slot.round);
                if (launcher == null || !launcher.OwnsRound(slot.round)
                    || !launcher.CanEngage(config, mission.CurrentTargetTile, out _))
                {
                    reason = "FFF.Strike.RoundUnavailable".Translate();
                }
                else if (!planner.TryReserve(slot.round, mission.id))
                {
                    reason = "FFF.Strike.RoundTaken".Translate();
                }
                if (reason != null)
                {
                    foreach (Thing round in added) { planner.Release(round); }
                    return false;
                }
                slot.configHash = StrikeRoundUtility.ConfigHash(config);
                slot.solved = launcher.OnboardSolution;
                added.Add(slot.round);
            }
            foreach (KeyValuePair<Thing, StrikeSlot> kv in previous)
            {
                if (!kept.Contains(kv.Key)) { planner.Release(kv.Key); }
            }

            mission.waves = waves.Where(w => w.slots.Count > 0).ToList();
            bool unsolved = mission.UnsolvedOpen.Any();
            if (Props.requiresComputation) { ApplyComputationProgress(0f); }
            else if (unsolved) { mission.computeDoneTick = now + Mathf.Max(0, Props.autoComputeTicks); }
            if (!mission.AllSlots.Any(s => !s.Open))
            {
                mission.state = mission.UnsolvedOpen.Any() ? StrikeMissionState.AwaitingComputation : StrikeMissionState.Ready;
            }
            Messages.Message("FFF.Strike.Msg.Adjusted".Translate(mission.Label, mission.RoundCount, mission.waves.Count, added.Count),
                parent, MessageTypeDefOf.TaskCompletion, false);
            TryFinish();
            return true;
        }

        // ==================================================================
        //  發射
        // ==================================================================

        /// <summary>發射前的永久性問題（彈藥不在、改裝過、超出射程）：這枚會被略過。沒有時回傳 null。</summary>
        private string PermanentProblem(StrikeSlot slot, IStrikeLaunchSource launcher)
        {
            if (launcher == null || slot.round == null || !launcher.OwnsRound(slot.round))
            {
                return "FFF.Strike.Skip.RoundGone".Translate();
            }
            MissileConfig config = launcher.BuildFiringConfig(slot.round);
            if (StrikeRoundUtility.ConfigHash(config) != slot.configHash) { return "FFF.Strike.Skip.Refitted".Translate(); }
            return launcher.CanEngage(config, mission.CurrentTargetTile, out string reason) ? null : reason;
        }

        private struct WaveCheck
        {
            public int pending;      // 待發射且沒有永久性問題
            public int skip;         // 發射時會被略過
            public int ready;        // 平台現在就能發射（含同平台漣波續射）
            public int channels;
            public int minReadyCost;
            public int blockedPlatforms;
        }

        private WaveCheck CheckWave(StrikeWave wave)
        {
            var check = new WaveCheck();
            int now = Find.TickManager.TicksGame;
            foreach (IGrouping<ThingWithComps, StrikeSlot> group in wave.slots.Where(s => s.state == StrikeSlotState.Pending)
                .GroupBy(s => s.launcher))
            {
                IStrikeLaunchSource launcher = StrikeLaunchSources.For(group.Key);
                bool platformReady = launcher != null && launcher.Active && !launcher.OnCooldown(now);
                bool counted = false;
                foreach (StrikeSlot slot in group)
                {
                    if (PermanentProblem(slot, launcher) != null) { check.skip++; continue; }
                    check.pending++;
                    int cost = StrikeRoundUtility.ChannelCost(slot);
                    check.channels += cost;
                    if (platformReady)
                    {
                        check.minReadyCost = check.ready == 0 ? cost : Mathf.Min(check.minReadyCost, cost);
                        check.ready++;
                    }
                    else if (!counted) { check.blockedPlatforms++; counted = true; }
                }
            }
            return check;
        }

        /// <summary>第 <paramref name="index"/> 波能否發射；可以時回傳 null。<paramref name="partial"/> = 只發射現在辦得到的部分。</summary>
        public string CannotFireReason(int index, bool partial)
        {
            if (mission == null || index < 0 || index >= mission.waves.Count) { return "FFF.Strike.NotReady".Translate(); }
            if (!mission.IsActive) { return "FFF.Strike.NotReady".Translate(); }
            if (!Active) { return "FFF.BVR.DeviceInactive".Translate(); }
            StrikeWave wave = mission.waves[index];
            if (!wave.HasPending) { return "FFF.Strike.WaveDone".Translate(); }
            // 人工版逐枚解出：本波的待發射導彈都解好了就能發射，不必等後面的波次
            if (wave.slots.Any(s => s.state == StrikeSlotState.Pending && !s.solved)) { return ComputingReason(); }
            WaveCheck check = CheckWave(wave);
            if (check.pending == 0) { return null; }   // 全部會被略過：發射即結算
            int free = StrikeFree;
            if (partial)
            {
                if (check.ready > 0 && free >= check.minReadyCost) { return null; }
            }
            else if (check.ready == check.pending && free >= check.channels)
            {
                return null;
            }
            if (check.ready < check.pending && (partial ? check.ready == 0 : true))
            {
                return "FFF.Strike.PlatformsNotReady".Translate(check.blockedPlatforms);
            }
            int release = Planner?.TicksUntilNextRelease(Side) ?? -1;
            return release > 0
                ? "FFF.Strike.NotEnoughChannelsRelease".Translate(free, partial && check.ready > 0 ? check.minReadyCost : check.channels, release.ToStringTicksToPeriod())
                : "FFF.Strike.NotEnoughChannels".Translate(free, partial && check.ready > 0 ? check.minReadyCost : check.channels);
        }

        /// <summary>
        /// 發射第 <paramref name="index"/> 波（§7）：永久性問題的導彈略過；其餘依平台分組排入漣波佇列，
        /// 同平台各枚相隔 <see cref="CompMissileLauncher_WorldTargeting.SalvoIntervalTicks"/>，每枚依發射配置占用導引通道。
        /// 部分發射時，平台未就緒或通道不足的導彈留在本波等待補射。回傳排入佇列的枚數。
        /// </summary>
        public int FireWave(int index, bool partial)
        {
            if (CannotFireReason(index, partial) != null) { return 0; }
            MapComponent_StrikePlanner planner = Planner;
            StrikeWave wave = mission.waves[index];
            int now = Find.TickManager.TicksGame;
            int start = now + 1;   // 第一枚在下一個 tick 發射，之後每枚間隔固定
            int free = StrikeFree;
            int queued = 0, skipped = 0;
            foreach (IGrouping<ThingWithComps, StrikeSlot> group in wave.slots.Where(s => s.state == StrikeSlotState.Pending)
                .GroupBy(s => s.launcher).ToList())
            {
                IStrikeLaunchSource launcher = StrikeLaunchSources.For(group.Key);
                int salvo = 0;
                foreach (StrikeSlot slot in group)
                {
                    string problem = PermanentProblem(slot, launcher);
                    if (problem != null)
                    {
                        Skip(slot, problem, planner);
                        skipped++;
                        continue;
                    }
                    int cost = StrikeRoundUtility.ChannelCost(slot);
                    if (!launcher.Active || (salvo == 0 && launcher.OnCooldown(now)) || free < cost) { continue; }
                    planner.Enqueue(new StrikeQueuedLaunch
                    {
                        console = parent,
                        missionId = mission.id,
                        wave = index,
                        slot = wave.slots.IndexOf(slot),
                        fireTick = start + salvo * launcher.SalvoIntervalTicks,
                        channelCost = cost,
                        salvoContinuation = salvo > 0,
                    });
                    slot.state = StrikeSlotState.Queued;
                    salvo++;
                    free -= cost;
                    queued++;
                }
            }
            if (queued > 0)
            {
                if (wave.launchedTick < 0) { wave.launchedTick = now; }
                mission.state = StrikeMissionState.Executing;
            }
            Messages.Message("FFF.Strike.Msg.WaveFired".Translate(mission.Label, index + 1, queued, skipped), parent,
                MessageTypeDefOf.NeutralEvent, false);
            TryFinish();
            return queued;
        }

        /// <summary>Gizmo／視窗的發射按鈕：不能發射時以拒絕訊息說明原因。</summary>
        public void TryFireFromUI(int index, bool partial)
        {
            string reason = CannotFireReason(index, partial);
            if (reason != null)
            {
                Messages.Message(reason, parent, MessageTypeDefOf.RejectInput, false);
                return;
            }
            FireWave(index, partial);
        }

        private void Skip(StrikeSlot slot, string reason, MapComponent_StrikePlanner planner)
        {
            slot.state = StrikeSlotState.Skipped;
            slot.skipReason = reason;
            planner?.Release(slot.round);
        }

        /// <summary>佇列到時由地圖管理器呼叫：發射這一枚，成功則掛上任務標記並開始導引期。</summary>
        public void ExecuteQueued(StrikeQueuedLaunch launch, MapComponent_StrikePlanner planner)
        {
            if (mission == null || mission.id != launch.missionId || launch.wave < 0 || launch.wave >= mission.waves.Count) { return; }
            List<StrikeSlot> slots = mission.waves[launch.wave].slots;
            if (launch.slot < 0 || launch.slot >= slots.Count) { return; }
            StrikeSlot slot = slots[launch.slot];
            if (slot.state != StrikeSlotState.Queued) { return; }

            int now = Find.TickManager.TicksGame;
            IStrikeLaunchSource launcher = slot.Source;
            if (launcher != null && launcher.OwnsRound(slot.round) && launcher.QueuedLaunchBlocked(now, launch.salvoContinuation))
            {
                // 暫時性問題（排隊期間斷電、被單發搶先進入冷卻）：留在本波等待補射
                slot.state = StrikeSlotState.Pending;
                Messages.Message("FFF.Strike.Msg.Deferred".Translate(mission.Label, slot.round.LabelShort, launch.wave + 1),
                    parent, MessageTypeDefOf.RejectInput, false);
                return;
            }
            string reason = null;
            WorldObject_OutgoingMissile track = launcher != null
                ? launcher.TryLaunch(mission.Target, slot.round, launch.salvoContinuation, out reason)
                : null;
            if (track != null)
            {
                planner.Release(slot.round);
                slot.state = StrikeSlotState.Launched;
                slot.track = track;
                slot.launchTick = now;
                track.strikeMissionId = mission.id;
                track.strikeWave = launch.wave;
                if (launch.channelCost > 0) { planner.AddGuidanceHold(Side, now + AirDefenseTuningDef.Current.strikeGuidanceTicks, launch.channelCost); }
                // 發射者：地面發射架記基地名稱，飛行器記機體名稱
                string launchedBy = launcher is CompMissileLauncher_WorldTargeting ? parent.Map?.Parent?.LabelCap ?? parent.LabelShort : launcher.Label;
                WorldComponent_StrikeReports.Current?.RecordLaunch(mission.id, launch.wave, mission.TargetLabel, launchedBy, mission.Label);
            }
            else
            {
                Skip(slot, reason ?? "FFF.Strike.Skip.RoundGone".Translate(), planner);
                Messages.Message("FFF.Strike.Msg.Skipped".Translate(mission.Label, slot.round?.LabelShort ?? "?", slot.skipReason),
                    parent, MessageTypeDefOf.RejectInput, false);
            }
            TryFinish();
        }

        /// <summary>沒有任何待發射或排隊中的導彈：任務結束，釋放保留，指揮台可規劃下一個任務。</summary>
        private void TryFinish()
        {
            if (mission == null || mission.AllSlots.Any(s => s.Open)) { return; }
            int launched = mission.AllSlots.Count(s => s.state == StrikeSlotState.Launched);
            int skipped = mission.AllSlots.Count(s => s.state == StrikeSlotState.Skipped);
            mission.state = StrikeMissionState.Completed;
            StrikeSorties.EndAll(mission, Planner);
            Planner?.ReleaseAll(mission.id);
            WorldComponent_StrikeReports.Current?.Close(mission.id);
            Messages.Message("FFF.Strike.Msg.Completed".Translate(mission.Label, launched, skipped), parent,
                MessageTypeDefOf.TaskCompletion, false);
            mission = null;
        }

        /// <summary>取消任務：移除佇列（釋放已訂通道）、釋放保留。已升空的導彈照常飛行。</summary>
        public void CancelMission(string messageKey = "FFF.Strike.Msg.Cancelled")
        {
            if (mission == null) { return; }
            MapComponent_StrikePlanner planner = Planner;
            planner?.DropQueued(mission.id);
            StrikeSorties.EndAll(mission, planner);
            planner?.ReleaseAll(mission.id);
            WorldComponent_StrikeReports.Current?.Close(mission.id);
            mission.state = StrikeMissionState.Cancelled;
            if (!messageKey.NullOrEmpty())
            {
                Messages.Message(messageKey.Translate(mission.Label), parent, MessageTypeDefOf.NeutralEvent, false);
            }
            mission = null;
        }

        // ==================================================================
        //  生命週期與顯示
        // ==================================================================

        public override void PostSpawnSetup(bool respawningAfterLoad)
        {
            base.PostSpawnSetup(respawningAfterLoad);
            MapComponent_StrikePlanner planner = Planner;
            if (planner == null) { return; }
            planner.consoles.Add(this);
            // 保留索引不存檔：讀檔後依任務重建
            if (mission != null)
            {
                foreach (StrikeSlot slot in mission.AllSlots.Where(s => s.Open && s.round != null))
                {
                    planner.TryReserve(slot.round, mission.id);
                }
                StrikeSorties.Rereserve(mission, planner);
            }
        }

        public override void PostDeSpawn(Map map, DestroyMode mode = DestroyMode.Vanish)
        {
            base.PostDeSpawn(map, mode);
            MapComponent_StrikePlanner planner = map?.GetComponent<MapComponent_StrikePlanner>();
            planner?.consoles.Remove(this);
            if (mission != null && mode != DestroyMode.WillReplace && !parent.BeingTransportedOnGravship)
            {
                planner?.DropQueued(mission.id);
                StrikeSorties.EndAll(mission, planner);
                planner?.ReleaseAll(mission.id);
                WorldComponent_StrikeReports.Current?.Close(mission.id);
                Messages.Message("FFF.Strike.Msg.ConsoleLost".Translate(mission.Label), MessageTypeDefOf.NegativeEvent, false);
                mission = null;
            }
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Deep.Look(ref mission, "strikeMission");
        }

        public string StateLabel
        {
            get
            {
                if (mission == null) { return string.Empty; }
                switch (mission.state)
                {
                    case StrikeMissionState.AwaitingComputation:
                        return Props.requiresComputation
                            ? "FFF.Strike.State.ComputingManual".Translate(ComputeProgress.ToStringPercent())
                            : "FFF.Strike.State.Computing".Translate(ComputeTicksLeft.ToStringTicksToPeriod());
                    case StrikeMissionState.Ready: return "FFF.Strike.State.Ready".Translate();
                    case StrikeMissionState.Executing:
                        return NeedsManualComputation
                            ? "FFF.Strike.State.ExecutingComputing".Translate(ComputeProgress.ToStringPercent())
                            : "FFF.Strike.State.Executing".Translate();
                    default: return mission.state.ToString();
                }
            }
        }

        public override string CompInspectStringExtra()
        {
            if (!parent.Spawned) { return null; }
            var sb = new StringBuilder();
            sb.Append("FFF.Strike.Inspect.Channels".Translate(StrikeFree, StrikeCapacity));
            if (mission != null)
            {
                sb.AppendLine();
                sb.Append("FFF.Strike.Inspect.Mission".Translate(mission.Label, mission.TargetLabel, StateLabel,
                    mission.AllSlots.Count(s => s.state == StrikeSlotState.Launched), mission.RoundCount));
                foreach (StrikeSortie s in mission.sorties.Where(x => x.Live)) { sb.AppendLine().Append(StrikeSorties.StatusLine(s)); }
            }
            return sb.ToString();
        }

        public override IEnumerable<Gizmo> CompGetGizmosExtra()
        {
            foreach (Gizmo g in base.CompGetGizmosExtra()) { yield return g; }
            if (parent.Faction != Faction.OfPlayer) { yield break; }

            if (mission == null)
            {
                var plan = new Command_Action
                {
                    defaultLabel = "FFF.Strike.Console.Plan".Translate(),
                    defaultDesc = "FFF.Strike.Console.PlanDesc".Translate(),
                    icon = StrikeTextures.Schedule,
                    action = BeginTargeting,
                };
                string reason = CannotPlanReason();
                if (reason != null) { plan.Disable(reason); }
                yield return plan;
                yield break;
            }

            // 手動起飛的出擊編組：整備好了就能按
            foreach (StrikeSortie s in mission.sorties.Where(x => x.Live && x.timing == SortieLaunchTiming.Manual && !x.launchOrdered && x.BeforeLaunch))
            {
                StrikeSortie sortie = s;
                var go = new Command_Action
                {
                    defaultLabel = "FFF.Aerocraft.Plan.LaunchNow".Translate(sortie.Label),
                    defaultDesc = "FFF.Aerocraft.Plan.LaunchNowDesc".Translate(),
                    icon = AerocraftTex.TakeOff,
                    action = () => sortie.launchOrdered = true,
                };
                if (sortie.stage != SortieStage.ReadyToLaunch) { go.Disable(StrikeSorties.StatusLine(sortie)); }
                yield return go;
            }

            yield return new Command_Action
            {
                defaultLabel = "FFF.Strike.Console.Open".Translate(),
                defaultDesc = "FFF.Strike.Console.OpenDesc".Translate(),
                icon = StrikeTextures.Schedule,
                action = () => Find.WindowStack.Add(new Dialog_StrikePlan(this, mission)),
            };

            int next = mission.NextWaveIndex;
            if (next >= 0)
            {
                var fire = new Command_Action
                {
                    defaultLabel = "FFF.Strike.Console.FireWave".Translate(next + 1),
                    defaultDesc = "FFF.Strike.Console.FireWaveDesc".Translate(),
                    icon = next == 0 ? StrikeTextures.LaunchSalvo : StrikeTextures.LaunchNextWave,
                    action = () => TryFireFromUI(next, Event.current != null && Event.current.shift),
                };
                string blocked = CannotFireReason(next, partial: false);
                if (blocked != null && CannotFireReason(next, partial: true) != null) { fire.Disable(blocked); }
                yield return fire;
            }

            yield return new Command_Action
            {
                defaultLabel = "FFF.Strike.Console.Cancel".Translate(),
                defaultDesc = "FFF.Strike.Console.CancelDesc".Translate(),
                icon = StrikeTextures.CancelMission,
                action = () => Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                    "FFF.Strike.Console.CancelConfirm".Translate(mission.Label), () => CancelMission(), destructive: true)),
            };

            if (DebugSettings.ShowDevGizmos && (NeedsManualComputation || mission.state == StrikeMissionState.AwaitingComputation))
            {
                yield return new Command_Action
                {
                    defaultLabel = "DEV: Finish firing solutions",
                    action = FinishComputation,
                };
            }
        }
    }
}
