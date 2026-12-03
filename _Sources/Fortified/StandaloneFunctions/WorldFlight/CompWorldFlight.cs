using System.Collections.Generic;
using System.Linq;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    // 大地圖飛行裝置：掛在服裝（穿著）或裝備（持有）上，讓持有者飛往大地圖上的其他地點。
    // 走原版運輸艙／穿梭機的路線：起飛時把持有者裝進 ActiveTransporter，交給 FlyShipLeaving 起飛，
    // 由 TravellingTransporters 在大地圖上移動；到達時原版 DropPodUtility.MakeDropPodAt 依
    // ActiveTransporterInfo.sentTransporterDef（也就是這件物品的 ThingDef）的 dropPodFaller / dropPodActive
    // 決定降落用的 skyfaller，所以降落動畫只要在物品的 ThingDef 上填這兩個欄位。
    // 指令：服裝走 CompGetWornGizmosExtra；裝備沒有對應的入口，由 Patch_WorldFlightEquipmentGizmos 補上；
    // 大地圖上由 Patch_WorldFlightCaravanGizmos 掛在商隊上。
    public class CompProperties_WorldFlight : CompProperties
    {
        /// <summary>最大飛行距離（大地圖格數）；workers 可以再往下限制。</summary>
        public int maxDistance = 10;

        /// <summary>兩次飛行之間的冷卻（tick）。</summary>
        public int cooldownTicks = 60000;

        /// <summary>起飛用的 skyfaller，thingClass 必須是 FlyShipLeaving 或其子類別（建議 WorldFlightLeaving）。</summary>
        public ThingDef skyfallerLeaving;

        /// <summary>大地圖上的移動物件，預設 TravellingTransporters。</summary>
        public WorldObjectDef worldObjectDef;

        /// <summary>屋頂下不能起飛。</summary>
        public bool requireUnroofed = true;

        /// <summary>允許飛往其他星球圖層（例如軌道）。</summary>
        public bool allowLayerChange = false;

        public string iconPath = "UI/Commands/LaunchShuttle";

        /// <summary>飛行條件與成本（靈能熵、燃料…），全部通過才能起飛。</summary>
        public List<WorldFlightWorker> workers = new List<WorldFlightWorker>();

        [MustTranslate] public string commandLabel;
        [MustTranslate] public string commandDesc;

        public CompProperties_WorldFlight()
        {
            compClass = typeof(CompWorldFlight);
        }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string error in base.ConfigErrors(parentDef))
            {
                yield return error;
            }
            if (!parentDef.IsApparel && parentDef.equipmentType == EquipmentType.None)
            {
                yield return "CompProperties_WorldFlight only works on apparel or equipment.";
            }
            if (skyfallerLeaving == null)
            {
                yield return "skyfallerLeaving is null.";
            }
            else if (!typeof(FlyShipLeaving).IsAssignableFrom(skyfallerLeaving.thingClass))
            {
                yield return $"skyfallerLeaving {skyfallerLeaving.defName} must use a FlyShipLeaving thingClass.";
            }
            foreach (WorldFlightWorker worker in workers)
            {
                foreach (string error in worker.ConfigErrors(parentDef))
                {
                    yield return error;
                }
            }
            if (parentDef.dropPodFaller == null)
            {
                yield return "dropPodFaller is not set; the holder will land in a vanilla drop pod.";
            }
        }
    }

    public class CompWorldFlight : ThingComp
    {
        private int lastFlightTick = -99999999;

        private Texture2D cachedIcon;

        public CompProperties_WorldFlight Props => (CompProperties_WorldFlight)props;

        /// <summary>穿著這件服裝、或持有這件裝備的 pawn。</summary>
        public Pawn Holder
        {
            get
            {
                if (parent is Apparel apparel)
                {
                    return apparel.Wearer;
                }
                return parent.ParentHolder is Pawn_EquipmentTracker equipment ? equipment.pawn : null;
            }
        }

        public int CooldownTicksLeft => Mathf.Max(0, lastFlightTick + Props.cooldownTicks - Find.TickManager.TicksGame);

        public Texture2D Icon => cachedIcon ??= ContentFinder<Texture2D>.Get(Props.iconPath, reportFailure: false) ?? BaseContent.BadTex;

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Values.Look(ref lastFlightTick, "lastFlightTick", -99999999);
        }

        public override IEnumerable<Gizmo> CompGetWornGizmosExtra()
        {
            foreach (Gizmo gizmo in base.CompGetWornGizmosExtra())
            {
                yield return gizmo;
            }
            Gizmo flight = MapGizmo();
            if (flight != null)
            {
                yield return flight;
            }
        }

        /// <summary>地圖上的飛行指令；持有者不在地圖上或不受玩家控制時為 null。</summary>
        public Gizmo MapGizmo()
        {
            Pawn pawn = Holder;
            if (pawn == null || !pawn.Spawned || pawn.Faction != Faction.OfPlayer || !pawn.IsColonistPlayerControlled)
            {
                return null;
            }
            return MakeCommand(pawn, labelWithPawn: false);
        }

        /// <summary>飛行指令；地圖上由持有者顯示，大地圖上由商隊（Patch_WorldFlightCaravanGizmos）顯示。</summary>
        public Command_Action MakeCommand(Pawn pawn, bool labelWithPawn)
        {
            StringBuilder desc = new StringBuilder(Props.commandDesc ?? "FFF.WorldFlight.Desc".Translate().ToString());
            desc.AppendLine().AppendLine();
            desc.Append("FFF.WorldFlight.Range".Translate(Mathf.Max(0, MaxDistance(pawn))));
            foreach (WorldFlightWorker worker in Props.workers)
            {
                string extra = worker.ExtraDescription(pawn, parent);
                if (!extra.NullOrEmpty())
                {
                    desc.AppendLine().Append(extra);
                }
            }
            string label = Props.commandLabel ?? "FFF.WorldFlight.Label".Translate().ToString();
            if (labelWithPawn)
            {
                label = "FFF.WorldFlight.LabelWithPawn".Translate(label, pawn.LabelShort);
            }
            Command_Action command = new Command_Action
            {
                defaultLabel = label,
                defaultDesc = desc.ToString(),
                icon = Icon,
                action = StartChoosingDestination,
            };
            AcceptanceReport report = CanLaunchNow(pawn);
            if (!report.Accepted)
            {
                command.Disable(report.Reason);
            }
            return command;
        }

        public override string CompInspectStringExtra()
        {
            int left = CooldownTicksLeft;
            return left > 0 ? "FFF.WorldFlight.Cooldown".Translate(left.ToStringTicksToPeriod()).ToString() : null;
        }

        public AcceptanceReport CanLaunchNow(Pawn pawn)
        {
            if (pawn == null || pawn.Dead)
            {
                return false;
            }
            Caravan caravan = pawn.Spawned ? null : pawn.GetCaravan();
            if (!pawn.Spawned && caravan == null)
            {
                return false;
            }
            if (pawn.Downed || pawn.InMentalState || pawn.IsPrisoner)
            {
                return "FFF.WorldFlight.Incapable".Translate(pawn.LabelShort);
            }
            int left = CooldownTicksLeft;
            if (left > 0)
            {
                return "FFF.WorldFlight.Cooldown".Translate(left.ToStringTicksToPeriod());
            }
            if (pawn.Spawned && Props.requireUnroofed && pawn.Position.Roofed(pawn.Map))
            {
                return "FFF.WorldFlight.Roofed".Translate();
            }
            // 商隊裡唯一能帶隊的人飛走，剩下的動物、囚犯會被丟在原地
            if (caravan != null && CaravanUtility.IsOwner(pawn, Faction.OfPlayer)
                && caravan.PawnsListForReading.Any(p => p != pawn)
                && !caravan.PawnsListForReading.Any(p => p != pawn && CaravanUtility.IsOwner(p, Faction.OfPlayer)))
            {
                return "FFF.WorldFlight.LastOwner".Translate(pawn.LabelShort);
            }
            if (Props.skyfallerLeaving == null)
            {
                return false;
            }
            foreach (WorldFlightWorker worker in Props.workers)
            {
                AcceptanceReport report = worker.CanFly(pawn, parent);
                if (!report.Accepted)
                {
                    return report;
                }
            }
            return true;
        }

        /// <summary>目前實際可飛的最大距離：Props.maxDistance 和每個 worker 的上限取最小值。</summary>
        public int MaxDistance(Pawn pawn)
        {
            int max = Props.maxDistance;
            if (pawn != null)
            {
                foreach (WorldFlightWorker worker in Props.workers)
                {
                    max = Mathf.Min(max, worker.MaxDistance(pawn, parent));
                }
            }
            return max;
        }

        /// <summary>起飛地點：地圖所在的格子，或商隊所在的格子。</summary>
        public static PlanetTile OriginTile(Pawn pawn)
        {
            if (pawn == null)
            {
                return PlanetTile.Invalid;
            }
            if (pawn.Spawned)
            {
                return pawn.Map.Tile;
            }
            Caravan caravan = pawn.GetCaravan();
            return caravan != null ? caravan.Tile : PlanetTile.Invalid;
        }

        private static int DistanceBetween(PlanetTile from, PlanetTile to)
        {
            return Find.WorldGrid.TraversalDistanceBetween(from, to, passImpassable: true, int.MaxValue, canTraverseLayers: true);
        }

        // ── 選擇目的地 ──────────────────────────────────────────────

        private void StartChoosingDestination()
        {
            Pawn pawn = Holder;
            PlanetTile origin = OriginTile(pawn);
            if (!origin.Valid)
            {
                return;
            }
            bool fromMap = pawn.Spawned;
            CameraJumper.TryJump(CameraJumper.GetWorldTarget(new GlobalTargetInfo(origin)));
            Find.WorldSelector.ClearSelection();
            Find.WorldTargeter.BeginTargeting(
                ChoseWorldTarget,
                canTargetTiles: true,
                CompLaunchable.TargeterMouseAttachment,
                closeWorldTabWhenFinished: fromMap,
                onUpdate: delegate
                {
                    if (Find.WorldSelector.SelectedLayer == origin.Layer)
                    {
                        GenDraw.DrawWorldRadiusRing(origin, Mathf.Max(0, MaxDistance(Holder)));
                    }
                },
                extraLabelGetter: target => TargetingLabel(target, origin),
                canSelectTarget: null,
                originForClosest: origin,
                showCancelButton: true);
        }

        private AcceptanceReport ValidateTarget(GlobalTargetInfo target, PlanetTile origin)
        {
            if (!target.IsValid)
            {
                return "MessageTransportPodsDestinationIsInvalid".Translate();
            }
            if (target.Tile.Layer != origin.Layer && (!Props.allowLayerChange || !origin.Layer.HasConnectionPathTo(target.Tile.Layer)))
            {
                return "TransportPodDestinationNoPath".Translate(target.Tile.Layer.Def.Named("LAYER"));
            }
            if (target.HasWorldObject && !target.WorldObject.def.validLaunchTarget)
            {
                return "MessageWorldObjectIsInvalid".Translate(target.WorldObject.Named("OBJECT"));
            }
            if (ModsConfig.OdysseyActive && target.HasWorldObject && target.WorldObject.RequiresSignalJammerToReach)
            {
                return "TransportPodDestinationRequiresSignalJammer".Translate();
            }
            if (DistanceBetween(origin, target.Tile) > MaxDistance(Holder))
            {
                return "TransportPodDestinationBeyondMaximumRange".Translate();
            }
            return true;
        }

        private TaggedString TargetingLabel(GlobalTargetInfo target, PlanetTile origin)
        {
            if (!target.IsValid)
            {
                return null;
            }
            AcceptanceReport report = ValidateTarget(target, origin);
            if (!report.Accepted)
            {
                GUI.color = ColorLibrary.RedReadable;
                return report.Reason;
            }
            List<FloatMenuOption> options = GetOptionsForTile(target.Tile).ToList();
            if (options.Count == 0)
            {
                GUI.color = ColorLibrary.RedReadable;
                return "MessageTransportPodsDestinationIsInvalid".Translate();
            }
            string label = options.Count == 1 ? options[0].Label : string.Empty;
            string cost = CostLabel(Holder, DistanceBetween(origin, target.Tile));
            if (!cost.NullOrEmpty())
            {
                label = label.NullOrEmpty() ? cost : label + "\n" + cost;
            }
            return label;
        }

        private string CostLabel(Pawn pawn, int distance)
        {
            if (pawn == null)
            {
                return null;
            }
            List<string> parts = new List<string>();
            foreach (WorldFlightWorker worker in Props.workers)
            {
                string part = worker.CostLabel(pawn, parent, distance);
                if (!part.NullOrEmpty())
                {
                    parts.Add(part);
                }
            }
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }

        private bool ChoseWorldTarget(GlobalTargetInfo target)
        {
            Pawn pawn = Holder;
            AcceptanceReport canLaunch = CanLaunchNow(pawn);
            if (!canLaunch.Accepted)
            {
                if (!canLaunch.Reason.NullOrEmpty())
                {
                    Messages.Message(canLaunch.Reason, MessageTypeDefOf.RejectInput, historical: false);
                }
                return true;
            }
            AcceptanceReport valid = ValidateTarget(target, OriginTile(pawn));
            if (!valid.Accepted)
            {
                Messages.Message(valid.Reason, MessageTypeDefOf.RejectInput, historical: false);
                return false;
            }
            List<FloatMenuOption> options = GetOptionsForTile(target.Tile).ToList();
            if (options.Count == 0)
            {
                Messages.Message("MessageTransportPodsDestinationIsInvalid".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                return false;
            }
            if (options.Count == 1)
            {
                if (!options[0].Disabled)
                {
                    options[0].action();
                    return true;
                }
                return false;
            }
            Find.WindowStack.Add(new FloatMenu(options));
            return false;
        }

        // 和 CompLaunchable.GetTransportersFloatMenuOptionsAt 相同的選項來源（運輸艙版本，不是穿梭機版本），
        // 但不提供「內容物將遺失」：那會直接殺死持有者。
        private IEnumerable<FloatMenuOption> GetOptionsForTile(PlanetTile tile)
        {
            Pawn pawn = Holder;
            if (pawn == null)
            {
                yield break;
            }
            List<IThingHolder> pods = new List<IThingHolder> { new WorldFlightPreviewPods(pawn) };
            if (TransportersArrivalAction_FormCaravan.CanFormCaravanAt(pods, tile) && !Find.WorldObjects.AnySettlementBaseAt(tile) && !Find.WorldObjects.AnySiteAt(tile))
            {
                yield return new FloatMenuOption("FormCaravanHere".Translate(), delegate
                {
                    Launch(tile, new TransportersArrivalAction_FormCaravan("MessageTransportPodsArrived"));
                });
            }
            List<WorldObject> worldObjects = Find.WorldObjects.AllWorldObjects;
            for (int i = 0; i < worldObjects.Count; i++)
            {
                if (worldObjects[i].Tile != tile)
                {
                    continue;
                }
                foreach (FloatMenuOption option in worldObjects[i].GetTransportersFloatMenuOptions(pods, Launch))
                {
                    yield return option;
                }
            }
        }

        // ── 起飛 ────────────────────────────────────────────────────

        public void Launch(PlanetTile destinationTile, TransportersArrivalAction arrivalAction)
        {
            Pawn pawn = Holder;
            AcceptanceReport canLaunch = CanLaunchNow(pawn);
            if (!canLaunch.Accepted)
            {
                if (!canLaunch.Reason.NullOrEmpty())
                {
                    Messages.Message(canLaunch.Reason, MessageTypeDefOf.RejectInput, historical: false);
                }
                return;
            }
            int distance = DistanceBetween(OriginTile(pawn), destinationTile);
            if (distance > MaxDistance(pawn))
            {
                Messages.Message("TransportPodDestinationBeyondMaximumRange".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                return;
            }
            if (!pawn.Spawned)
            {
                LaunchFromCaravan(pawn, pawn.GetCaravan(), destinationTile, arrivalAction, distance);
                return;
            }
            Map map = pawn.Map;
            IntVec3 cell = pawn.Position;
            Current.Game.CurrentMap = map;

            ActiveTransporter activeTransporter = (ActiveTransporter)ThingMaker.MakeThing(parent.def.dropPodActive ?? ThingDefOf.ActiveDropPod);
            activeTransporter.Contents = new ActiveTransporterInfo();
            // 到達時 DropPodUtility.MakeDropPodAt 以這個 def 的 dropPodFaller / dropPodActive 決定降落演出
            activeTransporter.Contents.sentTransporterDef = parent.def;
            // 落地就立刻走出來，不等運輸艙開艙的延遲
            activeTransporter.Contents.openDelay = 0;
            activeTransporter.Contents.leaveSlag = false;
            activeTransporter.Rotation = pawn.Rotation;

            // 成本在持有者還在地圖上時扣（靈能熵的門檻音效要用到地圖位置）
            foreach (WorldFlightWorker worker in Props.workers)
            {
                worker.PayCost(pawn, parent, distance);
            }

            pawn.DeSpawnOrDeselect();
            if (!activeTransporter.Contents.innerContainer.TryAdd(pawn))
            {
                Log.Error($"[FFF] World flight: could not load {pawn} into the transporter.");
                GenSpawn.Spawn(pawn, cell, map);
                activeTransporter.Destroy();
                return;
            }
            lastFlightTick = Find.TickManager.TicksGame;

            FlyShipLeaving leaving = (FlyShipLeaving)SkyfallerMaker.MakeSkyfaller(Props.skyfallerLeaving, activeTransporter);
            leaving.groupID = Find.UniqueIDsManager.GetNextTransporterGroupID();
            leaving.destinationTile = destinationTile;
            leaving.arrivalAction = arrivalAction;
            leaving.worldObjectDef = Props.worldObjectDef ?? WorldObjectDefOf.TravellingTransporters;
            GenSpawn.Spawn(leaving, cell, map);
            CameraJumper.TryHideWorld();
        }

        // 從商隊起飛：沒有地圖可以播起飛動畫，直接和原版 CaravanShuttleUtility.LaunchShuttle 一樣
        // 建立 TravellingTransporters；降落時一樣走 dropPodFaller 的演出。
        private void LaunchFromCaravan(Pawn pawn, Caravan caravan, PlanetTile destinationTile, TransportersArrivalAction arrivalAction, int distance)
        {
            Find.WorldTargeter.StopTargeting();
            PlanetTile origin = caravan.Tile;

            foreach (WorldFlightWorker worker in Props.workers)
            {
                worker.PayCost(pawn, parent, distance);
            }
            lastFlightTick = Find.TickManager.TicksGame;

            // 隊伍裡還有人能帶貨就把貨留下，只有自己一人時連貨一起帶走
            List<Pawn> others = caravan.PawnsListForReading.Where(p => p != pawn).ToList();
            if (others.Any(p => CaravanUtility.IsOwner(p, Faction.OfPlayer)))
            {
                CaravanInventoryUtility.MoveAllInventoryToSomeoneElse(pawn, others);
            }
            caravan.RemovePawn(pawn);

            ActiveTransporterInfo info = new ActiveTransporterInfo();
            info.sentTransporterDef = parent.def;
            info.openDelay = 0;
            info.leaveSlag = false;
            if (!info.innerContainer.TryAdd(pawn))
            {
                Log.Error($"[FFF] World flight: could not load {pawn} from {caravan}.");
                caravan.AddPawn(pawn, addCarriedPawnToWorldPawnsIfAny: true);
                return;
            }

            TravellingTransporters travelling = (TravellingTransporters)WorldObjectMaker.MakeWorldObject(Props.worldObjectDef ?? WorldObjectDefOf.TravellingTransporters);
            travelling.SetFaction(Faction.OfPlayer);
            travelling.destinationTile = destinationTile;
            travelling.arrivalAction = arrivalAction;
            if (origin.Layer != destinationTile.Layer)
            {
                origin = destinationTile.Layer.GetClosestTile_NewTemp(origin);
            }
            travelling.Tile = origin;
            travelling.AddTransporter(info, justLeftTheMap: true);
            Find.WorldObjects.Add(travelling);

            if (!caravan.Destroyed && !caravan.PawnsListForReading.Any())
            {
                caravan.Destroy();
            }
            Find.WorldSelector.ClearSelection();
            Find.WorldSelector.Select(travelling);
        }
    }

    // 選目的地時，原版的選項（組成商隊、拜訪聚落、降落在地圖…）會檢查「運輸艙」裡有沒有可擁有商隊的殖民者。
    // 持有者此時還在地圖上，不能真的放進容器，所以用一個唯讀的假容器把他列出來。
    internal class WorldFlightPreviewPods : IThingHolder
    {
        private readonly PreviewThingOwner owner;

        public WorldFlightPreviewPods(Pawn pawn)
        {
            owner = new PreviewThingOwner(this, pawn);
        }

        public IThingHolder ParentHolder => null;

        public ThingOwner GetDirectlyHeldThings() => owner;

        public void GetChildHolders(List<IThingHolder> outChildren)
        {
        }

        private class PreviewThingOwner : ThingOwner
        {
            private readonly List<Thing> things;

            public PreviewThingOwner(IThingHolder holder, Thing thing) : base(holder)
            {
                things = new List<Thing> { thing };
            }

            public override int Count => things.Count;

            public override int TryAdd(Thing item, int count, bool canMergeWithExistingStacks = true) => 0;

            public override bool TryAdd(Thing item, bool canMergeWithExistingStacks = true) => false;

            public override int IndexOf(Thing item) => things.IndexOf(item);

            public override bool Remove(Thing item) => false;

            protected override Thing GetAt(int index) => things[index];
        }
    }
}
