using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 世界打擊：從空中的飛行器發射掛點飛彈（docs/固定翼UAV_出擊回收_實作計畫.md §5.3）。
    /// 射程從飛行器當下的位置算（乘 <see cref="AerocraftTuningDef.airLaunchRangeFactor"/>），飛彈不經地圖升空，
    /// 直接以 <see cref="WorldObject_Missile.BeginFromAir"/> 從飛行器的位置出發，所以進場邊緣是「飛行器 → 目標」的方向。
    /// 需要中途導引的彈（<see cref="MissileConfig.StrikeChannelCost"/> &gt; 0）佔飛行器自己的導引通道
    /// （<see cref="AerocraftTuningDef.maxSimultaneousGuidedPerAerocraft"/>），佔用時間同地面打擊（<see cref="AirDefenseTuningDef.strikeGuidanceTicks"/>）。
    /// 每次發射是一個單發的打擊任務，戰果信的發射者是飛行器。
    /// </summary>
    public partial class WorldObject_Aerocraft
    {
        /// <summary>導引通道的佔用到期 tick（每枚需要導引的飛彈一筆）。</summary>
        private List<int> guidanceHolds = new List<int>();

        public int GuidanceChannelsTotal => Mathf.Max(0, AerocraftTuningDef.Current.maxSimultaneousGuidedPerAerocraft);

        public int GuidanceChannelsUsed
        {
            get
            {
                int now = Find.TickManager.TicksGame;
                guidanceHolds.RemoveAll(t => t <= now);
                return guidanceHolds.Count;
            }
        }

        /// <summary>導引通道全滿時，最早空出一條還要多久；有空通道時為 0。</summary>
        public int TicksUntilGuidanceFree
        {
            get
            {
                if (GuidanceChannelsUsed < GuidanceChannelsTotal || guidanceHolds.Count == 0) { return 0; }
                return Mathf.Max(0, guidanceHolds.Min() - Find.TickManager.TicksGame);
            }
        }

        /// <summary>掛點飛彈的射程（地表格，已乘空射倍率）。</summary>
        public static float AirLaunchRange(MissileConfig config) => (config?.Range ?? 0) * Mathf.Max(0f, AerocraftTuningDef.Current.airLaunchRangeFactor);

        /// <summary>現在能不能發射這枚掛點飛彈（不看目標）。</summary>
        public bool CanFireStore(Thing store, out string reason)
        {
            reason = null;
            if (!Airborne) { reason = "FFF.Aerocraft.Strike.NotAirborne".Translate(); return false; }
            if (LinkLost) { reason = "FFF.Aerocraft.Link.NoOrders".Translate(); return false; }
            if (store == null || store.Destroyed || Comp == null || !Comp.Stores.Contains(store)) { reason = "FFF.Aerocraft.Strike.NoMissile".Translate(); return false; }
            if (!MissileRoleExtension.CanStrike(store)) { reason = "FFF.Aerocraft.Strike.NotStrike".Translate(store.LabelShort); return false; }
            MissileConfig config = MissileItemExtension.ConfigFor(store);
            if (config == null) { reason = "FFF.Aerocraft.Strike.NoMissile".Translate(); return false; }
            if (Ext?.missileWorldObjectDef == null) { reason = "FFF.BVR.DeviceInactive".Translate(); return false; }
            if (config.StrikeChannelCost > 0 && GuidanceChannelsUsed >= GuidanceChannelsTotal)
            {
                reason = "FFF.Aerocraft.Strike.NoGuidanceChannel".Translate(GuidanceChannelsTotal);
                return false;
            }
            return true;
        }

        /// <summary>目標格可不可以打（射程從飛行器目前所在格算）。</summary>
        public bool CanFireAt(Thing store, PlanetTile target, out string reason)
        {
            if (!CanFireStore(store, out reason)) { return false; }
            if (!target.Valid) { reason = "MessageTransportPodsDestinationIsInvalid".Translate(); return false; }
            MapParent parent = Find.WorldObjects.MapParentAt(target);
            if (target.Tile.PrimaryBiome.isWaterBiome && parent == null) { reason = "FFF.MissileLauncher.NoTargetHere".Translate(); return false; }
            if (Find.World.worldObjects.WorldObjectAt<WorldObject>(target) is WorldObject wo && !(wo is MapParent) && wo != this)
            {
                reason = "FFF.MissileLauncher.NoTargetHere".Translate();
                return false;
            }
            if (parent != null && parent.Faction == Faction && parent.HasMap) { reason = "FFF.Aerocraft.Strike.OwnSite".Translate(); return false; }
            return InAirLaunchRange(MissileItemExtension.ConfigFor(store), target, out reason);
        }

        /// <summary>從飛行器目前所在格打不打得到（射程乘空射倍率、跨圖層導引）。</summary>
        public bool InAirLaunchRange(MissileConfig config, PlanetTile target, out string reason) => InAirLaunchRange(config, Tile, target, out reason);

        /// <summary>從 <paramref name="from"/> 空射打不打得到 <paramref name="target"/>（出擊編組用計畫的發射點）。</summary>
        public static bool InAirLaunchRange(MissileConfig config, PlanetTile from, PlanetTile target, out string reason)
        {
            reason = null;
            PlanetTile Tile = from;
            if (config == null) { reason = "FFF.Aerocraft.Strike.NoMissile".Translate(); return false; }
            float factor = AerocraftTuningDef.Current.airLaunchRangeFactor;
            if (factor <= 1f) { return MissileWorldUtility.CanEngage(config, Tile, target, config.Range * Mathf.Max(0f, factor), out reason); }
            // 空射加成：射程超過彈體本身時只能用直線規則（彈體自己的交戰規則以彈體射程為準）。
            if (config.body?.engageWorker != null || !MissileWorldUtility.SameLayer(Tile, target))
            {
                return MissileWorldUtility.CanEngage(config, Tile, target, 0f, out reason);
            }
            float range = AirLaunchRange(config);
            if (MissileWorldUtility.RangeDistance(Tile, target) > range)
            {
                reason = "FFF.MissileLauncher.OutOfRange".Translate(Mathf.RoundToInt(range));
                return false;
            }
            return true;
        }

        /// <summary>發射掛點飛彈。成功時飛彈已離開掛點、世界航跡已加入世界。</summary>
        /// <param name="ownReport">單發時自己開一份戰果帳；打擊任務發射時為 false，由指揮台記到任務上。</param>
        public WorldObject_OutgoingMissile FireStore(Thing store, GlobalTargetInfo target, out string reason, bool ownReport = true)
        {
            if (!CanFireAt(store, target.Tile, out reason)) { return null; }
            CompAerocraft comp = Comp;
            AerocraftHardpoint slot = comp.State.hardpoints.Find(h => h.store == store);
            MissileConfig config = MissileItemExtension.ConfigFor(store);
            WorldObject_OutgoingMissile wo = (WorldObject_OutgoingMissile)WorldObjectMaker.MakeWorldObject(Ext.missileWorldObjectDef);
            wo.skyfallerIncoming = config.body?.incomingSkyfaller;
            wo.SetFaction(Faction);
            wo.destinationTile = target.Tile;
            wo.targetParent = target.WorldObject as MapParent ?? Find.WorldObjects.MapParentAt(target.Tile);
            wo.config = config;
            wo.launchedByLabel = Label;
            wo.launchSpawnTick = Find.TickManager.TicksGame;
            wo.BeginFromAir(PositionAt(0), Tile);

            WorldComponent_StrikeReports reports = WorldComponent_StrikeReports.Current;
            if (ownReport && reports != null && Faction == Faction.OfPlayer)
            {
                wo.strikeMissionId = reports.NewMissionId();
                wo.strikeWave = 0;
                reports.RecordLaunch(wo.strikeMissionId, 0, wo.targetParent?.LabelCap ?? target.Tile.ToString(), Label,
                    "FFF.Aerocraft.Strike.MissionLabel".Translate(Label, store.LabelNoCount));
                reports.Close(wo.strikeMissionId);
            }

            if (slot != null) { AerocraftHardpoints.Unmount(comp, slot.slot); }
            else { comp.Stores.Remove(store); }
            store.Destroy();
            if (config.StrikeChannelCost > 0)
            {
                guidanceHolds.Add(Find.TickManager.TicksGame + AirDefenseTuningDef.Current.strikeGuidanceTicks);
            }
            if (config.ChaffCharges > 0 || config.TargetingGuidance?.HomesOnEmissions == true) { ConceptTeachUtility.TeachElectronicWarfare(); }
            Find.WorldObjects.Add(wo);
            AerocraftEvents.RaiseFired(this, wo);
            return wo;
        }

        /// <summary>發射前選彈：同一種彈只列一項（附數量）。</summary>
        private void OpenFireMenu()
        {
            List<IGrouping<string, AerocraftHardpoint>> groups = AerocraftHardpoints.Loaded(Comp)
                .Where(h => MissileRoleExtension.CanStrike(h.store) && !StrikeReservation.IsReservedAnywhere(h.store))
                .GroupBy(h => AerocraftHardpoints.GroupKey(h.store)).ToList();
            if (groups.Count == 1) { BeginFireTargeting(groups[0].First().store); return; }
            List<FloatMenuOption> options = groups.Select(g =>
            {
                Thing store = g.First().store;
                return new FloatMenuOption(AerocraftHardpoints.GroupLabel(store) + " ×" + g.Count(), () => BeginFireTargeting(store));
            }).ToList();
            Find.WindowStack.Add(new FloatMenu(options));
        }

        private void BeginFireTargeting(Thing store)
        {
            MissileConfig config = MissileItemExtension.ConfigFor(store);
            Find.WorldTargeter.BeginTargeting(t =>
            {
                if (FireStore(store, t, out string reason) == null)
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
                int r = Mathf.RoundToInt(AirLaunchRange(config));
                if (r > 0 && Tile.Valid) { GenDraw.DrawWorldRadiusRing(Tile, r); }
                AerocraftLink.DrawRings(Faction, Ext);
            },
            extraLabelGetter: t => t.IsValid ? FireLabel(store, config, t.Tile) : null);
        }

        private string FireLabel(Thing store, MissileConfig config, PlanetTile target)
        {
            float distance = MissileWorldUtility.RangeDistance(Tile, target);
            string label = "FFF.MissileLauncher.RangeLabel".Translate(Mathf.RoundToInt(distance), Mathf.RoundToInt(AirLaunchRange(config)));
            if (SensorActive && distance <= Ext.sensorRangeTiles) { label += "\n" + "FFF.Aerocraft.Strike.OnboardLock".Translate(); }
            string seeker = CompMissileLauncher_WorldTargeting.GuidanceTargetingText(config);
            if (!seeker.NullOrEmpty()) { label += "\n" + seeker; }
            if (!CanFireAt(store, target, out string reason) && !reason.NullOrEmpty()) { label += "\n" + reason; }
            return label;
        }

        private IEnumerable<Gizmo> StrikeGizmos()
        {
            CompAerocraft comp = Comp;
            int slots = comp?.Ext?.HardpointCount ?? 0;
            if (slots == 0) { yield break; }
            List<AerocraftHardpoint> strike = AerocraftHardpoints.Loaded(comp)
                .Where(h => MissileRoleExtension.CanStrike(h.store) && !StrikeReservation.IsReservedAnywhere(h.store)).ToList();
            Command_Action fire = new Command_Action
            {
                defaultLabel = "FFF.Aerocraft.Strike.Fire".Translate(),
                defaultDesc = "FFF.Aerocraft.Strike.FireDesc".Translate(GuidanceChannelsUsed, GuidanceChannelsTotal),
                icon = CompLaunchable.LaunchCommandTex,
                action = OpenFireMenu,
            };
            string reason = strike.Count > 0 ? null
                : AerocraftHardpoints.Loaded(comp).Any(h => MissileRoleExtension.CanStrike(h.store)) ? "FFF.Aerocraft.Strike.Reserved".Translate().ToString()
                : "FFF.Aerocraft.Strike.NoMissile".Translate().ToString();
            foreach (AerocraftHardpoint h in strike)
            {
                if (CanFireStore(h.store, out string why)) { reason = null; break; }
                reason = why;
            }
            if (reason != null) { fire.Disable(reason); }
            yield return fire;
        }

        private void ExposeStrikeData()
        {
            Scribe_Collections.Look(ref guidanceHolds, "guidanceHolds", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit) { guidanceHolds ??= new List<int>(); }
        }
    }
}
