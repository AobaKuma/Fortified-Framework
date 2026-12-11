using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 進站攻擊（docs/固定翼UAV_出擊回收_實作計畫.md §5.4、§5.5）：飛到站點（<see cref="AerocraftWorldMode.Striking"/>），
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

        /// <summary>這個格子能不能下令進站攻擊。</summary>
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

        public bool CanStrafe(out string reason)
        {
            reason = null;
            if (SiteMap == null) { reason = "FFF.Aerocraft.Site.NotOver".Translate(); return false; }
            if (!Airborne) { reason = "FFF.Aerocraft.Strike.NotAirborne".Translate(); return false; }
            if (LinkLost) { reason = "FFF.Aerocraft.Link.NoOrders".Translate(); return false; }
            AerocraftHardpoint pod = AerocraftHardpoints.ArmedPods(Comp).FirstOrDefault();
            if (pod == null) { reason = "FFF.Aerocraft.Pod.Empty".Translate(); return false; }
            if ((pod.pod.flyByThingDef ?? Ext?.passFlyBy) == null) { reason = "FFF.BVR.DeviceInactive".Translate(); return false; }
            int wait = nextPassTick - Find.TickManager.TicksGame;
            if (wait > 0) { reason = "FFF.Aerocraft.Pod.Cooldown".Translate(wait.ToStringTicksToPeriod()); return false; }
            return true;
        }

        /// <summary>掃射一趟：飛越物從進場航向的邊緣進來、直線飛過 <paramref name="target"/>、從對邊出去。扣一趟彈藥。</summary>
        public AirSupportData_SpawnFlyBy Strafe(LocalTargetInfo target, out string reason)
        {
            if (!CanStrafe(out reason)) { return null; }
            Map map = SiteMap;
            if (!target.IsValid || !target.Cell.InBounds(map)) { reason = "FFF.Aerocraft.Site.NoTarget".Translate(); return null; }
            AerocraftHardpoint pod = AerocraftHardpoints.ArmedPods(Comp).First();
            Vector3 aim = target.Cell.ToVector3Shifted();
            Vector3 origin = MissileMapEntryUtility.InsetFromEdge(map.Size, MissileMapEntryUtility.EdgePoint(map.Size, aim, siteHeading));
            AirSupportData_SpawnFlyBy pass = AirSupportPlanner.PlanStrafe(pod.pod.Params(Ext?.passFlyBy), origin, map, target, null, Faction,
                () => new AerocraftPodShotData { aerocraft = this });
            if (pass == null) { reason = "FFF.BVR.DeviceInactive".Translate(); return null; }
            pod.podPasses--;
            int now = Find.TickManager.TicksGame;
            AerocraftTuningDef tuning = AerocraftTuningDef.Current;
            nextPassTick = now + Mathf.Max(1, tuning.passCooldownTicks);
            exposedUntil = now + Mathf.RoundToInt(Mathf.Max(1, tuning.passCooldownTicks) * Mathf.Max(0f, tuning.passExposureDurationFactor));
            return pass;
        }

        // ── 自由攻擊 ───────────────────────────────────────────────────────

        /// <summary>用第一枚可發射的對地掛點飛彈的導引頭在攻擊區（地圖中心、短邊 ×0.35）找目標；找到就發射。砲莢只在玩家下令時用。</summary>
        private Thing TryFreeAttack(Map map)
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
            if (!OverSite)
            {
                Command_Action attack = new Command_Action
                {
                    defaultLabel = "FFF.Aerocraft.Site.Attack".Translate(),
                    defaultDesc = "FFF.Aerocraft.Site.AttackDesc".Translate(),
                    icon = ContentFinder<Texture2D>.Get("UI/Commands/Attack", false) ?? CompLaunchable.LaunchCommandTex,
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
                yield break;
            }

            List<AerocraftHardpoint> strike = AerocraftHardpoints.Loaded(Comp).Where(h => MissileRoleExtension.CanStrike(h.store)).ToList();
            if (strike.Count > 0)
            {
                Command_Action fire = new Command_Action
                {
                    defaultLabel = "FFF.Aerocraft.Site.Fire".Translate(),
                    defaultDesc = "FFF.Aerocraft.Site.FireDesc".Translate(),
                    icon = CompLaunchable.LaunchCommandTex,
                    action = OpenSiteFireMenu,
                };
                string reason = null;
                foreach (AerocraftHardpoint h in strike)
                {
                    if (CanFireIntoSite(h.store, out string why)) { reason = null; break; }
                    reason = why;
                }
                if (reason != null) { fire.Disable(reason); }
                yield return fire;
            }
            if (AerocraftHardpoints.Pods(Comp).Any())
            {
                int passes = AerocraftHardpoints.Pods(Comp).Sum(h => h.podPasses);
                Command_Action strafe = new Command_Action
                {
                    defaultLabel = "FFF.Aerocraft.Pod.Strafe".Translate(passes),
                    defaultDesc = "FFF.Aerocraft.Pod.StrafeDesc".Translate(),
                    icon = ContentFinder<Texture2D>.Get("UI/Commands/Attack", false) ?? CompLaunchable.LaunchCommandTex,
                    action = () => BeginMapTargeting(t =>
                    {
                        if (Strafe(t, out string why) == null && !why.NullOrEmpty()) { Messages.Message(why, MessageTypeDefOf.RejectInput, false); }
                    }, things: true),
                };
                if (!CanStrafe(out string why)) { strafe.Disable(why); }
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
                icon = TexCommand.ReleaseAnimals,
                action = LeaveSite,
            };
            if (noLink != null) { leave.Disable(noLink); }
            yield return leave;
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

        private void OpenSiteFireMenu()
        {
            List<IGrouping<string, AerocraftHardpoint>> groups = AerocraftHardpoints.Loaded(Comp)
                .Where(h => MissileRoleExtension.CanStrike(h.store))
                .GroupBy(h => AerocraftHardpoints.GroupKey(h.store)).ToList();
            void Pick(Thing store) => BeginMapTargeting(t =>
            {
                if (FireIntoSite(store, t.Cell, out string why) == null && !why.NullOrEmpty()) { Messages.Message(why, MessageTypeDefOf.RejectInput, false); }
            }, things: false);
            if (groups.Count == 1) { Pick(groups[0].First().store); return; }
            Find.WindowStack.Add(new FloatMenu(groups.Select(g =>
            {
                Thing store = g.First().store;
                return new FloatMenuOption(AerocraftHardpoints.GroupLabel(store) + " ×" + g.Count(), () => Pick(store));
            }).ToList()));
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
