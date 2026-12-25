using System.Linq;
using CombatExtended;
using Fortified;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace FortifiedCE
{
    /// <summary>
    /// CE 近防砲（<see cref="Building_CIWS_CE"/>）攔截 FFF 導彈的數值，掛在砲塔的 ThingDef 上；沒有掛就用這裡的預設值。
    /// <c>&lt;li Class="FortifiedCE.ModExtension_CEPointDefense"&gt;</c>
    /// </summary>
    public class ModExtension_CEPointDefense : DefModExtension
    {
        /// <summary>打滿一輪連射的攔截率；0 = 不攔導彈。彈匣不夠一輪時依實際發數等比降低。</summary>
        public float interceptChance = 0.10f;

        /// <summary>兩輪連射的間隔（ticks）。</summary>
        public int cooldownTicks = 60;

        /// <summary>爭取的末端接戰時間（ticks），見 <see cref="IMapAirEffector.TerminalWindowTicks"/>。</summary>
        public int terminalWindowTicks = 1200;

        /// <summary>朝天空射出的曳光彈（只是畫面）；null = FFF_Bullet_CEPointDefense。</summary>
        public ThingDef tracer;

        public static readonly ModExtension_CEPointDefense Default = new ModExtension_CEPointDefense();
    }

    /// <summary>
    /// 讓 CE 近防砲參與 FFF 的末端攔截。FFF 把來襲導彈收離地圖、放進防空波次，CE 的 verb 看不到它們。
    /// <para>
    /// 一輪連射的發數與射速沿用砲塔的 CIWS verb，逐發扣 CE 彈匣，全部打完才判定一次。連射期間 <see cref="TryFire"/>
    /// 回傳 false（框架不擲骰），最後一發才回傳 true。狀態不存檔：讀檔後中斷的連射重新開始。
    /// </para>
    /// 只打導彈；空投艙留給 CE 自己的 VerbCIWSSkyfaller。
    /// </summary>
    public class CEPointDefenseEffector : IMapAirEffector
    {
        private readonly Building_CIWS_CE turret;
        private int readyTick;
        private int nextShotTick;
        private int burstTargetId = -1;
        private int burstShots;
        private int shotsFired;

        public CEPointDefenseEffector(Building_CIWS_CE turret) { this.turret = turret; }

        public Thing Source => turret;

        private ModExtension_CEPointDefense Settings
            => turret.def.GetModExtension<ModExtension_CEPointDefense>() ?? ModExtension_CEPointDefense.Default;

        /// <summary>能用的 CIWS verb：CE 的總開關開啟、砲塔運作中，而且玩家沒有對這個 verb 停火。</summary>
        private VerbCIWS ActiveVerb => turret.GunCompEq?.AllVerbs.OfType<VerbCIWS>().FirstOrDefault(v => v.Active);

        private bool Bursting => burstTargetId >= 0;

        public bool Operational
            => Settings.interceptChance > 0f && ActiveVerb != null
               && (turret.MannableComp == null || turret.MannableComp.MannedNow)
               && !TurretHoldFireUtility.HoldingFire(turret)
               && (turret.isReloading || Rounds > 0);

        public int TerminalWindowTicks => Settings.terminalWindowTicks;

        /// <summary>彈匣裡的發數；沒有彈匣的砲塔視為無限。</summary>
        private int Rounds => CombatCompat.HasMagazine(turret) ? CombatCompat.Active.LoadedRounds(turret) : int.MaxValue;

        private static int FullBurst(VerbCIWS verb) => Mathf.Max(1, verb.verbProps.burstShotCount);

        private int ShotInterval => Mathf.Max(1, ActiveVerb?.verbProps.ticksBetweenBurstShots ?? 1);

        public bool CanFire(int now)
        {
            // 目標被別人攔下或落地：這一輪作廢，不判定。
            if (Bursting && now > nextShotTick + 5) { EndBurst(now); }
            if (!Operational || turret.isReloading || (turret.GetComp<CompStunnable>()?.StunHandler?.Stunned ?? false) || Rounds <= 0) { return false; }
            if (Bursting) { return now >= nextShotTick; }
            // 正在打地面目標或空投艙時不搶。
            return now >= readyTick && !turret.CurrentTarget.IsValid && turret.AttackVerb?.state != VerbState.Bursting;
        }

        public bool CanEngage(MapAirEngagement engagement)
        {
            AirDefenseTarget target = engagement.Target;
            if (target?.Missile == null || engagement.Domain != CombatDomainDefOf.Air) { return false; }
            if (Bursting) { return target.id == burstTargetId; }
            // 雷達波次的中過程也打，但只在自己的窗口內；末端與盤旋不限。
            if (engagement.Phase == MapAirPhase.Midcourse
                && engagement.TicksToImpact > TerminalTiming.CiwsWindow(TerminalWindowTicks, target.speed)) { return false; }

            VerbCIWS verb = ActiveVerb;
            if (verb == null || !engagement.ImpactCell.InHorDistOf(turret.Position, verb.verbProps.range)) { return false; }
            ThingDef def = engagement.Payload.def;
            return !verb.Props.Ignored.Contains(def) && !turret.IgnoredDefsSettings.Contains(def)
                && (turret.CompFireArc?.WithinFireArc(engagement.ImpactCell) ?? true);
        }

        public float HitChance(MapAirEngagement engagement)
        {
            VerbCIWS verb = ActiveVerb;
            if (verb == null) { return 0f; }
            int full = FullBurst(verb);
            int shots = Bursting ? burstShots : Mathf.Min(full, Rounds);
            float chance = Settings.interceptChance * shots / full * Mathf.Max(0f, FFF_AerospaceMod.Settings?.ciwsInterceptMultiplier ?? 1f);
            // 框架只在末端階段乘目標的末端倍率；這裡讓中過程階段的射擊也一樣難打彈道導彈。
            return engagement.Phase == MapAirPhase.Terminal ? chance : chance * CompTerminalCIWS.TargetFactor(engagement.Payload);
        }

        public bool TryFire(MapAirEngagement engagement, int now)
        {
            VerbCIWS verb = ActiveVerb;
            if (verb == null || !CanFire(now)) { return false; }
            if (!Bursting)
            {
                burstTargetId = engagement.Target.id;
                burstShots = Mathf.Min(FullBurst(verb), Rounds);
                shotsFired = 0;
            }
            if (CombatCompat.HasMagazine(turret) && !CombatCompat.Active.TryConsumeRounds(turret, 1)) { EndBurst(now); return false; }

            FireVisual(engagement, verb);
            shotsFired++;
            nextShotTick = now + ShotInterval;
            // 連射期間不讓砲塔自己開始打別的目標。
            turret.burstCooldownTicksLeft = Mathf.Max(turret.burstCooldownTicksLeft, ShotInterval + 1);
            if (shotsFired < burstShots) { return false; }
            EndBurst(now);
            return true;
        }

        private void EndBurst(int now)
        {
            burstTargetId = -1;
            readyTick = now + Mathf.Max(1, Settings.cooldownTicks);
        }

        private void FireVisual(MapAirEngagement engagement, VerbCIWS verb)
        {
            Map map = turret.Map;
            int window = TerminalTiming.CiwsWindow(TerminalWindowTicks, engagement.Target.speed);
            float approach = engagement.Loitering ? 1f : Mathf.Clamp01(1f - (float)engagement.TicksToImpact / Mathf.Max(1, window));
            IntVec3 cell = CompTerminalCIWS.AimCell(engagement.Target, turret.Position, map.Size, approach, shotsFired, burstShots,
                1f, 0.5f, 4, 4, engagement.Loitering);
            CombatCompat.FaceTurret(turret, new LocalTargetInfo(cell));
            verb.verbProps.soundCast?.PlayOneShot(new TargetInfo(turret.Position, map));
            FleckMaker.Static(turret.DrawPos, map, FleckDefOf.ShotFlash, verb.verbProps.muzzleFlashScale > 0f ? verb.verbProps.muzzleFlashScale : 9f);

            ThingDef tracer = Settings.tracer ?? DefDatabase<ThingDef>.GetNamedSilentFail("FFF_Bullet_CEPointDefense");
            if (tracer == null) { return; }
            var shot = (Projectile)GenSpawn.Spawn(tracer, turret.Position, map);
            shot.Launch(turret, turret.DrawPos, cell, cell, ProjectileHitFlags.None);
        }
    }

    /// <summary>
    /// 註冊與取消。有 <see cref="CompTerminalCIWS"/> 的砲塔已經走 FFF 自己的流程，不註冊，否則同一座砲會算兩次。
    /// </summary>
    [HarmonyPatch(typeof(Building_CIWS_CE))]
    public static class Patch_BuildingCIWS_Register
    {
        [HarmonyPostfix, HarmonyPatch(nameof(Building_CIWS_CE.SpawnSetup))]
        public static void SpawnSetup(Building_CIWS_CE __instance, Map map)
        {
            if (__instance.GetComp<CompTerminalCIWS>() != null) { return; }
            MapComponent_AirEffectors registry = map.GetComponent<MapComponent_AirEffectors>();
            if (registry != null && !registry.MapEffectors.Any(e => e.Source == __instance))
            {
                registry.RegisterMapEffector(new CEPointDefenseEffector(__instance));
            }
        }

        [HarmonyPrefix, HarmonyPatch(nameof(Building_CIWS_CE.DeSpawn))]
        public static void DeSpawn(Building_CIWS_CE __instance)
        {
            MapComponent_AirEffectors registry = __instance.Map?.GetComponent<MapComponent_AirEffectors>();
            IMapAirEffector mine = registry?.MapEffectors.FirstOrDefault(e => e is CEPointDefenseEffector && e.Source == __instance);
            if (mine != null) { registry.DeregisterMapEffector(mine); }
        }
    }
}
