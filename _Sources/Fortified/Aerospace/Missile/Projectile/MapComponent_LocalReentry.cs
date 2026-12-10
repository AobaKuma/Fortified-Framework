using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 本圖再入（DMSE docs/軍刀單兵發射_升空再入計畫.md §3.2）：從地圖上垂直升空的導彈，經過一段爬升／巡航後
    /// 在射手指定點 <see cref="aimCell"/> 附近重新進入同一張地圖。導引頭只在 <see cref="seekRadius"/> 內找目標；
    /// 找到就交給 BVR 末端，找不到而有盤旋飛控就盤旋，盤旋用完落在指定點。
    /// </summary>
    public class LocalReentry : IExposable
    {
        public MissileConfig config;

        /// <summary>再入的落地導彈 def（彈體的 incomingSkyfaller）。</summary>
        public ThingDef incomingDef;

        public IntVec3 aimCell = IntVec3.Invalid;
        public float seekRadius;

        /// <summary>發射位置：再入從這一側飛來；太近時垂直落下。</summary>
        public IntVec3 origin = IntVec3.Invalid;

        public Faction faction;

        /// <summary>傷害歸因（射手）；存檔時已摧毀則為 null。</summary>
        public Thing launcher;

        /// <summary>升空彈離開畫面後，再過多少 tick 再入。</summary>
        public int delayTicks;

        /// <summary>排定再入的 tick（<see cref="MapComponent_LocalReentry.Schedule"/> 填入）。</summary>
        public int dueTick;

        public MissileSeekArea Area => new MissileSeekArea(aimCell, seekRadius);

        public void ExposeData()
        {
            Scribe_Deep.Look(ref config, "config");
            Scribe_Defs.Look(ref incomingDef, "incomingDef");
            Scribe_Values.Look(ref aimCell, "aimCell", IntVec3.Invalid);
            Scribe_Values.Look(ref seekRadius, "seekRadius", 0f);
            Scribe_Values.Look(ref origin, "origin", IntVec3.Invalid);
            Scribe_References.Look(ref faction, "faction");
            if (Scribe.mode == LoadSaveMode.Saving && launcher != null && launcher.Destroyed) { launcher = null; }
            Scribe_References.Look(ref launcher, "launcher");
            Scribe_Values.Look(ref delayTicks, "delayTicks", 0);
            Scribe_Values.Look(ref dueTick, "dueTick", 0);
        }
    }

    /// <summary>等待再入的本圖導彈（隨地圖存檔）。升空彈離開畫面時由 <see cref="Projectile_MissileLaunch"/> 排入。</summary>
    [FFF_Feature(FFF_AerospaceFeatures.Missiles)]
    public class MapComponent_LocalReentry : MapComponent
    {
        private List<LocalReentry> pending = new List<LocalReentry>();

        public MapComponent_LocalReentry(Map map) : base(map) { }

        public int PendingCount => pending.Count;

        /// <summary>排定再入；地圖沒有這個元件（功能關閉）時立刻再入。</summary>
        public static void Schedule(Map map, LocalReentry reentry)
        {
            if (map == null || reentry == null) { return; }
            reentry.dueTick = Find.TickManager.TicksGame + Mathf.Max(0, reentry.delayTicks);
            MapComponent_LocalReentry comp = map.GetComponent<MapComponent_LocalReentry>();
            if (comp == null || reentry.delayTicks <= 0)
            {
                Reenter(map, reentry);
                return;
            }
            comp.pending.Add(reentry);
        }

        public override void MapComponentTick()
        {
            if (pending.Count == 0) { return; }
            int now = Find.TickManager.TicksGame;
            for (int i = 0; i < pending.Count; i++)
            {
                if (pending[i].dueTick > now) { continue; }
                LocalReentry reentry = pending[i];
                pending.RemoveAt(i);
                i--;
                Reenter(map, reentry);
            }
        }

        /// <summary>
        /// 生成再入的落地導彈：導引頭在搜尋區域內找目標，找到就俯衝（交給 BVR 末端），
        /// 找不到且有盤旋飛控就盤旋，否則落在指定點。回傳生成的導彈（失敗時 null）。
        /// </summary>
        public static Thing Reenter(Map map, LocalReentry reentry)
        {
            if (map == null || reentry?.incomingDef == null) { return null; }
            IntVec3 aim = reentry.aimCell.IsValid ? reentry.aimCell.ClampInsideMap(map) : map.Center;
            var area = new MissileSeekArea(aim, reentry.seekRadius);
            float? heading = EntryHeading(reentry.origin, aim);

            IntVec3 cell = GuidanceType.ArrivalCell(reentry.config, map, reentry.faction, out bool loiter,
                approachHeading: heading, area: area);
            Thing thing = MissileProjectileMaker.SpawnIncoming(reentry.incomingDef, cell, map, heading);
            if (!(thing is IIncomingMissile incoming)) { return thing; }

            incoming.Config = reentry.config?.Clone();
            incoming.WorldPhaseDone = true;
            incoming.Attacker = reentry.faction;
            if (thing is Projectile_MissileIncoming p)
            {
                p.SeekArea = area;
                p.SetLauncher(reentry.launcher);
                p.ApplyLandingScatter();
                cell = p.Position;
            }
            bool loitering = loiter && MissileAirDefenseUtility.TryRegisterLoitering(thing, cell, incoming.Config);
            if (!loitering) { MissileAirDefenseUtility.TryRegister(thing, cell); }

            if (reentry.faction != null && reentry.faction.IsPlayer)
            {
                MissileConfig config = incoming.Config;
                string message = loitering
                    ? "FFF.Missile.Loitering".Translate(config.LoiterTicks.ToStringTicksToPeriod()).ToString()
                    : "FFF.Missile.SeekerLocked".Translate(config != null ? config.TargetingLabel : "FFF.Guidance.Inertial".Translate().ToString()).ToString();
                Messages.Message(message, new TargetInfo(cell, map), MessageTypeDefOf.NeutralEvent, historical: false);
            }
            return thing;
        }

        /// <summary>再入方位：從發射位置那一側飛來（0 = 北、順時針）；發射位置未知或太近時 null（垂直落下）。</summary>
        private static float? EntryHeading(IntVec3 origin, IntVec3 aim)
        {
            if (!origin.IsValid) { return null; }
            Vector3 delta = (origin - aim).ToVector3();
            delta.y = 0f;
            if (delta.magnitude < 3f) { return null; }
            return MissileMapEntryUtility.HeadingOf(delta);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref pending, "pending", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && pending == null) { pending = new List<LocalReentry>(); }
        }
    }
}
