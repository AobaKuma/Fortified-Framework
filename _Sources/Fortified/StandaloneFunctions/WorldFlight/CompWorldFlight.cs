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
    // 地圖上多選幾名帶著同一種物品的持有者再按指令，會一起起飛（Command_WorldFlight、WorldFlightGroup）。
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

        /// <summary>地圖上的飛行指令；持有者不在地圖上或不受玩家控制時為 null。多選時同一種物品的指令合併，一起起飛。</summary>
        public Gizmo MapGizmo()
        {
            Pawn pawn = Holder;
            if (pawn == null || !pawn.Spawned || pawn.Faction != Faction.OfPlayer || !pawn.IsColonistPlayerControlled)
            {
                return null;
            }
            return MakeCommand(pawn, labelWithPawn: false, groupLaunch: true);
        }

        /// <summary>單人的飛行指令，給大地圖上的商隊（Patch_WorldFlightCaravanGizmos）用：按下去直接執行 action。</summary>
        public Command_Action MakeCommand(Pawn pawn, bool labelWithPawn)
        {
            return MakeCommand(pawn, labelWithPawn, groupLaunch: false);
        }

        private Command_WorldFlight MakeCommand(Pawn pawn, bool labelWithPawn, bool groupLaunch)
        {
            // 地圖上的指令代表整隊（自己加上其他選取中能飛的同款持有者）：航程與能否起飛都以全隊計算
            AcceptanceReport report = CanLaunchNow(pawn, inGroup: groupLaunch);
            int range = MaxDistance(pawn);
            if (groupLaunch && report.Accepted)
            {
                WorldFlightGroup group = WorldFlightGroup.ForSelection(this);
                report = group.CanLaunchNow();
                range = group.MaxDistance();
            }

            StringBuilder desc = new StringBuilder(Props.commandDesc ?? "FFF.WorldFlight.Desc".Translate().ToString());
            desc.AppendLine().AppendLine();
            desc.Append("FFF.WorldFlight.Range".Translate(Mathf.Max(0, range)));
            foreach (WorldFlightWorker worker in Props.workers)
            {
                string extra = worker.ExtraDescription(pawn, parent);
                if (!extra.NullOrEmpty())
                {
                    desc.AppendLine().Append(extra);
                }
            }
            if (groupLaunch)
            {
                desc.AppendLine().AppendLine().Append("FFF.WorldFlight.GroupDesc".Translate());
                foreach (WorldFlightWorker worker in Props.workers)
                {
                    string extra = worker.GroupDescription();
                    if (!extra.NullOrEmpty())
                    {
                        desc.AppendLine().Append(extra);
                    }
                }
            }
            string label = Props.commandLabel ?? "FFF.WorldFlight.Label".Translate().ToString();
            if (labelWithPawn)
            {
                label = "FFF.WorldFlight.LabelWithPawn".Translate(label, pawn.LabelShort);
            }
            Command_WorldFlight command = new Command_WorldFlight(this, groupLaunch)
            {
                defaultLabel = label,
                defaultDesc = desc.ToString(),
                icon = Icon,
            };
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
            return CanLaunchNow(pawn, inGroup: false);
        }

        /// <param name="inGroup">
        /// 一起起飛的成員：workers 改查 CanFlyInGroup（成本由全隊分攤的 worker 不在這裡查成本，
        /// 由 WorldFlightGroup 查 CanGroupFly）。地圖上的指令都是這種，只有一人時結果相同。
        /// </param>
        public AcceptanceReport CanLaunchNow(Pawn pawn, bool inGroup)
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
            // 超重動不了的商隊，任何人都不能飛走（和原版 Farskip 相同）；否則獨自一人的持有者會連整支商隊的貨一起帶走
            if (caravan != null && caravan.ImmobilizedByMass)
            {
                return "CaravanImmobilizedByMass".Translate();
            }
            // 從地圖起飛時身上的裝備與物品全部帶走，超過自己能背的重量就不能飛
            // （否則超重的商隊進入地圖後，可以改從地圖上飛走）
            if (pawn.Spawned)
            {
                float carried = MassUtility.GearAndInventoryMass(pawn);
                float capacity = MassUtility.Capacity(pawn);
                if (carried > capacity)
                {
                    return "FFF.WorldFlight.Overweight".Translate(pawn.LabelShort, carried.ToStringMass(), capacity.ToStringMass());
                }
            }
            if (Props.skyfallerLeaving == null)
            {
                return false;
            }
            foreach (WorldFlightWorker worker in Props.workers)
            {
                AcceptanceReport report = inGroup ? worker.CanFlyInGroup(pawn, parent) : worker.CanFly(pawn, parent);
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

        /// <summary>單人起飛：選目的地。地圖上的指令改由 Command_WorldFlight 帶著全部選取的成員呼叫 WorldFlightGroup。</summary>
        public void StartChoosingDestination()
        {
            Pawn pawn = Holder;
            if (pawn != null)
            {
                new WorldFlightGroup(new List<CompWorldFlight> { this }).StartChoosingDestination();
            }
        }

        // ── 起飛（成本由 WorldFlightGroup 先扣好）────────────────────────────

        /// <summary>從地圖起飛：裝進運輸艙、生成起飛 skyfaller。同一 groupID 的 skyfaller 離開地圖時合成一個 TravellingTransporters。</summary>
        internal void LaunchFromMap(PlanetTile destinationTile, TransportersArrivalAction arrivalAction, int groupID)
        {
            Pawn pawn = Holder;
            Map map = pawn.Map;
            IntVec3 cell = pawn.Position;

            ActiveTransporter activeTransporter = (ActiveTransporter)ThingMaker.MakeThing(parent.def.dropPodActive ?? ThingDefOf.ActiveDropPod);
            activeTransporter.Contents = new ActiveTransporterInfo();
            // 到達時 DropPodUtility.MakeDropPodAt 以這個 def 的 dropPodFaller / dropPodActive 決定降落演出
            activeTransporter.Contents.sentTransporterDef = parent.def;
            // 落地就立刻走出來，不等運輸艙開艙的延遲
            activeTransporter.Contents.openDelay = 0;
            activeTransporter.Contents.leaveSlag = false;
            activeTransporter.Rotation = pawn.Rotation;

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
            leaving.groupID = groupID;
            leaving.destinationTile = destinationTile;
            leaving.arrivalAction = arrivalAction;
            leaving.worldObjectDef = Props.worldObjectDef ?? WorldObjectDefOf.TravellingTransporters;
            GenSpawn.Spawn(leaving, cell, map);
        }

        // 從商隊起飛（一次一人）：沒有地圖可以播起飛動畫，直接和原版 CaravanShuttleUtility.LaunchShuttle 一樣
        // 建立 TravellingTransporters；降落時一樣走 dropPodFaller 的演出。
        internal void LaunchFromCaravan(PlanetTile destinationTile, TransportersArrivalAction arrivalAction)
        {
            Pawn pawn = Holder;
            Caravan caravan = pawn.GetCaravan();
            Find.WorldTargeter.StopTargeting();
            PlanetTile origin = caravan.Tile;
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

    // 飛行指令。地圖上的版本（groupLaunch）：多選時同一種物品的指令合併成一個，按下去由
    // ProcessGroupInput 帶著整隊（WorldFlightGroup.ForSelection）一起選目的地；只選一人時就是一人的隊伍。
    // 商隊上的版本照一般 Command_Action 執行 action（Patch_WorldFlightCaravanGizmos 也會把 action 放進選單）。
    public class Command_WorldFlight : Command_Action
    {
        public readonly CompWorldFlight comp;

        private readonly bool groupLaunch;

        public Command_WorldFlight(CompWorldFlight comp, bool groupLaunch)
        {
            this.comp = comp;
            this.groupLaunch = groupLaunch;
            // 地圖上的起飛在 ProcessGroupInput 做，不能讓原版再逐一執行每個成員的 action
            action = groupLaunch ? delegate { } : comp.StartChoosingDestination;
        }

        public override bool GroupsWith(Gizmo other)
        {
            return groupLaunch && other is Command_WorldFlight command && command.groupLaunch && command.comp.parent.def == comp.parent.def;
        }

        public override bool InheritInteractionsFrom(Gizmo other) => !groupLaunch && base.InheritInteractionsFrom(other);

        public override void ProcessGroupInput(Event ev, List<Gizmo> group)
        {
            base.ProcessGroupInput(ev, group);
            if (!groupLaunch)
            {
                return;
            }
            Pawn pawn = comp.Holder;
            if (pawn != null && pawn.Spawned)
            {
                // 和指令顯示的航程、能否起飛用同一隊；合併的指令就是這些人的
                WorldFlightGroup.ForSelection(comp).StartChoosingDestination();
            }
        }
    }

    // 選目的地時，原版的選項（組成商隊、拜訪聚落、降落在地圖…）會檢查「運輸艙」裡有沒有可擁有商隊的殖民者。
    // 飛行者此時還在地圖上，不能真的放進容器，所以用一個唯讀的假容器把他們列出來。
    internal class WorldFlightPreviewPods : IThingHolder
    {
        private readonly PreviewThingOwner owner;

        public WorldFlightPreviewPods(IEnumerable<Pawn> pawns)
        {
            owner = new PreviewThingOwner(this, pawns);
        }

        public IThingHolder ParentHolder => null;

        public ThingOwner GetDirectlyHeldThings() => owner;

        public void GetChildHolders(List<IThingHolder> outChildren)
        {
        }

        private class PreviewThingOwner : ThingOwner
        {
            private readonly List<Thing> things;

            public PreviewThingOwner(IThingHolder holder, IEnumerable<Pawn> pawns) : base(holder)
            {
                things = new List<Thing>(pawns.Cast<Thing>());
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
