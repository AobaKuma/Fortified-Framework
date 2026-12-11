using System.Collections.Generic;
using System.Linq;
using LudeonTK;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Fortified
{
    /// <summary>飛行器 P0 的開發指令：讓選取的機體升空盤旋、拉回地圖、擊中，以及確認防空網路有沒有休眠。</summary>
    public static class DebugActions_Aerocraft
    {
        private const string Category = "FFF Aerocraft";

        private static bool Enabled => FFF_FeatureRegistry.IsEnabled(FFF_AerospaceFeatures.Aerocraft);

        /// <summary>建立世界物件並把機體移進去；失敗時什麼都不變。</summary>
        public static WorldObject_Aerocraft LaunchToLoiter(Thing airframe, PlanetTile tile)
        {
            AerocraftExtension ext = AerocraftExtension.Of(airframe?.def);
            if (ext == null) { return null; }
            WorldObjectDef def = ext.worldObjectDef ?? DefDatabase<WorldObjectDef>.GetNamedSilentFail("FFF_Aerocraft");
            if (def == null) { Log.Error("[Fortified] FFF_Aerocraft world object def missing"); return null; }
            CompAerocraft comp = airframe.TryGetComp<CompAerocraft>();
            Faction faction = comp?.State.faction ?? airframe.Faction ?? Faction.OfPlayer;
            WorldObject_Aerocraft craft = (WorldObject_Aerocraft)WorldObjectMaker.MakeWorldObject(def);
            craft.Setup(tile, faction);
            if (!ExclusiveCustody.Transfer(airframe, craft, out string reason))
            {
                Messages.Message("Launch failed: " + reason, MessageTypeDefOf.RejectInput, historical: false);
                return null;
            }
            if (comp != null)
            {
                comp.State.sorties++;
                comp.State.wear += ext.wearPerSortie;
                comp.State.home ??= Find.WorldObjects.MapParentAt(tile);
            }
            Find.WorldObjects.Add(craft);
            return craft;
        }

        [DebugAction(Category, "Launch selected aerocraft (loiter here)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void LaunchSelected()
        {
            if (!Enabled) { Messages.Message("FFF_Feature_Aerocraft is off", MessageTypeDefOf.RejectInput, false); return; }
            Map map = Find.CurrentMap;
            List<Thing> selected = Find.Selector.SelectedObjects.OfType<Thing>().Where(t => t.TryGetComp<CompAerocraft>() != null).ToList();
            if (selected.Count == 0) { Messages.Message("Select an aerocraft first", MessageTypeDefOf.RejectInput, false); return; }
            foreach (Thing t in selected)
            {
                WorldObject_Aerocraft craft = LaunchToLoiter(t, map.Tile);
                if (craft != null) { Messages.Message($"{craft.Label} is loitering over {map.Parent.LabelCap}", new GlobalTargetInfo(craft), MessageTypeDefOf.NeutralEvent, false); }
            }
        }

        [DebugAction(Category, "Recover aerocraft to current map...", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Recover()
        {
            Map map = Find.CurrentMap;
            List<DebugMenuOption> options = new List<DebugMenuOption>();
            foreach (WorldObject_Aerocraft craft in Find.WorldObjects.AllWorldObjects.OfType<WorldObject_Aerocraft>().Where(a => a.Airborne))
            {
                WorldObject_Aerocraft c = craft;
                options.Add(new DebugMenuOption($"{c.Label} #{c.ID}", DebugMenuOptionMode.Action, () =>
                {
                    IntVec3 cell = DropCellFinder.TradeDropSpot(map);
                    if (!c.LandOn(map, cell)) { Messages.Message("Recover failed", MessageTypeDefOf.RejectInput, false); }
                }));
            }
            if (options.Count == 0) { Messages.Message("No aerocraft in the air", MessageTypeDefOf.RejectInput, false); return; }
            Find.WindowStack.Add(new Dialog_DebugOptionListLister(options));
        }

        [DebugAction(Category, "Hit aerocraft (world)...", allowedGameStates = AllowedGameStates.Playing)]
        private static void Hit()
        {
            List<DebugMenuOption> options = new List<DebugMenuOption>();
            foreach (WorldObject_Aerocraft craft in Find.WorldObjects.AllWorldObjects.OfType<WorldObject_Aerocraft>().Where(a => a.Airborne))
            {
                WorldObject_Aerocraft c = craft;
                options.Add(new DebugMenuOption($"{c.Label} #{c.ID} ({c.Airframe.HitPoints}/{c.Airframe.MaxHitPoints})", DebugMenuOptionMode.Action,
                    () => c.Notify_Intercepted(Find.FactionManager.RandomEnemyFaction() ?? Faction.OfPlayer)));
            }
            if (options.Count == 0) { Messages.Message("No aerocraft in the air", MessageTypeDefOf.RejectInput, false); return; }
            Find.WindowStack.Add(new Dialog_DebugOptionListLister(options));
        }

        [DebugAction(Category, "Air network sleep status", allowedGameStates = AllowedGameStates.Playing)]
        private static void NetworkStatus()
        {
            WorldComponent_AirDefenseNetwork network = WorldComponent_AirDefenseNetwork.Current;
            if (network == null) { Log.Message("[Fortified] no air defense network"); return; }
            string registry = AirTrackRegistry.Verify() ?? "in sync";
            int tracks = network.Tracks.Count();
            int persistent = network.Tracks.Count(t => t.Persistent);
            Log.Message($"[Fortified] air network: scanActive={network.ScanActive}, scans this session={network.ScanCount}, tracks={tracks} (persistent {persistent}), registry {registry}");
        }

        [DebugAction(Category, "Log gate clearance (selected)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void GateClearance()
        {
            foreach (object o in Find.Selector.SelectedObjects)
            {
                if (!(o is ThingWithComps t)) { continue; }
                CompAirGate gate = t.TryGetComp<CompAirGate>();
                if (gate == null) { continue; }
                AcceptanceReport r = gate.CheckClear(out List<IntVec3> blockers);
                Log.Message($"[Fortified] gate {t}: origin {gate.Origin}, heading {gate.OutboundHeading:0}, clear={r.Accepted} {r.Reason}, blockers: {string.Join(" ", blockers)}");
            }
        }
    }
}
