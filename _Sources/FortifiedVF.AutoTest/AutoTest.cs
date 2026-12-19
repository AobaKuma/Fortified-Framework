using Fortified;
using FortifiedVF;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using UnityEngine;
using Vehicles;
using Vehicles.World;
using Verse;
using Verse.AI.Group;

namespace FortifiedVF_AutoTest
{
    /// <summary>
    /// Only acts when the game is started with -fffvfautotest (run_autotest.ps1 does that, with -quicktest and
    /// an isolated -savedatafolder). Captures log errors from mod loading on, and gives the quick test a fixed
    /// world seed.
    /// </summary>
    public class AutoTestMod : Mod
    {
        public AutoTestMod(ModContentPack content) : base(content)
        {
            if (!AutoTest.Active)
            {
                return;
            }
            AutoTest.Init();
            Harmony harmony = new Harmony("Aoba.Framework.VFAutoTest");
            harmony.Patch(AccessTools.Method(typeof(Log), nameof(Log.Error), new[] { typeof(string) }),
                prefix: new HarmonyMethod(typeof(AutoTest), nameof(AutoTest.LogErrorPrefix)));
            harmony.Patch(AccessTools.Method(typeof(Log), nameof(Log.Warning), new[] { typeof(string) }),
                prefix: new HarmonyMethod(typeof(AutoTest), nameof(AutoTest.LogWarningPrefix)));
            harmony.Patch(AccessTools.Method(typeof(Root_Play), nameof(Root_Play.SetupForQuickTestPlay)),
                prefix: new HarmonyMethod(typeof(AutoTest), nameof(AutoTest.SetupPrefix)));
            System.Reflection.MethodInfo dropAt = AccessTools.Method(typeof(Paratrooper), "Vehicles.IAirDroppable.TryDropAt");
            if (dropAt != null)
            {
                harmony.Patch(dropAt, postfix: new HarmonyMethod(typeof(AutoTest), nameof(AutoTest.DropAtPostfix)));
            }
        }
    }

    /// <summary>Drives the test once a frame while a game is being played (Game.FillComponents adds it to every game).</summary>
    public class AutoTestGameComponent : GameComponent
    {
        public AutoTestGameComponent(Game game)
        {
        }

        public override void GameComponentUpdate()
        {
            if (AutoTest.Active)
            {
                AutoTest.Update();
            }
        }
    }

    /// <summary>
    /// The test aircraft's arrival: records the tick and removes the aircraft with its crew, as a landing would
    /// take it off the world map. VF calls it after the last node, from inside MoveForward; the aircraft must be
    /// gone by then, or VF goes on to read the first node of the now empty path.
    /// </summary>
    public class TestArrivalAction : IArrivalAction
    {
        public static readonly Dictionary<int, int> ArrivedAt = new Dictionary<int, int>(); // aerial ID -> tick

        private AerialVehicleInFlight aerial;

        public TestArrivalAction()
        {
        }

        public TestArrivalAction(AerialVehicleInFlight aerial)
        {
            this.aerial = aerial;
        }

        public void Arrived(GlobalTargetInfo target)
        {
            if (aerial == null)
            {
                return;
            }
            ArrivedAt[aerial.ID] = Find.TickManager.TicksGame;
            if (!aerial.Destroyed)
            {
                aerial.Destroy();
            }
        }

        public void ExposeData()
        {
            Scribe_References.Look(ref aerial, "aerial");
        }
    }

    public static class AutoTest
    {
        private const string AircraftDefName = "FFFVFTest_Aircraft";
        private const string SaveName = "FFFVF_AutoTest";
        private const int DefaultTimeoutMinutes = 15;

        public static bool Active => GenCommandLine.CommandLineArgPassed("fffvfautotest");

        private static readonly Stopwatch clock = new Stopwatch();
        private static readonly object reportLock = new object();
        private static readonly StringBuilder body = new StringBuilder();
        private static readonly List<string> errors = new List<string>();
        private static readonly List<string> warnings = new List<string>();
        private static readonly List<AirCombatEvent> events = new List<AirCombatEvent>();
        private static Timer watchdog;
        private static string reportPath;
        private static string seed;
        private static string phase = "loading mods";
        private static int passed;
        private static int failed;
        private static int step;
        private static int waitFrames;
        private static int frame;
        private static int quitFrame = -1;
        private static bool finished;
        private static bool subscribed;

        // Carried between steps.
        private static AerialVehicleInFlight pending;
        private static HashSet<int> crashSitesBefore = new HashSet<int>();
        private static int savedAerialId = -1;
        private static PlanetTile savedDestination = PlanetTile.Invalid;
        private static Vector3 savedDrawPos;
        private static int savedTick;
        private static readonly List<Vector3> savedPrediction = new List<Vector3>(); // predicted position i ticks after saving
        private static float savedAngularSpeed;
        private static string heldVehicleId; // a landing held by the map-layer air defense over the save

        public static void Init()
        {
            clock.Start();
            reportPath = GenCommandLine.TryGetCommandLineArg("fffvfreport", out string path) && !path.NullOrEmpty()
                ? path
                : Path.Combine(GenFilePaths.SaveDataFolderPath, "FFFVF_AutoTest_Report.txt");
            seed = GenCommandLine.TryGetCommandLineArg("fffvfseed", out string s) && !s.NullOrEmpty() ? s : "fffvfautotest";
            int minutes = GenCommandLine.TryGetCommandLineArg("fffvftimeout", out string m) && int.TryParse(m, out int parsed) ? parsed : DefaultTimeoutMinutes;
            // Last resort when the game never reaches a playable map (an exception in world or map generation
            // sends it back to the main menu, where no game component runs).
            watchdog = new Timer(_ =>
            {
                Info("Timed out after " + minutes + " minutes in phase \"" + phase + "\".");
                failed++;
                WriteReport();
                Environment.Exit(2);
            }, null, TimeSpan.FromMinutes(minutes), Timeout.InfiniteTimeSpan);
            WriteReport();
        }

        // ---------------------------------------------------------------- log capture

        /// <summary>Every paratrooper drop VF attempts: the drop point and whether it found a cell.</summary>
        public static readonly List<string> DropAttempts = new List<string>();

        public static void DropAtPostfix(Map map, IntVec3 center, bool __result)
        {
            DropAttempts.Add(center + (center.InBounds(map) ? (center.Fogged(map) ? " fogged" : "") : " out of bounds") + (__result ? " ok" : " FAILED"));
        }

        public static void LogErrorPrefix(string text)
        {
            lock (reportLock)
            {
                errors.Add("[" + phase + "] " + text);
            }
        }

        public static void LogWarningPrefix(string text)
        {
            lock (reportLock)
            {
                warnings.Add("[" + phase + "] " + text);
            }
        }

        // ---------------------------------------------------------------- game setup

        /// <summary>Root_Play.SetupForQuickTestPlay with a fixed world seed and a smaller map.</summary>
        public static bool SetupPrefix()
        {
            try
            {
                phase = "world generation";
                Current.ProgramState = ProgramState.Entry;
                Game.ClearCaches();
                Current.Game = new Game();
                Current.Game.InitData = new GameInitData();
                Current.Game.Scenario = ScenarioDefOf.Crashlanded.scenario.CopyForEditing();
                Find.Scenario.PreConfigure();
                Current.Game.storyteller = new Storyteller(StorytellerDefOf.Cassandra, DifficultyDefOf.Rough);
                Current.Game.World = WorldGenerator.GenerateWorld(0.3f, seed, OverallRainfall.Normal, OverallTemperature.Normal, OverallPopulation.Normal, LandmarkDensity.Normal);
                Find.GameInitData.ChooseRandomStartingTile();
                Find.GameInitData.mapSize = 150;
                phase = "starting pawns";
                // Without Ideology, WorldGenerator.GenerateWorld has already done this, as vanilla's pages rely on.
                if (ModsConfig.IdeologyActive)
                {
                    Find.Scenario.PostIdeoChosen();
                }
                phase = "map generation";
            }
            catch (Exception ex)
            {
                Check(false, "Game setup in phase \"" + phase + "\"", ex.ToString());
                WriteReport();
                throw;
            }
            return false;
        }

        // ---------------------------------------------------------------- driver

        public static void Update()
        {
            frame++;
            if (quitFrame >= 0)
            {
                if (frame - quitFrame > 240)
                {
                    Environment.Exit(failed == 0 ? 0 : 1);
                }
                return;
            }
            if (finished || Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null || LongEventHandler.AnyEventNowOrWaiting)
            {
                return;
            }
            // Paused also while waiting: the steps tick the game themselves, and a reloaded game starts unpaused,
            // which would move the aircraft between saving and checking.
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            if (waitFrames > 0)
            {
                waitFrames--;
                return;
            }
            try
            {
                RunStep();
            }
            catch (Exception ex)
            {
                Check(false, "Step " + step + " (" + phase + ") ran without an exception", ex.ToString());
                Finish();
            }
        }

        private static void RunStep()
        {
            switch (step)
            {
                case 0: Arrival(); break;
                case 1: Bootstrap(); break;
                case 2: TrackGeometryAndArrival(); break;
                case 3: RouteChange(); break;
                case 4: HitStillFlying(); break;
                case 5: NpcDownOverEmptyTile(); break;
                case 6: NpcDownOverPlayerMap(); break;
                case 7: NpcDownOverPlayerMapAfter(); break;
                case 8: PlayerDownOverEmptyTile(); break;
                case 9: PlayerDownOverEmptyTileAfter(); break;
                case 10: BlockadeDispatch(); break;
                case 11: DownOverSettlement(); break;
                case 12: MapLandingRelease(); break;
                case 13: MapLandingIntercept(); break;
                case 14: Paratroopers(); break;
                case 15: MissileDamage(); break;
                case 16: VehiclePlatforms(); break;
                case 17: SaveGame(); break;
                case 18: LoadGame(); break;
                case 19: AfterLoad(); break;
                case 20: AfterLoadLanding(); break;
                case 21: AfterLoadPlatforms(); break;
                case 22: Engagement(); break;
                case 23: NeutralOverflightStep(); break;
                default: Finish(); return;
            }
            step++;
            if (waitFrames < 5)
            {
                waitFrames = 5;
            }
            WriteReport();
        }

        // ---------------------------------------------------------------- steps

        private static void Arrival()
        {
            Section("Arrival");
            Map map = Find.CurrentMap;
            int start = Find.TickManager.TicksGame;
            while (map.mapPawns.FreeColonistsSpawnedCount == 0 && Find.TickManager.TicksGame - start < 2500)
            {
                Find.TickManager.DoSingleTick();
            }
            Info("Colonists on the map after " + (Find.TickManager.TicksGame - start) + " ticks; home tile " + map.Tile + ".");
            if (!subscribed)
            {
                AirCombatEvents.Raised += e =>
                {
                    lock (reportLock)
                    {
                        events.Add(e);
                    }
                };
                subscribed = true;
            }
        }

