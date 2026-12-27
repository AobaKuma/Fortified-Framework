using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace Fortified
{
    /// <summary>
    /// 手持防空武器：掛在武器 ThingDef 上，持有者（機械體、無人機、殖民者、NPC）自動對地圖層的來襲目標開火。
    /// 雷達波次仍需要同陣營的搜索雷達；世界層已結算的末端導彈不需要。
    /// </summary>
    public class CompProperties_EquippedAirDefense : CompProperties
    {
        /// <summary>打滿一輪連射的基礎攔截率；彈匣不夠一輪時依實際發數等比降低。</summary>
        public float interceptChance = 0.25f;

        /// <summary>攔截率再乘持有者的射擊精度（<see cref="StatDefOf.ShootingAccuracyPawn"/>）。</summary>
        public bool useShooterAccuracy = true;

        /// <summary>落點與持有者的最大距離（格）；不大於 0 時用武器主要動詞的射程。</summary>
        public float rangeCells = -1f;

        /// <summary>爭取的末端接戰時間（ticks），見 <see cref="IMapAirEffector.TerminalWindowTicks"/>；也是中過程開始射擊的時機。</summary>
        public int terminalWindowTicks = 900;

        /// <summary>兩輪連射的間隔（ticks）。</summary>
        public int cooldownTicks = 120;

        public int shotsPerBurst = 5;

        public int ticksBetweenShots = 6;

        /// <summary>能攔截的領域；空 = 只有空中。</summary>
        public List<CombatDomainDef> domains;

        /// <summary>朝天空射出的曳光彈（只是畫面，不造成傷害）；null = 只有槍口閃光與音效。</summary>
        public ThingDef projectile;

        /// <summary>每發的音效；null = 武器主要動詞的 soundCast。</summary>
        public SoundDef fireSound;

        public CompProperties_EquippedAirDefense() { compClass = typeof(CompEquippedAirDefense); }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string error in base.ConfigErrors(parentDef)) { yield return error; }
            if (parentDef.equipmentType == EquipmentType.None)
            {
                yield return $"{nameof(CompProperties_EquippedAirDefense)} only works on equippable weapons (equipmentType is None)";
            }
            if (shotsPerBurst < 1) { yield return "shotsPerBurst must be at least 1"; }
            if (projectile != null && !typeof(Projectile).IsAssignableFrom(projectile.thingClass))
            {
                yield return $"projectile {projectile.defName} is not a Projectile";
            }
        }
    }

    /// <summary>
    /// 以持有者為 <see cref="Source"/> 的 <see cref="IMapAirEffector"/>。武器被裝備時不在地圖上，所以不用 PostSpawnSetup 註冊，
    /// 而是跟著裝備、卸下與持有者的生成、離場（<see cref="Patch_EquippedAirDefense_Pawn"/>；讀檔不會重發 Notify_Equipped）。
    /// <para>
    /// 一輪連射逐發表現與扣彈，全部打完才讓框架擲一次骰：連射期間 <see cref="TryFire"/> 回傳 false。
    /// 進行中的連射不存檔，讀檔後重新開始。
    /// </para>
    /// </summary>
    public class CompEquippedAirDefense : ThingComp, IMapAirEffector
    {
        // 下一發逾時這麼久沒打出去（目標被別人攔下、落地或持有者不能射擊），這一輪作廢。
        private const int BurstStaleTicks = 5;

        private int readyTick;

        private MapComponent_AirEffectors registry;
        private Pawn wielder;
        private int nextShotTick;
        private int burstTargetId = -1;
        private int burstShots;
        private int shotsFired;

        public CompProperties_EquippedAirDefense Props => (CompProperties_EquippedAirDefense)props;

        /// <summary>持有者。取消註冊後保留最後一位：打完即毀的武器在 <see cref="TryFire"/> 中卸下，框架之後還會讀它。</summary>
        public Thing Source => wielder;

        public int TerminalWindowTicks => Props.terminalWindowTicks;

        private bool Bursting => burstTargetId >= 0;

        private Verb PrimaryVerb => parent.GetComp<CompEquippable>()?.PrimaryVerb;

        private float Range => Props.rangeCells > 0f ? Props.rangeCells : PrimaryVerb?.verbProps.range ?? 0f;

        // ---- 註冊 ----

        internal void Register(Pawn pawn)
        {
            Deregister();
            if (pawn == null || !pawn.Spawned) { return; }
            wielder = pawn;
            // 功能沒開時沒有這個地圖元件。
            registry = pawn.Map.GetComponent<MapComponent_AirEffectors>();
            registry?.RegisterMapEffector(this);
        }

        internal void Deregister()
        {
            registry?.DeregisterMapEffector(this);
            registry = null;
            burstTargetId = -1;
        }

        public override void Notify_Equipped(Pawn pawn)
        {
            base.Notify_Equipped(pawn);
            Register(pawn);
        }

        public override void Notify_Unequipped(Pawn pawn)
        {
            base.Notify_Unequipped(pawn);
            Deregister();
        }

        // ---- 彈藥 ----

        /// <summary>武器的充能 Comp（例如 <see cref="CompProperties_WeaponReloadable"/>）；一輪連射用掉一次。</summary>
        private CompApparelVerbOwner_Charged Charges => parent.GetComp<CompApparelVerbOwner_Charged>();

        /// <summary>這一輪最多能打幾發：相容層彈匣（CE）看剩餘發數，充能武器看還有沒有充能，其他不限。</summary>
        private int RoundsAvailable
        {
            get
            {
                if (CombatCompat.HasMagazine(parent)) { return CombatCompat.Active.LoadedRounds(parent); }
                CompApparelVerbOwner_Charged charges = Charges;
                return charges == null || charges.RemainingCharges > 0 ? int.MaxValue : 0;
            }
        }

        // ---- IMapAirEffector ----

        public bool Operational
            => registry != null && wielder.Spawned && !wielder.DeadOrDowned && !wielder.InMentalState
               && wielder.Awake() && !wielder.IsSelfShutdown() && !wielder.stances.stunner.Stunned
               && !(wielder.Drafted && !wielder.drafter.FireAtWill)
               && !wielder.WorkTagIsDisabled(WorkTags.Violent)
               && RoundsAvailable > 0
               && !MissileImpactUtility.UnderThickRoof(wielder.Position, wielder.Map);

        public bool CanFire(int now)
        {
            if (Bursting && now > nextShotTick + BurstStaleTicks) { EndBurst(now); }
            if (!Operational) { return false; }
            if (Bursting) { return now >= nextShotTick; }
            // 正在瞄準、射擊或冷卻：地面目標優先。
            return now >= readyTick && !wielder.stances.FullBodyBusy;
        }

        public bool CanEngage(MapAirEngagement engagement)
        {
            AirDefenseTarget target = engagement.Target;
            if (Bursting) { return target.id == burstTargetId; }
            if (!CombatDomainUtility.Covers(Props.domains, target.domain)) { return false; }
            // 雷達波次的中過程也打，但要進入自己的窗口；末端與盤旋不限。
            if (engagement.Phase == MapAirPhase.Midcourse && engagement.TicksToImpact > Window(engagement)) { return false; }
            return engagement.ImpactCell.InHorDistOf(wielder.Position, Range);
        }

        public float HitChance(MapAirEngagement engagement)
        {
            int shots = Bursting ? burstShots : Mathf.Min(Props.shotsPerBurst, RoundsAvailable);
            float chance = Props.interceptChance * shots / Mathf.Max(1, Props.shotsPerBurst)
                * Mathf.Max(0f, FFF_AerospaceMod.Settings?.ciwsInterceptMultiplier ?? 1f);
            if (Props.useShooterAccuracy) { chance *= wielder.GetStatValue(StatDefOf.ShootingAccuracyPawn); }
            // 框架只在末端階段乘目標的末端倍率；中過程的射擊也一樣難打彈道導彈。
            return engagement.Phase == MapAirPhase.Terminal ? chance : chance * CompTerminalCIWS.TargetFactor(engagement.Payload);
        }

        public bool TryFire(MapAirEngagement engagement, int now)
        {
            if (!CanFire(now)) { return false; }
            if (!Bursting)
            {
                burstTargetId = engagement.Target.id;
                burstShots = Mathf.Min(Props.shotsPerBurst, RoundsAvailable);
                shotsFired = 0;
            }
            FireVisual(engagement);
            shotsFired++;
            nextShotTick = now + Mathf.Max(1, Props.ticksBetweenShots);
            bool finished = shotsFired >= burstShots;
            if (finished) { EndBurst(now); }
            // 扣彈放最後：CE 彈匣打空會開始換彈，打完即毀的武器會在這裡卸下。
            if (CombatCompat.HasMagazine(parent)) { CombatCompat.Active.TryConsumeRounds(parent, 1); }
            else if (finished) { Charges?.UsedOnce(); }
            return finished;
        }

        private int Window(MapAirEngagement engagement) => TerminalTiming.CiwsWindow(TerminalWindowTicks, engagement.Target.speed);

        private void EndBurst(int now)
        {
            burstTargetId = -1;
            readyTick = now + Mathf.Max(1, Props.cooldownTicks);
        }

        private void FireVisual(MapAirEngagement engagement)
        {
            Map map = wielder.Map;
            float approach = engagement.Loitering ? 1f : Mathf.Clamp01(1f - (float)engagement.TicksToImpact / Mathf.Max(1, Window(engagement)));
            IntVec3 cell = CompTerminalCIWS.AimCell(engagement.Target, wielder.Position, map.Size, approach, shotsFired, burstShots,
                1f, 0.5f, 4, 4, engagement.Loitering);

            Verb verb = PrimaryVerb;
            // 舉槍朝向天空；到下一發之前不移動，也不開始打地面目標。
            wielder.stances.SetStance(new Stance_Cooldown(Mathf.Max(1, Props.ticksBetweenShots) + 1, cell, verb));
            wielder.rotationTracker.FaceCell(cell);
            (Props.fireSound ?? verb?.verbProps.soundCast)?.PlayOneShot(new TargetInfo(wielder.Position, map));
            float flash = verb?.verbProps.muzzleFlashScale ?? 0f;
            FleckMaker.Static(wielder.DrawPos, map, FleckDefOf.ShotFlash, flash > 0f ? flash : 9f);

            if (Props.projectile == null) { return; }
            var shot = (Projectile)GenSpawn.Spawn(Props.projectile, wielder.Position, map);
            shot.Launch(wielder, wielder.DrawPos, cell, cell, ProjectileHitFlags.None);
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Values.Look(ref readyTick, "fffAirDefenseReadyTick");
        }
    }

    /// <summary>持有者生成（含讀檔）與離開地圖時，註冊或取消手上的 <see cref="CompEquippedAirDefense"/>。</summary>
    [HarmonyPatch(typeof(Pawn))]
    [HarmonyPatchCategory(FFF_AerospaceFeatures.MissilePatches)]
    public static class Patch_EquippedAirDefense_Pawn
    {
        [HarmonyPostfix, HarmonyPatch(nameof(Pawn.SpawnSetup))]
        public static void SpawnSetup(Pawn __instance)
        {
            List<ThingWithComps> held = __instance.equipment?.AllEquipmentListForReading;
            if (held == null) { return; }
            for (int i = 0; i < held.Count; i++) { held[i].GetComp<CompEquippedAirDefense>()?.Register(__instance); }
        }

        [HarmonyPrefix, HarmonyPatch(nameof(Pawn.DeSpawn))]
        public static void DeSpawn(Pawn __instance)
        {
            List<ThingWithComps> held = __instance.equipment?.AllEquipmentListForReading;
            if (held == null) { return; }
            for (int i = 0; i < held.Count; i++) { held[i].GetComp<CompEquippedAirDefense>()?.Deregister(); }
        }
    }
}
