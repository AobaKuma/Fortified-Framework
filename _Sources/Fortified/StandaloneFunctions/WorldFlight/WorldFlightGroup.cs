using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    // 一次起飛：一名或多名飛行者飛往同一個目的地。地圖上多選幾名帶著同一種飛行物品的持有者再按指令，
    // 能飛的人全部一起起飛（Command_WorldFlight.ProcessGroupInput）；商隊上一次飛一人。
    // 航程、條件與成本由每個 worker 的群體版本決定（WorldFlightWorker.GroupMaxDistance 等），
    // 例如靈能熵由全隊按剩餘容量分攤；只有一人時和單人飛行相同。
    // 從地圖起飛時每人各自生成起飛 skyfaller，共用一個 groupID，離開地圖時原版 FlyShipLeaving.LeaveMap
    // 把它們合成一個 TravellingTransporters，一起抵達。
    internal class WorldFlightGroup
    {
        private readonly List<CompWorldFlight> members;

        /// <summary>members 至少一人，帶著同一種物品，都在同一張地圖上（或是商隊裡的一人）。</summary>
        public WorldFlightGroup(List<CompWorldFlight> members)
        {
            this.members = members;
        }

        /// <summary>
        /// 地圖上的指令代表的隊伍：comp 本身，加上其他選取中、在同一張地圖上、由玩家控制、帶著同一種物品而且
        /// 自己能飛（CanLaunchNow inGroup）的持有者。也就是多選時合併成一個的那些指令。
        /// </summary>
        public static WorldFlightGroup ForSelection(CompWorldFlight comp)
        {
            List<CompWorldFlight> members = new List<CompWorldFlight> { comp };
            Pawn pawn = comp.Holder;
            List<object> selected = Find.Selector.SelectedObjectsListForReading;
            for (int i = 0; i < selected.Count; i++)
            {
                if (!(selected[i] is Pawn other) || other == pawn || !other.Spawned || other.Map != pawn.Map
                    || other.Faction != Faction.OfPlayer || !other.IsColonistPlayerControlled)
                {
                    continue;
                }
                CompWorldFlight otherComp = FlightCompOfDef(other, comp.parent.def);
                if (otherComp != null && !members.Contains(otherComp) && otherComp.CanLaunchNow(other, inGroup: true).Accepted)
                {
                    members.Add(otherComp);
                }
            }
            return new WorldFlightGroup(members);
        }

        private static CompWorldFlight FlightCompOfDef(Pawn pawn, ThingDef def)
        {
            List<ThingWithComps> equipment = pawn.equipment?.AllEquipmentListForReading;
            if (equipment != null)
            {
                for (int i = 0; i < equipment.Count; i++)
                {
                    if (equipment[i].def == def)
                    {
                        return equipment[i].GetComp<CompWorldFlight>();
                    }
                }
            }
            List<Apparel> worn = pawn.apparel?.WornApparel;
            if (worn != null)
            {
                for (int i = 0; i < worn.Count; i++)
                {
                    if (worn[i].def == def)
                    {
                        return worn[i].GetComp<CompWorldFlight>();
                    }
                }
            }
            return null;
        }

        private CompProperties_WorldFlight Props => members[0].Props;

        private PlanetTile Origin => CompWorldFlight.OriginTile(members[0].Holder);

        private IEnumerable<Pawn> Pawns => members.Select(m => m.Holder);

        public int MaxDistance()
        {
            int max = Props.maxDistance;
            foreach (WorldFlightWorker worker in Props.workers)
            {
                max = Mathf.Min(max, worker.GroupMaxDistance(members));
            }
            return max;
        }

        public AcceptanceReport CanLaunchNow()
        {
            for (int i = 0; i < members.Count; i++)
            {
                Pawn pawn = members[i].Holder;
                AcceptanceReport report = members[i].CanLaunchNow(pawn, inGroup: true);
                if (!report.Accepted)
                {
                    // 多人時標出是誰
                    return members.Count > 1 && pawn != null && !report.Reason.NullOrEmpty() ? $"{pawn.LabelShort}: {report.Reason}" : report;
                }
            }
            foreach (WorldFlightWorker worker in Props.workers)
            {
                AcceptanceReport report = worker.CanGroupFly(members);
                if (!report.Accepted)
                {
                    return report;
                }
            }
            return true;
        }

        private static int DistanceBetween(PlanetTile from, PlanetTile to)
        {
            return Find.WorldGrid.TraversalDistanceBetween(from, to, passImpassable: true, int.MaxValue, canTraverseLayers: true);
        }

        // ── 選擇目的地 ──────────────────────────────────────────────

        public void StartChoosingDestination()
        {
            PlanetTile origin = Origin;
            if (!origin.Valid)
            {
                return;
            }
            bool fromMap = members[0].Holder.Spawned;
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
                        GenDraw.DrawWorldRadiusRing(origin, Mathf.Max(0, MaxDistance()));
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
            if (DistanceBetween(origin, target.Tile) > MaxDistance())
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
            string cost = CostLabel(DistanceBetween(origin, target.Tile));
            if (!cost.NullOrEmpty())
            {
                label = label.NullOrEmpty() ? cost : label + "\n" + cost;
            }
            return label;
        }

        private string CostLabel(int distance)
        {
            List<string> parts = new List<string>();
            foreach (WorldFlightWorker worker in Props.workers)
            {
                string part = worker.GroupCostLabel(members, distance);
                if (!part.NullOrEmpty())
                {
                    parts.Add(part);
                }
            }
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }

        private bool ChoseWorldTarget(GlobalTargetInfo target)
        {
            AcceptanceReport canLaunch = CanLaunchNow();
            if (!canLaunch.Accepted)
            {
                if (!canLaunch.Reason.NullOrEmpty())
                {
                    Messages.Message(canLaunch.Reason, MessageTypeDefOf.RejectInput, historical: false);
                }
                return true;
            }
            AcceptanceReport valid = ValidateTarget(target, Origin);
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
        // 但不提供「內容物將遺失」：那會直接殺死飛行者。
        private IEnumerable<FloatMenuOption> GetOptionsForTile(PlanetTile tile)
        {
            List<IThingHolder> pods = new List<IThingHolder> { new WorldFlightPreviewPods(Pawns) };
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

        private void Launch(PlanetTile destinationTile, TransportersArrivalAction arrivalAction)
        {
            AcceptanceReport canLaunch = CanLaunchNow();
            if (!canLaunch.Accepted)
            {
                if (!canLaunch.Reason.NullOrEmpty())
                {
                    Messages.Message(canLaunch.Reason, MessageTypeDefOf.RejectInput, historical: false);
                }
                return;
            }
            int distance = DistanceBetween(Origin, destinationTile);
            if (distance > MaxDistance())
            {
                Messages.Message("TransportPodDestinationBeyondMaximumRange".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                return;
            }

            // 成本在全員還在地圖上時扣（靈能熵的門檻音效要用到地圖位置）
            foreach (WorldFlightWorker worker in Props.workers)
            {
                worker.PayGroupCost(members, distance);
            }

            Pawn first = members[0].Holder;
            if (!first.Spawned)
            {
                members[0].LaunchFromCaravan(destinationTile, arrivalAction);
                return;
            }
            Current.Game.CurrentMap = first.Map;
            int groupID = Find.UniqueIDsManager.GetNextTransporterGroupID();
            for (int i = 0; i < members.Count; i++)
            {
                members[i].LaunchFromMap(destinationTile, arrivalAction, groupID);
            }
            CameraJumper.TryHideWorld();
        }
    }
}