        private static void Bootstrap()
        {
            Section("Bootstrap");
            Check(FFF_FeatureRegistry.IsEnabled(FFF_AerospaceFeatures.Missiles), "FFF missiles and air defense is on (the test aircraft's AirTargetExtension turns it on)");
            Check(VFCompatBootstrap.Active, "FortifiedVF is active");
            CheckPatched(AccessTools.Method(typeof(AerialVehicleInFlight), nameof(AerialVehicleInFlight.ArriveAtTile)), "AerialVehicleInFlight.ArriveAtTile");
            CheckPatched(AccessTools.Method(typeof(LaunchTargeter), "TargeterOnGUI"), "LaunchTargeter.TargeterOnGUI");
            VehicleDef def = AircraftDef;
            Check(def != null, "Test aircraft " + AircraftDefName + " is loaded");
            Check(def?.GetModExtension<AirTargetExtension>() != null, "It has an AirTargetExtension");
            Check(def?.GetModExtension<VFAirInterceptExtension>() != null, "It has a VFAirInterceptExtension");
            Check(HostileFaction != null, "There is a hostile humanlike faction", HostileFaction?.Name);
            Check(WorldComponent_AirDefenseNetwork.Current != null, "The air defense network world component exists");
        }

        private static void CheckPatched(System.Reflection.MethodBase method, string label)
        {
            Patches info = method == null ? null : Harmony.GetPatchInfo(method);
            Check(info != null && info.Owners.Contains("Fortified.VF"), label + " is patched by Fortified.VF",
                info == null ? (method == null ? "method not found" : "no patches") : string.Join(", ", info.Owners));
        }

        /// <summary>
        /// A hostile aircraft from 12-16 tiles out, over a waypoint, to the player's home. The provider turns it into
        /// a track whose predicted positions and arrival time match what VF then flies, and its arrival is reported.
        /// </summary>
        private static void TrackGeometryAndArrival()
        {
            Section("Track geometry and arrival");
            PlanetTile home = Home.Tile;
            PlanetTile start = FindTile(home, 12, 16);
            PlanetTile mid = FindTile(start, 4, 6, t => Find.WorldGrid.ApproxDistanceInTiles(t, home) < Find.WorldGrid.ApproxDistanceInTiles(start, home));
            if (!start.Valid || !mid.Valid)
            {
                Check(false, "Found tiles for the flight", start + " / " + mid);
                return;
            }
            AerialVehicleInFlight aerial = Launch(HostileFaction, start, mid, home);
            AerialVehicleAirTrack track = ProviderTrack(aerial);
            Check(track != null, "The provider yields the hostile aircraft as a track");
            if (track == null)
            {
                return;
            }
            Check(track.Destination == home, "Its destination is the player's home", track.Destination + " vs " + home);
            Check(track.TargetParent == Home, "Its target is the home settlement", track.TargetParent?.Label);
            Check(track.Attacker == HostileFaction, "Its attacker is the aircraft's faction", track.Attacker?.Name);
            Check(BlockadeHitUtility.InFlight(aerial), "The blockade sees it as an aircraft in flight");

            int bend = Mathf.CeilToInt(Find.WorldGrid.ApproxDistanceInTiles(start, mid) / Mathf.Max(0.0001f, TilesPerTick(track))) + 200;
            int eta = track.TicksToArrival;
            Vector3 at30 = track.PositionAt(30);
            Vector3 atBend = track.PositionAt(bend);
            int launched = Find.TickManager.TicksGame;
            Info("Flight: " + start + " -> " + mid + " -> " + home + ", predicted arrival in " + eta + " ticks, checking past the bend at +" + bend + ".");

            TickFor(30);
            float err30 = MissileWorldUtility.SurfaceTilesBetween(at30, aerial.DrawPos);
            Check(err30 < 0.25f, "The predicted position 30 ticks ahead matches", err30.ToString("0.000") + " tiles off");
            // 網路每 tick 只問一次來源：同一 tick 中途生成的載具要到下一 tick 才看得到，所以在走過幾 tick 後才檢查。
            Check(WorldComponent_AirDefenseNetwork.Current.TrackOf(aerial) != null, "The air defense network knows it as a track once a tick has passed");

            if (bend < eta)
            {
                TickTo(launched + bend);
                if (!aerial.Destroyed)
                {
                    float errBend = MissileWorldUtility.SurfaceTilesBetween(atBend, aerial.DrawPos);
                    Check(errBend < 0.5f, "The predicted position past the waypoint matches", errBend.ToString("0.000") + " tiles off");
                }
            }
            else
            {
                Info("SKIP  the waypoint is reached after the predicted arrival (" + bend + " >= " + eta + ").");
            }

            int id = aerial.ID;
            int deadline = launched + eta * 2 + 2500;
            while (!aerial.Destroyed && Find.TickManager.TicksGame < deadline)
            {
                Find.TickManager.DoSingleTick();
            }
            Check(TestArrivalAction.ArrivedAt.TryGetValue(id, out int arrivedAt), "The aircraft arrives home");
            if (arrivedAt > 0)
            {
                int actual = arrivedAt - launched;
                Check(Mathf.Abs(actual - eta) <= Mathf.Max(20, eta * 0.05f), "It arrives when the track predicted", "predicted " + eta + ", took " + actual);
            }
            Check(EventsFor(id).Any(e => e.Kind == AirCombatEventKind.TrackArrived), "A TrackArrived event is raised for it",
                string.Join(", ", EventsFor(id).Select(e => e.Kind)));
            Check(ProviderTrack(aerial) == null, "The provider no longer yields it");
        }

        private static void RouteChange()
        {
            Section("Route change");
            PlanetTile home = Home.Tile;
            PlanetTile start = FindTile(home, 10, 14);
            PlanetTile other = FindTile(start, 6, 10, t => t != home);
            AerialVehicleInFlight aerial = Launch(HostileFaction, start, home);
            AerialVehicleAirTrack track = ProviderTrack(aerial);
            if (track == null)
            {
                Check(false, "The provider yields the aircraft");
                return;
            }
            int revision = track.RouteRevision;
            TickFor(10);
            aerial.OrderFlyToTiles(new List<FlightNode> { new FlightNode(other) }, new TestArrivalAction(aerial));
            Check(track.Destination == other, "The new destination is read from the new path", track.Destination + " vs " + other);
            Check(track.RouteRevision == revision + 1, "The route revision goes up by one", revision + " -> " + track.RouteRevision);
            Check(track.TargetParent == null || track.TargetParent != Home, "The target is no longer the home settlement");
            aerial.Destroy();
        }

        private static void HitStillFlying()
        {
            Section("Hit, still flying");
            SetExt(40f, 0f);
            AerialVehicleInFlight aerial = Launch(HostileFaction, FindTile(Home.Tile, 10, 14), Home.Tile);
            AerialVehicleAirTrack track = ProviderTrack(aerial);
            if (track == null)
            {
                Check(false, "The provider yields the aircraft");
                return;
            }
            // The hit's penetration beats this armor, so the first hit should land (up to three in case VF puts it into
            // a crew member instead).
            float before = Health(aerial.Vehicle);
            int hits = 0;
            while (hits < 3 && Health(aerial.Vehicle) >= before && !aerial.Destroyed)
            {
                track.Notify_Intercepted(Faction.OfPlayer);
                hits++;
            }
            float after = Health(aerial.Vehicle);
            Check(after < before, "The hit damages the aircraft", before + " -> " + after + " after " + hits + " hit(s); "
                + string.Join(", ", aerial.Vehicle.statHandler.components.Select(c => c.props.key + " " + c.Health)));
            Check(!aerial.Destroyed && aerial.Flying, "It keeps flying");
            Check(ProviderTrack(aerial) != null, "It is still a track");
            if (!aerial.Destroyed)
            {
                aerial.Destroy();
            }
        }

        private static void NpcDownOverEmptyTile()
        {
            Section("NPC shot down over an empty tile");
            SetExt(40f, 1f);
            HashSet<int> sitesBefore = CrashSiteIds();
            PlanetTile start = FindTile(Home.Tile, 12, 16);
            AerialVehicleInFlight aerial = Launch(HostileFaction, start, Home.Tile);
            VehiclePawn vehicle = aerial.Vehicle;
            List<Pawn> crew = vehicle.AllPawnsAboard.ToList();
            AerialVehicleAirTrack track = ProviderTrack(aerial);
            if (track == null)
            {
                Check(false, "The provider yields the aircraft");
                return;
            }
            TickFor(5);
            track.Notify_Intercepted(Faction.OfPlayer);
            Check(aerial.Destroyed, "The aircraft is removed from the world map");
            Check(vehicle.Destroyed || vehicle.Discarded, "The vehicle is gone", vehicle.Destroyed + "/" + vehicle.Discarded);
            Check(crew.All(p => p.Dead && !p.Discarded && p.IsWorldPawn()), "Its crew is dead and kept as world pawns, not discarded", string.Join(", ", crew.Select(p => p.LabelShort + (p.Discarded ? " discarded" : p.Dead ? " dead" : " alive") + (p.IsWorldPawn() ? ", world pawn" : ""))));
            Check(!CrashSiteIds().Except(sitesBefore).Any(), "No crash site map is made for it");
        }

        /// <summary>A hostile aircraft shot down right over the player's map crashes into that map, through VF.</summary>
        private static void NpcDownOverPlayerMap()
        {
            Section("NPC shot down over the player's map");
            SetExt(40f, 1f);
            PlanetTile away = FindTile(Home.Tile, 8, 12);
            AerialVehicleInFlight aerial = Launch(HostileFaction, Home.Tile, away);
            AerialVehicleAirTrack track = ProviderTrack(aerial);
            if (track == null)
            {
                Check(false, "The provider yields the aircraft");
                return;
            }
            crashSitesBefore = CrashSiteIds();
            int crashingBefore = CrashingOnHome().Count;
            track.Notify_Intercepted(Faction.OfPlayer);
            List<VehicleSkyfaller_Crashing> crashing = CrashingOnHome();
            Check(crashing.Count > crashingBefore, "A crashing skyfaller appears on the home map", crashingBefore + " -> " + crashing.Count);
            Check(!CrashSiteIds().Except(crashSitesBefore).Any(), "No crash site map is made");
            Check(aerial.Destroyed, "The aircraft leaves the world map");
            pending = aerial;
            TickFor(600);
        }

