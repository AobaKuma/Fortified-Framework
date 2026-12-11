using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 近空支援（docs/固定翼UAV_出擊回收_實作計畫.md §5.4、§5.5）：飛到站點（<see cref="AerocraftWorldMode.Striking"/>），
    /// 到達時打開站點地圖，改為在站點上空盤旋（<see cref="AerocraftWorldMode.OverSite"/>）。世界物件不消失，地圖上只產生一次性的東西：
    /// 掛點飛彈是從進場方向的邊緣射入的一般來襲導彈；砲莢是一次 CAS 飛越（<see cref="AirSupportPlanner.PlanStrafe"/>），沿進場航向穿過目標。
    /// 站點對 UAV 的威脅全部在世界層：在上空的 UAV 是站點格上的航跡；每趟掃射後一段時間內被攔截的命中率乘 <see cref="AerocraftTuningDef.passExposureFactor"/>。
    /// </summary>
    public partial class WorldObject_Aerocraft
    {
        private MapParent siteParent;
        private float siteHeading;
        private bool pendingEntry;
        private bool freeAttack;
        private int nextFreeAttackTick = -1;
        private int nextPassTick = -1;
        private int exposedUntil = -1;
        /// <summary>上一次自由攻擊沒找到能打的目標。</summary>
        private bool freeAttackNoTarget;
        /// <summary>排隊等重新進場的掃射目標。</summary>
        private List<LocalTargetInfo> passQueue = new List<LocalTargetInfo>();
        /// <summary>與 <see cref="passQueue"/> 一一對應：用哪一種莢艙；null = 任何一種。</summary>
        private List<AerocraftWeaponPodDef> passQueuePods = new List<AerocraftWeaponPodDef>();

        /// <summary>正在攻擊（或飛往攻擊）的站點。</summary>
        public MapParent Site => siteParent;
        public bool OverSite => mode == AerocraftWorldMode.OverSite;
        /// <summary>在站點上空時的站點地圖；否則 null。</summary>
        public Map SiteMap => OverSite && siteParent != null && !siteParent.Destroyed ? siteParent.Map : null;
        /// <summary>進場航向（地圖羅盤角，0 = 北）：飛彈從這個方向的邊緣射入、掃射沿這個方向飛來。</summary>
        public float SiteHeading => siteHeading;
        public bool FreeAttack => freeAttack;
        /// <summary>掃射後的近距離暴露中（世界層攔截命中率加成）。</summary>
        public bool Exposed => exposedUntil > Find.TickManager.TicksGame;

        // ── 進站與離場 ─────────────────────────────────────────────────────

        /// <summary>這個格子能不能下令近空支援。</summary>
        public bool CanAttackSite(PlanetTile tile, out MapParent site, out string reason)
        {
            reason = null;
            site = tile.Valid ? Find.WorldObjects.MapParentAt(tile) : null;
            if (!Airborne) { reason = "FFF.Aerocraft.Strike.NotAirborne".Translate(); return false; }
            if (LinkLost) { reason = "FFF.Aerocraft.Link.NoOrders".Translate(); return false; }
            if (site == null || site.Destroyed) { reason = "FFF.Aerocraft.Site.NoSite".Translate(); return false; }
            if (site.Faction == Faction && Faction != null) { reason = "FFF.Aerocraft.Strike.OwnSite".Translate(); return false; }
            if (!MissileWorldUtility.SameLayer(Tile, tile)) { reason = "FFF.Aerocraft.Sortie.OtherLayer".Translate(); return false; }
            if (!HasSiteWeapons) { reason = "FFF.Aerocraft.Site.NoWeapons".Translate(); return false; }
            return true;
        }

        /// <summary>還有能在站點地圖上用的武器：對地掛點飛彈或有彈的砲莢。</summary>
        public bool HasSiteWeapons
            => AerocraftHardpoints.Loaded(Comp).Any(h => MissileRoleExtension.CanStrike(h.store)) || AerocraftHardpoints.ArmedPods(Comp).Any();

        /// <summary>飛往站點，到了就進站（站點沒有地圖時產生）。</summary>
        public bool AttackSite(PlanetTile tile, out string reason)
        {
            if (!CanAttackSite(tile, out MapParent site, out reason)) { return false; }
            if (siteParent != site)
            {
                passQueue.Clear();
                passQueuePods.Clear();
            }
            siteParent = site;
            BeginLeg(site.Tile, AerocraftWorldMode.Striking);
            return true;
        }

        /// <summary>
        /// 抵達站點：打開地圖（與導彈抵達相同：非敵對陣營轉敵對、地圖保留 2 天），記下進場航向，改為在上空盤旋。
        /// 在世界 tick 裡執行（<see cref="pendingEntry"/>），不在介面動作裡產生地圖。
        /// </summary>
        private void EnterSite()
        {
            pendingEntry = false;
            MapParent site = siteParent;
            Map map = site != null && !site.Destroyed && site.Tile == Tile ? MissileWorldUtility.ResolveArrivalMap(Tile, site, allowGenerateMap: true) : null;
            if (map == null)
            {
                if (Faction == Faction.OfPlayer) { Messages.Message("FFF.Aerocraft.Site.Gone".Translate(Label), new GlobalTargetInfo(this), MessageTypeDefOf.RejectInput, historical: false); }
                siteParent = null;
                mode = AerocraftWorldMode.Loiter;
                return;
            }
            if (map.Parent?.Faction is Faction f && Faction == Faction.OfPlayer && !f.IsPlayer && f.RelationKindWith(Faction.OfPlayer) != FactionRelationKind.Hostile)
            {
                f.TryAffectGoodwillWith(Faction.OfPlayer, f.GoodwillToMakeHostile(Faction.OfPlayer), true);
            }
            GameComponent_StrikeMapTimers.Comp?.times.SetOrAdd(map, Find.TickManager.TicksGame + GenDate.TicksPerDay * 2);
            siteHeading = ApproachHeading(map);
            mode = AerocraftWorldMode.OverSite;
            nextFreeAttackTick = Find.TickManager.TicksGame;
            WorldComponent_AirDefenseNetwork.Current?.NotifyTrackChanged(this);
            if (Faction == Faction.OfPlayer)
            {
                Messages.Message("FFF.Aerocraft.Site.Arrived".Translate(Label, site.LabelCap), new LookTargets(map.Center, map), MessageTypeDefOf.PositiveEvent, historical: false);
            }
        }

        /// <summary>進場航向：世界航線最後一段的方向；沒有（已在站點上空下令）時用母基地方向，再沒有就隨機。</summary>
        private float ApproachHeading(Map map)
        {
            PlanetLayer layer = map.Tile.Layer;
            Vector3 end = MissileWorldUtility.TileCenter(map.Tile);
            if (MissileMapEntryUtility.HasHorizontalHeading(layer, layer, legStart, end)) { return MissileMapEntryUtility.EntryHeading(layer, legStart, end); }
            MapParent home = Home;
            if (home != null && !home.Destroyed)
            {
                Vector3 h = MissileWorldUtility.TileCenter(home.Tile);
                if (MissileMapEntryUtility.HasHorizontalHeading(layer, home.Tile.Layer, h, end)) { return MissileMapEntryUtility.EntryHeading(layer, h, end); }
            }
            return Rand.Range(0f, 360f);
        }

        /// <summary>離開站點上空：有母基地就返航，否則原地盤旋。站點地圖照 2 天保留計時。</summary>
        public void LeaveSite()
        {
            if (!OverSite && mode != AerocraftWorldMode.Striking) { return; }
            bool wasOver = OverSite;
            ClearSite();
            MapParent home = Home;
            if (home != null && !home.Destroyed) { ReturnHome(); }
            else { mode = AerocraftWorldMode.Loiter; }
            if (wasOver && Faction == Faction.OfPlayer)
            {
                Messages.Message("FFF.Aerocraft.Site.Left".Translate(Label), new GlobalTargetInfo(this), MessageTypeDefOf.NeutralEvent, historical: false);
            }
        }

        /// <summary>新航段離開站點時呼叫（<see cref="BeginLeg"/>）。</summary>
        private void ClearSite()
        {
            siteParent = null;
            pendingEntry = false;
            freeAttack = false;
            freeAttackNoTarget = false;
            passQueue.Clear();
            passQueuePods.Clear();
        }

        /// <summary>站點上空的每次 tick：地圖消失就離開；武器打光自動離場；自由攻擊。</summary>
        private void TickSite()
        {
            if (pendingEntry) { EnterSite(); return; }
            if (!OverSite) { return; }
            Map map = SiteMap;
            if (map == null)
            {
                LeaveSite();
                return;
            }
            if (!HasSiteWeapons && !OutstandingPass)
            {
                if (Faction == Faction.OfPlayer) { Messages.Message("FFF.Aerocraft.Site.Winchester".Translate(Label), new GlobalTargetInfo(this), MessageTypeDefOf.NeutralEvent, historical: false); }
                LeaveSite();
                return;
            }
            if (TryQueuedPass()) { return; }
            if (freeAttack && !LinkLost && Find.TickManager.TicksGame >= nextFreeAttackTick)
            {
                nextFreeAttackTick = Find.TickManager.TicksGame + Mathf.Max(60, AerocraftTuningDef.Current.freeAttackIntervalTicks);
                TryFreeAttack(map);
            }
        }

        /// <summary>剛排了一趟掃射、飛越還沒結束（不要在這之前因為彈藥打光而離場）。</summary>
        private bool OutstandingPass => nextPassTick > Find.TickManager.TicksGame;

        /// <summary>受損：耐久低於 <see cref="AerocraftTuningDef.overSiteRetreatHealth"/> 時離開站點上空。</summary>
        private void CheckSiteDamage()
        {
            float limit = AerocraftTuningDef.Current.overSiteRetreatHealth;
            if (!OverSite || limit < 0f || Airframe == null) { return; }
            if (Airframe.HitPoints < Airframe.MaxHitPoints * limit)
            {
                if (Faction == Faction.OfPlayer) { Messages.Message("FFF.Aerocraft.Site.Retreat".Translate(Label), new GlobalTargetInfo(this), MessageTypeDefOf.NegativeEvent, historical: false); }
                LeaveSite();
            }
        }

        // ── 掛點飛彈射入站點地圖 ───────────────────────────────────────────

        public bool CanFireIntoSite(Thing store, out string reason)
        {
            if (SiteMap == null) { reason = "FFF.Aerocraft.Site.NotOver".Translate(); return false; }
            if (!CanFireStore(store, out reason)) { return false; }
            MissileConfig config = MissileItemExtension.ConfigFor(store);
            if ((config.body?.incomingSkyfaller ?? IncomingMissileUtility.DefaultIncomingDef) == null) { reason = "FFF.BVR.DeviceInactive".Translate(); return false; }
            return true;
        }

        /// <summary>
        /// 掛點飛彈射入站點地圖：從進場方向的邊緣飛入的一般來襲導彈（照 <see cref="MapComponent_LocalReentry.Reenter"/>），
        /// 導引頭在 <paramref name="aim"/> 周圍（<see cref="AerocraftTuningDef.overSiteSeekRadius"/>）找目標；電視導引直接打 <paramref name="aim"/>。
        /// 站點防空照常可以攔它。回傳生成的導彈。
        /// </summary>
        public Thing FireIntoSite(Thing store, IntVec3 aim, out string reason)
        {
            if (!CanFireIntoSite(store, out reason)) { return null; }
            Map map = SiteMap;
            MissileConfig config = MissileItemExtension.ConfigFor(store);
            ThingDef def = config.body?.incomingSkyfaller ?? IncomingMissileUtility.DefaultIncomingDef;
            aim = aim.IsValid && aim.InBounds(map) ? aim : map.Center;
            var area = new MissileSeekArea(aim, AerocraftTuningDef.Current.overSiteSeekRadius);
            bool loiter = false;
            IntVec3 cell = config.PlayerChoosesTarget ? aim
                : GuidanceType.ArrivalCell(config, map, Faction, out loiter, approachHeading: siteHeading, area: area);
            Thing thing = MissileProjectileMaker.SpawnIncoming(def, cell, map, siteHeading);
            if (thing == null) { reason = "FFF.Aerocraft.Arm.Failed".Translate(); return null; }

            AerocraftHardpoint slot = Comp.State.hardpoints.Find(h => h.store == store);
            if (slot != null) { AerocraftHardpoints.Unmount(Comp, slot.slot); }
            else { Comp.Stores.Remove(store); }
            store.Destroy();

            if (thing is IIncomingMissile incoming)
            {
                incoming.Config = config.Clone();
                incoming.WorldPhaseDone = true;
                incoming.Attacker = Faction;
                WorldComponent_StrikeReports reports = WorldComponent_StrikeReports.Current;
                if (reports != null && Faction == Faction.OfPlayer)
                {
                    int id = reports.NewMissionId();
                    reports.RecordLaunch(id, 0, siteParent?.LabelCap ?? map.Parent?.LabelCap ?? "?", Label,
                        "FFF.Aerocraft.Strike.MissionLabel".Translate(Label, config.body?.LabelCap ?? def.LabelCap));
                    reports.Record(id, 0, StrikeOutcome.Arrived);
                    reports.Close(id);
                    incoming.StrikeMissionId = id;
                    incoming.StrikeWave = 0;
                }
                if (thing is Projectile_MissileIncoming p)
                {
                    p.SeekArea = area;
                    p.ApplyLandingScatter();
                    cell = p.Position;
                }
                bool loitering = loiter && MissileAirDefenseUtility.TryRegisterLoitering(thing, cell, incoming.Config);
                if (!loitering) { MissileAirDefenseUtility.TryRegister(thing, cell); }
                if (Faction == Faction.OfPlayer)
                {
                    string message = loitering
                        ? "FFF.Missile.Loitering".Translate(config.LoiterTicks.ToStringTicksToPeriod()).ToString()
                        : "FFF.Missile.SeekerLocked".Translate(config.TargetingLabel).ToString();
                    Messages.Message(message, new TargetInfo(cell, map), MessageTypeDefOf.NeutralEvent, historical: false);
                }
            }
            if (config.StrikeChannelCost > 0) { guidanceHolds.Add(Find.TickManager.TicksGame + AirDefenseTuningDef.Current.strikeGuidanceTicks); }
            if (config.ChaffCharges > 0 || config.TargetingGuidance?.HomesOnEmissions == true) { ConceptTeachUtility.TeachElectronicWarfare(); }
            AerocraftEvents.RaiseFiredOnMap(this, thing);
            return thing;
        }

        // ── 砲莢掃射 ───────────────────────────────────────────────────────

        /// <summary>還有彈藥的莢艙；<paramref name="pod"/> 為 null 時不限種類。</summary>
        private IEnumerable<AerocraftHardpoint> ArmedPods(AerocraftWeaponPodDef pod)
            => AerocraftHardpoints.ArmedPods(Comp).Where(h => pod == null || h.pod == pod);

        /// <param name="podDef">用哪一種莢艙；null = 任何一種。</param>
        public bool CanStrafe(out string reason, AerocraftWeaponPodDef podDef = null)
        {
            reason = null;
            if (SiteMap == null) { reason = "FFF.Aerocraft.Site.NotOver".Translate(); return false; }
            if (!Airborne) { reason = "FFF.Aerocraft.Strike.NotAirborne".Translate(); return false; }
            if (LinkLost) { reason = "FFF.Aerocraft.Link.NoOrders".Translate(); return false; }
            AerocraftHardpoint pod = ArmedPods(podDef).FirstOrDefault();
            if (pod == null) { reason = "FFF.Aerocraft.Pod.Empty".Translate(); return false; }
            if ((pod.pod.flyByThingDef ?? Ext?.passFlyBy) == null) { reason = "FFF.BVR.DeviceInactive".Translate(); return false; }
            int wait = nextPassTick - Find.TickManager.TicksGame;
            if (wait > 0) { reason = "FFF.Aerocraft.Pod.Cooldown".Translate(wait.ToStringTicksToPeriod()); return false; }
            return true;
        }

        /// <summary>掃射一趟：飛越物從進場航向的邊緣進來、直線飛過 <paramref name="target"/>、從對邊出去。扣一趟彈藥。</summary>
        public AirSupportData_SpawnFlyBy Strafe(LocalTargetInfo target, out string reason, AerocraftWeaponPodDef podDef = null)
        {
            if (!CanStrafe(out reason, podDef)) { return null; }
            Map map = SiteMap;
            if (!target.IsValid || !target.Cell.InBounds(map)) { reason = "FFF.Aerocraft.Site.NoTarget".Translate(); return null; }
            AerocraftHardpoint pod = ArmedPods(podDef).First();
            Vector3 aim = target.Cell.ToVector3Shifted();
            Vector3 origin = MissileMapEntryUtility.InsetFromEdge(map.Size, MissileMapEntryUtility.EdgePoint(map.Size, aim, siteHeading));
            // 發射者是機體本身：沒有發射者時 CAS 會替每一發各生成一個小人。
            AirSupportData_SpawnFlyBy pass = AirSupportPlanner.PlanStrafe(pod.pod.Params(Ext?.passFlyBy), origin, map, target, Airframe, Faction,
                () => new AerocraftPodShotData { aerocraft = this });
            if (pass == null) { reason = "FFF.BVR.DeviceInactive".Translate(); return null; }
            if (pod.pod.passSound != null)
            {
                GameComponent_CAS.AddData(new AirSupportData_Sound
                {
                    soundDef = pod.pod.passSound,
                    map = map,
                    target = target.Cell,
                    triggerTick = Find.TickManager.TicksGame + Rand.RangeInclusive(0, 30),
                    triggerFaction = Faction,
                });
            }
            pod.podPasses--;
            int now = Find.TickManager.TicksGame;
            AerocraftTuningDef tuning = AerocraftTuningDef.Current;
            nextPassTick = now + Mathf.Max(1, tuning.passCooldownTicks);
            exposedUntil = now + Mathf.RoundToInt(Mathf.Max(1, tuning.passCooldownTicks) * Mathf.Max(0f, tuning.passExposureDurationFactor));
            return pass;
        }

        // ── 自由攻擊 ───────────────────────────────────────────────────────

        /// <summary>能不能下令掃射（重新進場中也行，會排隊）；剩餘趟數都已排滿時不行。</summary>
        public bool CanOrderStrafe(out string reason, AerocraftWeaponPodDef podDef = null)
        {
            int passes = ArmedPods(podDef).Sum(h => h.podPasses);
            int queued = podDef == null ? passQueue.Count : passQueuePods.Count(p => p == podDef);
            if (passes > 0 && queued >= passes) { reason = "FFF.Aerocraft.Pod.QueueFull".Translate(); return false; }
            return CanStrafe(out reason, podDef) || (nextPassTick > Find.TickManager.TicksGame && SiteMap != null && Airborne && !LinkLost && passes > 0);
        }

        /// <summary>下令掃射：現在能進場就進場，重新進場中就排隊。</summary>
        public bool OrderStrafe(LocalTargetInfo target, out string reason, AerocraftWeaponPodDef podDef = null)
        {
            if (!CanOrderStrafe(out reason, podDef)) { return false; }
            if (passQueue.Count == 0 && CanStrafe(out _, podDef)) { return Strafe(target, out reason, podDef) != null; }
            if (!target.IsValid || !target.Cell.InBounds(SiteMap)) { reason = "FFF.Aerocraft.Site.NoTarget".Translate(); return false; }
            passQueue.Add(target);
            passQueuePods.Add(podDef);
            return true;
        }

        /// <summary>執行排隊的下一趟掃射；目標已經不在就跳過。</summary>
        private bool TryQueuedPass()
        {
            if (passQueue.Count == 0 || !CanStrafe(out _)) { return false; }
            while (passQueue.Count > 0)
            {
                LocalTargetInfo target = passQueue[0];
                AerocraftWeaponPodDef podDef = passQueuePods[0];
                passQueue.RemoveAt(0);
                passQueuePods.RemoveAt(0);
                if (target.HasThing && (!target.Thing.Spawned || target.Thing.Map != SiteMap)) { continue; }
                if (Strafe(target, out _, podDef) != null) { return true; }
            }
            return false;
        }

        /// <summary>先試掛點飛彈（導引頭找目標，要人選點的彈打掃射目標），沒有能打的再用砲莢掃射。</summary>
        private void TryFreeAttack(Map map)
        {
            if (TryFreeMissile(map) != null) { freeAttackNoTarget = false; return; }
            LocalTargetInfo target = PickStrafeTarget(map);
            freeAttackNoTarget = !target.IsValid;
            if (!target.IsValid) { return; }
            foreach (AerocraftHardpoint h in AerocraftHardpoints.Loaded(Comp).ToList())
            {
                if (!MissileRoleExtension.CanStrike(h.store) || !CanFireIntoSite(h.store, out _)) { continue; }
                if (!MissileItemExtension.ConfigFor(h.store).PlayerChoosesTarget) { continue; }
                if (FireIntoSite(h.store, target.Cell, out _) != null) { return; }
            }
            if (CanStrafe(out _)) { Strafe(target, out _); }
        }

        /// <summary>
        /// 自由攻擊的掃射目標：敵人最密集的地方（砲塔加重），沒有敵人時打敵方的用電建築與發射架。
        /// 厚岩頂下的打不到，己方人員太近的不打。
        /// </summary>
        private LocalTargetInfo PickStrafeTarget(Map map)
        {
            const float ClusterRadius = 5f, SafeRadius = 9f;
            List<Pawn> friends = map.mapPawns.SpawnedPawnsInFaction(Faction);
            bool Usable(Thing t) => t.Spawned && !MissileImpactUtility.UnderThickRoof(t.Position, map)
                && !friends.Any(p => p.Position.InHorDistOf(t.Position, SafeRadius));
            List<Thing> foes = map.attackTargetsCache.TargetsHostileToFaction(Faction)
                .Where(t => t.Thing.Spawned && !t.ThreatDisabled(null)).Select(t => t.Thing).ToList();
            Thing best = null;
            float bestScore = 0f;
            foreach (Thing t in foes)
            {
                if (!Usable(t)) { continue; }
                float score = (t is Building ? 2f : 0f) + foes.Count(o => o.Position.InHorDistOf(t.Position, ClusterRadius));
                if (score > bestScore) { best = t; bestScore = score; }
            }
            if (best != null) { return best; }
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial))
            {
                if (t.Faction == null || !t.Faction.HostileTo(Faction) || (!(t is IMissileRack) && t.TryGetComp<CompPower>() == null) || !Usable(t)) { continue; }
                if (t.MarketValue > bestScore) { best = t; bestScore = t.MarketValue; }
            }
            return best ?? LocalTargetInfo.Invalid;
        }

        /// <summary>用第一枚可發射的對地掛點飛彈的導引頭在攻擊區（地圖中心、短邊 ×0.35）找目標；找到就發射。</summary>
        private Thing TryFreeMissile(Map map)
        {
            foreach (AerocraftHardpoint h in AerocraftHardpoints.Loaded(Comp).ToList())
            {
                if (!MissileRoleExtension.CanStrike(h.store) || !CanFireIntoSite(h.store, out _)) { continue; }
                MissileConfig config = MissileItemExtension.ConfigFor(h.store);
                if (config.PlayerChoosesTarget) { continue; }
                var area = new MissileSeekArea(map.Center, Mathf.Min(map.Size.x, map.Size.z) * 0.35f);
                if (!GuidanceType.TryPickTarget(config, map, Faction, out IntVec3 cell, approachHeading: siteHeading, area: area)) { continue; }
                return FireIntoSite(h.store, cell, out _);
            }
            return null;
        }

        // ── 防空修正：掃射暴露 ─────────────────────────────────────────────

        public bool ModifiesDefense => Exposed;

        public void ModifyDefense(AirDefenseQuery query, ref float value)
        {
            if (query.Stat == AirDefenseStat.HitChance && query.Layer == AirCombatLayer.World && Exposed)
            {
                value *= Mathf.Max(0f, AerocraftTuningDef.Current.passExposureFactor);
            }
        }

        // ── 介面 ───────────────────────────────────────────────────────────

        private IEnumerable<Gizmo> SiteGizmos()
        {
            string noLink = LinkLost ? "FFF.Aerocraft.Link.NoOrders".Translate().ToString() : null;
            // 在站點上空也能改攻擊別的站點。
            {
                Command_Action attack = new Command_Action
                {
                    defaultLabel = "FFF.Aerocraft.Site.Attack".Translate(),
                    defaultDesc = "FFF.Aerocraft.Site.AttackDesc".Translate(),
                    icon = AerocraftTex.Bombard,
                    action = () => Find.WorldTargeter.BeginTargeting(t =>
                    {
                        if (!AttackSite(t.Tile, out string reason))
                        {
                            if (!reason.NullOrEmpty()) { Messages.Message(reason, MessageTypeDefOf.RejectInput, false); }
                            return false;
                        }
                        return true;
                    }, canTargetTiles: true, mouseAttachment: CompLaunchable.TargeterMouseAttachment, closeWorldTabWhenFinished: false,
                    onUpdate: () => AerocraftLink.DrawRings(Faction, Ext),
                    extraLabelGetter: t =>
                    {
                        if (!t.IsValid) { return null; }
                        string label = MoveLabel(t.Tile);
                        if (!CanAttackSite(t.Tile, out _, out string why) && !why.NullOrEmpty()) { label += "\n" + why; }
                        return label;
                    }),
                };
                if (noLink != null) { attack.Disable(noLink); }
                else if (!HasSiteWeapons) { attack.Disable("FFF.Aerocraft.Site.NoWeapons".Translate()); }
                yield return attack;
            }
            if (!OverSite) { yield break; }
            foreach (Gizmo g in SiteMapGizmos()) { yield return g; }
            Map map = SiteMap;
            if (map != null)
            {
                yield return new Command_Action
                {
                    defaultLabel = "FFF.Aerocraft.Site.ShowMap".Translate(),
                    defaultDesc = "FFF.Aerocraft.Site.ShowMapDesc".Translate(),
                    icon = ContentFinder<Texture2D>.Get("UI/Commands/ShowMap", false) ?? CompLaunchable.LaunchCommandTex,
                    action = () => CameraJumper.TryJump(map.Center, map),
                };
            }
        }

        /// <summary>在站點上空時的攻擊指令（世界物件與站點地圖共用，見 <see cref="MapComponent_SiteAircraft"/>）。</summary>
        public IEnumerable<Gizmo> SiteMapGizmos()
        {
            if (!OverSite) { yield break; }
            string noLink = LinkLost ? "FFF.Aerocraft.Link.NoOrders".Translate().ToString() : null;
            // 每一種掛載各一個指令：同一種飛彈、同一種莢艙合併。
            foreach (IGrouping<string, AerocraftHardpoint> g in AerocraftHardpoints.Loaded(Comp)
                .Where(h => MissileRoleExtension.CanStrike(h.store)).GroupBy(h => AerocraftHardpoints.GroupKey(h.store)).ToList())
            {
                Thing store = null;
                string reason = null;
                foreach (AerocraftHardpoint h in g)
                {
                    if (CanFireIntoSite(h.store, out string why)) { store = h.store; break; }
                    reason = why;
                }
                Thing shown = store ?? g.First().store;
                Command_Action fire = new Command_Action
                {
                    defaultLabel = shown.LabelCapNoCount + " ×" + g.Count(),
                    defaultDesc = AerocraftHardpoints.GroupLabel(shown) + "\n\n" + "FFF.Aerocraft.Site.FireDesc".Translate(),
                    // 同名但零件不同的彈不可合併成一個按鈕。
                    groupable = false,
                    action = () => BeginMapTargeting(t =>
                    {
                        if (FireIntoSite(store, t.Cell, out string why) == null && !why.NullOrEmpty()) { Messages.Message(why, MessageTypeDefOf.RejectInput, false); }
                    }, things: false),
                };
                SetStoreIcon(fire, shown.def, AerocraftTex.Bombard);
                if (store == null) { fire.Disable(reason); }
                yield return fire;
            }
            foreach (IGrouping<AerocraftWeaponPodDef, AerocraftHardpoint> g in AerocraftHardpoints.WeaponPods(Comp).GroupBy(h => h.pod).ToList())
            {
                AerocraftWeaponPodDef pod = g.Key;
                Command_Action strafe = new Command_Action
                {
                    defaultLabel = "FFF.Aerocraft.Pod.Strafe".Translate(pod.LabelCap, g.Sum(h => h.podPasses)),
                    defaultDesc = "FFF.Aerocraft.Pod.StrafeDesc".Translate(),
                    action = () => BeginMapTargeting(t =>
                    {
                        if (!OrderStrafe(t, out string why, pod) && !why.NullOrEmpty()) { Messages.Message(why, MessageTypeDefOf.RejectInput, false); }
                    }, things: true),
                };
                SetStoreIcon(strafe, pod.itemDef, AerocraftTex.Strafe);
                if (!CanOrderStrafe(out string why, pod)) { strafe.Disable(why); }
                yield return strafe;
            }
            Command_Toggle free = new Command_Toggle
            {
                defaultLabel = "FFF.Aerocraft.Site.FreeAttack".Translate(),
                defaultDesc = "FFF.Aerocraft.Site.FreeAttackDesc".Translate(),
                icon = TexCommand.FireAtWill,
                isActive = () => freeAttack,
                toggleAction = () =>
                {
                    freeAttack = !freeAttack;
                    nextFreeAttackTick = Find.TickManager.TicksGame;
                },
            };
            if (noLink != null) { free.Disable(noLink); }
            yield return free;
            Command_Action leave = new Command_Action
            {
                defaultLabel = "FFF.Aerocraft.Site.Leave".Translate(),
                defaultDesc = "FFF.Aerocraft.Site.LeaveDesc".Translate(),
                icon = AerocraftTex.HeadBack,
                action = LeaveSite,
            };
            if (noLink != null) { leave.Disable(noLink); }
            yield return leave;
        }

        /// <summary>指令用掛載物品的圖示；沒有物品圖示時用 <paramref name="fallback"/>。</summary>
        private static void SetStoreIcon(Command command, ThingDef item, Texture2D fallback)
        {
            if (item?.uiIcon == null || item.uiIcon == BaseContent.BadTex) { command.icon = fallback; return; }
            command.icon = item.uiIcon;
            command.iconAngle = item.uiIconAngle;
            command.iconOffset = item.uiIconOffset;
            command.defaultIconColor = item.uiIconColor;
        }

        /// <summary>跳到站點地圖，開地圖 targeter 選格（或目標）。</summary>
        private void BeginMapTargeting(System.Action<LocalTargetInfo> act, bool things)
        {
            Map map = SiteMap;
            if (map == null) { return; }
            if (Find.CurrentMap != map) { CameraJumper.TryJump(map.Center, map, CameraJumper.MovementMode.Cut); }
            Find.Targeter.BeginTargeting(new TargetingParameters
            {
                canTargetLocations = true,
                canTargetPawns = things,
                canTargetBuildings = things,
                canTargetItems = false,
                mapBoundsContractedBy = 1,
            }, t => act(t), null, null, null, null, null, true, null);
        }

        private string SiteInspectLine()
        {
            if (mode == AerocraftWorldMode.Striking && siteParent != null) { return "FFF.Aerocraft.Site.InspectHeading".Translate(siteParent.LabelCap); }
            if (!OverSite || siteParent == null) { return null; }
            string line = "FFF.Aerocraft.Site.InspectOver".Translate(siteParent.LabelCap);
            if (freeAttack) { line += "\n" + "FFF.Aerocraft.Site.FreeAttackOn".Translate(); }
            if (freeAttack && freeAttackNoTarget) { line += "\n" + "FFF.Aerocraft.Site.FreeAttackNoTarget".Translate(); }
            if (passQueue.Count > 0) { line += "\n" + "FFF.Aerocraft.Pod.Queued".Translate(passQueue.Count); }
            if (Exposed) { line += "\n" + "FFF.Aerocraft.Pod.ExposedInspect".Translate((exposedUntil - Find.TickManager.TicksGame).ToStringTicksToPeriod()); }
            return line;
        }

        private void ExposeSiteData()
        {
            Scribe_References.Look(ref siteParent, "siteParent");
            Scribe_Values.Look(ref siteHeading, "siteHeading");
            Scribe_Values.Look(ref pendingEntry, "pendingEntry");
            Scribe_Values.Look(ref freeAttack, "freeAttack");
            Scribe_Values.Look(ref nextFreeAttackTick, "nextFreeAttackTick", -1);
            Scribe_Values.Look(ref nextPassTick, "nextPassTick", -1);
            Scribe_Values.Look(ref exposedUntil, "exposedUntil", -1);
            Scribe_Collections.Look(ref passQueue, "passQueue", LookMode.LocalTargetInfo);
            Scribe_Collections.Look(ref passQueuePods, "passQueuePods", LookMode.Def);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                passQueue ??= new List<LocalTargetInfo>();
                passQueuePods ??= new List<AerocraftWeaponPodDef>();
                // 兩份清單對不上（舊存檔、莢艙 Def 已移除）：放棄排隊。
                if (passQueuePods.Count != passQueue.Count)
                {
                    passQueue.Clear();
                    passQueuePods.Clear();
                }
            }
            if (Scribe.mode == LoadSaveMode.PostLoadInit && (mode == AerocraftWorldMode.OverSite || mode == AerocraftWorldMode.Striking) && (siteParent == null || siteParent.Destroyed))
            {
                // 讀檔時站點已不在：改成原地盤旋，下一次 tick 不會在沒有地圖的站點上空。
                siteParent = null;
                pendingEntry = false;
                if (mode == AerocraftWorldMode.OverSite) { mode = AerocraftWorldMode.Loiter; }
                else { mode = AerocraftWorldMode.Transit; }
            }
        }
    }
}
