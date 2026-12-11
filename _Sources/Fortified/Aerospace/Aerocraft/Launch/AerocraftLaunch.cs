using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>發射架型機體的起飛點：專用發射架，或（之後）裝了掛載元件的既有發射平台。</summary>
    public interface IAerocraftLaunchMount
    {
        Thing Parent { get; }

        /// <summary>放機體的容器。</summary>
        ThingOwner HeldContainer { get; }

        Rot4 LaunchRotation { get; }

        IntVec3 LaunchCell { get; }

        /// <summary>現在能不能出擊（不看機體本身）。</summary>
        bool CanLaunch(out string reason);
    }

    /// <summary>
    /// 出擊：建好 <see cref="WorldObject_Aerocraft"/>、把機體轉進去，再排進導彈發射佇列（升空彈帶著世界物件，飛出地圖時加入世界）。
    /// </summary>
    public static class AerocraftSortie
    {
        /// <summary>機體本身能不能出擊：油量要超過返航保留、耐久至少 30%。</summary>
        public static bool AirframeReady(Thing airframe, out string reason)
        {
            reason = null;
            CompAerocraft comp = airframe?.TryGetComp<CompAerocraft>();
            AerocraftExtension ext = comp?.Ext;
            if (comp == null || ext == null) { reason = "FFF.Aerocraft.Gate.NotAerocraft".Translate(airframe?.LabelShort ?? "?"); return false; }
            if (ext.launchProjectile == null) { reason = "FFF.Aerocraft.Sortie.NoLaunchDef".Translate(); return false; }
            AerocraftState s = comp.State;
            if (s.tank.fuel <= s.tank.capacity * ext.fuelReserveFactor) { reason = "FFF.Aerocraft.Sortie.LowFuel".Translate(); return false; }
            if (airframe.def.useHitPoints && airframe.HitPoints < airframe.MaxHitPoints * 0.3f) { reason = "FFF.Aerocraft.Sortie.Damaged".Translate(); return false; }
            return true;
        }

        /// <summary>往返 <paramref name="target"/> 需要的油量（去程＋回程）。</summary>
        public static float RoundTripFuel(AerocraftExtension ext, PlanetTile from, PlanetTile target)
        {
            if (ext == null || !from.Valid || !target.Valid) { return 0f; }
            float tiles = MissileWorldUtility.SurfaceTilesBetween(MissileWorldUtility.TileCenter(from), MissileWorldUtility.TileCenter(target));
            return tiles * 2f * ext.fuelPerTile;
        }

        /// <summary>第一航點的選擇是否可行。</summary>
        public static bool CanFlyTo(Thing airframe, PlanetTile from, PlanetTile target, out string reason)
        {
            reason = null;
            CompAerocraft comp = airframe?.TryGetComp<CompAerocraft>();
            AerocraftExtension ext = comp?.Ext;
            if (ext == null) { reason = "?"; return false; }
            if (!target.Valid) { reason = "FFF.Aerocraft.Sortie.NoTarget".Translate(); return false; }
            if (!MissileWorldUtility.SameLayer(from, target)) { reason = "FFF.Aerocraft.Sortie.OtherLayer".Translate(); return false; }
            float usable = comp.State.tank.fuel - comp.State.tank.capacity * ext.fuelReserveFactor;
            if (RoundTripFuel(ext, from, target) > usable) { reason = "FFF.Aerocraft.Sortie.OutOfRange".Translate(); return false; }
            return true;
        }

        /// <summary>目標格的提示：距離、往返油耗、到達後可盤旋多久。</summary>
        public static string TargetLabel(Thing airframe, PlanetTile from, PlanetTile target)
        {
            CompAerocraft comp = airframe?.TryGetComp<CompAerocraft>();
            AerocraftExtension ext = comp?.Ext;
            if (ext == null || !from.Valid || !target.Valid) { return null; }
            float tiles = MissileWorldUtility.SurfaceTilesBetween(MissileWorldUtility.TileCenter(from), MissileWorldUtility.TileCenter(target));
            float trip = RoundTripFuel(ext, from, target);
            float spare = comp.State.tank.fuel - comp.State.tank.capacity * ext.fuelReserveFactor - trip;
            string label = "FFF.Aerocraft.Sortie.TargetLabel".Translate(tiles.ToString("0.#"), trip.ToString("0.#"));
            if (spare > 0f && ext.fuelPerDayLoiter > 0f)
            {
                label += "\n" + "FFF.Aerocraft.Sortie.LoiterTime".Translate(((int)(spare / ext.fuelPerDayLoiter * GenDate.TicksPerDay)).ToStringTicksToPeriod());
            }
            if (!CanFlyTo(airframe, from, target, out string reason)) { label += "\n" + reason; }
            return label;
        }

        /// <summary>
        /// 從 <paramref name="mount"/> 出擊飛向 <paramref name="target"/>。閘門（若有）要淨空。成功時機體已在世界物件裡、升空彈已排程；
        /// 失敗時一切不變，<paramref name="reason"/> 說明原因。
        /// </summary>
        public static WorldObject_Aerocraft Launch(IAerocraftLaunchMount mount, Thing airframe, PlanetTile target, out string reason)
        {
            Thing parent = mount?.Parent;
            Map map = parent?.MapHeld;
            if (map == null) { reason = "FFF.Aerocraft.Gate.NoMap".Translate(); return null; }
            if (!mount.CanLaunch(out reason)) { return null; }
            if (!AirframeReady(airframe, out reason)) { return null; }
            if (!CanFlyTo(airframe, map.Tile, target, out reason)) { return null; }
            if (!AerocraftLink.CanControlNew(parent.Faction, map.Tile, AerocraftExtension.Of(airframe.def), out reason)) { return null; }
            if (parent is ThingWithComps twc && twc.GetComp<CompAirGate>() is CompAirGate gate)
            {
                if (!gate.Accepts(airframe, out reason)) { return null; }
                AcceptanceReport clear = gate.CheckClear(out _);
                if (!clear.Accepted) { reason = clear.Reason; return null; }
            }
            AerocraftExtension ext = AerocraftExtension.Of(airframe.def);
            CompAerocraft comp = airframe.TryGetComp<CompAerocraft>();
            WorldObjectDef def = ext.worldObjectDef ?? DefDatabase<WorldObjectDef>.GetNamedSilentFail("FFF_Aerocraft");
            WorldObject_Aerocraft craft = (WorldObject_Aerocraft)WorldObjectMaker.MakeWorldObject(def);
            Faction faction = parent.Faction ?? Faction.OfPlayer;
            craft.Setup(map.Tile, faction);
            craft.SetLaunchSite(mount.LaunchCell, airframe.def.category == ThingCategory.Building ? airframe.Rotation : Rot4.North);
            if (!ExclusiveCustody.Transfer(airframe, craft, out reason)) { return null; }
            comp.State.faction = faction;
            comp.State.home = map.Parent;
            comp.State.sorties++;
            AerocraftHardpoints.RefillPods(comp); // 砲莢彈藥：出擊時補滿（材料消耗在 P7 的整補）
            comp.State.wear = Mathf.Min(1f, comp.State.wear + ext.wearPerSortie);
            craft.BeginLeg(target, AerocraftWorldMode.Transit);
            float? heading = MissileProjectileMaker.DepartureHeading(map.Tile, target);
            MapComponent_MissileLaunchQueue.Launch(map, new PendingMissileLaunch
            {
                def = ext.launchProjectile,
                cell = mount.LaunchCell,
                rotation = mount.LaunchRotation,
                launcher = parent,
                worldObject = craft,
                hasHeading = heading != null,
                heading = heading ?? 0f,
            });
            return craft;
        }

        /// <summary>出擊指令：選第一航點後起飛。</summary>
        public static Command LaunchCommand(IAerocraftLaunchMount mount, Thing airframe)
        {
            Thing parent = mount.Parent;
            Command_Action cmd = new Command_Action
            {
                defaultLabel = "FFF.Aerocraft.Sortie.Label".Translate(),
                defaultDesc = "FFF.Aerocraft.Sortie.Desc".Translate(),
                icon = CompLaunchable.LaunchCommandTex,
                action = () =>
                {
                    Map map = parent.Map;
                    CameraJumper.TryJump(CameraJumper.GetWorldTarget(parent), CameraJumper.MovementMode.Pan);
                    Find.WorldTargeter.BeginTargeting(t =>
                    {
                        if (Launch(mount, airframe, t.Tile, out string reason) == null)
                        {
                            if (!reason.NullOrEmpty()) { Messages.Message(reason, MessageTypeDefOf.RejectInput, false); }
                            return false;
                        }
                        return true;
                    },
                    canTargetTiles: true,
                    mouseAttachment: CompLaunchable.TargeterMouseAttachment,
                    closeWorldTabWhenFinished: true,
                    onUpdate: () => AerocraftLink.DrawRings(mount.Parent.Faction, AerocraftExtension.Of(airframe?.def)),
                    extraLabelGetter: t => t.IsValid && map != null ? TargetLabel(airframe, map.Tile, t.Tile) : null);
                }
            };
            string reason2;
            if (airframe == null) { cmd.Disable("FFF.Aerocraft.Sortie.NoAirframe".Translate()); }
            else if (!mount.CanLaunch(out reason2) || !AirframeReady(airframe, out reason2)) { cmd.Disable(reason2); }
            else if (mount.Parent.MapHeld is Map m && !AerocraftLink.CanControlNew(mount.Parent.Faction, m.Tile, AerocraftExtension.Of(airframe.def), out reason2)) { cmd.Disable(reason2); }
            return cmd;
        }
    }

    /// <summary>
    /// 發射架型機體的專用發射架：容器放一架機體（沿用導彈架的搬運與儲存設定，篩選只收機體），選取時畫出升空淨空區。
    /// </summary>
    public class Building_AerocraftLauncher : Building_MissileRack, IAerocraftLaunchMount, IExclusiveHolder
    {
        private CompAirGate gateInt;
        private CompPowerTrader powerInt;

        public CompAirGate Gate => gateInt ??= GetComp<CompAirGate>();
        private CompPowerTrader Power => powerInt ??= GetComp<CompPowerTrader>();

        public Thing Airframe => innerContainer.InnerListForReading.FirstOrDefault(t => t.TryGetComp<CompAerocraft>() != null);

        public Thing Parent => this;
        public ThingOwner HeldContainer => innerContainer;
        public Rot4 LaunchRotation => MissileRackUtility.LaunchRotationOf(this);
        public IntVec3 LaunchCell => Position;
        public string CustodyLabel => $"{LabelCap} {Position}";

        // ── 掛彈（P4 暫行：發射架兼整補位，殖民者把指定的彈搬來掛上；每掛點的指定彈種留到 P7）──
        private bool armEnabled;
        /// <summary>要掛的彈種（<see cref="AerocraftHardpoints.GroupKey"/>）；空字串 = 任何相容的對地彈。</summary>
        private string armGroupKey = "";
        private string armGroupLabel;

        public CompAerocraft AirframeComp => Airframe?.TryGetComp<CompAerocraft>();

        /// <summary>有架上的機體、掛點有空、而且有指定要掛的彈。</summary>
        public bool WantsArming => Spawned && armEnabled && AirframeComp is CompAerocraft c && c.Ext.HardpointsUnlocked && AerocraftHardpoints.HasFreeSlot(c);

        /// <summary>這枚飛彈是不是現在要掛上的。</summary>
        public bool WantsMissile(Thing missile)
        {
            CompAerocraft comp = AirframeComp;
            if (!armEnabled || comp == null || missile == null || !AerocraftHardpoints.IsUsableFromAir(missile)) { return false; }
            // 「任何相容」只掛對地彈；攔截彈要指定彈種。
            if (armGroupKey.NullOrEmpty() ? !MissileRoleExtension.CanStrike(missile) : AerocraftHardpoints.GroupKey(missile) != armGroupKey) { return false; }
            return AerocraftHardpoints.FirstFreeSlotFor(comp, missile) >= 0;
        }

        public void SetArming(bool enabled, string groupKey = "", string groupLabel = null)
        {
            armEnabled = enabled;
            armGroupKey = groupKey ?? "";
            armGroupLabel = groupLabel;
        }

        private string ArmingLabel => !armEnabled ? "FFF.Aerocraft.Arm.Off".Translate().ToString()
            : armGroupKey.NullOrEmpty() ? "FFF.Aerocraft.Arm.Any".Translate().ToString()
            : armGroupLabel ?? armGroupKey;

        private void OpenArmingMenu()
        {
            List<FloatMenuOption> options = new List<FloatMenuOption>
            {
                new FloatMenuOption("FFF.Aerocraft.Arm.Off".Translate(), () => SetArming(false)),
                new FloatMenuOption("FFF.Aerocraft.Arm.Any".Translate(), () => SetArming(true)),
            };
            CompAerocraft comp = AirframeComp;
            foreach (IGrouping<string, Thing> g in AerocraftHardpoints.AvailableOnMap(Map).GroupBy(AerocraftHardpoints.GroupKey))
            {
                Thing sample = g.First();
                string key = g.Key;
                string label = AerocraftHardpoints.GroupLabel(sample);
                FloatMenuOption opt = new FloatMenuOption(label + " ×" + g.Count(), () => SetArming(true, key, label));
                MissileBodyDef body = MissileItemExtension.BodyOf(sample);
                if (comp?.Ext != null && !comp.Ext.hardpoints.Any(h => h != null && h.sizeClasses.Contains(body?.sizeClass)))
                {
                    opt.Disabled = true;
                    opt.Label += " (" + "FFF.Aerocraft.Arm.WrongSize".Translate(body?.sizeClass?.label ?? "?") + ")";
                }
                options.Add(opt);
            }
            Find.WindowStack.Add(new FloatMenu(options));
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref armEnabled, "armEnabled");
            Scribe_Values.Look(ref armGroupKey, "armGroupKey", "");
            Scribe_Values.Look(ref armGroupLabel, "armGroupLabel");
            if (Scribe.mode == LoadSaveMode.PostLoadInit) { armGroupKey ??= ""; }
        }

        public bool CanLaunch(out string reason)
        {
            reason = null;
            if (!Spawned) { reason = "FFF.Aerocraft.Gate.NoMap".Translate(); return false; }
            if (Power != null && !Power.PowerOn) { reason = "NoPower".Translate(); return false; }
            if (this.IsBrokenDown()) { reason = "BrokenDown".Translate(); return false; }
            return true;
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo g in base.GetGizmos()) { yield return g; }
            if (Faction != Faction.OfPlayer) { yield break; }
            yield return AerocraftSortie.LaunchCommand(this, Airframe);
            CompAerocraft ac = AirframeComp;
            if (ac != null) { yield return AerocraftLink.LinkLossCommand(ac.State); }
            if ((ac?.Ext?.HardpointCount ?? 0) > 0 || armEnabled)
            {
                Command_Action arm = new Command_Action
                {
                    defaultLabel = "FFF.Aerocraft.Arm.Label".Translate(ArmingLabel),
                    defaultDesc = "FFF.Aerocraft.Arm.Desc".Translate(),
                    icon = ContentFinder<Texture2D>.Get("UI/Commands/LoadTransporter", false) ?? BaseContent.BadTex,
                    action = OpenArmingMenu,
                };
                if (ac?.Ext != null && !ac.Ext.HardpointsUnlocked) { arm.Disable("FFF.Aerocraft.Arm.NeedsResearch".Translate(ac.Ext.hardpointResearch.LabelCap)); }
                yield return arm;
            }
            if (ac != null && AerocraftHardpoints.LoadedCount(ac) > 0)
            {
                yield return new Command_Action
                {
                    defaultLabel = "FFF.Aerocraft.Arm.Unload".Translate(),
                    defaultDesc = "FFF.Aerocraft.Arm.UnloadDesc".Translate(),
                    icon = ContentFinder<Texture2D>.Get("UI/Commands/DropCarriedPawn", false) ?? BaseContent.BadTex,
                    action = () =>
                    {
                        SetArming(false);
                        AerocraftHardpoints.DropAll(ac, InteractionCell, Map);
                    },
                };
            }
            if (DebugSettings.godMode && ac != null)
            {
                yield return new Command_Action
                {
                    defaultLabel = "DEV: Arm hardpoints",
                    action = () =>
                    {
                        foreach (Thing m in AerocraftHardpoints.AvailableOnMap(Map).ToList())
                        {
                            int slot = AerocraftHardpoints.FirstFreeSlotFor(ac, m);
                            if (slot >= 0) { AerocraftHardpoints.Mount(ac, m, slot, out _); }
                        }
                    },
                };
            }
        }

        public override string GetInspectString()
        {
            string s = base.GetInspectString();
            Thing airframe = Airframe;
            CompAerocraft comp = airframe?.TryGetComp<CompAerocraft>();
            if (comp != null)
            {
                s += "\n" + comp.AerocraftName + ": " + comp.CompInspectStringExtra();
            }
            if (armEnabled || (comp?.Ext?.HardpointCount ?? 0) > 0)
            {
                s += "\n" + "FFF.Aerocraft.Arm.Inspect".Translate(ArmingLabel);
            }
            return s;
        }
    }
}