        private static void NpcDownOverPlayerMapAfter()
        {
            phase = "NPC shot down over the player's map";
            Map map = Home.Map;
            List<VehiclePawn> landed = map.listerThings.AllThings.OfType<VehiclePawn>().Where(v => v.def.defName == AircraftDefName).ToList();
            Check(CrashingOnHome().Count == 0, "The skyfaller has landed");
            Info(landed.Count + " test aircraft on the home map after the crash.");
            foreach (VehiclePawn v in landed)
            {
                DisposeCrew(v);
                if (!v.Destroyed)
                {
                    v.Destroy();
                }
            }
            RemoveRaiders(map); // raiders thrown out by the crash
            pending = null;
        }

        /// <summary>A player aircraft shot down anywhere goes through VF's crash: a crash site map with the crew.</summary>
        private static void PlayerDownOverEmptyTile()
        {
            Section("Player shot down over an empty tile");
            SetExt(40f, 1f);
            PlanetTile start = FindTile(Home.Tile, 6, 8);
            PlanetTile to = FindTile(start, 8, 12, t => Find.WorldGrid.ApproxDistanceInTiles(t, Home.Tile) > 10);
            AerialVehicleInFlight aerial = Launch(Faction.OfPlayer, start, to);
            AerialVehicleAirTrack track = ProviderTrack(aerial);
            if (track == null)
            {
                Check(false, "The provider yields the player's aircraft");
                return;
            }
            crashSitesBefore = CrashSiteIds();
            TickFor(10);
            track.Notify_Intercepted(HostileFaction);
            pending = aerial;
            waitFrames = 60;
        }

        private static void PlayerDownOverEmptyTileAfter()
        {
            phase = "Player shot down over an empty tile";
            List<CrashSite> made = Find.WorldObjects.AllWorldObjects.OfType<CrashSite>().Where(s => !crashSitesBefore.Contains(s.ID)).ToList();
            Check(made.Count == 1, "A crash site is made", made.Count.ToString());
            Check(made.Any(s => s.HasMap), "It has a map");
            Check(pending == null || pending.Destroyed || !pending.Flying, "The aircraft is no longer flying");
            Check(made.Any(s => s.HasMap && s.Map.listerThings.AllThings.Any(t => t is VehicleSkyfaller_Crashing || (t is VehiclePawn v && v.def.defName == AircraftDefName))),
                "The aircraft comes down on the crash site map");
            foreach (CrashSite site in made)
            {
                RemoveCrashSite(site);
            }
            pending = null;
        }

        private static void BlockadeDispatch()
        {
            Section("Blockade hit dispatch");
            SetExt(40f, 1f);
            AerialVehicleInFlight aerial = Launch(HostileFaction, FindTile(Home.Tile, 12, 16), Home.Tile);
            TickFor(5);
            Check(BlockadeHitUtility.InFlight(aerial), "The blockade sees the aircraft in flight");
            BlockadeHitUtility.ApplyHit(aerial, Faction.OfPlayer);
            Check(aerial.Destroyed, "A blockade hit reaches FortifiedVF and downs it");
            Check(!BlockadeHitUtility.InFlight(aerial), "It is no longer in flight");
        }

