using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.Sound;

namespace Fortified
{
    // ════════════════════════════════════════════════════════════
    //  共用：呼叫類效果器的派系、目標、回饋
    //  Shared by the "call something in" effectors: faction, targets, feedback
    // ════════════════════════════════════════════════════════════

    /// <summary>
    /// 呼叫類警報效果器（砲擊、援軍）的共用設定。
    /// Shared settings of the "call something in" alert effectors (fire mission, reinforcements).
    /// </summary>
    public abstract class CompProperties_AlertEffector_Summon : CompProperties_AlertEffector
    {
        /// <summary>
        /// 建築沒有派系時改用的派系（例如任務據點裡未歸屬的呼叫器）；兩者都沒有時，以玩家為敵人。
        /// Faction used when the building has none (e.g. an unowned caller on a quest site); with neither,
        /// the player counts as the enemy.
        /// </summary>
        public FactionDef fallbackFactionDef;

        /// <summary>觸發當下在呼叫器播的音效（預設開關聲）／特效。Played at the caller when it fires the call (default: flick switch).</summary>
        public SoundDef callSound;
        public EffecterDef callEffecter;

        /// <summary>
        /// 觸發訊息的 Keyed 鍵，{0} = 呼叫器名稱；空字串 = 不發訊息。未填時用各效果器的 FFF 預設鍵。
        /// Keyed key of the message sent on firing, {0} = the caller's label; empty = no message.
        /// Unset uses each effector's FFF default key.
        /// </summary>
        public string messageKey;
    }

    public abstract class CompAlertEffector_Summon : CompAlertEffector
    {
        private CompProperties_AlertEffector_Summon SummonProps => (CompProperties_AlertEffector_Summon)props;

        protected abstract string DefaultMessageKey { get; }

        /// <summary>建築的派系，否則 <see cref="CompProperties_AlertEffector_Summon.fallbackFactionDef"/>。The building's faction, else the fallback.</summary>
        protected Faction OwnFaction =>
            parent.Faction ?? (SummonProps.fallbackFactionDef == null ? null : Find.FactionManager.FirstFactionOfDef(SummonProps.fallbackFactionDef));

        /// <summary>活著、在地圖上、與 <paramref name="own"/> 敵對（沒有派系時：屬於玩家）。Alive, spawned, hostile to own (no faction: the player's).</summary>
        protected static bool IsHostileTarget(Pawn pawn, Faction own)
        {
            if (pawn == null || pawn.Dead || !pawn.Spawned) return false;
            return own == null ? pawn.Faction == Faction.OfPlayer : pawn.HostileTo(own);
        }

        /// <summary>播放呼叫音效／特效並發出訊息。Plays the call sound/effecter and sends the message.</summary>
        protected void PlayCallFeedback()
        {
            Map map = parent.Map;
            (SummonProps.callSound ?? SoundDefOf.FlickSwitch).PlayOneShot(new TargetInfo(parent.Position, map));
            SummonProps.callEffecter?.Spawn(parent.Position, map).Cleanup();

            string key = SummonProps.messageKey ?? DefaultMessageKey;
            if (!key.NullOrEmpty())
            {
                MessageTypeDef type = parent.Faction == Faction.OfPlayer ? MessageTypeDefOf.NeutralEvent : MessageTypeDefOf.ThreatBig;
                Messages.Message(key.Translate(parent.LabelCap), new LookTargets(parent), type);
            }
        }
    }

    // ════════════════════════════════════════════════════════════
    //  CompAlertEffector_AirSupport：警報 → 對範圍內敵人呼叫 AirSupportDef
    // ════════════════════════════════════════════════════════════

    /// <summary>
    /// 收到警報後挑一名範圍內的敵對 pawn，把它交給 <see cref="AirSupportDef"/>（砲擊、空襲）。
    /// 砲彈種類、發數、散布、延遲、來向都在 AirSupportDef 裡設定。
    /// On alarm, pick a hostile pawn in range and hand it to an <see cref="AirSupportDef"/> (fire mission, air strike).
    /// Projectile, count, spread, delay and direction of fire all live on the AirSupportDef.
    /// </summary>
    public class CompProperties_AlertEffector_AirSupport : CompProperties_AlertEffector_Summon
    {
        public AirSupportDef airSupportDef;

