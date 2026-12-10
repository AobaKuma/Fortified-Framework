using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    // ============================================================
    //  分段引爆（Staged Detonation）
    //  把 FFF 既有的複合爆炸（ModExtension_CompositeExplosion 的 CompositeExplosion）與
    //  爆炸觸發的地圖狀態（ModExtension_ExpolsionWithConditions 的 Condition）搬到導彈部件上：
    //  每一段在落地後 countdown 個 tick 引爆（0 = 立即），延遲段由 MapComponent_DelayedPayloads 計時並存檔。
    //  referenceCapacity > 0 時半徑隨載荷容量縮放（N / referenceCapacity）。
    //  酬載槽用 PayloadEffect_StagedDetonation，戰鬥部槽用 WarheadEffect_StagedDetonation，邏輯共用 StagedDetonationUtility。
    //  核彈（PayloadEffect_Nuclear）是酬載版加上熱閃光與瞬發輻射。
    // ============================================================

    /// <summary>分段引爆的設定（戰鬥部與酬載兩個版本都實作）。</summary>
    public interface IStagedDetonation
    {
        List<CompositeExplosion> Stages { get; }
        List<Condition> Conditions { get; }
        float ReferenceCapacity { get; }
        EffecterDef ExplosionEffect { get; }
        ThingDef CraterDef { get; }
        float FlashIntensity { get; }
        bool PenetratesRoof { get; }
    }

    public static class StagedDetonationUtility
    {
        public static float RadiusScale(IStagedDetonation s, float N)
            => s.ReferenceCapacity > 0f ? Mathf.Max(0.25f, N / s.ReferenceCapacity) : 1f;

        public static float ScaledRadius(IStagedDetonation s, float radius, float N)
            => Mathf.Clamp(radius * RadiusScale(s, N), 0.5f, GenRadial.MaxRadialPatternRadius - 1f);

        /// <summary>效果器、閃光、地圖狀態、各段爆炸（立即段當場、延遲段排程）、彈坑。<paramref name="afterImmediate"/> 在立即段之後、彈坑之前呼叫。</summary>
        public static void Run(IStagedDetonation s, MissileImpactContext context, Thing instigator, Action afterImmediate = null)
        {
            Map map = context.Map;
            IntVec3 center = context.Center;
            float N = context.PayloadCapacity;
            MissilePartDef sourcePart = FindSourcePart(s);

            if (s.ExplosionEffect != null)
            {
                Effecter effecter = s.ExplosionEffect.Spawn();
                effecter.Trigger(new TargetInfo(center, map), new TargetInfo(center, map));
                effecter.Cleanup();
            }
            if (s.FlashIntensity > 0f && map.weatherManager?.eventHandler != null)
            {
                map.weatherManager.eventHandler.AddEvent(new WeatherEvent_MissileFlash(map, s.FlashIntensity,
                    new Vector2(Rand.Range(-4f, 4f), Rand.Range(-4f, 0f))));
            }
            if (s.Conditions != null)
            {
                foreach (Condition condition in s.Conditions) { TryStartCondition(map, condition); }
            }

            List<CompositeExplosion> stages = s.Stages;
            for (int i = 0; stages != null && i < stages.Count; i++)
            {
                CompositeExplosion stage = stages[i];
                if (stage == null) { continue; }
                if (stage.countdown <= 0 || sourcePart == null)
                {
                    DoStage(s, stage, center, map, N, instigator, sourcePart);
                }
                else
                {
                    MapComponent_DelayedPayloads.Schedule(map, new DelayedPayloadStage
                    {
                        part = sourcePart, fromWarhead = sourcePart.warheadEffect == s, stageIndex = i,
                        ticksLeft = stage.countdown, center = center, capacity = N, instigator = instigator,
                    });
                }
            }

            afterImmediate?.Invoke();
            SpawnCrater(s.CraterDef, center, map);
        }

        /// <summary>引爆一段；延遲段由 <see cref="MapComponent_DelayedPayloads"/> 回呼。</summary>
        public static void DoStage(IStagedDetonation s, CompositeExplosion stage, IntVec3 center, Map map, float N,
            Thing instigator, MissilePartDef sourcePart)
        {
            if (stage == null || map == null || !center.InBounds(map) || stage.damamgeDef == null) { return; }
            var old = MissileExplosion.SetSources(sourcePart);
            try { MissileExplosion.DoComposite(center, map, ScaledRadius(s, stage.radius, N), stage, instigator); }
            finally { MissileExplosion.RestoreSources(old); }
        }

        /// <summary>目前正在套用的部件（<see cref="MissileImpactUtility"/> 設定的來源）中，裝著這個效果的那個。</summary>
        private static MissilePartDef FindSourcePart(IStagedDetonation s)
        {
            foreach (Def def in MissileExplosion.CurrentSources)
            {
                if (def is MissilePartDef part && (part.payloadEffect == s || part.warheadEffect == s)) { return part; }
            }
            return DefDatabase<MissilePartDef>.AllDefsListForReading.FirstOrDefault(p => p.payloadEffect == s || p.warheadEffect == s);
        }

        private static void SpawnCrater(ThingDef craterDef, IntVec3 center, Map map)
        {
            if (craterDef == null) { return; }
            if (!GenAdj.OccupiedRect(center, Rot4.North, craterDef.size).InBounds(map)) { return; }
            if (!GenConstruct.CanPlaceBlueprintAt(craterDef, center, Rot4.North, map).Accepted) { return; }
            GenSpawn.Spawn(craterDef, center, map, WipeMode.Vanish);
        }

        private static void TryStartCondition(Map map, Condition condition)
        {
            if (condition?.conditionDef == null || Rand.Range(1, 101) > condition.percent) { return; }
            if (map.gameConditionManager.ConditionIsActive(condition.conditionDef)) { return; }
            GameCondition cond = GameConditionMaker.MakeCondition(condition.conditionDef, condition.duration.RandomInRange);
            map.gameConditionManager.RegisterCondition(cond);
        }

        public static string Describe(IStagedDetonation s, float N, string pre)
        {
            StringBuilder sb = new StringBuilder();
            if (!pre.NullOrEmpty()) { sb.Append(pre); }
            if (s.Stages != null)
            {
                foreach (CompositeExplosion stage in s.Stages)
                {
                    if (stage?.damamgeDef == null) { continue; }
                    if (sb.Length > 0) { sb.Append("\n"); }
                    string when = stage.countdown <= 0
                        ? "FFF.Card.Payload.StageNow".Translate().ToString()
                        : "FFF.Card.Payload.StageDelay".Translate(stage.countdown.ToStringSecondsFromTicks()).ToString();
                    int amount = stage.amount > 0 ? stage.amount : stage.damamgeDef.defaultDamage;
                    sb.Append("FFF.Card.Payload.Stage".Translate(when, ScaledRadius(s, stage.radius, N).ToString("0.#"),
                        amount, stage.damamgeDef.label));
                }
            }
            if (s.Conditions != null && s.Conditions.Count > 0)
            {
                string list = string.Join(", ", s.Conditions.Where(c => c?.conditionDef != null)
                    .Select(c => c.conditionDef.label + " (" + (c.percent / 100f).ToStringPercent() + ")"));
                sb.Append("\n").Append("FFF.Card.Payload.Conditions".Translate(list));
            }
            if (s.PenetratesRoof) { sb.Append("\n").Append("FFF.Card.Payload.PenetratesRoof".Translate()); }
            return sb.ToString();
        }

        public static IEnumerable<string> ConfigErrors(IStagedDetonation s, MissilePartDef parent, string owner)
        {
            if (s.Stages == null || s.Stages.Count == 0) { yield return $"{parent?.defName}: {owner} has no stages"; yield break; }
            for (int i = 0; i < s.Stages.Count; i++)
            {
                if (s.Stages[i]?.damamgeDef == null) { yield return $"{parent?.defName}: stage {i} has no damamgeDef"; }
            }
        }
    }

    /// <summary>酬載槽的分段引爆。</summary>
    public class PayloadEffect_StagedDetonation : PayloadEffect, IStagedDetonation
    {
        /// <summary>依序引爆的各段爆炸；countdown = 落地後的延遲（tick）。</summary>
        public List<CompositeExplosion> stages = new List<CompositeExplosion>();
        /// <summary>引爆時依機率觸發的地圖狀態（落塵、核冬天、電磁脈衝…）；同種狀態已在進行時不重複觸發。</summary>
        public List<Condition> conditions;
        /// <summary>&gt; 0：半徑乘以 N / referenceCapacity；0 = 不縮放。</summary>
        public float referenceCapacity = 0f;
        /// <summary>引爆瞬間在爆心播放的效果器（例如原版 GiantExplosion）。</summary>
        public EffecterDef explosionEffect;
        /// <summary>爆心留下的彈坑（例如 CraterMedium）；不可放置時略過。</summary>
        public ThingDef craterDef;
        /// <summary>天空閃光強度（0–1）；0 = 不追加閃光。</summary>
        public float flashIntensity = 1f;
        public bool penetratesThickRoof = false;

        List<CompositeExplosion> IStagedDetonation.Stages => stages;
        List<Condition> IStagedDetonation.Conditions => conditions;
        float IStagedDetonation.ReferenceCapacity => referenceCapacity;
        EffecterDef IStagedDetonation.ExplosionEffect => explosionEffect;
        ThingDef IStagedDetonation.CraterDef => craterDef;
        float IStagedDetonation.FlashIntensity => flashIntensity;
        bool IStagedDetonation.PenetratesRoof => penetratesThickRoof;

        public override bool PenetratesThickRoof => penetratesThickRoof;

        public float ScaledRadius(float radius, float N) => StagedDetonationUtility.ScaledRadius(this, radius, N);

        public override void Apply(MissileImpactContext context)
        {
            if (context.Map == null || !context.Center.InBounds(context.Map)) { return; }
            Thing instigator = context.Instigator ?? MissileImpactUtility.Instigator;
            PreDetonate(context, instigator);
            StagedDetonationUtility.Run(this, context, instigator, () => PostDetonate(context, instigator));
        }

        /// <summary>主爆炸之前的效果（核閃光等）。</summary>
        protected virtual void PreDetonate(MissileImpactContext context, Thing instigator) { }

        /// <summary>立即段之後的效果。</summary>
        protected virtual void PostDetonate(MissileImpactContext context, Thing instigator) { }

        public override string EffectDescription(float N) => StagedDetonationUtility.Describe(this, N, PreEffectDescription(N));

        protected virtual string PreEffectDescription(float N) => null;

        public override IEnumerable<string> ConfigErrors(MissilePartDef parent)
            => StagedDetonationUtility.ConfigErrors(this, parent, GetType().Name);
    }

    /// <summary>
    /// 戰鬥部槽的分段引爆：在主彈體爆炸之後追加各段（例如低當量彈頭的衝擊波與延燒）。
    /// 欄位與 <see cref="PayloadEffect_StagedDetonation"/> 相同。
    /// </summary>
    public class WarheadEffect_StagedDetonation : WarheadEffect, IStagedDetonation
    {
        public List<CompositeExplosion> stages = new List<CompositeExplosion>();
        public List<Condition> conditions;
        public float referenceCapacity = 0f;
        public EffecterDef explosionEffect;
        public ThingDef craterDef;
        public float flashIntensity = 1f;
        public bool penetratesThickRoof = false;

        List<CompositeExplosion> IStagedDetonation.Stages => stages;
        List<Condition> IStagedDetonation.Conditions => conditions;
        float IStagedDetonation.ReferenceCapacity => referenceCapacity;
        EffecterDef IStagedDetonation.ExplosionEffect => explosionEffect;
        ThingDef IStagedDetonation.CraterDef => craterDef;
        float IStagedDetonation.FlashIntensity => flashIntensity;
        bool IStagedDetonation.PenetratesRoof => penetratesThickRoof;

        public override bool PenetratesThickRoof => penetratesThickRoof;

        public override void Apply(MissileImpactContext context)
        {
            if (context.Map == null || !context.Center.InBounds(context.Map)) { return; }
            StagedDetonationUtility.Run(this, context, context.Instigator ?? MissileImpactUtility.Instigator);
        }

        public override string EffectDescription(float N) => StagedDetonationUtility.Describe(this, N, null);

        public override IEnumerable<string> ConfigErrors(MissilePartDef parent)
            => StagedDetonationUtility.ConfigErrors(this, parent, GetType().Name);
    }

    // ============================================================
    //  核彈（Nuclear）
    //  分段：火球 → 衝擊波 → 熱輻射延燒；前置效果：
    //  · 熱閃光：視線內、無屋頂的生物受燒傷，空曠地面依機率起火（隨距離衰減，牆擋得住）。
    //  · 瞬發輻射：半徑內的血肉生物累積毒素（輻射病），屋頂減半、厚岩頂完全遮蔽，毒素抗性照算。
    //  落塵、核冬天等長期後果交給 conditions。
    // ============================================================
    public class PayloadEffect_Nuclear : PayloadEffect_StagedDetonation
    {
        public float flashRadius = 20f;
        public int flashBurnDamage = 40;
        public float flashIgniteChance = 0.12f;

        public float radiationRadius = 16f;
        /// <summary>爆心的毒素累積量（0–1），往外線性遞減。</summary>
        public float radiationSeverity = 0.8f;
        /// <summary>一般屋頂下的輻射倍率；厚岩頂下為 0。</summary>
        public float roofShielding = 0.5f;

        protected override void PreDetonate(MissileImpactContext context, Thing instigator)
        {
            Map map = context.Map;
            IntVec3 center = context.Center;
            float N = context.PayloadCapacity;
            float flashR = ScaledRadius(flashRadius, N);
            float radR = ScaledRadius(radiationRadius, N);
            float maxR = Mathf.Max(flashR, radR);

            List<Pawn> pawns = map.mapPawns.AllPawnsSpawned
                .Where(p => !p.Dead && p.Position.InHorDistOf(center, maxR))
                .ToList();
            foreach (Pawn pawn in pawns)
            {
                if (pawn.Dead || !pawn.Spawned) { continue; }
                float dist = pawn.Position.DistanceTo(center);
                RoofDef roof = pawn.Position.GetRoof(map);

                if (dist <= radR && pawn.RaceProps.IsFlesh)
                {
                    float severity = radiationSeverity * (1f - dist / radR);
                    if (roof != null) { severity *= roof.isThickRoof ? 0f : roofShielding; }
                    severity *= Mathf.Max(0f, 1f - pawn.GetStatValue(StatDefOf.ToxicResistance));
                    if (severity > 0.001f) { HealthUtility.AdjustSeverity(pawn, HediffDefOf.ToxicBuildup, severity); }
                }

                if (dist <= flashR && roof == null && GenSight.LineOfSight(center, pawn.Position, map, skipFirstCell: true))
                {
                    int damage = Mathf.RoundToInt(flashBurnDamage * (1f - dist / flashR));
                    if (damage > 0)
                    {
                        MissileDirectDamage.Apply(pawn, new DamageInfo(DamageDefOf.Burn, damage,
                            MissileExplosion.DirectArmorPenetration(0f, DamageDefOf.Burn), -1f, instigator), center);
                    }
                }
            }

            if (flashIgniteChance > 0f)
            {
                foreach (IntVec3 cell in GenRadial.RadialCellsAround(center, flashR, true))
                {
                    if (!cell.InBounds(map) || cell.Roofed(map)) { continue; }
                    float chance = flashIgniteChance * (1f - cell.DistanceTo(center) / flashR);
                    if (Rand.Chance(chance)) { FireUtility.TryStartFireIn(cell, map, Rand.Range(0.3f, 0.9f), instigator); }
                }
            }
        }

        protected override string PreEffectDescription(float N)
            => "FFF.Card.Payload.Nuclear".Translate(ScaledRadius(flashRadius, N).ToString("0.#"), flashBurnDamage,
                ScaledRadius(radiationRadius, N).ToString("0.#"), radiationSeverity.ToStringPercent());
    }

    // ============================================================
    //  子母彈酬載（Cluster Bomblets）
    //  WarheadEffect_ClusterBomblets 的酬載槽版本：真的生成子彈藥 Projectile，逐枚落地。
    //  欄位與戰鬥部版本相同，兩邊的設定值可以直接互相搬。
    // ============================================================
    public class PayloadEffect_ClusterBomblets : PayloadEffect
    {
        public ThingDef projectile;
        public int clusterBurstCount = 6;
        public float countPerCapacity = 1f;
        public float forceMissingRange = 6f;
        public int maxCount = 60;
        public bool correctNeutralGoodwill = true;
        public int goodwillPenalty = 10;

        public int BombletCount(float N)
            => ClusterBombletUtility.Count(clusterBurstCount, countPerCapacity, maxCount, N);

        public override string EffectDescription(float N)
            => ClusterBombletUtility.Describe(BombletCount(N), projectile, forceMissingRange, correctNeutralGoodwill, goodwillPenalty);

        public override void Apply(float N, IntVec3 center, Map map, Faction attacker)
            => ClusterBombletUtility.Release(projectile, BombletCount(N), forceMissingRange, center, map, attacker,
                correctNeutralGoodwill, goodwillPenalty);

        public override IEnumerable<string> ConfigErrors(MissilePartDef parent)
            => ClusterBombletUtility.ConfigErrors(projectile, parent, nameof(PayloadEffect_ClusterBomblets));
    }

    /// <summary>子母彈戰鬥部與酬載共用的撒佈邏輯。</summary>
    public static class ClusterBombletUtility
    {
        public static int Count(int baseCount, float perCapacity, int maxCount, float N)
            => Mathf.Clamp(baseCount + Mathf.FloorToInt(Mathf.Max(0f, N) * perCapacity), 1, Mathf.Max(1, maxCount));

        public static string Describe(int count, ThingDef projectile, float range, bool correctGoodwill, int goodwillPenalty)
        {
            string s = "FFF.Card.Warhead.ClusterBomblets".Translate(count,
                projectile != null ? projectile.LabelCap.ToString() : "?", range.ToString("0.#"));
            if (correctGoodwill && goodwillPenalty != 0)
            {
                s += " " + "FFF.Card.Warhead.ClusterGoodwill".Translate(Mathf.Abs(goodwillPenalty));
            }
            return s;
        }

        public static void Release(ThingDef projectile, int count, float range, IntVec3 center, Map map, Faction attacker,
            bool correctGoodwill, int goodwillPenalty)
        {
            if (projectile == null || map == null || !center.InBounds(map)) { return; }

            List<IntVec3> cells = GenRadial.RadialCellsAround(center, range, true).Where(c => c.InBounds(map)).ToList();
            if (cells.Count == 0) { return; }

            Thing launcher = MissileImpactUtility.Instigator;
            Vector3 origin = center.ToVector3Shifted();
            for (int i = 0; i < count; i++)
            {
                IntVec3 target = cells.RandomElement();
                Projectile shell = (Projectile)GenSpawn.Spawn(projectile, center, map, WipeMode.Vanish);
                shell.Launch(launcher ?? (Thing)shell, origin,
                    new LocalTargetInfo(target), new LocalTargetInfo(target),
                    (ProjectileHitFlags)(-1));
            }

            // 只有玩家的彈才動聲望：敵方打來的子母彈炸到中立勢力，不該由玩家買單。同一勢力只扣一次。
            if (correctGoodwill && attacker != null && attacker.IsPlayer && goodwillPenalty != 0)
            {
                HashSet<Faction> done = new HashSet<Faction>();
                foreach (IntVec3 cell in cells)
                {
                    foreach (Thing thing in cell.GetThingList(map))
                    {
                        if (!(thing is Pawn pawn) || pawn.Dead || pawn.Faction == null || pawn.Faction.IsPlayer) { continue; }
                        if (FactionUtility.HostileTo(pawn.Faction, attacker) || !done.Add(pawn.Faction)) { continue; }
                        pawn.Faction.TryAffectGoodwillWith(attacker, -Mathf.Abs(goodwillPenalty), true, false);
                    }
                }
            }
        }

        public static IEnumerable<string> ConfigErrors(ThingDef projectile, MissilePartDef parent, string owner)
        {
            if (projectile == null)
            {
                yield return $"{owner} 未指定 projectile（{parent?.defName}）。";
            }
            else if (!typeof(Projectile).IsAssignableFrom(projectile.thingClass))
            {
                yield return $"{owner}.projectile={projectile.defName} 不是 Projectile 子類。";
            }
        }
    }

    // ============================================================
    //  延遲段計時（存檔）
    // ============================================================
    public class DelayedPayloadStage : IExposable
    {
        public MissilePartDef part;
        /// <summary>這段屬於部件的戰鬥部效果（否則是酬載效果）。</summary>
        public bool fromWarhead;
        public int stageIndex;
        public int ticksLeft;
        public IntVec3 center;
        public float capacity;
        public Thing instigator;

        public void ExposeData()
        {
            if (Scribe.mode == LoadSaveMode.Saving && instigator != null && (instigator.Destroyed || !instigator.Spawned))
            {
                instigator = null;
            }
            Scribe_Defs.Look(ref part, "part");
            Scribe_Values.Look(ref fromWarhead, "fromWarhead");
            Scribe_Values.Look(ref stageIndex, "stageIndex");
            Scribe_Values.Look(ref ticksLeft, "ticksLeft");
            Scribe_Values.Look(ref center, "center");
            Scribe_Values.Look(ref capacity, "capacity");
            Scribe_References.Look(ref instigator, "instigator");
        }

        public void Fire(Map map)
        {
            IStagedDetonation effect = fromWarhead ? part?.warheadEffect as IStagedDetonation : part?.payloadEffect as IStagedDetonation;
            if (effect?.Stages == null || stageIndex < 0 || stageIndex >= effect.Stages.Count) { return; }
            StagedDetonationUtility.DoStage(effect, effect.Stages[stageIndex], center, map, capacity, instigator, part);
        }
    }

    public class MapComponent_DelayedPayloads : MapComponent
    {
        private List<DelayedPayloadStage> pending = new List<DelayedPayloadStage>();

        public MapComponent_DelayedPayloads(Map map) : base(map) { }

        public static void Schedule(Map map, DelayedPayloadStage stage)
        {
            MapComponent_DelayedPayloads comp = map?.GetComponent<MapComponent_DelayedPayloads>();
            if (comp == null) { stage.Fire(map); return; }
            comp.pending.Add(stage);
        }

        public override void MapComponentTick()
        {
            if (pending.Count == 0) { return; }
            List<DelayedPayloadStage> due = null;
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                if (--pending[i].ticksLeft > 0) { continue; }
                (due ??= new List<DelayedPayloadStage>()).Add(pending[i]);
                pending.RemoveAt(i);
            }
            if (due == null) { return; }
            for (int i = due.Count - 1; i >= 0; i--) { due[i].Fire(map); }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref pending, "pending", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                pending ??= new List<DelayedPayloadStage>();
                pending.RemoveAll(s => s?.part == null);
            }
        }
    }
}
