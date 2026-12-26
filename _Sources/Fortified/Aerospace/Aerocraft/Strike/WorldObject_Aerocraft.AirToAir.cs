using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>空對空的解算結果：會合時間、會合點、命中率；不可打時 <see cref="reason"/> 說明原因。</summary>
    public struct AirToAirSolution
    {
        public bool ok;
        public string reason;
        public int ticks;
        public Vector3 point;
        public float chance;
        public float minAltitude, maxAltitude;
    }

    /// <summary>
    /// 空對空（docs/固定翼UAV_出擊回收_實作計畫.md §5.3.1）：用掛點上的攔截彈打玩家已探明的敵方空中航跡。
    /// 能不能打看「會合點」：從飛行器當下位置解會合（<see cref="InterceptSolver.TrySolveGeneral"/>），會合點要在射程內
    /// （彈體射程 × <see cref="AerocraftTuningDef.airToAirRangeFactor"/>），目標在會合時的高度要在彈的空射包絡內
    /// （<see cref="AirToAirEnvelope"/>，以飛行器高度為基準）。攔截彈與結算走防空網路（<see cref="WorldComponent_AirDefenseNetwork.LaunchAirToAir"/>）。
    /// </summary>
    public partial class WorldObject_Aerocraft
    {
        /// <summary>這枚掛點飛彈能不能空對空：攔截／兩用、可空射、有空對空包絡。</summary>
        public static bool CanAirToAir(Thing store)
            => store != null && MissileRoleExtension.CanIntercept(store) && AerocraftHardpoints.IsAirLaunchable(store)
               && MissileItemExtension.ConfigFor(store)?.AirToAirEnvelope != null;

        /// <summary>空對空射程（地表格）。</summary>
        public static float AirToAirRange(MissileConfig config) => (config?.Range ?? 0) * Mathf.Max(0f, AerocraftTuningDef.Current.airToAirRangeFactor);

        /// <summary>這條航跡可不可以當空對空目標（不看彈）：真實的世界物件、我方已探明、不是自己人、不是已識破的誘餌。</summary>
        public bool IsAirTarget(IAirDefenseTrack track, out string reason)
        {
            reason = null;
            if (track?.Self == null || track.Self.Destroyed || track.Self == this) { reason = "FFF.Aerocraft.AirToAir.NoTarget".Translate(); return false; }
            if (track.Self is WorldObject_DropPodTrack || BlockadeViolatorTrack.Of(track) != null) { reason = "FFF.Aerocraft.AirToAir.NoTarget".Translate(); return false; }
            bool known = Faction == Faction.OfPlayer ? AirDefenseWorldDrawer.KnownToPlayer(track)
                : track.State.FactionSees(Faction, Find.TickManager.TicksGame - Mathf.Max(1, AirDefenseTuningDef.Current.scanIntervalTicks) * 2);
            if (!known) { reason = "FFF.Aerocraft.AirToAir.NotDetected".Translate(); return false; }
            Faction attacker = track.Attacker;
            if (attacker == Faction || (attacker != null && AirDefenseAlertPolicy.IsFriendly(Faction, attacker))) { reason = "FFF.Aerocraft.AirToAir.Friendly".Translate(); return false; }
            if (!track.MayBeEngagedBy(Faction)) { reason = "FFF.Aerocraft.AirToAir.NoTarget".Translate(); return false; }
            if (track.State.DecoyIdentifiedBy(Faction)) { reason = "FFF.Aerocraft.AirToAir.Decoy".Translate(); return false; }
            return true;
        }

        /// <summary>現在能不能用這枚彈打空中目標（不看目標）。</summary>
        public bool CanFireAirToAir(Thing store, out string reason)
        {
            reason = null;
            if (!Airborne) { reason = "FFF.Aerocraft.Strike.NotAirborne".Translate(); return false; }
            if (LinkLost) { reason = "FFF.Aerocraft.Link.NoOrders".Translate(); return false; }
            if (store == null || store.Destroyed || Comp == null || !Comp.Stores.Contains(store) || !CanAirToAir(store))
            {
                reason = "FFF.Aerocraft.AirToAir.NoMissile".Translate();
                return false;
            }
            if (StrikeReservation.IsReservedAnywhere(store))
            {
                reason = "FFF.Aerocraft.Strike.Reserved".Translate();
                return false;
            }
            MissileConfig config = MissileItemExtension.ConfigFor(store);
            if (config.StrikeChannelCost > 0 && GuidanceChannelsUsed >= GuidanceChannelsTotal)
            {
                reason = "FFF.Aerocraft.Strike.NoGuidanceChannel".Translate(GuidanceChannelsTotal);
                return false;
            }
            return true;
        }

        /// <summary>對 <paramref name="track"/> 解算：會合點、射程、射高與命中率。</summary>
        public AirToAirSolution SolveAirToAir(Thing store, IAirDefenseTrack track)
        {
            AirToAirSolution s = new AirToAirSolution();
            if (!CanFireAirToAir(store, out s.reason) || !IsAirTarget(track, out s.reason)) { return s; }
            MissileConfig config = MissileItemExtension.ConfigFor(store);
            AirToAirEnvelope envelope = config.AirToAirEnvelope;
            if (CombatDomainUtility.Resolve(config.body?.domain) != CombatDomainUtility.Of(track))
            {
                s.reason = "FFF.Aerocraft.AirToAir.WrongDomain".Translate();
                return s;
            }
            AirEffectorShot shot = AirDefenseHooks.ShotFrom(config);
            Vector3 here = PositionAt(0);
            if (!InterceptSolver.TrySolveGeneral(track, here, shot.AngularSpeed, out s.ticks, out s.point))
            {
                s.reason = "FFF.Aerocraft.AirToAir.NoSolution".Translate();
                return s;
            }
            float distance = MissileWorldUtility.SurfaceTilesBetween(here, s.point);
            float range = AirToAirRange(config);
            if (range > 0f && distance > range)
            {
                s.reason = "FFF.Aerocraft.AirToAir.OutOfRange".Translate(distance.ToString("0.#"), range.ToString("0.#"));
                return s;
            }
            float launchAltitude = AltitudeAt(0);
            s.minAltitude = envelope.MinFor(launchAltitude);
            s.maxAltitude = envelope.MaxFor(launchAltitude);
            float altitude = track.AltitudeAt(s.ticks);
            if (altitude > s.maxAltitude)
            {
                s.reason = "FFF.Aerocraft.AirToAir.TooHigh".Translate(MissileWorldMotion.AltitudeLabel(s.maxAltitude));
                return s;
            }
            if (altitude < s.minAltitude)
            {
                s.reason = "FFF.Aerocraft.AirToAir.TooLow".Translate(MissileWorldMotion.AltitudeLabel(s.minAltitude));
                return s;
            }
            // 命中率沿用火控的公式（高度邊緣、速度、隱身），導引頭自己追蹤，不看導引時間。
            CompProperties_FireControlRadar profile = new CompProperties_FireControlRadar
            {
                maxHitChance = AerocraftTuningDef.Current.airToAirHitChance,
                guidanceAccuracyTime = 1f,
                minInterceptAltitude = s.minAltitude,
                maxInterceptAltitude = s.maxAltitude,
            };
            AirDefenseTarget target = new AirDefenseTarget
            {
                stealthLevel = track.TargetProps.stealthLevel,
                speed = track.TargetProps.speed,
                altitude = altitude,
                domain = CombatDomainUtility.Of(track),
            };
            float baseChance = CompFireControlRadar.ComputeHitChance(profile, target, 1);
            s.chance = AirDefenseHooks.WorldStat(AirDefenseStat.HitChance, Mathf.Clamp01(baseChance * shot.HitFactor + shot.HitBonus),
                Faction, null, track, config, Airframe, track.TicksToArrival);
            s.ok = true;
            return s;
        }

        /// <summary>發射一枚掛點攔截彈。成功時彈已離開掛點、攔截物已在世界上。</summary>
        public WorldObject_Interceptor FireAirToAir(Thing store, IAirDefenseTrack track, out string reason)
        {
            AirToAirSolution s = SolveAirToAir(store, track);
            reason = s.reason;
            if (!s.ok) { return null; }
            WorldComponent_AirDefenseNetwork net = WorldComponent_AirDefenseNetwork.Current;
            MissileConfig config = MissileItemExtension.ConfigFor(store);
            WorldObject_Interceptor interceptor = net?.LaunchAirToAir(this, track, AirDefenseHooks.ShotFrom(config), s.chance);
            if (interceptor == null) { reason = "FFF.Aerocraft.AirToAir.NoSolution".Translate(); return null; }
            AerocraftHardpoint slot = Comp.State.hardpoints.Find(h => h.store == store);
            if (slot != null) { AerocraftHardpoints.Unmount(Comp, slot.slot); }
            else { Comp.Stores.Remove(store); }
            store.Destroy();
            if (config.StrikeChannelCost > 0) { guidanceHolds.Add(interceptor.interceptTick); }
            AerocraftEvents.RaiseFired(this, interceptor);
            return interceptor;
        }

        /// <summary>可以打的航跡（任何一枚掛點攔截彈解得出來）。</summary>
        public IEnumerable<IAirDefenseTrack> KnownAirTargets()
        {
            WorldComponent_AirDefenseNetwork net = WorldComponent_AirDefenseNetwork.Current;
            if (net == null) { yield break; }
            foreach (IAirDefenseTrack t in net.Tracks)
            {
                if (IsAirTarget(t, out _)) { yield return t; }
            }
        }

        /// <summary>點選處的航跡：點中的世界物件，或點選格 0.75 格內最近的可打航跡。</summary>
        private IAirDefenseTrack TrackUnder(GlobalTargetInfo t)
        {
            WorldComponent_AirDefenseNetwork net = WorldComponent_AirDefenseNetwork.Current;
            if (net == null || !t.IsValid) { return null; }
            if (t.WorldObject != null && net.TrackOf(t.WorldObject) is IAirDefenseTrack direct && direct.Self != this) { return direct; }
            if (!t.Tile.Valid) { return null; }
            Vector3 at = MissileWorldUtility.TileCenter(t.Tile);
            IAirDefenseTrack best = null;
            float bestDist = 0.75f;
            foreach (IAirDefenseTrack track in KnownAirTargets())
            {
                float d = MissileWorldUtility.SurfaceTilesBetween(at, track.PositionAt(0));
                if (d <= bestDist) { best = track; bestDist = d; }
            }
            return best;
        }

        private void OpenAirToAirMenu()
        {
            List<IGrouping<string, AerocraftHardpoint>> groups = AerocraftHardpoints.Loaded(Comp)
                .Where(h => CanAirToAir(h.store))
                .GroupBy(h => AerocraftHardpoints.GroupKey(h.store)).ToList();
            if (groups.Count == 1) { BeginAirToAirTargeting(groups[0].First().store); return; }
            Find.WindowStack.Add(new FloatMenu(groups.Select(g =>
            {
                Thing store = g.First().store;
                return new FloatMenuOption(AerocraftHardpoints.GroupLabel(store) + " ×" + g.Count(), () => BeginAirToAirTargeting(store));
            }).ToList()));
        }

        private void BeginAirToAirTargeting(Thing store)
        {
            MissileConfig config = MissileItemExtension.ConfigFor(store);
            Find.WorldTargeter.BeginTargeting(t =>
            {
                IAirDefenseTrack track = TrackUnder(t);
                if (track == null)
                {
                    Messages.Message("FFF.Aerocraft.AirToAir.NoTarget".Translate(), MessageTypeDefOf.RejectInput, false);
                    return false;
                }
                if (FireAirToAir(store, track, out string reason) == null)
                {
                    if (!reason.NullOrEmpty()) { Messages.Message(reason, MessageTypeDefOf.RejectInput, false); }
                    return false;
                }
                return true;
            },
            canTargetTiles: true,
            mouseAttachment: config?.body?.ExpandingIcon ?? CompLaunchable.TargeterMouseAttachment,
            closeWorldTabWhenFinished: false,
            onUpdate: () =>
            {
                int r = Mathf.RoundToInt(AirToAirRange(config));
                if (r > 0 && Tile.Valid) { GenDraw.DrawWorldRadiusRing(Tile, r); }
            },
            extraLabelGetter: t =>
            {
                IAirDefenseTrack track = TrackUnder(t);
                if (track == null) { return "FFF.Aerocraft.AirToAir.PickTarget".Translate(); }
                AirToAirSolution s = SolveAirToAir(store, track);
                string label = track.Self.LabelCap;
                if (!s.ok) { return label + "\n" + s.reason; }
                return label + "\n" + "FFF.Aerocraft.AirToAir.Solution".Translate(s.ticks.ToStringTicksToPeriod(), s.chance.ToStringPercent(),
                    MissileWorldMotion.AltitudeLabel(s.minAltitude), MissileWorldMotion.AltitudeLabel(s.maxAltitude));
            });
        }

        private IEnumerable<Gizmo> AirToAirGizmos()
        {
            CompAerocraft comp = Comp;
            if ((comp?.Ext?.HardpointCount ?? 0) == 0) { yield break; }
            List<AerocraftHardpoint> loaded = AerocraftHardpoints.Loaded(comp).Where(h => CanAirToAir(h.store)).ToList();
            if (loaded.Count == 0) { yield break; }
            Command_Action cmd = new Command_Action
            {
                defaultLabel = "FFF.Aerocraft.AirToAir.Label".Translate(),
                defaultDesc = "FFF.Aerocraft.AirToAir.Desc".Translate(GuidanceChannelsUsed, GuidanceChannelsTotal),
                icon = AerocraftTex.AntiAir,
                action = OpenAirToAirMenu,
            };
            string reason = null;
            foreach (AerocraftHardpoint h in loaded)
            {
                if (CanFireAirToAir(h.store, out string why)) { reason = null; break; }
                reason = why;
            }
            if (reason == null && !KnownAirTargets().Any()) { reason = "FFF.Aerocraft.AirToAir.NoKnownTargets".Translate(); }
            if (reason != null) { cmd.Disable(reason); }
            yield return cmd;
        }
    }
}