        /// <summary>
        /// A player aircraft shot down right over a hostile settlement that has no map yet. VF's crash event would make
        /// the settlement's map and fail treating it as a crash site; FortifiedVF moves the crash to a free tile next to it.
        /// </summary>
        private static void DownOverSettlement()
        {
            Section("Player shot down over a settlement without a map");
            Settlement settlement = Find.WorldObjects.Settlements
                .Where(s => s.Faction != null && s.Faction.HostileTo(Faction.OfPlayer) && !s.HasMap && s.Tile.Layer == Home.Tile.Layer)
                .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Tile, Home.Tile))
                .FirstOrDefault();
            if (settlement == null)
            {
                Info("SKIP  no hostile settlement without a map.");
                return;
            }
            SetExt(40f, 1f);
            PlanetTile away = FindTile(settlement.Tile, 6, 10);
            AerialVehicleInFlight aerial = Launch(Faction.OfPlayer, settlement.Tile, away);
            AerialVehicleAirTrack track = ProviderTrack(aerial);
            Check(aerial.Tile == settlement.Tile, "The aircraft is over " + settlement.Label);
            if (track == null)
            {
                Check(false, "The provider yields the player's aircraft");
                return;
            }
            crashSitesBefore = CrashSiteIds();
            int errorsBefore = errors.Count;
            track.Notify_Intercepted(settlement.Faction);
            List<CrashSite> made = Find.WorldObjects.AllWorldObjects.OfType<CrashSite>().Where(s => !crashSitesBefore.Contains(s.ID)).ToList();
            Check(errors.Count == errorsBefore, "VF's crash event runs without an error", errors.Skip(errorsBefore).FirstOrDefault());
            Check(!settlement.HasMap, "The settlement's map is not generated");
            Check(made.Count == 1 && made[0].HasMap, "A crash site with a map is made", made.Count.ToString());
            Check(made.Count == 1 && Find.WorldGrid.IsNeighbor(made[0].Tile, settlement.Tile), "It is next to the settlement");
            Check(made.Any(s => s.HasMap && s.Map.listerThings.AllThings.Any(t => t is VehicleSkyfaller_Crashing || (t is VehiclePawn v && v.def.defName == AircraftDefName))),
                "The aircraft comes down there");
            foreach (CrashSite site in made)
            {
                RemoveCrashSite(site);
            }
        }

        /// <summary>
        /// Map layer (M2): a VF landing on the home map. Without a hostile radar it lands as usual; with the player's
        /// radar a hostile landing is held as an air defense target, and when nothing intercepts it, it is put back
        /// where it was going, facing the same way, and lands.
        /// </summary>
        private static void MapLandingRelease()
        {
            Section("Map layer: landing held and released");
            Map map = Home.Map;
            CheckPatched(AccessTools.Method(typeof(GenSpawn), nameof(GenSpawn.Spawn),
                new[] { typeof(Thing), typeof(IntVec3), typeof(Map), typeof(Rot4), typeof(WipeMode), typeof(bool), typeof(bool) }), "GenSpawn.Spawn");
            SetExt(40f, 0f);

            VehicleSkyfaller_Arriving own = Land(Faction.OfPlayer, Rot4.East, out VehiclePawn ownVehicle);
            Check(own.Spawned && AirTarget(own) == null, "A player landing with no hostile radar on the map is left alone");
            TickUntil(() => ownVehicle.Spawned, 3000);
            Check(ownVehicle.Spawned, "It lands");
            RemoveVehicle(ownVehicle);

            MapComponent_AirDefense comp = map.GetComponent<MapComponent_AirDefense>();
            Building radar = PlaceRadar(map);
            Check(radar != null && radar.Spawned, "The test search radar is placed on the home map");
            Check(comp.ResolveDefender(HostileFaction) == Faction.OfPlayer, "The player defends the home map against the hostile faction");

            int detected = EventCount(AirCombatEventKind.TrackDetected);
            // VF itself never lands a vehicle with a raid lord (its raids walk in, its airdrop is paratroopers), but a
            // mod sending one may assign the lord before landing: holding and releasing must not lose it.
            Lord raid = LordMaker.MakeNewLord(HostileFaction, new LordJob_AssaultColony(HostileFaction), map);
            int lordErrors = errors.Count;
            VehicleSkyfaller_Arriving sf = Land(HostileFaction, Rot4.East, out VehiclePawn vehicle, raid);
            AirDefenseTarget target = AirTarget(sf);
            Check(!sf.Spawned, "A hostile landing is taken off the map");
            Check(target != null, "It is held as an air defense target");
            if (target == null)
            {
                RemoveVehicle(vehicle);
                return;
            }
            AirDefenseWave wave = comp.WaveOf(target);
            Info("Warning window " + (wave.tickToImpact - Find.TickManager.TicksGame) + " ticks.");
            Check(wave.defenderFaction == Faction.OfPlayer, "The player is the defender");
            Check(target.DisplayLabel(0) == vehicle.LabelCap, "The alert names the vehicle", target.DisplayLabel(0));
            Check(target.ContainedPawns.Count == vehicle.AllPawnsAboard.Count && target.ContainedPawns.Count > 0, "The crew counts as aboard", target.ContainedPawns.Count.ToString());
            Check(EventCount(AirCombatEventKind.TrackDetected) > detected, "A TrackDetected event is raised");
            Check(target.speed == AircraftDef.GetModExtension<AirTargetExtension>().speed, "The target takes the aircraft's AirTargetExtension", target.speed.ToString());

            TickTo(wave.tickToImpact + 1);
            Check(sf.Spawned && !sf.Destroyed, "Not intercepted, the landing is put back on the map");
            Check(AirTarget(sf) == null && !comp.Waves.Contains(wave), "It is not held again");
            Check(sf.Rotation == Rot4.East, "It keeps its landing direction", sf.Rotation.ToStringHuman());
            TickUntil(() => vehicle.Spawned, 3000);
            Check(vehicle.Spawned && vehicle.Map == map, "The vehicle lands");
            Check(vehicle.GetLord() == raid && map.lordManager.lords.Contains(raid), "It is still in the raid lord it had before landing",
                vehicle.GetLord()?.LordJob?.GetType().Name ?? "no lord");
            Check(errors.Count == lordErrors, "No errors while the lord's only member was held", errors.Skip(lordErrors).FirstOrDefault());
            RemoveVehicle(vehicle);
        }

        /// <summary>A held landing that is intercepted (both intercept endings) crashes through VF instead, damaged.</summary>
        private static void MapLandingIntercept()
        {
            Section("Map layer: landing intercepted");
            Map map = Home.Map;
            MapComponent_AirDefense comp = map.GetComponent<MapComponent_AirDefense>();
            SetExt(40f, 0f);
            // Penetration above the aircraft's armor: VF's armor roll can deflect or halve a hit otherwise.
            AircraftDef.GetModExtension<VFAirInterceptExtension>().hitArmorPenetration = 1f;

            VehicleSkyfaller_Arriving a = Land(HostileFaction, Rot4.East, out VehiclePawn va);
            VehicleSkyfaller_Arriving b = Land(HostileFaction, Rot4.West, out VehiclePawn vb);
            AirDefenseTarget ta = AirTarget(a);
            AirDefenseTarget tb = AirTarget(b);
            Check(ta != null && tb != null, "Both landings are held");
            if (ta == null || tb == null)
            {
                RemoveVehicle(va);
                RemoveVehicle(vb);
                return;
            }
            float healthA = Health(va);
            float healthB = Health(vb);

            comp.RemoveTarget(ta.id); // a midcourse hit: Discard
            Check(CrashingOnHome().Any(c => c.vehicle == va), "A midcourse kill turns the landing into a VF crash");
            Check(Health(va) < healthA, "The vehicle takes the hit's damage", healthA + " -> " + Health(va));
            Check(a.Destroyed, "The held landing is gone");
            Check(AirTarget(a) == null, "It is no longer a target");

            tb.SpawnDebris(map, IntVec3.Invalid); // a terminal kill
            comp.WaveOf(tb)?.targets.Remove(tb);
            Check(CrashingOnHome().Any(c => c.vehicle == vb), "A terminal kill also crashes through VF");
            Check(Health(vb) < healthB, "That vehicle is damaged too", healthB + " -> " + Health(vb));
            AircraftDef.GetModExtension<VFAirInterceptExtension>().hitArmorPenetration = -1f;

            TickFor(600);
            Check(!CrashingOnHome().Any(c => c.vehicle == va || c.vehicle == vb), "Both crashes have come down");
            Info("After the crashes: " + DescribeVehicle(va) + "; " + DescribeVehicle(vb) + ".");
            RemoveVehicle(va);
            RemoveVehicle(vb);
            RemoveRaiders(map);
        }

        /// <summary>
        /// M4: missile damage on a VF vehicle. Direct-hit warheads (blades, thermobaric, bunker buster structure damage)
        /// go through MissileDirectDamage, which FortifiedVF points at the vehicle cell nearest the blast; explosions go
        /// through VF's own reroute. The test tank has a front and a rear armor row, so each check reads which side was hit.
        /// </summary>
        private static void MissileDamage()
        {
            Section("Map layer: missile damage on a vehicle");
            Map map = Home.Map;
            VehicleDef def = DefDatabase<VehicleDef>.GetNamedSilentFail("FFFVFTest_Tank");
            Check(def != null, "Test tank FFFVFTest_Tank is loaded");
            if (def == null) { return; }
            Check(MissileDirectDamage.Override != null && MissileDirectDamage.IsVehicle != null, "FortifiedVF set the direct damage hooks");
            // The tank's 3x3 must be standable; out to 5 cells (the blasts reach 4.5) nothing that could soak up or block a hit.
            if (!CellFinder.TryFindRandomCell(map, c => CellRect.CenteredOn(c, 5).InBounds(map)
                    && CellRect.CenteredOn(c, 1).Cells.All(x => x.Standable(map))
                    && CellRect.CenteredOn(c, 5).Cells.All(x => !x.Roofed(map) && x.GetFirstPawn(map) == null && x.GetEdifice(map) == null),
                    out IntVec3 at))
            {
                Info("SKIP  no clear 11x11 area for the test tank.");
                return;
            }
            VehiclePawn tank = VehicleSpawner.GenerateVehicle(def, Faction.OfPlayer);
            GenSpawn.Spawn(tank, at, map, Rot4.North);
            float front() => tank.statHandler.GetComponent("FrontArmor").Health;
            float rear() => tank.statHandler.GetComponent("RearArmor").Health;
            float hull() => tank.statHandler.GetComponent("Hull").Health;
            try
            {
                float f0 = front(), r0 = rear(), h0 = hull();
                new WarheadEffect_KineticBlades().Apply(4f, at + new IntVec3(0, 0, 3), map, HostileFaction);
                Check(front() < f0 && rear() == r0 && hull() == h0, "Kinetic blades from the north hit the front armor only",
                    "front " + f0 + "->" + front() + ", rear " + r0 + "->" + rear() + ", hull " + h0 + "->" + hull());

                f0 = front(); r0 = rear(); h0 = hull();
                new WarheadEffect_Thermobaric().Apply(8f, at + new IntVec3(0, 0, -3), map, HostileFaction);
                Check(rear() < r0 && front() == f0 && hull() == h0, "A thermobaric burn from the south hits the rear armor only",
                    "front " + f0 + "->" + front() + ", rear " + r0 + "->" + rear() + ", hull " + h0 + "->" + hull());
                foreach (Fire fire in map.listerThings.ThingsOfDef(ThingDefOf.Fire).Cast<Fire>().ToList()) { fire.Destroy(); }

                f0 = front(); r0 = rear(); h0 = hull();
                MissileExplosion.Do(at + new IntVec3(0, 0, 4), map, 3.5f, DamageDefOf.Bomb, null, 20);
                TickFor(30);
                Check(front() < f0 && rear() == r0 && hull() == h0, "A missile explosion to the north damages the front armor only (VF's reroute)",
                    "front " + f0 + "->" + front() + ", rear " + r0 + "->" + rear() + ", hull " + h0 + "->" + hull());

                f0 = front(); r0 = rear(); h0 = hull();
                new PayloadEffect_BunkerBuster { damageAmount = 1, structureDamage = 200 }.Apply(1f, at + new IntVec3(0, 0, -2), map, HostileFaction);
                TickFor(30);
                Check(r0 - rear() + (h0 - hull()) >= 150f && front() == f0, "A bunker buster's structure damage hits the vehicle from the near side",
                    "front " + f0 + "->" + front() + ", rear " + r0 + "->" + rear() + ", hull " + h0 + "->" + hull());
                Check(tank.Spawned && !tank.Destroyed, "The tank is still standing");
            }
            finally
            {
                foreach (Fire fire in map.listerThings.ThingsOfDef(ThingDefOf.Fire).Cast<Fire>().ToList()) { fire.Destroy(); }
                if (!tank.Destroyed) { tank.Destroy(); }
            }
        }

        private const string RadarTruckDefName = "FFFVFTest_RadarTruck";

        /// <summary>
        /// M5: VF vehicles as air defense platforms. A radar truck is a sensor only while deployed (and manned); deployed
        /// trucks refuse draft orders; an NPC truck counts as deployed while parked. A SAM truck fires on a held hostile
        /// landing through the IMapAirEffector framework, paying one steel from cargo per shot. The deployed radar truck
        /// is left on the map over the save (checked in AfterLoadPlatforms).
        /// </summary>
        private static void VehiclePlatforms()
        {
            Section("Map layer: vehicles as air defense platforms");
            Map map = Home.Map;
            VehicleDef radarDef = DefDatabase<VehicleDef>.GetNamedSilentFail(RadarTruckDefName);
            VehicleDef samDef = DefDatabase<VehicleDef>.GetNamedSilentFail("FFFVFTest_SamTruck");
            Check(radarDef != null && samDef != null, "The test radar and SAM trucks are loaded");
            if (radarDef == null || samDef == null) { return; }

            VehiclePawn radar = SpawnTruck(radarDef, Faction.OfPlayer, map);
            CompVehicleDeployment deploy = radar.GetComp<CompVehicleDeployment>();
            CompVehicleSearchRadar sensor = radar.GetComp<CompVehicleSearchRadar>();
            bool inSensors() => AirSensors.ActiveOn(map, Faction.OfPlayer).Contains(sensor);
            Check(deploy != null && sensor != null, "The radar truck has the deployment and radar comps");
            if (deploy == null || sensor == null) { RemoveVehicle(radar); return; }
            Check(!sensor.Active && !inSensors(), "Stowed, its radar is off");
            Check(!deploy.CanDeploy().Accepted, "It cannot deploy without an operator", deploy.CanDeploy().Reason);
            radar.TryAddPawn(PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true)));
            Check(deploy.CanDeploy().Accepted, "With an operator aboard it can deploy", deploy.CanDeploy().Reason);
            deploy.Deploy();
            Check(deploy.Deploying && !sensor.Active, "Deploying, the radar is still off");
            Check(!radar.CanDraft().Accepted, "A deploying truck refuses to be drafted", radar.CanDraft().Reason);
            TickFor(310);
            Check(deploy.Deployed && sensor.Active && inSensors(), "Deployed, it is an active sensor on the map");
            ITurretFacing dish = TurretFacing.For(radar);
            Check(dish is CompVehicleTurretFacing, "Its antenna is a VF turret behind ITurretFacing", dish?.GetType().Name ?? "none");
            float dish0 = dish?.CurRotation ?? 0f;
            TickFor(20);
            Check(dish != null && Mathf.Abs(Mathf.DeltaAngle(dish0, dish.CurRotation)) > 20f, "Deployed, the antenna spins",
                dish0.ToString("0") + " -> " + (dish?.CurRotation.ToString("0") ?? "-"));
            Check(((IAirSensor)sensor).WorldDetectionRange(AirTargetExtension.Default) > 0f, "It has a world detection range",
                ((IAirSensor)sensor).WorldDetectionRange(AirTargetExtension.Default).ToString("0.#"));
            deploy.Stow();
            Check(!sensor.Active && !inSensors(), "Stowed again, the radar goes off at once");
            float dishStowed = dish?.CurRotation ?? 0f;
            TickFor(20);
            Check(dish != null && Mathf.Approximately(dishStowed, dish.CurRotation), "Stowed, the antenna stops");
            Check(radar.CanDraft().Accepted, "Stowed, it can be drafted", radar.CanDraft().Reason);

            VehiclePawn npcRadar = SpawnTruck(radarDef, HostileFaction, map);
            npcRadar.TryAddPawn(PawnGenerator.GeneratePawn(new PawnGenerationRequest(HostileFaction.RandomPawnKind(), HostileFaction, forceGenerateNewPawn: true, mustBeCapableOfViolence: false)));
            Check(npcRadar.GetComp<CompVehicleSearchRadar>().Active, "A parked NPC radar truck counts as deployed",
                "drafted " + npcRadar.Drafted + ", moving " + (npcRadar.vehiclePather?.Moving ?? false) + ", crew " + npcRadar.AllPawnsAboard.Count
                + ", deployed " + npcRadar.GetComp<CompVehicleDeployment>().Deployed);
            RemoveVehicle(npcRadar);

            // SAM truck against a hostile landing held by the home radar.
            VehiclePawn sam = SpawnTruck(samDef, Faction.OfPlayer, map);
            CompVehicleAirDefense weapon = sam.GetComp<CompVehicleAirDefense>();
            Thing steel = ThingMaker.MakeThing(ThingDefOf.Steel);
            steel.stackCount = 2;
            sam.inventory.innerContainer.TryAdd(steel);
            int now = Find.TickManager.TicksGame;
            Check(!weapon.CanFire(now), "Stowed, the SAM truck cannot fire");
            Check(map.GetComponent<MapComponent_AirEffectors>().MapEffectors.Contains(weapon), "It is registered as a map air effector");
            sam.GetComp<CompVehicleDeployment>().Deploy();
            TickFor(70);
            Check(weapon.CanFire(Find.TickManager.TicksGame), "Deployed with ammo, it can fire", "ammo " + weapon.AmmoCount);

            VehicleSkyfaller_Arriving sf = Land(HostileFaction, Rot4.East, out VehiclePawn landing);
            Check(AirTarget(sf) != null, "A hostile landing is held");
            Vector3 landingAt = (AirTarget(sf)?.position ?? sam.Position).ToVector3Shifted();
            TickUntil(() => AirTarget(sf) == null, 2000);
            Check(CrashingOnHome().Any(c => c.vehicle == landing), "The SAM truck shoots it down: VF crash", DescribeVehicle(landing));
            TickFor(60);
            ITurretFacing samHead = TurretFacing.For(sam);
            Check(samHead != null && samHead.IsFacing(landingAt, 5f), "Its turret turned toward the landing it shot at",
                (samHead?.CurRotation.ToString("0") ?? "-") + " vs " + (landingAt - sam.DrawPos).AngleFlat().ToString("0"));
            Check(weapon.AmmoCount == 1, "One steel was used", weapon.AmmoCount.ToString());
            Check(!weapon.CanFire(Find.TickManager.TicksGame), "It is cooling down after the shot");
            sam.inventory.innerContainer.ClearAndDestroyContents();
            TickFor(130);
            Check(!weapon.CanFire(Find.TickManager.TicksGame), "Without ammo it cannot fire");
            TickFor(600);
            RemoveVehicle(landing);
            RemoveVehicle(sam);
            RemoveRaiders(map);

            TelTruck(map);
            JammerTruck(map);

            deploy.Deploy();
            TickFor(310);
            Check(deploy.Deployed, "The radar truck is deployed again for the save");
        }

        /// <summary>
        /// M5 TEL: missiles in the truck's cargo are its rounds (other cargo is not); it launches only when deployed, and a
        /// launch goes out through the shipped rail launcher flow (world missile, round used up).
        /// </summary>
        private static void TelTruck(Map map)
        {
            VehicleDef def = DefDatabase<VehicleDef>.GetNamedSilentFail("FFFVFTest_TelTruck");
            CompProperties_MissileRailLauncher source = DefDatabase<ThingDef>.AllDefs
                .SelectMany(d => d.comps ?? new List<CompProperties>()).OfType<CompProperties_MissileRailLauncher>()
                .FirstOrDefault(p => !(p is CompProperties_VehicleMissileLauncher) && p.skyfaller != null && p.worldObjectDef != null && p.missileBody != null);
            ThingDef missileDef = DefDatabase<ThingDef>.AllDefs.FirstOrDefault(d => d.category == ThingCategory.Item
                && (d.HasModExtension<MissileItemExtension>() || (d.comps?.Any(c => c is CompProperties_MissileConfig) ?? false))
                && MissileRoleExtension.RoleOf(d) == MissileRole.Strike);
            if (def == null || source == null || missileDef == null)
            {
                Info("SKIP  TEL truck: needs a rail launcher and a strike missile from a content mod (run with -WithDmse).");
                return;
            }
            CompProperties_VehicleMissileLauncher props = (CompProperties_VehicleMissileLauncher)def.comps.First(c => c is CompProperties_VehicleMissileLauncher);
            props.skyfaller = source.skyfaller;
            props.skyfallerIncoming = source.skyfallerIncoming;
            props.worldObjectDef = source.worldObjectDef;
            props.missileBody = source.missileBody;
            Info("TEL uses " + source.skyfaller.defName + " / " + source.worldObjectDef.defName + ", missile " + missileDef.defName + ".");

            VehiclePawn tel = SpawnTruck(def, Faction.OfPlayer, map);
            CompVehicleMissileLauncher launcher = tel.GetComp<CompVehicleMissileLauncher>();
            Thing missile = ThingMaker.MakeThing(missileDef, GenStuff.DefaultStuffFor(missileDef));
            Thing steel = ThingMaker.MakeThing(ThingDefOf.Steel);
            steel.stackCount = 10;
            tel.inventory.innerContainer.TryAdd(missile);
            tel.inventory.innerContainer.TryAdd(steel);
            try
            {
                Check(launcher.StrikeRounds.Count() == 1 && launcher.StrikeRounds.First().def == missileDef,
                    "Only the missile in its cargo counts as a round, not the steel", string.Join(", ", launcher.StrikeRounds.Select(t => t.def.defName)));
                Check(map.GetComponent<MapComponent_StrikePlanner>().launchers.Contains(launcher), "The strike planner lists it as a launcher");
                Check(launcher.BuildFiringConfig(launcher.StrikeRounds.First()) != null, "Its round has a firing config");

                List<PlanetTile> neighbors = new List<PlanetTile>();
                Find.WorldGrid.GetTileNeighbors(map.Tile, neighbors);
                GlobalTargetInfo target = new GlobalTargetInfo(neighbors.First());
                WorldObject_OutgoingMissile stowedShot = launcher.TryLaunchRound(target, launcher.StrikeRounds.First(), false, out string stowedReason);
                Check(stowedShot == null && !launcher.Active, "Stowed, it cannot launch", stowedReason);

                ITurretFacing head = TurretFacing.For(tel);
                Vector3 east = tel.DrawPos + new Vector3(10f, 0f, 0f);
                float stowedRotation = head?.CurRotation ?? 0f;
                head?.ForceFaceTarget(east, 200);
                TickFor(30);
                Check(head != null && Mathf.Approximately(stowedRotation, head.CurRotation), "Stowed, its launcher does not turn");

                tel.GetComp<CompVehicleDeployment>().Deploy();
                TickFor(70);
                Check(launcher.Active, "Deployed, the launcher is active");
                head?.ForceFaceTarget(east, 200);
                TickFor(70);
                Check(head != null && head.IsFacing(east, 3f) && Mathf.Abs(Mathf.DeltaAngle(head.CurRotation, 90f)) <= 3f,
                    "Deployed, an aim order turns the VF turret to face east (90 degrees, VF and vanilla agree)", head?.CurRotation.ToString("0.#") ?? "-");
                WorldObject_OutgoingMissile shot = launcher.TryLaunchRound(target, launcher.StrikeRounds.First(), false, out string reason);
                Check(shot != null, "Deployed, it launches at a nearby tile", reason);
                Check(!launcher.StrikeRounds.Any() && tel.inventory.innerContainer.TotalStackCountOfDef(ThingDefOf.Steel) == 10,
                    "The missile is used up; the steel is untouched");
                Check(launcher.OnCooldown(Find.TickManager.TicksGame), "It is cooling down");
                if (shot != null)
                {
                    TickUntil(() => shot.Spawned || shot.Destroyed, 2000);
                    Check(shot.Spawned || shot.Destroyed, "The missile leaves the map into the world", shot.Spawned ? "in flight" : "already arrived");
                    if (shot.Spawned) { shot.Destroy(); }
                }
            }
            finally
            {
                RemoveVehicle(tel);
            }
        }

        /// <summary>
        /// M5 jammer: jams (and blocks comms) only when deployed, and only then is it an emitter that anti-radiation
        /// seekers home on; the core seeker now looks at emitter pawns as well as buildings.
        /// </summary>
        private static void JammerTruck(Map map)
        {
            VehicleDef def = DefDatabase<VehicleDef>.GetNamedSilentFail("FFFVFTest_JammerTruck");
            Check(def != null, "The test jammer truck is loaded");
            if (def == null) { return; }
            VehiclePawn truck = SpawnTruck(def, Faction.OfPlayer, map);
            CompVehicleJammer jammer = truck.GetComp<CompVehicleJammer>();
            try
            {
                Check(MapComponent_EWControl.For(map)?.jammers.Contains(jammer) ?? false, "It is registered as a jammer on the map");
                Check(jammer.CurrentJamPower == 0f && !jammer.ActiveForSeeker, "Stowed, it does not jam or emit");
                IntVec3 stowedAim = GuidanceType_AntiRadiation.BestRadarCell(map, HostileFaction);
                Check(stowedAim != truck.Position, "Stowed, anti-radiation seekers ignore it", stowedAim.ToString());

                truck.GetComp<CompVehicleDeployment>().Deploy();
                TickFor(70);
                Check(jammer.CurrentJamPower > 0f && jammer.BlocksCommsNow, "Deployed, it jams and blocks comms", jammer.CurrentJamPower.ToStringPercent());
                Check(JammerUtility.AllJammers().Contains(jammer), "The world-layer jamming sees it");
                IntVec3 aim = GuidanceType_AntiRadiation.BestRadarCell(map, HostileFaction);
                Check(aim == truck.Position, "Deployed, it is the strongest emitter for anti-radiation seekers", aim + " vs " + truck.Position);

                truck.GetComp<CompVehicleDeployment>().Stow();
                Check(jammer.CurrentJamPower == 0f && !jammer.ActiveForSeeker, "Stowed again, it stops at once");
            }
            finally
            {
                RemoveVehicle(truck);
            }
        }

        private static void AfterLoadPlatforms()
        {
            phase = "Save and reload";
            Section("Map layer: platforms after loading");
            VehiclePawn radar = Home.Map.listerThings.AllThings.OfType<VehiclePawn>().FirstOrDefault(v => v.def.defName == RadarTruckDefName);
            Check(radar != null, "The radar truck is back");
            if (radar == null) { return; }
            Check(radar.GetComp<CompVehicleDeployment>().Deployed && radar.GetComp<CompVehicleSearchRadar>().Active,
                "It is still deployed and its radar is on");
            Check(!radar.CanDraft().Accepted, "It still refuses to be drafted");
            RemoveVehicle(radar);
        }

        private static VehiclePawn SpawnTruck(VehicleDef def, Faction faction, Map map)
        {
            VehiclePawn vehicle = VehicleSpawner.GenerateVehicle(def, faction);
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 40,
                    c => c.Standable(map) && !c.Roofed(map) && c.GetFirstBuilding(map) == null && !c.GetThingList(map).Any(t => t is Pawn || t is VehicleSkyfaller),
                    out IntVec3 cell))
            {
                cell = map.Center;
            }
            GenSpawn.Spawn(vehicle, cell, map, Rot4.North);
            return vehicle;
        }

        /// <summary>
        /// M3: a real VF paratrooper raid (ParatrooperDrop) on the home map with the player's radar up. Every parachute is
        /// held; one is shot down midcourse, one terminally; the rest are released, land and stay in the raid lord.
        /// </summary>
        private static void Paratroopers()
        {
            Section("Map layer: paratrooper raid");
            Map map = Home.Map;
            MapComponent_AirDefense comp = map.GetComponent<MapComponent_AirDefense>();
            PawnsArrivalModeDef mode = DefDatabase<PawnsArrivalModeDef>.GetNamedSilentFail("ParatrooperDrop");
            if (mode == null)
            {
                Info("SKIP  VF's ParatrooperDrop arrival mode is not loaded.");
                return;
            }
            IncidentParms parms = new IncidentParms
            {
                target = map,
                faction = HostileFaction,
                points = 600f,
                raidArrivalMode = mode,
                raidStrategy = RaidStrategyDefOf.ImmediateAttack,
                forced = true
            };
            HashSet<Pawn> before = new HashSet<Pawn>(map.mapPawns.AllPawns);
            HashSet<Lord> lordsBefore = new HashSet<Lord>(map.lordManager.lords);
            DropAttempts.Clear();
            List<Pawn> troopersOf(IncidentParms _) => map.lordManager.lords.Where(l => !lordsBefore.Contains(l) && l.faction == HostileFaction)
                .SelectMany(l => l.ownedPawns).ToList();
            Check(IncidentDefOf.RaidEnemy.Worker.TryExecute(parms), "The raid starts");
            TickFor(1200); // the transport drops one paratrooper every 10 ticks after a 6 s delay
            List<AirDefenseTarget> held = comp.Waves.SelectMany(w => w.targets).Where(t => t.Payload is AirdropSkyfaller).ToList();
            List<Pawn> troopers = held.SelectMany(t => t.ContainedPawns).ToList();
            int landedUnheld = map.mapPawns.AllPawnsSpawned.Count(p => p.Faction == HostileFaction && !before.Contains(p));
            List<Pawn> raiders = troopersOf(parms);
            Info("Raid of " + raiders.Count + "; drops attempted: " + (DropAttempts.Count == 0 ? "none" : string.Join(", ", DropAttempts)) + ".");
            Info(held.Count + " parachutes held, " + landedUnheld + " raiders landed without being held.");
            int dropped = DropAttempts.Count(a => a.EndsWith(" ok"));
            if (dropped == 0 && landedUnheld == 0)
            {
                // VF found no drop cell for anyone (seen once: every drop point at (0,0,0)); nothing reached our capture.
                Info("SKIP  VF dropped no parachutes (" + DropAttempts.Count + " drops failed in VF).");
                return;
            }
            Check(held.Count > 0 && landedUnheld == 0, "Every paratrooper is held by the air defense", held.Count + " held, " + landedUnheld + " landed");
            Check(held.Count == DropAttempts.Count(a => a.EndsWith(" ok")), "Each parachute VF drops is held", held.Count + " held of " + DropAttempts.Count(a => a.EndsWith(" ok")) + " dropped");
            if (held.Count < 3)
            {
                // VF's own drop-cell search can fail; the pawn then waits 5 real seconds to walk in (VF's OnFailureToDrop).
                Info("SKIP  only " + held.Count + " parachutes to test with (" + DropAttempts.Count(a => a.EndsWith("FAILED")) + " drops failed in VF).");
                return;
            }
            Lord raid = troopers[0].GetLord();
            Check(raid != null && troopers.All(p => p.GetLord() == raid), "They all keep the raid lord while held", raid?.LordJob?.GetType().Name ?? "no lord");
            Check(held.All(t => t.DisplayLabel(0).Length > 0 && comp.WaveOf(t).defenderFaction == Faction.OfPlayer), "The player defends against them");

            Pawn shotMid = held[0].ContainedPawns.First();
            comp.RemoveTarget(held[0].id); // midcourse kill: Discard
            Check(shotMid.Dead, "A midcourse kill kills the paratrooper", shotMid.LabelShort);
            Pawn shotTerminal = held[1].ContainedPawns.First();
            held[1].SpawnDebris(map, IntVec3.Invalid); // terminal kill: the body comes down in a debris pod
            comp.WaveOf(held[1])?.targets.Remove(held[1]);
            Check(shotTerminal.Dead, "A terminal kill kills the paratrooper", shotTerminal.LabelShort);

            List<Pawn> released = held.Skip(2).SelectMany(t => t.ContainedPawns).ToList();
            int impact = held.Skip(2).Select(t => comp.WaveOf(t)?.tickToImpact ?? 0).DefaultIfEmpty(0).Max();
            TickTo(impact + 1);
            Check(!comp.Waves.SelectMany(w => w.targets).Any(t => t.Payload is AirdropSkyfaller), "The rest are released, none held again");
            TickUntil(() => released.All(p => p.Spawned || p.Dead), 1500);
            Check(released.All(p => p.Spawned && p.Map == map), "They land", released.Count(p => p.Spawned) + " of " + released.Count);
            Check(released.All(p => p.GetLord() == raid), "They are still in the raid lord");
            Check(map.listerThings.AllThings.OfType<Corpse>().Any(c => c.InnerPawn == shotTerminal), "The terminal kill's body comes down on the map");

            RemoveRaiders(map);
            foreach (Corpse c in map.listerThings.AllThings.OfType<Corpse>().Where(c => c.InnerPawn == shotMid || c.InnerPawn == shotTerminal).ToList())
            {
                c.Destroy();
            }
        }

        private static void SaveGame()
        {
            Section("Save and reload");
            // A hostile landing held by the home map's air defense goes into the save with it.
            VehicleSkyfaller_Arriving held = Land(HostileFaction, Rot4.South, out VehiclePawn heldVehicle);
            heldVehicleId = AirTarget(held) != null ? heldVehicle.ThingID : null;
            Check(heldVehicleId != null, "A hostile landing is held while saving");
            SetExt(40f, 0f);
            AerialVehicleInFlight aerial = Launch(HostileFaction, FindTile(Home.Tile, 14, 18), Home.Tile);
            TickFor(60);
            AerialVehicleAirTrack track = ProviderTrack(aerial);
            Check(track != null, "The aircraft is a track before saving");
            savedAerialId = aerial.ID;
            savedDestination = track?.Destination ?? PlanetTile.Invalid;
            savedDrawPos = aerial.DrawPos;
            savedTick = Find.TickManager.TicksGame;
            savedPrediction.Clear();
            for (int i = 0; i <= 120; i++)
            {
                savedPrediction.Add(track?.PositionAt(i) ?? aerial.DrawPos);
            }
            savedAngularSpeed = track?.AngularSpeed ?? 0f;
            Info("Saving with aircraft " + savedAerialId + " on its way to " + savedDestination + " at tick " + savedTick
                + ", " + SpeedReport(aerial, track) + ".");
            GameDataSaveLoader.SaveGame(SaveName);
            waitFrames = 30;
        }

        private static void LoadGame()
        {
            phase = "reloading";
            GameDataSaveLoader.LoadGame(SaveName);
        }

        private static void AfterLoad()
        {
            phase = "Save and reload";
            AerialVehicleInFlight aerial = Find.WorldObjects.AllWorldObjects.OfType<AerialVehicleInFlight>().FirstOrDefault(a => a.ID == savedAerialId);
            Check(aerial != null, "The aircraft is back after loading");
            if (aerial == null)
            {
                return;
            }
            Check(aerial.Flying, "It is still flying");
            // The game ticks a few times while it finishes loading, before the harness can pause it, and whether VF
            // moves the aircraft on those ticks varies from run to run. So it must sit on the path the track predicted
            // before saving, somewhere between where it was saved and where it would be after that many ticks.
            int elapsed = Find.TickManager.TicksGame - savedTick;
            int nearest = -1;
            float moved = float.MaxValue;
            for (int k = 0; k <= elapsed && k < savedPrediction.Count; k++)
            {
                float d = MissileWorldUtility.SurfaceTilesBetween(savedPrediction[k], aerial.DrawPos);
                if (d < moved)
                {
                    moved = d;
                    nearest = k;
                }
            }
            Info("The game ran " + elapsed + " ticks while loading.");
            Check(nearest >= 0 && moved < 0.02f, "It is on its saved path", moved.ToString("0.000") + " tiles off, nearest the point " + nearest + " ticks after saving");
            AerialVehicleAirTrack track = ProviderTrack(aerial);
            Check(track != null, "The provider yields it again");
            if (track == null)
            {
                return;
            }
            Check(track.Destination == savedDestination, "Its destination survives the reload", savedDestination + " -> " + track.Destination);
            Check(WorldComponent_AirDefenseNetwork.Current.TrackOf(aerial) != null, "The network knows it as a track after loading");
            Info("After loading: " + SpeedReport(aerial, track) + ".");
            float speedChange = savedAngularSpeed <= 0f ? 1f : Mathf.Abs(track.AngularSpeed - savedAngularSpeed) / savedAngularSpeed;
            Check(speedChange < 0.01f, "Its speed survives the reload", (speedChange * 100f).ToString("0.0") + "% change");
            Vector3 predicted = track.PositionAt(120);
            TickFor(120);
            float err = MissileWorldUtility.SurfaceTilesBetween(predicted, aerial.DrawPos);
            Check(err < 0.25f, "The predicted position after loading matches", err.ToString("0.000") + " tiles off");
            aerial.Destroy();
        }

        private static void AfterLoadLanding()
        {
            phase = "Save and reload";
            Map map = Home.Map;
            MapComponent_AirDefense comp = map.GetComponent<MapComponent_AirDefense>();
            AirDefenseTarget target = comp.Waves.SelectMany(w => w.targets)
                .FirstOrDefault(t => (t.Payload as VehicleSkyfaller_Arriving)?.vehicle?.ThingID == heldVehicleId);
            Check(heldVehicleId != null && target != null, "The held landing is still held after loading", heldVehicleId);
            if (target != null)
            {
                VehicleSkyfaller_Arriving sf = (VehicleSkyfaller_Arriving)target.Payload;
                VehiclePawn vehicle = sf.vehicle;
                Check(target.ContainedPawns.Count > 0, "Its crew is still aboard");
                TickTo(comp.WaveOf(target).tickToImpact + 1);
                Check(sf.Spawned, "Released after loading, it is put back on the map");
                Check(sf.Rotation == Rot4.South, "It keeps its landing direction over the save", sf.Rotation.ToStringHuman());
                TickUntil(() => vehicle.Spawned, 3000);
                Check(vehicle.Spawned, "The vehicle lands");
                RemoveVehicle(vehicle);
            }
            foreach (Building radar in map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed(RadarDefName)).OfType<Building>().ToList())
            {
                radar.Destroy();
            }
            RemoveRaiders(map);
        }

        /// <summary>
        /// Needs an NPC settlement with a synthetic air defense (a doctrine from a content mod such as DMS Expedition).
        /// Forces it into blockade, checks the zone and the route check, then flies a player aircraft through it.
        /// </summary>
        private static void Engagement()
        {
            Section("Engagement and blockade");
            AirDefenseTuningDef tuning = AirDefenseTuningDef.Current;
            if (tuning.networkResearch != null && !tuning.networkResearch.IsFinished)
            {
                Find.ResearchManager.FinishProject(tuning.networkResearch, doCompletionDialog: false);
            }
            Check(WorldComponent_FactionAirDefenseAlert.Enabled, "NPC air defense is enabled after the network research");
            WorldComponent_SettlementDefense defense = WorldComponent_SettlementDefense.Current;
            // The stock is filled the first time the network reads it (IAirDefense.Stock), so read it the same way.
            List<Settlement> hostile = Find.WorldObjects.Settlements
                .Where(s => s.Faction != null && s.Faction.HostileTo(Faction.OfPlayer) && s.Tile.Layer == Home.Tile.Layer)
                .ToList();
            List<Settlement> eligible = hostile.Where(WorldComponent_SettlementDefense.Eligible).ToList();
            Settlement site = eligible
                .Where(s => (defense?.DefenseFor(s)?.Stock ?? 0) > 0)
                .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Tile, Home.Tile))
                .FirstOrDefault();
            if (site == null)
            {
                Info("SKIP  no hostile settlement with an air defense: " + hostile.Count + " hostile, " + eligible.Count + " eligible; doctrines by faction: "
                    + string.Join(", ", hostile.Select(s => s.Faction).Distinct().Select(f => f.def.defName + "=" + (MissileDoctrine.For(f)?.defName ?? "none")))
                    + " (the doctrine comes from a content mod, e.g. DMS Expedition).");
                return;
            }
            Info("Using " + site.Label + " (" + site.Faction.Name + ") at " + Find.WorldGrid.ApproxDistanceInTiles(site.Tile, Home.Tile).ToString("0.0") + " tiles.");
            WorldComponent_FactionAirDefenseAlert.Current.DevSetStage(site, 5);
            AirspaceRestrictionUtility.Invalidate();
            Check(WorldComponent_FactionAirDefenseAlert.Current.StageOf(site) == 5, "The settlement is in blockade");
            Check(AirspaceRestrictionUtility.ActiveZones.Any(z => z.site == site), "Its blockade zone is active",
                AirspaceRestrictionUtility.ActiveZones.Count + " zones");
            Check(AirspaceRestrictionUtility.CheckRoute(Faction.OfPlayer, Home.Tile, site.Tile).Restricted, "A route from home to it is restricted");

            SetExt(40f, 1f);
            crashSitesBefore = CrashSiteIds();
            PlanetTile start = FindTile(site.Tile, 10, 14);
            AerialVehicleInFlight aerial = Launch(Faction.OfPlayer, start.Valid ? start : Home.Tile, site.Tile);
            int id = aerial.ID;
            int both = 0;
            int violator = 0;
            int deadline = Find.TickManager.TicksGame + 30000;
            while (!aerial.Destroyed && aerial.Flying && Find.TickManager.TicksGame < deadline)
            {
                Find.TickManager.DoSingleTick();
                if (Find.TickManager.TicksGame % 10 != 0)
                {
                    continue;
                }
                bool isViolator = WorldComponent_BlockadeInterception.Current?.Violators.Any(t => t.Self == aerial) ?? false;
                if (isViolator)
                {
                    violator++;
                    List<IAirTrack> tracks = new List<IAirTrack>();
                    AerialVehicleTrackProvider.Instance.CollectTracks(tracks);
                    if (tracks.Any(t => t.Self == aerial))
                    {
                        both++;
                    }
                }
            }
            List<AirCombatEventKind> kinds = EventsFor(id).Select(e => e.Kind).ToList();
            Info("Events: " + (kinds.Count == 0 ? "none" : string.Join(", ", kinds.GroupBy(k => k).Select(g => g.Key + " x" + g.Count()))) + "; blockade violator on " + violator + " checks.");
            Check(kinds.Contains(AirCombatEventKind.TrackDetected) || violator > 0, "The settlement detects the aircraft");
            Check(kinds.Contains(AirCombatEventKind.InterceptorLaunched) || violator > 0, "It engages the aircraft");
            Check(both == 0, "A blockade violator is never also a provider track", both + " of " + violator);
            Check(aerial.Destroyed || !aerial.Flying, "The aircraft is shot down or lands", TestArrivalAction.ArrivedAt.ContainsKey(id) ? "arrived" : "down");
            if (!TestArrivalAction.ArrivedAt.ContainsKey(id))
            {
                List<CrashSite> sites = Find.WorldObjects.AllWorldObjects.OfType<CrashSite>().Where(s => !crashSitesBefore.Contains(s.ID)).ToList();
                Check(sites.Count == 1 && sites[0].HasMap, "Shot down, it crashes on a crash site map of its own", sites.Count + " site(s)"
                    + (sites.Count == 1 ? ", " + Find.WorldGrid.ApproxDistanceInTiles(sites[0].Tile, site.Tile).ToString("0.0") + " tiles from the settlement" : ""));
            }

            foreach (CrashSite made in Find.WorldObjects.AllWorldObjects.OfType<CrashSite>().Where(s => !crashSitesBefore.Contains(s.ID)).ToList())
            {
                RemoveCrashSite(made);
            }
        }

        /// <summary>
        /// A neutral faction's air defense, in blockade: a player aircraft passing over is detected, costs goodwill once
        /// and is not engaged; flying to one of its settlements costs nothing.
        /// </summary>
        private static void NeutralOverflightStep()
        {
            Section("Neutral overflight");
            WorldComponent_SettlementDefense defense = WorldComponent_SettlementDefense.Current;
            Settlement site = Find.WorldObjects.Settlements
                .Where(s => s.Faction != null && !s.Faction.IsPlayer && s.Faction.HasGoodwill && !s.Faction.def.PermanentlyHostileTo(Faction.OfPlayer.def)
                    && s.Tile.Layer == Home.Tile.Layer && (defense?.DefenseFor(s)?.Stock ?? 0) > 0)
                .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Tile, Home.Tile))
                .FirstOrDefault();
            if (site == null)
            {
                Info("SKIP  no settlement with an air defense whose faction can be neutral (the doctrine comes from a content mod, e.g. DMS Expedition).");
                return;
            }
            Faction neutral = site.Faction;
            foreach (FactionRelation relation in new[] { neutral.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(neutral) })
            {
                relation.baseGoodwill = 20;
                relation.kind = FactionRelationKind.Neutral;
            }
            Find.GoodwillSituationManager.RecalculateAll(canSendHostilityChangedLetter: false);
            Info("Using " + site.Label + " (" + neutral.Name + "), goodwill " + neutral.PlayerGoodwill + ", " + neutral.PlayerRelationKind + ".");
            Check(neutral.PlayerRelationKind == FactionRelationKind.Neutral, "The faction is neutral");
            WorldComponent_FactionAirDefenseAlert.Current.DevSetStage(site, 5);
            AirspaceRestrictionUtility.Invalidate();
            Check(AirspaceRestrictionUtility.ActiveZones.Any(z => z.site == site), "Its blockade zone is active");

            SetExt(0f, 0f);
            PlanetTile start = FindTile(site.Tile, 10, 13);
            PlanetTile end = FindTile(site.Tile, 10, 13, t => Find.WorldGrid.ApproxDistanceInTiles(start, t) > 20f);
            Check(start.Valid && end.Valid, "Found a route over the settlement");
            if (!start.Valid || !end.Valid) { return; }

            int before = neutral.PlayerGoodwill;
            AerialVehicleInFlight aerial = Launch(Faction.OfPlayer, start, end);
            int id = aerial.ID;
            bool violated = false;
            TickUntil(() =>
            {
                violated |= WorldComponent_BlockadeInterception.Current?.Violators.Any(t => t.Self == aerial && ((BlockadeViolatorTrack)t).Zones.Any(z => z.faction == neutral)) ?? false;
                return aerial.Destroyed || !aerial.Flying;
            }, 60000);
            List<AirCombatEvent> theirs = EventsFor(id).Where(e => e.Defender == neutral).ToList();
            Info("Their events: " + (theirs.Count == 0 ? "none" : string.Join(", ", theirs.Select(e => e.Kind))));
            Check(theirs.Any(e => e.Kind == AirCombatEventKind.TrackDetected), "The neutral faction detects the overflight");
            Check(!violated && !theirs.Any(e => e.Kind == AirCombatEventKind.LockStarted || e.Kind == AirCombatEventKind.InterceptorLaunched), "It neither locks nor fires");
            Check(neutral.PlayerGoodwill == before - NeutralOverflight.GoodwillPenalty, "The overflight costs goodwill once", before + " -> " + neutral.PlayerGoodwill);

            before = neutral.PlayerGoodwill;
            AerialVehicleInFlight visitor = Launch(Faction.OfPlayer, start, site.Tile);
            int visitorId = visitor.ID;
            TickUntil(() => visitor.Destroyed || !visitor.Flying, 60000);
            theirs = EventsFor(visitorId).Where(e => e.Defender == neutral).ToList();
            Check(theirs.Any(e => e.Kind == AirCombatEventKind.TrackDetected), "A flight to the settlement is detected");
            Check(neutral.PlayerGoodwill == before, "It costs no goodwill", before + " -> " + neutral.PlayerGoodwill);
            Check(!theirs.Any(e => e.Kind == AirCombatEventKind.InterceptorLaunched), "It is not fired at");
        }

        // ---------------------------------------------------------------- helpers

        private static VehicleDef AircraftDef => DefDatabase<VehicleDef>.GetNamedSilentFail(AircraftDefName);

        private static MapParent Home => Find.Maps.FirstOrDefault(m => m.IsPlayerHome)?.Parent;

        private static Faction HostileFaction => Find.FactionManager.AllFactionsVisible
            .Where(f => !f.IsPlayer && !f.Hidden && !f.defeated && f.def.humanlikeFaction && f.HostileTo(Faction.OfPlayer))
            .OrderBy(f => f.loadID)
            .FirstOrDefault();

        /// <summary>A test aircraft of the faction with one pilot, flying from the first tile over the rest.</summary>
        private static AerialVehicleInFlight Launch(Faction faction, PlanetTile from, params PlanetTile[] route)
        {
            VehiclePawn vehicle = VehicleSpawner.GenerateVehicle(AircraftDef, faction);
            PawnKindDef kind = faction.IsPlayer ? PawnKindDefOf.Colonist : faction.RandomPawnKind();
            Pawn pilot = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction, forceGenerateNewPawn: true, mustBeCapableOfViolence: false));
            if (!vehicle.TryAddPawn(pilot))
            {
                Info("Could not board the pilot " + pilot.LabelShort + ".");
            }
            AerialVehicleInFlight aerial = AerialVehicleInFlight.Create(vehicle, from);
            aerial.OrderFlyToTiles(route.Select(t => new FlightNode(t)).ToList(), new TestArrivalAction(aerial));
            return aerial;
        }

        private static AerialVehicleAirTrack ProviderTrack(AerialVehicleInFlight aerial)
        {
            List<IAirTrack> tracks = new List<IAirTrack>();
            AerialVehicleTrackProvider.Instance.CollectTracks(tracks);
            return tracks.OfType<AerialVehicleAirTrack>().FirstOrDefault(t => t.Aerial == aerial);
        }

        private static float TilesPerTick(AerialVehicleAirTrack track)
        {
            Vector3 a = track.PositionAt(0);
            Vector3 b = track.PositionAt(60);
            return MissileWorldUtility.SurfaceTilesBetween(a, b) / 60f;
        }

        /// <summary>A surface tile min-max tiles from root, with nothing on it.</summary>
        private static PlanetTile FindTile(PlanetTile root, float min, float max, Predicate<PlanetTile> extra = null)
        {
            WorldGrid grid = Find.WorldGrid;
            PlanetLayer layer = root.Layer;
            PlanetTile best = PlanetTile.Invalid;
            for (int i = 0; i < layer.TilesCount; i++)
            {
                PlanetTile t = new PlanetTile(i, layer);
                float d = grid.ApproxDistanceInTiles(root, t);
                if (d < min || d > max || Find.WorldObjects.AnyWorldObjectAt(t) || (extra != null && !extra(t)))
                {
                    continue;
                }
                best = t;
                break;
            }
            return best;
        }

        /// <summary>
        /// Removes a crash site and its map. The vehicles and their crews go first: removing the map would pass them
        /// to the world with their launch protocol still pointing at the removed map, which then breaks the save.
        /// </summary>
        private static void RemoveCrashSite(CrashSite site)
        {
            if (site.HasMap)
            {
                foreach (VehiclePawn v in site.Map.listerThings.AllThings.OfType<VehiclePawn>().ToList())
                {
                    DisposeCrew(v);
                    if (!v.Destroyed)
                    {
                        v.Destroy();
                    }
                }
                foreach (Thing t in site.Map.listerThings.AllThings.OfType<VehicleSkyfaller>().ToList())
                {
                    t.Destroy();
                }
                Current.Game.DeinitAndRemoveMap(site.Map, notifyPlayer: false);
            }
            if (!site.Destroyed)
            {
                site.Destroy();
            }
            if (Find.CurrentMap != Home.Map)
            {
                Current.Game.CurrentMap = Home.Map;
            }
        }

        /// <summary>
        /// Takes the crew out and hands them to the world pawns, which keep anyone a tale or record still points at,
        /// instead of destroying them (a destroyed pawn in a tale breaks the next save).
        /// </summary>
        private static void DisposeCrew(VehiclePawn vehicle)
        {
            foreach (Pawn p in vehicle.AllPawnsAboard.ToList())
            {
                vehicle.RemovePawn(p);
                if (!p.Destroyed && !p.IsWorldPawn())
                {
                    Find.WorldPawns.PassToWorld(p, PawnDiscardDecideMode.Decide);
                }
            }
        }

        private static string SpeedReport(AerialVehicleInFlight aerial, AerialVehicleAirTrack track)
            => "flight speed " + aerial.Vehicle.CompVehicleLauncher.FlightSpeed.ToString("0.###")
               + ", " + (track == null ? "no track" : "angular speed " + track.AngularSpeed.ToString("0.000000") + " rad/tick, arrival in " + track.TicksToArrival + " ticks");

        private static float Health(VehiclePawn vehicle) => vehicle.statHandler.components.Sum(c => c.Health);

        private static void SetExt(float damage, float downChance)
        {
            VFAirInterceptExtension ext = AircraftDef.GetModExtension<VFAirInterceptExtension>();
            ext.hitDamage = damage;
            ext.downChancePerHit = downChance;
        }

        private static HashSet<int> CrashSiteIds() => new HashSet<int>(Find.WorldObjects.AllWorldObjects.OfType<CrashSite>().Select(s => s.ID));

        private static List<VehicleSkyfaller_Crashing> CrashingOnHome()
            => Home.Map.listerThings.AllThings.OfType<VehicleSkyfaller_Crashing>().ToList();

        private static List<AirCombatEvent> EventsFor(int worldObjectId)
        {
            lock (reportLock)
            {
                return events.Where(e => (e.Track?.Self?.ID ?? e.TargetObject?.ID ?? -1) == worldObjectId).ToList();
            }
        }

        /// <summary>
        /// A landing of a test aircraft (one pilot) on an open cell near the middle of the home map, spawned the way VF's
        /// ArrivalAction_LandToCell does. A hostile radar on the map may take it off again at once.
        /// </summary>
        private static VehicleSkyfaller_Arriving Land(Faction faction, Rot4 rot, out VehiclePawn vehicle, Lord lord = null)
        {
            Map map = Home.Map;
            vehicle = VehicleSpawner.GenerateVehicle(AircraftDef, faction);
            PawnKindDef kind = faction.IsPlayer ? PawnKindDefOf.Colonist : faction.RandomPawnKind();
            vehicle.TryAddPawn(PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction, forceGenerateNewPawn: true, mustBeCapableOfViolence: false)));
            lord?.AddPawn(vehicle);
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 40,
                    c => c.Standable(map) && !c.Roofed(map) && c.GetFirstBuilding(map) == null && !c.GetThingList(map).Any(t => t is Pawn || t is VehicleSkyfaller),
                    out IntVec3 cell))
            {
                cell = map.Center;
            }
            VehicleSkyfaller_Arriving sf = (VehicleSkyfaller_Arriving)VehicleSkyfallerMaker.MakeSkyfaller(vehicle.CompVehicleLauncher.Props.skyfallerIncoming, vehicle);
            sf.rotatePostLanding = rot;
            GenSpawn.Spawn(sf, cell, map, rot);
            return sf;
        }

        private const string RadarDefName = "FFFVFTest_SearchRadar";

        private static Building PlaceRadar(Map map)
        {
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 30, c => c.Standable(map) && c.GetFirstBuilding(map) == null && !c.GetThingList(map).Any(t => t is Pawn), out IntVec3 cell))
            {
                return null;
            }
            Building radar = (Building)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(RadarDefName));
            radar.SetFaction(Faction.OfPlayer);
            return (Building)GenSpawn.Spawn(radar, cell, map);
        }

        private static AirDefenseTarget AirTarget(Thing payload)
            => Home.Map.GetComponent<MapComponent_AirDefense>().Waves.SelectMany(w => w.targets).FirstOrDefault(t => t.Payload == payload);

        private static int EventCount(AirCombatEventKind kind)
        {
            lock (reportLock)
            {
                return events.Count(e => e.Kind == kind);
            }
        }

        private static string DescribeVehicle(VehiclePawn v)
            => v.LabelShort + (v.Destroyed ? " destroyed" : v.Spawned ? " on the map, health " + Health(v) : " not spawned");

        /// <summary>A vehicle (spawned or not) with its crew, as after a test landing.</summary>
        private static void RemoveVehicle(VehiclePawn vehicle)
        {
            if (vehicle == null || vehicle.Destroyed)
            {
                return;
            }
            DisposeCrew(vehicle);
            vehicle.Destroy();
        }

        /// <summary>Hostile pawns that got onto the home map (thrown out of a crash, or out of a landed vehicle).</summary>
        private static void RemoveRaiders(Map map)
        {
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.Where(p => p.Faction == HostileFaction && !(p is VehiclePawn)).ToList())
            {
                p.GetLord()?.RemovePawn(p); // a lord must not own a world pawn
                p.DeSpawn();
                Find.WorldPawns.PassToWorld(p, PawnDiscardDecideMode.Decide);
            }
        }

        private static void TickUntil(Func<bool> done, int maxTicks)
        {
            int end = Find.TickManager.TicksGame + maxTicks;
            while (!done() && Find.TickManager.TicksGame < end)
            {
                Find.TickManager.DoSingleTick();
            }
        }

        private static void TickFor(int ticks)
        {
            TickTo(Find.TickManager.TicksGame + ticks);
        }

        private static void TickTo(int tick)
        {
            while (Find.TickManager.TicksGame < tick)
            {
                Find.TickManager.DoSingleTick();
            }
        }

        // ---------------------------------------------------------------- report

        private static void Check(bool ok, string what, string detail = null)
        {
            lock (reportLock)
            {
                if (ok)
                {
                    passed++;
                }
                else
                {
                    failed++;
                }
                body.AppendLine((ok ? "PASS  " : "FAIL  ") + what + (detail.NullOrEmpty() ? "" : "   [" + detail + "]"));
            }
        }

        private static void Info(string text)
        {
            lock (reportLock)
            {
                body.AppendLine("      " + text);
            }
        }

        private static void Section(string name)
        {
            phase = name;
            lock (reportLock)
            {
                body.AppendLine();
                body.AppendLine("== " + name);
            }
        }

        private static void Finish()
        {
            if (finished)
            {
                return;
            }
            finished = true;
            phase = "finished";
            List<string> ours = errors.Where(IsOurs).ToList();
            Check(ours.Count == 0, "No errors from FortifiedVF or the test aircraft", ours.Count.ToString());
            WriteReport();
            watchdog?.Dispose();
            quitFrame = frame;
            try
            {
                Root.Shutdown();
            }
            catch (Exception)
            {
                Environment.Exit(failed == 0 ? 0 : 1);
            }
        }

        private static bool IsOurs(string error)
        {
            string[] markers = { "FortifiedVF", "Fortified.VF", "[Fortified]", "AerialVehicle", "FFFVFTest", "FFF.VF" };
            return markers.Any(m => error.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static void WriteReport()
        {
            lock (reportLock)
            {
                StringBuilder text = new StringBuilder();
                text.AppendLine("FFF x Vehicle Framework air defense auto test");
                text.AppendLine("Written " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + ", " + clock.Elapsed.TotalSeconds.ToString("0") + " s after mod load, world seed \"" + seed + "\"");
                text.AppendLine((finished ? "FINISHED" : "IN PROGRESS (phase: " + phase + ")") + " - " + passed + " passed, " + failed + " failed, "
                    + errors.Count + " errors and " + warnings.Count + " warnings logged");
                text.Append(body);
                text.AppendLine();
                text.AppendLine("== Errors logged (" + errors.Count + ")");
                foreach (string error in errors)
                {
                    text.AppendLine((IsOurs(error) ? "OURS  " : "      ") + error.Replace("\n", "\n      "));
                }
                text.AppendLine();
                text.AppendLine("== Warnings logged (" + warnings.Count + ")");
                foreach (string warning in warnings)
                {
                    text.AppendLine((IsOurs(warning) ? "OURS  " : "      ") + warning.Replace("\n", "\n      "));
                }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(reportPath));
                    File.WriteAllText(reportPath, text.ToString(), new UTF8Encoding(false));
                }
                catch (Exception)
                {
                    // Nowhere left to report to.
                }
            }
        }
    }
}