        /// <summary>從呼叫器算起找目標的半徑。Radius around the caller to look for targets in.</summary>
        public float targetSearchRadius = 30f;

        /// <summary>
        /// 跳過厚屋頂下的目標：flyOverhead 的砲彈會被厚屋頂擋掉。直射類支援可關掉。
        /// Skip targets under a thick roof: flyOverhead shells can't get through one. Turn off for direct-fire support.
        /// </summary>
        public bool skipThickRoofed = true;

        public CompProperties_AlertEffector_AirSupport()
        {
            compClass = typeof(CompAlertEffector_AirSupport);
        }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string e in base.ConfigErrors(parentDef)) yield return e;
            if (airSupportDef == null)
                yield return $"[FFF] {nameof(CompProperties_AlertEffector_AirSupport)} on {parentDef.defName}: airSupportDef is null.";
        }
    }

    public class CompAlertEffector_AirSupport : CompAlertEffector_Summon
    {
        public new CompProperties_AlertEffector_AirSupport Props => (CompProperties_AlertEffector_AirSupport)props;

        protected override string DefaultMessageKey => "FFF_Alert_AirSupport_Triggered";

        protected override void DoEffect()
        {
            if (!parent.Spawned || Props.airSupportDef == null) return;

            Map map = parent.Map;
            Faction own = OwnFaction;
            List<Pawn> targets = map.mapPawns.AllPawnsSpawned
                .Where(p => IsHostileTarget(p, own)
                            && p.Position.InHorDistOf(parent.Position, Props.targetSearchRadius)
                            && !(Props.skipThickRoofed && (map.roofGrid.RoofAt(p.Position)?.isThickRoof ?? false)))
                .ToList();
            if (targets.Count == 0) return;

            Props.airSupportDef.Trigger(parent, map, targets.RandomElement());
            PlayCallFeedback();
        }
    }

    // ════════════════════════════════════════════════════════════
    //  CompAlertEffector_RaidWave：警報 → 叫一波 RaidWave 援軍
    // ════════════════════════════════════════════════════════════

    /// <summary>
    /// 收到警報後透過 <see cref="RaidWaveDef"/> 叫一波援軍；每呼叫一次升級到下一波（GameComponent_RaidWave 記錄次數）。
    /// 兵力、派系、到場方式、延遲、信件都由 RaidWaveDef 與它的 quest 決定。
    /// On alarm, summon a wave through a <see cref="RaidWaveDef"/>; each call escalates to the next wave
    /// (GameComponent_RaidWave keeps the count). Squad, faction, arrival, delay and letters come from the RaidWaveDef.
    /// </summary>
    public class CompProperties_AlertEffector_RaidWave : CompProperties_AlertEffector_Summon
    {
        public RaidWaveDef raidWaveDef;

        /// <summary>
        /// 是否受 RaidWave 的全域冷卻限制。預設不受限：警報就是要叫人；但呼叫仍會刷新全域冷卻時間戳，
        /// 玩家自己的信標會跟著進冷卻。
        /// Whether to honour RaidWave's global cooldown. Off by default: an alarm should bring people; the call
        /// still stamps the global cooldown, so the player's own beacons go on cooldown too.
        /// </summary>
        public bool respectCooldown = false;

        public CompProperties_AlertEffector_RaidWave()
        {
            compClass = typeof(CompAlertEffector_RaidWave);
        }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string e in base.ConfigErrors(parentDef)) yield return e;
            if (raidWaveDef == null)
                yield return $"[FFF] {nameof(CompProperties_AlertEffector_RaidWave)} on {parentDef.defName}: raidWaveDef is null.";
        }
    }

    public class CompAlertEffector_RaidWave : CompAlertEffector_Summon
    {
        public new CompProperties_AlertEffector_RaidWave Props => (CompProperties_AlertEffector_RaidWave)props;

        protected override string DefaultMessageKey => "FFF_Alert_RaidWave_Triggered";

        protected override void DoEffect()
        {
            if (!parent.Spawned || Props.raidWaveDef == null) return;

            RaidWaveWorker worker = Props.raidWaveDef.Worker;
            if (Props.respectCooldown && !worker.CanResolve().Accepted) return;

            worker.Resolve(parent.Map);
            PlayCallFeedback();
        }
    }
}
