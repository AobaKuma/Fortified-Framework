using AirCombatEventKind = Fortified.AirCombatEventKind;
using AirCombatEvents = Fortified.AirCombatEvents;
using AirDefenseStat = Fortified.AirDefenseStat;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Fortified
{

    /// <summary>
    /// 單兵防空導彈發射具（docs/三代裝備體系_實作計畫.md §10 C10）。
    /// 與 DMS 拋棄式發射器同為腰帶層 Apparel；彈藥用原版 <see cref="CompApparelReloadable"/> 裝填（ammoDef = 輕型防空導彈，一發一枚）。
    /// </summary>
    public class CompProperties_ManPortableSAM : CompProperties_ApparelReloadable
    {
        /// <summary>防空發射的預設升空 def（thingClass 應為 <see cref="Projectile_MissileLaunch"/>）：裝填導彈的彈體沒有 launchProjectile 時使用；沒設定則不能發射。</summary>
        public ThingDef interceptorSkyfaller;

        /// <summary>原地瞄準鎖定時間（ticks）。</summary>
        public int aimTicks = 90;

        /// <summary>兩次防空發射之間的冷卻（ticks）。單兵發射不占火控通道，以冷卻限制射速。</summary>
        public int cooldownTicks = 300;

        /// <summary>攔截彈飛行時間（ticks）：期間目標標記為已接戰，其他攔截器不重複射擊。</summary>
        public int interceptorTravelTicks = 180;

        /// <summary>目標預計落點與裝備者的最大距離（格）。</summary>
        public float maxRangeCells = 40f;

        /// <summary>只接戰剩餘時間不超過此值的目標（ticks）。</summary>
        public int maxEtaTicks = 2400;

        /// <summary>
        /// 末端窗口（ticks）：已結束世界層飛行、正在俯衝的來襲導彈，原本只有 CIWS 能接戰（沒有 CIWS 就直接落地）。
        /// 地圖上有玩家裝備者能接戰時，裝備者的陣營也算末端防禦方，波次至少保留這麼久，讓裝備者來得及瞄準與發射。
        /// 要大於 aimTicks 加上攔截彈飛出地圖的時間。
        /// </summary>
        public int terminalWindowTicks = 600;

        /// <summary>導引頭參數：沿用火控雷達的命中率公式（隱身對衝、速度懲罰、導引時間）。</summary>
        public CompProperties_FireControlRadar seeker;

        public string uiIconPath;

        /// <summary>
        /// 除 <see cref="CompProperties_ApparelReloadable.ammoDef"/> 外也能裝填的彈藥（如輕型巡飛彈）。
        /// 原版自動裝填只找 ammoDef；這些彈藥經 <see cref="FloatMenuOptionProvider_ManPortableSAMReload"/> 手動裝入。
        /// </summary>
        public List<ThingDef> extraAmmoDefs = new List<ThingDef>();

        public CompProperties_ManPortableSAM()
        {
            compClass = typeof(CompManPortableSAM);
        }

        public override System.Collections.Generic.IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string e in base.ConfigErrors(parentDef)) { yield return e; }
            string launchError = MissileProjectileMaker.LaunchDefError(interceptorSkyfaller, "interceptorSkyfaller");
            if (launchError != null) { yield return launchError; }
        }
    }

    /// <summary>
    /// 可對 BVR 目標發射攔截彈的單兵發射具。繼承原版 <see cref="CompApparelReloadable"/>：
    /// 對地射擊（原版 Verb_LaunchProjectile）與防空 Gizmo 共用同一組裝填彈數，裝填走原版「裝填」工作。
    ///
    /// 裝填時原版會銷毀彈藥物品，所以由 <see cref="Patch_ManPortableSAMReload"/> 先記下該枚導彈的裝配設定（彈體、戰鬥部），
    /// 發射時取最後裝入的一枚；沒有紀錄的彈數（出廠滿彈、開發者裝填）用彈藥的預設構型。
    ///
    /// 只接戰本地圖 <see cref="MapComponent_AirDefense"/> 的波次（地圖內空投與已進入末端的世界導彈），
    /// 防禦方須是裝備者的陣營；不占火控通道，但需要雷達網提供的航跡。
    /// </summary>
    public class CompManPortableSAM : CompApparelReloadable
    {
        private int cooldownUntil;

        /// <summary>已裝入導彈的裝配設定，後進先出；數量不超過剩餘彈數。</summary>
        private List<MissileConfig> loadedConfigs = new List<MissileConfig>();

        private MissileConfig reloadingConfig;
        private int chargesBeforeReload;

        public new CompProperties_ManPortableSAM Props => (CompProperties_ManPortableSAM)props;

        public bool OnCooldown => Find.TickManager.TicksGame < cooldownUntil;

        private Texture2D iconInt;
        private Texture2D Icon
        {
            get
            {
                if (iconInt == null)
                {
                    iconInt = !Props.uiIconPath.NullOrEmpty()
                        ? ContentFinder<Texture2D>.Get(Props.uiIconPath, false)
                        : parent.def.uiIcon;
                }
                return iconInt;
            }
        }

        /// <summary>裝備者身上的單兵發射具；沒有為 null。</summary>
        public static CompManPortableSAM WornBy(Pawn pawn)
        {
            List<Apparel> worn = pawn?.apparel?.WornApparel;
            if (worn == null) { return null; }
            for (int i = 0; i < worn.Count; i++)
            {
                CompManPortableSAM comp = worn[i].GetComp<CompManPortableSAM>();
                if (comp != null) { return comp; }
            }
            return null;
        }

        /// <summary>下一發的裝配設定（副本）：最後裝入的一枚，否則彈藥的預設構型。</summary>
        public MissileConfig NextConfig
        {
            get
            {
                if (loadedConfigs.Count > 0) { return loadedConfigs[loadedConfigs.Count - 1].Clone(); }
                MissileBodyDef body = BodyOfDef(Props.ammoDef);
                return body != null ? MissileConfig.NewWithDefaults(body) : null;
            }
        }

        /// <summary>下一發的彈藥物品：最後裝入那枚的彈體屬於哪個 <see cref="CompProperties_ManPortableSAM.extraAmmoDefs"/>，否則 ammoDef。</summary>
        public ThingDef NextAmmoDef
        {
            get
            {
                if (loadedConfigs.Count > 0 && !Props.extraAmmoDefs.NullOrEmpty())
                {
                    MissileBodyDef body = loadedConfigs[loadedConfigs.Count - 1].body;
                    for (int i = 0; i < Props.extraAmmoDefs.Count; i++)
                    {
                        if (BodyOfDef(Props.extraAmmoDefs[i]) == body) { return Props.extraAmmoDefs[i]; }
                    }
                }
                return Props.ammoDef;
            }
        }

        /// <summary>
        /// 玩家能對它下令：殖民者，以及被當成玩家控制的亞人處理的非人形單位（例如 Exosuit Framework 的無人機體，它不是殖民者）。
        /// </summary>
        private static bool PlayerControlled(Pawn pawn)
            => pawn.IsColonistPlayerControlled || pawn.IsColonySubhumanPlayerControlled;

        /// <summary>
        /// 能擔任末端防禦方：裝備者是玩家控制、在地圖上、沒倒下，且下一發能防空（冷卻中也算）。
        /// 只算玩家：NPC 不會使用發射具，算進去只會讓來襲導彈晚一點落地。
        /// </summary>
        public bool ReadyForTerminalDefense
        {
            get
            {
                Pawn pawn = Wearer;
                return pawn != null && pawn.Spawned && !pawn.Downed && PlayerControlled(pawn)
                    && Props.interceptorSkyfaller != null && RemainingCharges > 0
                    && MissileRoleExtension.RoleOf(NextAmmoDef) != MissileRole.Strike;
            }
        }

        /// <summary>地圖上能擔任末端防禦方的單兵發射具（<see cref="ReadyForTerminalDefense"/>）。</summary>
        public static IEnumerable<CompManPortableSAM> TerminalDefendersOn(Map map)
        {
            if (map == null) { yield break; }
            // 不只看殖民者名單：無人機體不在裡面。
            IReadOnlyList<Pawn> pawns = map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer);
            for (int i = 0; i < pawns.Count; i++)
            {
                CompManPortableSAM comp = WornBy(pawns[i]);
                if (comp != null && comp.ReadyForTerminalDefense) { yield return comp; }
            }
        }

        public bool CanLoad(ThingDef def) => def != null && (def == Props.ammoDef || Props.extraAmmoDefs.Contains(def));

        private static MissileBodyDef BodyOfDef(ThingDef def)
            => def?.GetCompProperties<CompProperties_MissileConfig>()?.defaultBody
               ?? def?.GetModExtension<MissileItemExtension>()?.body;

        /// <summary>可接戰的目標：本陣營防禦、未被攔截彈占用、在射程與時間內。</summary>
        public IEnumerable<AirDefenseTarget> EngageableTargets(Pawn pawn)
        {
            MapComponent_AirDefense combat = pawn?.Map?.GetComponent<MapComponent_AirDefense>();
            if (combat == null) { yield break; }
            int now = Find.TickManager.TicksGame;
            foreach (AirDefenseWave wave in combat.Waves)
            {
                if (wave.defenderFaction != pawn.Faction) { continue; }
                int eta = wave.tickToImpact - now;
                if (eta <= 0 || eta > Props.maxEtaTicks) { continue; }
                foreach (AirDefenseTarget target in wave.targets)
                {
                    if (target.midcourseEngagedUntil > now) { continue; }
                    if (target.position.DistanceTo(pawn.Position) > Props.maxRangeCells) { continue; }
                    if (Props.seeker != null && !Props.seeker.InAltitudeEnvelope(target.altitude)) { continue; }
                    yield return target;
                }
            }
        }

        private static AirDefenseWave WaveOf(MapComponent_AirDefense combat, AirDefenseTarget target)
            => combat?.Waves.FirstOrDefault(w => w.targets.Contains(target));

        /// <summary>命中率：導引頭公式 × 彈體攔截係數 × 射手射擊精度，再加戰鬥部攔截加成。</summary>
        public float HitChance(Pawn pawn, AirDefenseTarget target, int eta)
        {
            if (Props.seeker == null) { return 0f; }
            float chance = CompFireControlRadar.ComputeHitChance(Props.seeker, target, eta);
            MissileConfig cfg = NextConfig;
            chance *= cfg?.InterceptHitFactor ?? 1f;
            chance *= pawn.GetStatValue(StatDefOf.ShootingAccuracyPawn);
            MissilePartDef warhead = cfg?.PartFor(MissilePartCategoryDefOf.Warhead);
            if (warhead?.warheadEffect != null)
            {
                chance += warhead.warheadEffect.InterceptBonus(cfg.PayloadCapacity);
            }
            return AirDefenseHooks.MapStat(AirDefenseStat.HitChance, Mathf.Clamp01(chance), pawn.Map, pawn.Faction, target.Payload, cfg, pawn, eta);
        }

        /// <summary>發射前的共同檢查；回傳 null 表示可以發射，否則為停用理由。</summary>
        public string CannotFireReason(Pawn pawn)
        {
            if (pawn == null || !pawn.Spawned || pawn.Downed || pawn != Wearer) { return "FFF.ManPortableSAM.NotReady".Translate(); }
            if (!CanBeUsed(out string reason)) { return reason.NullOrEmpty() ? "FFF.ManPortableSAM.NotReady".Translate().ToString() : reason; }
            ThingDef next = NextAmmoDef;
            if (MissileRoleExtension.RoleOf(next) == MissileRole.Strike)
            {
                return "FFF.ManPortableSAM.CannotIntercept".Translate(next.label);
            }
            if (OnCooldown)
            {
                return "FFF.MissileLauncher.LaunchCooldown".Translate(
                    (cooldownUntil - Find.TickManager.TicksGame).ToStringTicksToPeriod());
            }
            return null;
        }

        public override IEnumerable<Gizmo> CompGetWornGizmosExtra()
        {
            foreach (Gizmo g in base.CompGetWornGizmosExtra())
            {
                // 每種彈藥各有一個對地射擊動詞，只顯示下一發彈藥的那個。
                if (g is Command_VerbTarget cmd && cmd.verb is Verb_LaunchManPortableMissile v && !v.MatchesLoadedAmmo) { continue; }
                yield return g;
            }
            Pawn pawn = Wearer;
            if (pawn == null || !PlayerControlled(pawn)) { yield break; }

            Command_Action command = new Command_Action
            {
                defaultLabel = "FFF.ManPortableSAM.Fire".Translate(),
                defaultDesc = "FFF.ManPortableSAM.FireDesc".Translate(LabelRemaining),
                icon = Icon,
                action = () => OpenTargetMenu(pawn)
            };
            string reason = CannotFireReason(pawn);
            if (reason == null && pawn.WorkTagIsDisabled(WorkTags.Violent))
            {
                reason = "IsIncapableOfViolenceLower".Translate(pawn.LabelShort, pawn).CapitalizeFirst() + ".";
            }
            if (reason == null && !EngageableTargets(pawn).Any())
            {
                reason = "FFF.ManPortableSAM.NoTargets".Translate();
            }
            if (reason != null) { command.Disable(reason); }
            yield return command;
        }

        private void OpenTargetMenu(Pawn pawn)
        {
            MapComponent_AirDefense combat = pawn.Map?.GetComponent<MapComponent_AirDefense>();
            int now = Find.TickManager.TicksGame;
            List<FloatMenuOption> options = new List<FloatMenuOption>();
            foreach (AirDefenseTarget target in EngageableTargets(pawn).ToList())
            {
                AirDefenseWave wave = WaveOf(combat, target);
                if (wave == null) { continue; }
                int eta = wave.tickToImpact - now;
                string label = "FFF.ManPortableSAM.TargetOption".Translate(
                    target.Payload?.LabelShortCap ?? "?",
                    eta.ToStringTicksToPeriod(),
                    HitChance(pawn, target, eta).ToStringPercent());
                int id = target.id;
                options.Add(new FloatMenuOption(label, () =>
                {
                    Job job = JobMaker.MakeJob(FFF_MissileDefOf.FFF_FireManPortableSAM, pawn);
                    job.count = id;
                    pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                }));
            }
            if (options.Count > 0) { Find.WindowStack.Add(new FloatMenu(options)); }
        }

        /// <summary>
        /// 對指定目標發射：消耗一發裝填彈、生成攔截彈（命中與否在它離開地圖時擲骰）、起算冷卻。
        /// 失敗時回傳 false 與理由（目標已消失、已被其他攔截彈占用、彈藥用完…）。
        /// </summary>
        public bool TryFire(Pawn pawn, int targetId, out string failReason)
        {
            failReason = CannotFireReason(pawn);
            if (failReason != null) { return false; }
            MapComponent_AirDefense combat = pawn.Map.GetComponent<MapComponent_AirDefense>();
            AirDefenseTarget target = combat?.GetTarget(targetId);
            AirDefenseWave wave = WaveOf(combat, target);
            int now = Find.TickManager.TicksGame;
            if (target == null || wave == null || wave.tickToImpact <= now || target.midcourseEngagedUntil > now)
            {
                failReason = "FFF.ManPortableSAM.TargetLost".Translate();
                return false;
            }
            if (Props.interceptorSkyfaller == null)
            {
                failReason = "FFF.BVR.DeviceInactive".Translate();
                return false;
            }

            float chance = HitChance(pawn, target, wave.tickToImpact - now);
            if (!AirDefenseHooks.MapAllows(AirCombatEventKind.InterceptorLaunched, pawn.Map, pawn.Faction, target.Payload, NextConfig, pawn, chance))
            {
                failReason = "FFF.BVR.EngagementVetoed".Translate();
                return false;
            }
            // 升空外觀與尾焰隨裝填導彈的彈體；沒有 launchProjectile 時退回 interceptorSkyfaller。
            ThingDef launchDef = NextConfig?.body?.launchProjectile ?? Props.interceptorSkyfaller;
            // 升空後轉向來襲方位；經發射排程錯開生成。
            float? heading = MissileProjectileMaker.IncomingBearing(target, pawn.Position);
            MapComponent_MissileLaunchQueue.Launch(pawn.Map, new PendingMissileLaunch
            {
                def = launchDef,
                cell = pawn.Position,
                rotation = pawn.Rotation,
                launcher = pawn,
                interceptor = true,
                targetId = target.id,
                hitChance = chance,
                hasHeading = heading != null,
                heading = heading ?? 0f,
            });
            target.midcourseEngagedUntil = now + Props.interceptorTravelTicks;
            target.lockUntil = -1;
            AirCombatEvents.Raise(AirDefenseHooks.MapEvent(AirCombatEventKind.InterceptorLaunched, pawn.Map, pawn.Faction, target.Payload,
                NextConfig, pawn, chance));

            UsedOnce();
            cooldownUntil = now + Props.cooldownTicks;
            return true;
        }

        /// <summary>每發（對地射擊或防空）消耗一發：彈出最後裝入的設定。</summary>
        public override void UsedOnce()
        {
            base.UsedOnce();
            if (loadedConfigs.Count > 0) { loadedConfigs.RemoveAt(loadedConfigs.Count - 1); }
            while (loadedConfigs.Count > RemainingCharges) { loadedConfigs.RemoveAt(0); }
        }

        internal void BeginReload(Thing ammo)
        {
            reloadingConfig = MissileItemExtension.ConfigFor(ammo);
            chargesBeforeReload = RemainingCharges;
        }

        internal void EndReload()
        {
            if (reloadingConfig != null)
            {
                for (int i = chargesBeforeReload; i < RemainingCharges; i++)
                {
                    loadedConfigs.Add(reloadingConfig.Clone());
                }
            }
            while (loadedConfigs.Count > RemainingCharges) { loadedConfigs.RemoveAt(0); }
            reloadingConfig = null;
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Values.Look(ref cooldownUntil, "manPortableSamCooldownUntil", 0);
            Scribe_Collections.Look(ref loadedConfigs, "manPortableSamLoadedConfigs", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && loadedConfigs == null)
            {
                loadedConfigs = new List<MissileConfig>();
            }
        }
    }

    /// <summary>原版裝填會銷毀彈藥物品；先記下它的裝配設定，裝填完成後按實際增加的彈數存入發射具。</summary>
    [HarmonyPatch(typeof(CompApparelReloadable), nameof(CompApparelReloadable.ReloadFrom))]
    [HarmonyPatchCategory(FFF_AerospaceFeatures.MissilePatches)]
    public static class Patch_ManPortableSAMReload
    {
        public static void Prefix(CompApparelReloadable __instance, Thing ammo)
        {
            (__instance as CompManPortableSAM)?.BeginReload(ammo);
        }

        public static void Postfix(CompApparelReloadable __instance)
        {
            (__instance as CompManPortableSAM)?.EndReload();
        }
    }

    /// <summary>原地瞄準 <see cref="CompProperties_ManPortableSAM.aimTicks"/> 後發射；目標 id 放在 job.count。</summary>
    public class JobDriver_FireManPortableSAM : JobDriver
    {
        private CompManPortableSAM Launcher => CompManPortableSAM.WornBy(pawn);

        private AirDefenseTarget Target => pawn.Map?.GetComponent<MapComponent_AirDefense>()?.GetTarget(job.count);

        public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOn(() => Launcher == null || Target == null);

            Toil aim = Toils_General.Wait(Launcher?.Props.aimTicks ?? 90);
            aim.WithProgressBarToilDelay(TargetIndex.A);
            aim.handlingFacing = true;
            aim.tickAction = () =>
            {
                AirDefenseTarget target = Target;
                if (target != null) { pawn.rotationTracker.FaceCell(target.position); }
            };
            yield return aim;

            Toil fire = ToilMaker.MakeToil("FFF_FireManPortableSAM");
            fire.initAction = () =>
            {
                CompManPortableSAM launcher = Launcher;
                if (launcher == null) { return; }
                if (!launcher.TryFire(pawn, job.count, out string reason) && pawn.Faction == Faction.OfPlayer)
                {
                    Messages.Message(reason, pawn, MessageTypeDefOf.RejectInput, false);
                }
            };
            fire.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return fire;
        }
    }

    /// <summary>單兵發射具的對地射擊動詞屬性：<see cref="ammoDef"/> 為此動詞發射的彈藥；空 = 任何彈藥都可用。</summary>
    public class VerbProperties_ManPortableMissile : VerbProperties
    {
        public ThingDef ammoDef;

        /// <summary>本圖再入（<see cref="Verb_LaunchManPortableLoiter"/>）：導引頭只在指定點周圍這個半徑（格）內找目標。</summary>
        public float seekRadius = 12f;

        /// <summary>本圖再入：升空彈離開畫面後，再過多少 tick 再入。</summary>
        public int reentryDelayTicks = 90;
    }

    /// <summary>
    /// 單兵發射具的對地射擊：只在下一發彈藥是 <see cref="VerbProperties_ManPortableMissile.ammoDef"/> 時可用，
    /// 讓防空導彈與巡飛彈各用自己的投射物與射程；不符的動詞 Gizmo 由 <see cref="CompManPortableSAM"/> 隱藏。
    /// </summary>
    public class Verb_LaunchManPortableMissile : Verb_LaunchProjectile
    {
        public bool MatchesLoadedAmmo
        {
            get
            {
                ThingDef ammo = (verbProps as VerbProperties_ManPortableMissile)?.ammoDef;
                return ammo == null || !(DirectOwner is CompManPortableSAM launcher) || launcher.NextAmmoDef == ammo;
            }
        }

        public override bool Available() => base.Available() && MatchesLoadedAmmo;
    }

    /// <summary>
    /// 單兵發射的巡飛彈（DMSE docs/輕型巡飛彈_單兵發射與再入.md）：不直射投射物，改從射手位置垂直升空，
    /// <see cref="VerbProperties_ManPortableMissile.reentryDelayTicks"/> 後在指定點附近落回本圖；
    /// 導引頭只在 <see cref="VerbProperties_ManPortableMissile.seekRadius"/> 內找目標，找到就進入 BVR 末端俯衝，
    /// 找不到就盤旋（盤旋飛控），盤旋用完落在指定點。
    /// 下一發彈藥的彈體沒有升空彈或落地導彈 def 時，照原版射出 defaultProjectile。射手在厚岩頂下不能發射。
    /// </summary>
    public class Verb_LaunchManPortableLoiter : Verb_LaunchManPortableMissile
    {
        private VerbProperties_ManPortableMissile Props => verbProps as VerbProperties_ManPortableMissile;

        private CompManPortableSAM Launcher => DirectOwner as CompManPortableSAM;

        private bool UnderThickRoof => caster != null && caster.Spawned && MissileImpactUtility.UnderThickRoof(caster.Position, caster.Map);

        public override bool ValidateTarget(LocalTargetInfo target, bool showMessages = true)
        {
            if (UnderThickRoof)
            {
                if (showMessages)
                {
                    Messages.Message("FFF.ManPortableSAM.ThickRoof".Translate(), caster, MessageTypeDefOf.RejectInput, false);
                }
                return false;
            }
            return base.ValidateTarget(target, showMessages);
        }

        protected override bool TryCastShot()
        {
            CompManPortableSAM launcher = Launcher;
            MissileConfig config = launcher?.NextConfig;
            MissileBodyDef body = config?.body;
            if (body?.launchProjectile == null || body.incomingSkyfaller == null || !caster.Spawned)
            {
                return base.TryCastShot();
            }
            if (UnderThickRoof) { return false; }
            Map map = caster.Map;
            IntVec3 aim = currentTarget.Cell;
            if (!aim.IsValid || !aim.InBounds(map)) { return false; }

            MapComponent_MissileLaunchQueue.Launch(map, new PendingMissileLaunch
            {
                def = body.launchProjectile,
                cell = caster.Position,
                rotation = caster.Rotation,
                launcher = caster,
                reentry = new LocalReentry
                {
                    config = config,
                    incomingDef = body.incomingSkyfaller,
                    aimCell = aim,
                    seekRadius = Props?.seekRadius ?? 12f,
                    origin = caster.Position,
                    faction = caster.Faction,
                    launcher = caster,
                    delayTicks = Props?.reentryDelayTicks ?? 90,
                },
            });
            // 原版 Verb_LaunchProjectile 在發射時扣一發；這裡不走原版，自己扣（同時彈出這一發的裝配設定）。
            launcher.UsedOnce();
            return true;
        }
    }

    /// <summary>原版「裝填」選單只認 ammoDef；為 <see cref="CompProperties_ManPortableSAM.extraAmmoDefs"/> 補上右鍵裝填選項。</summary>
    public class FloatMenuOptionProvider_ManPortableSAMReload : FloatMenuOptionProvider
    {
        protected override bool Drafted => true;

        protected override bool Undrafted => true;

        protected override bool Multiselect => false;

        // 人形機兵也能穿發射具；沒穿的機械體在 GetOptionsFor 就會略過。
        protected override bool MechanoidCanDo => true;

        public override IEnumerable<FloatMenuOption> GetOptionsFor(Thing clickedThing, FloatMenuContext context)
        {
            Pawn pawn = context.FirstSelectedPawn;
            CompManPortableSAM launcher = CompManPortableSAM.WornBy(pawn);
            if (launcher == null || clickedThing.def == launcher.Props.ammoDef || !launcher.CanLoad(clickedThing.def)) { yield break; }

            string text = "Reload".Translate(launcher.parent.Named("GEAR"), clickedThing.def.Named("AMMO")) + " (" + launcher.LabelRemaining + ")";
            if (!pawn.CanReach(clickedThing, PathEndMode.ClosestTouch, Danger.Deadly))
            {
                yield return new FloatMenuOption(text + ": " + "NoPath".Translate().CapitalizeFirst(), null);
                yield break;
            }
            if (!launcher.NeedsReload(allowForcedReload: true))
            {
                yield return new FloatMenuOption(text + ": " + "ReloadFull".Translate(), null);
                yield break;
            }
            if (clickedThing.stackCount < launcher.MinAmmoNeeded(allowForcedReload: true) || !pawn.CanReserve(clickedThing))
            {
                yield return new FloatMenuOption(text + ": " + "ReloadNotEnough".Translate(), null);
                yield break;
            }
            List<Thing> chosenAmmo = new List<Thing> { clickedThing };
            yield return RimWorld.FloatMenuUtility.DecoratePrioritizedTask(new FloatMenuOption(text, () =>
            {
                pawn.jobs.TryTakeOrderedJob(JobGiver_Reload.MakeReloadJob(launcher, chosenAmmo), JobTag.Misc);
            }), pawn, clickedThing);
        }
    }
}
