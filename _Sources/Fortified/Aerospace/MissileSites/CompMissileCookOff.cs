using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 掛在 <see cref="MissilePartDef"/>（彈頭、載荷…）上的殉爆修正（原版 Def.modExtensions）。
    /// 沒掛的部件只透過自身的 explosionRadiusOffset / damageAmountOffset / damageDefOverride 影響殉爆
    ///（已含在 <see cref="MissileConfig.ExplosionRadius"/> 等有效數值裡）。
    /// Cook-off modifiers on a missile part (warhead, payload…). Parts without it only count through their regular offsets.
    /// </summary>
    public class MissileCookOffExtension : DefModExtension
    {
        /// <summary>殉爆半徑加成（格）。</summary>
        public float radiusOffset;

        /// <summary>殉爆半徑倍率。</summary>
        public float radiusFactor = 1f;

        /// <summary>殉爆傷害倍率。</summary>
        public float damageFactor = 1f;

        /// <summary>殉爆傷害類型（優先於彈頭的 damageDefOverride）。</summary>
        public DamageDef damageDef;

        /// <summary>起火機率（與平台設定取大者）。</summary>
        public float chanceToStartFire;

        /// <summary>殉爆後釋放的氣體（毒氣酬載等）。</summary>
        public GasType? postExplosionGasType;
    }

    /// <summary>
    /// 導彈平台殉爆：原版 <see cref="CompProperties_Explosive"/> 的欄位照用（startWickHitPointsPercent、wickTicks、
    /// explodeOnKilled、wickMessages…），威力改由平台上的導彈決定：
    ///   每枚導彈 r = 有效爆炸半徑（彈體 + 彈頭/載荷偏移 + <see cref="MissileCookOffExtension"/>），
    ///   總半徑 = missileRadiusFactor × √Σr²（面積相加），上限 maxExplosiveRadius；
    ///   傷害 = 最大單枚傷害 × damageFactor；傷害類型取半徑最大的那枚。
    /// 平台空著時半徑 0：原版不點引信、不爆炸。發射井類型把 startWickHitPointsPercent、missileRadiusFactor、maxExplosiveRadius 調低即可。
    /// 需要 tickerType Normal（原版 CompExplosive 的要求）。
    /// </summary>
    public class CompProperties_MissileCookOff : CompProperties_Explosive
    {
        /// <summary>導彈總半徑的倍率：殉爆不是正常引爆，通常小於 1；發射井（有裝甲與洩壓）更低。</summary>
        public float missileRadiusFactor = 0.8f;

        /// <summary>單枚導彈傷害的倍率。</summary>
        public float damageFactor = 1f;

        /// <summary>半徑上限。</summary>
        public float maxExplosiveRadius = 9.9f;

        /// <summary>讀不到構型的導彈（沒有 MissileItemExtension / CompMissileConfig）每枚的半徑。</summary>
        public float fallbackMissileRadius = 3f;

        public CompProperties_MissileCookOff()
        {
            compClass = typeof(CompMissileCookOff);
        }
    }

    /// <summary>
    /// 原版 <see cref="CompExplosive"/> 的子類：引信、音效、覆蓋圖、受傷判定都走原版；
    /// 只有最後的引爆換成依導彈構型算出的爆炸（原版 Detonate 只能用 def 上固定的傷害類型與數值）。
    /// 導彈來源：
    ///   - 容器（原版 <see cref="IThingHolder"/>：<see cref="Building_MissileRack"/> 本身或 <see cref="CompMissileRackStorage"/>）裡的導彈物品；
    ///   - 就地裝配的彈道發射井／發射塔（<see cref="CompMissileLauncher_Ballistic.IsLoaded"/> 時讀 <see cref="CompMissileConfig.config"/>）。
    /// 殉爆時導彈一併銷毀（發射井清空裝配），不會掉出完好的導彈。
    /// </summary>
    public class CompMissileCookOff : CompExplosive
    {
        private static readonly List<MissileConfig> tmpConfigs = new List<MissileConfig>();

        public CompProperties_MissileCookOff CookOffProps => (CompProperties_MissileCookOff)props;

        private ThingOwner StoredContainer
        {
            get
            {
                if (parent is IThingHolder holder && holder.GetDirectlyHeldThings() is ThingOwner own)
                {
                    return own;
                }
                List<ThingComp> comps = parent.AllComps;
                for (int i = 0; i < comps.Count; i++)
                {
                    if (comps[i] is IThingHolder compHolder && compHolder.GetDirectlyHeldThings() is ThingOwner owner)
                    {
                        return owner;
                    }
                }
                return null;
            }
        }

        private CompMissileConfig LoadedSiloConfig
        {
            get
            {
                CompMissileLauncher_Ballistic launcher = parent.TryGetComp<CompMissileLauncher_Ballistic>();
                if (launcher == null || !launcher.IsLoaded) { return null; }
                CompMissileConfig cfg = parent.TryGetComp<CompMissileConfig>();
                return cfg?.config?.body != null ? cfg : null;
            }
        }

        public int StoredMissileCount => (StoredContainer?.TotalStackCount ?? 0) + (LoadedSiloConfig != null ? 1 : 0);

        // ---------------- 威力 ----------------

        /// <summary>
        /// 列出每枚導彈的構型；讀不到構型的導彈以 null 佔位（用 fallbackMissileRadius）。
        /// </summary>
        private void CollectConfigs(List<MissileConfig> outConfigs)
        {
            outConfigs.Clear();
            ThingOwner container = StoredContainer;
            if (container != null)
            {
                for (int i = 0; i < container.Count; i++)
                {
                    Thing t = container[i];
                    MissileConfig cfg = MissileItemExtension.ConfigFor(t);
                    for (int n = 0; n < t.stackCount; n++) { outConfigs.Add(cfg); }
                }
            }
            CompMissileConfig silo = LoadedSiloConfig;
            if (silo != null) { outConfigs.Add(silo.config); }
        }

        private MissileCookOffYield ComputeYield()
        {
            CollectConfigs(tmpConfigs);
            MissileCookOffYield y = MissileCookOffYield.Compute(tmpConfigs, CookOffProps);
            tmpConfigs.Clear();
            return y;
        }

        /// <summary>原版 StartWick / Detonate 只看半徑是否 &gt; 0：空平台不點引信。</summary>
        private void RefreshRadius()
        {
            customExplosiveRadius = StoredMissileCount > 0 ? ComputeYield().radius : 0f;
        }

        // ---------------- 引爆 ----------------

        private void CookOff()
        {
            Map map = parent.MapHeld;
            IntVec3 cell = parent.PositionHeld;
            MissileCookOffYield y = ComputeYield();
            if (StoredMissileCount <= 0 || y.radius <= 0f || map == null)
            {
                StopWick();
                return;
            }

            // 導彈跟著炸掉：清空容器、清掉發射井的裝配。
            StoredContainer?.ClearAndDestroyContents();
            LoadedSiloConfig?.parent.TryGetComp<CompMissileLauncher_Ballistic>()?.NpcUnload();

            StopWick();
            if (!parent.Destroyed)
            {
                destroyedThroughDetonation = true;
                parent.Kill();
            }

            y.Detonate(cell, map, parent, Props);
        }

        public override void CompTick()
        {
            if (wickStarted)
            {
                if (StoredMissileCount <= 0)
                {
                    StopWick();
                    return;
                }
                // 原版 CompTick 先遞減再在 <= 0 時引爆：這一 tick 改由這裡引爆。
                if (wickTicksLeft <= 1)
                {
                    CookOff();
                    return;
                }
            }
            base.CompTick();
        }

        public override void PostPreApplyDamage(ref DamageInfo dinfo, out bool absorbed)
        {
            // 與原版致命一擊的引爆條件相同；原版會直接 Detonate，這裡改成 CookOff。
            if (Props.chanceNeverExplodeFromDamage < 1E-05f
                && parent.MapHeld != null
                && dinfo.Def.ExternalViolenceFor(parent)
                && dinfo.Amount >= parent.HitPoints
                && (Props.requiredDamageTypeToExplode == null || Props.requiredDamageTypeToExplode == dinfo.Def)
                && StoredMissileCount > 0)
            {
                CookOff();
                absorbed = parent.Destroyed;
                return;
            }
            customExplosiveRadius = 0f; // 原版致命分支在半徑 0 時什麼都不做
            base.PostPreApplyDamage(ref dinfo, out absorbed);
        }

        public override void PostPostApplyDamage(DamageInfo dinfo, float totalDamageDealt)
        {
            RefreshRadius();
            base.PostPostApplyDamage(dinfo, totalDamageDealt);
        }

        public override void PostDestroy(DestroyMode mode, Map previousMap)
        {
            // 原版在這裡依 explodeOnKilled 引爆；平台被其他方式擊毀時導彈已掉出容器，不再另外爆炸（掉出的導彈仍在原地）。
        }
    }

    /// <summary>
    /// 一堆導彈一起殉爆的威力：半徑取各彈半徑的平方和開根號（乘 <see cref="CompProperties_MissileCookOff.missileRadiusFactor"/>，有上限），
    /// 傷害取最大的一枚，傷害類型取半徑最大的那枚。發射平台與墜毀的飛行器共用。讀不到構型的導彈以 null 佔位（用 fallbackMissileRadius）。
    /// </summary>
    public struct MissileCookOffYield
    {
        public float radius;
        public int damage;
        public DamageDef damageDef;
        public float fireChance;
        public GasType? gas;

        public static MissileCookOffYield Compute(List<MissileConfig> configs, CompProperties_MissileCookOff p)
        {
            MissileCookOffYield y = new MissileCookOffYield { damage = -1, damageDef = p.explosiveDamageType, fireChance = p.chanceToStartFire };
            if (configs == null || configs.Count == 0) { return y; }

            float sumSq = 0f;
            float largest = -1f;
            int maxDamage = -1;
            for (int i = 0; i < configs.Count; i++)
            {
                MissileConfig cfg = configs[i];
                if (cfg?.body == null)
                {
                    sumSq += p.fallbackMissileRadius * p.fallbackMissileRadius;
                    if (p.fallbackMissileRadius > largest) { largest = p.fallbackMissileRadius; }
                    continue;
                }

                float r = cfg.ExplosionRadius;
                float dmg = cfg.DamageAmount;
                DamageDef def = cfg.DamageDef;
                for (int k = 0; k < cfg.parts.Count; k++)
                {
                    MissileCookOffExtension ext = cfg.parts[k]?.GetModExtension<MissileCookOffExtension>();
                    if (ext == null) { continue; }
                    r = (r + ext.radiusOffset) * ext.radiusFactor;
                    dmg *= ext.damageFactor;
                    if (ext.damageDef != null) { def = ext.damageDef; }
                    if (ext.chanceToStartFire > y.fireChance) { y.fireChance = ext.chanceToStartFire; }
                    if (ext.postExplosionGasType.HasValue) { y.gas = ext.postExplosionGasType; }
                }
                r = Mathf.Max(0.5f, r);
                sumSq += r * r;
                int dmgInt = Mathf.Max(1, Mathf.RoundToInt(dmg * p.damageFactor));
                if (dmgInt > maxDamage) { maxDamage = dmgInt; }
                if (r > largest)
                {
                    largest = r;
                    y.damageDef = def ?? p.explosiveDamageType;
                }
            }

            y.radius = Mathf.Min(p.missileRadiusFactor * Mathf.Sqrt(sumSq), p.maxExplosiveRadius);
            y.damage = maxDamage;
            return y;
        }

        /// <summary>在 <paramref name="cell"/> 引爆（特效、聲音與其他參數取自 <paramref name="p"/>）。</summary>
        public void Detonate(IntVec3 cell, Map map, Thing instigator, CompProperties_Explosive p)
        {
            if (map == null || radius <= 0f) { return; }
            if (p.explosionEffect != null)
            {
                Effecter effecter = p.explosionEffect.Spawn();
                effecter.Trigger(new TargetInfo(cell, map), new TargetInfo(cell, map));
                effecter.Cleanup();
            }
            GenExplosion.DoExplosion(cell, map, radius, damageDef ?? DamageDefOf.Bomb, instigator,
                damAmount: damage, armorPenetration: p.armorPenetrationBase, explosionSound: p.explosionSound,
                postExplosionGasType: gas, postExplosionGasAmount: p.postExplosionGasAmount,
                applyDamageToExplosionCellsNeighbors: p.applyDamageToExplosionCellsNeighbors,
                chanceToStartFire: fireChance, damageFalloff: p.damageFalloff,
                doVisualEffects: p.doVisualEffects, doSoundEffects: p.doSoundEffects, propagationSpeed: p.propagationSpeed);
        }
    }
}
