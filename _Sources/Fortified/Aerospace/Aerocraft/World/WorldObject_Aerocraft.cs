using System.Collections.Generic;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    public enum AerocraftWorldMode
    {
        /// <summary>飛向航點。</summary>
        Transit,
        /// <summary>在航點上空盤旋。</summary>
        Loiter,
        /// <summary>飛回母基地，到了就降落。</summary>
        Returning,
        /// <summary>飛往要攻擊的站點，到了就進站（docs §5.4）。</summary>
        Striking,
        /// <summary>在有地圖的站點上空盤旋，可以對站點地圖攻擊（docs §5.4）。</summary>
        OverSite,
    }

    /// <summary>
    /// 世界上正在飛的飛行器。機體保管在它的容器裡（<see cref="IExclusiveHolder"/>）；它本身是防空航跡（直接實作 <see cref="IAirDefenseTrack"/>），
    /// 屬於常駐航跡（<see cref="IAirTrack.Persistent"/>）：<see cref="TicksToArrival"/> 只是有上限的預測窗口，不會抵達。
    /// 分段大圓移動（照 <see cref="WorldObject_Missile"/>）：每段從 <see cref="legStart"/> 飛向 <see cref="destinationTile"/>，到了就盤旋；
    /// 改航時目前位置成為新一段的起點、<see cref="RouteRevision"/> 加一。
    /// </summary>
    public partial class WorldObject_Aerocraft : WorldObject, IAerocraft, IAirDefenseTrack, IExclusiveHolder
    {
        private const int TileUpdateInterval = 60;
        private const int BingoCheckInterval = 250;

        private ThingOwner<Thing> innerContainer;
        private AirTrackState trackState = new AirTrackState();
        private PlanetTile originTile = PlanetTile.Invalid;
        private int routeRevision;
        private bool lost;

        private Vector3 legStart;
        private PlanetTile destinationTile = PlanetTile.Invalid;
        private float traveledPct = 1f;
        private AerocraftWorldMode mode = AerocraftWorldMode.Loiter;
        private bool bingoWarned;
        private IntVec3 launchCell = IntVec3.Invalid;
        private Rot4 launchRot = Rot4.North;
        private int linkLostAt = -1;
        private bool linkLossActed;

        public WorldObject_Aerocraft()
        {
            innerContainer = new ThingOwner<Thing>(this, oneStackOnly: true);
        }

        // ── 機體 ─────────────────────────────────────────────────────────────

        public Thing Airframe => innerContainer.Count > 0 ? innerContainer[0] : null;
        public CompAerocraft Comp => Airframe?.TryGetComp<CompAerocraft>();
        public AerocraftExtension Ext => AerocraftExtension.Of(Airframe?.def);
        public bool Airborne => !lost && !Destroyed && Airframe != null;
        public AerocraftWorldMode Mode => mode;
        public PlanetTile DestinationTile => destinationTile.Valid ? destinationTile : Tile;
        public MapParent Home => Comp?.State.home;

        /// <summary>資料鏈中斷中（玩家不能下令）。</summary>
        public bool LinkLost => linkLostAt >= 0;

        /// <summary>機載感測器在工作：在空、資料鏈在線、機體有偵測距離（見 <see cref="AerocraftSensors"/>）。</summary>
        public bool SensorActive => Airborne && !LinkLost && (Ext?.sensorRangeTiles ?? 0f) > 0f;

        public override string Label => Comp?.AerocraftName ?? base.Label;

        /// <summary>初始化（加入世界之前呼叫）：原地盤旋。</summary>
        public void Setup(PlanetTile tile, Faction faction)
        {
            Tile = tile;
            originTile = tile;
            destinationTile = tile;
            legStart = MissileWorldUtility.TileCenter(tile);
            traveledPct = 1f;
            mode = AerocraftWorldMode.Loiter;
            SetFaction(faction);
        }

        /// <summary>起飛的發射架位置：升空前發射被取消時，機體放回這裡。</summary>
        public void SetLaunchSite(IntVec3 cell, Rot4? rot = null)
        {
            launchCell = cell;
            launchRot = rot ?? Rot4.North;
        }

        // ── 移動 ────────────────────────────────────────────────────────────

        private Vector3 End => MissileWorldUtility.TileCenter(DestinationTile);

        /// <summary>每 tick 的球心角速度（與導彈同一套換算，見 <see cref="MissileWorldMotion.BaseAngularSpeed"/>）。</summary>
        public float CruiseAngularSpeed => 1f / Mathf.Max(0.001f, Find.WorldGrid.ApproxDistanceInTiles(1f) * Mathf.Max(1f, Ext?.worldTicksPerTile ?? 400f));

        private float LegAngle => MissileWorldUtility.SphericalDistance(legStart.normalized, End.normalized);

        private float StepPerTick
        {
            get
            {
                float angle = LegAngle;
                return angle <= 1e-6f ? 1f : CruiseAngularSpeed / angle;
            }
        }

        public bool InTransit => traveledPct < 1f;

        /// <summary>開始新的一段：從目前位置飛向 <paramref name="target"/>。</summary>
        public void BeginLeg(PlanetTile target, AerocraftWorldMode legMode)
        {
            if (legMode != AerocraftWorldMode.Striking) { ClearSite(); }
            landingRetryAt = -1;
            goArounds = 0;
            Vector3 here = Spawned ? PositionAt(0) : MissileWorldUtility.TileCenter(Tile);
            legStart = here;
            destinationTile = target;
            traveledPct = MissileWorldUtility.SurfaceTilesBetween(here, End) < 0.05f ? 1f : 0f;
            mode = legMode;
            if (traveledPct >= 1f && mode == AerocraftWorldMode.Transit) { mode = AerocraftWorldMode.Loiter; }
            if (Spawned)
            {
                routeRevision++;
                WorldComponent_AirDefenseNetwork.Current?.NotifyTrackChanged(this);
                AerocraftEvents.RaiseRouteChanged(this);
                if (traveledPct >= 1f) { Arrive(); }
            }
        }

        /// <summary>改航（玩家指令）。跨圖層拒絕。</summary>
        public bool Retarget(PlanetTile target, out string reason)
        {
            reason = null;
            if (!Airborne) { return false; }
            if (!MissileWorldUtility.SameLayer(Tile, target)) { reason = "FFF.Aerocraft.Sortie.OtherLayer".Translate(); return false; }
            BeginLeg(target, AerocraftWorldMode.Transit);
            return true;
        }

        /// <summary>返航：飛回母基地，到了就降落。</summary>
        public void ReturnHome()
        {
            MapParent home = Home;
            if (home == null || home.Destroyed) { return; }
            BeginLeg(home.Tile, AerocraftWorldMode.Returning);
        }

        /// <summary>原地盤旋（停在目前位置）。</summary>
        public void LoiterHere()
        {
            Vector3 here = PositionAt(0);
            PlanetTile tile = ClosestTile(here, Tile);
            BeginLeg(tile, AerocraftWorldMode.Transit);
        }

        private void Arrive()
        {
            traveledPct = 1f;
            Tile = DestinationTile;
            if (mode == AerocraftWorldMode.Returning)
            {
                MapParent home = Home;
                if (home != null && home.Tile == Tile) { TryLandHome(); return; }
            }
            if (mode == AerocraftWorldMode.Striking && siteParent != null)
            {
                pendingEntry = true; // 在世界 tick 裡進站（TickSite），不在介面動作裡產生地圖。
                return;
            }
            mode = AerocraftWorldMode.Loiter;
        }

        /// <summary>沿相鄰格貪婪逼近：每次最多移動零點幾格，幾步就收斂。</summary>
        private static readonly List<PlanetTile> neighbors = new List<PlanetTile>();

        internal static PlanetTile ClosestTile(Vector3 pos, PlanetTile from)
        {
            if (!from.Valid) { return from; }
            PlanetTile best = from;
            float bestDist = (MissileWorldUtility.TileCenter(from) - pos).sqrMagnitude;
            for (int step = 0; step < 16; step++)
            {
                neighbors.Clear();
                Find.WorldGrid.GetTileNeighbors(best, neighbors);
                PlanetTile next = best;
                for (int i = 0; i < neighbors.Count; i++)
                {
                    float d = (MissileWorldUtility.TileCenter(neighbors[i]) - pos).sqrMagnitude;
                    if (d < bestDist) { bestDist = d; next = neighbors[i]; }
                }
                if (next == best) { break; }
                best = next;
            }
            return best;
        }

        // ── IAirTrack ───────────────────────────────────────────────────────

        public WorldObject Self => this;
        public Faction Attacker => Faction;
        public PlanetTile Origin => originTile.Valid ? originTile : Tile;
        public PlanetTile Destination => DestinationTile;
        public MapParent TargetParent => null;
        public float AngularSpeed => InTransit ? CruiseAngularSpeed : 0f;
        public bool VariableSpeed => true;
        public bool Persistent => true;
        public int RouteRevision => routeRevision;
        /// <summary>預測窗口：轉場時是剩餘航段（不超過上限），盤旋時是上限。一定 &gt; 0（否則網路永遠不鎖定）。</summary>
        public int TicksToArrival => InTransit
            ? Mathf.Clamp(Mathf.CeilToInt((1f - traveledPct) / Mathf.Max(1e-6f, StepPerTick)), 1, PredictionHorizonTicks)
            : PredictionHorizonTicks;
        public int PredictionHorizonTicks => Mathf.Max(1, AerocraftTuningDef.Current.predictionHorizonCap);
        public IMissileLoadout Loadout => null;
        /// <summary>ROE 的停火類別：機體沒指定時用 FFF 的「飛行器」類別。</summary>
        public HoldFireClassDef HoldFireClass => Ext?.holdFireClass ?? (defaultHoldFire ??= DefDatabase<HoldFireClassDef>.GetNamedSilentFail("Aerocraft"));

        private static HoldFireClassDef defaultHoldFire;

        public Vector3 PositionAt(int ticksAhead)
        {
            if (!InTransit) { return End; }
            float pct = Mathf.Clamp01(traveledPct + StepPerTick * Mathf.Max(0, ticksAhead));
            return Vector3.Slerp(legStart, End, pct);
        }

        public float AltitudeAt(int ticksAhead) => TargetProps.altitude;

        public AirTrackSignature Signature => TargetProps.Signature;

        public override Vector3 DrawPos => AirTrackDisplay.Raised(InTransit ? PositionAt(0) : LoiterPoint(0f), AirTrackDisplay.CurrentLift(this));

        public override float ExpandingIconRotation
        {
            get
            {
                if (InTransit) { return Find.WorldGrid.GetHeadingFromTo(DrawPos, End); }
                // 盤旋：機頭沿圓周切線（往稍前方的圓周點）。
                return Find.WorldGrid.GetHeadingFromTo(LoiterPoint(0f), LoiterPoint(LoiterHeadingLeadDeg));
            }
        }

        /// <summary>盤旋圓半徑（格）與角速度（度／tick）；只影響畫面，航跡位置仍是盤旋點本身。</summary>
        private const float LoiterRadiusTiles = 0.6f;
        private const float LoiterDegPerTick = 0.3f;
        private const float LoiterHeadingLeadDeg = 5f;

        /// <summary>盤旋時畫在以 <see cref="End"/> 為圓心的圓上（逆時針），<paramref name="leadDeg"/> 是往前多少度。</summary>
        private Vector3 LoiterPoint(float leadDeg)
        {
            Vector3 center = End;
            float r = center.magnitude;
            if (r < 1e-4f) { return center; }
            Vector3 up = center / r;
            Vector3 east = Vector3.Cross(Vector3.up, up);
            if (east.sqrMagnitude < 1e-6f) { east = Vector3.Cross(Vector3.forward, up); }
            east.Normalize();
            Vector3 north = Vector3.Cross(up, east);
            float deg = Find.TickManager.TicksGame * LoiterDegPerTick + ID * 37f + leadDeg;
            float rad = deg * Mathf.Deg2Rad;
            Vector3 p = center + (east * Mathf.Cos(rad) + north * Mathf.Sin(rad)) * (Find.WorldGrid.AverageTileSize * LoiterRadiusTiles);
            return p.normalized * r;
        }

        // ── IAirDefenseTrack ────────────────────────────────────────────────

        public AirTargetExtension TargetProps => Ext?.TargetProps ?? AirTargetExtension.Default;
        public MissileConfig Config => null;
        public AirTrackState State => trackState ??= new AirTrackState();

        public void Notify_Intercepted(Faction by)
        {
            if (!Airborne) { return; }
            float damage = Airframe.MaxHitPoints * AerocraftTuningDef.Current.worldHitDamageFraction;
            ApplyHit(new AirHit(by, damage));
        }

        public AirHitOutcome ApplyHit(AirHit hit)
        {
            if (!Airborne) { return AirHitOutcome.Evaded; }
            Thing airframe = Airframe;
            int damage = Mathf.CeilToInt(Mathf.Max(0f, hit.damage));
            AirHitOutcome outcome;
            if (damage >= airframe.HitPoints) { outcome = AirHitOutcome.Destroyed; }
            else
            {
                airframe.HitPoints -= damage;
                outcome = damage > 0 ? AirHitOutcome.Damaged : AirHitOutcome.Evaded;
            }
            WorldComponent_AirDefenseNetwork.Current?.AddFlash(DrawPos);
            if (outcome == AirHitOutcome.Destroyed && Faction == Faction.OfPlayer)
            {
                Find.LetterStack.ReceiveLetter("FFF.Aerocraft.World.LostLetter".Translate(Label),
                    "FFF.Aerocraft.World.LostLetterText".Translate(Label, hit.by?.Name ?? "?", Comp?.State.sorties ?? 0),
                    LetterDefOf.NegativeEvent, new GlobalTargetInfo(Tile));
            }
            else if (hit.by == Faction.OfPlayer || Faction == Faction.OfPlayer)
            {
                Messages.Message(("FFF.Aerocraft.World." + outcome).Translate(Label, hit.by?.Name ?? "?"), new GlobalTargetInfo(this),
                    Faction == Faction.OfPlayer ? MessageTypeDefOf.NegativeEvent : MessageTypeDefOf.PositiveEvent, historical: false);
            }
            AerocraftEvents.RaiseHit(this, hit, outcome);
            if (outcome == AirHitOutcome.Destroyed) { CrashOnMap(); Lose(); }
            else if (outcome == AirHitOutcome.Damaged) { CheckSiteDamage(); }
            return outcome;
        }

        /// <summary>墜毀／被擊落：機體與掛載物一起銷毀，世界物件移除。地圖上的殘骸與殉爆由呼叫者先做（<see cref="CrashOnMap"/>）。</summary>
        public void Lose()
        {
            if (lost) { return; }
            lost = true;
            AerocraftEvents.RaiseLost(this);
            innerContainer.ClearAndDestroyContents();
            if (!Destroyed) { Destroy(); }
        }

        // ── 降落 ────────────────────────────────────────────────────────────

        /// <summary>
        /// 抵達母基地：機體轉進落下彈，世界物件移除。發射架型有可用的回收網時用降落 Def 沿網的走廊撞網（<see cref="Building_AerocraftRecovery"/>），
        /// 否則傘降，從世界航線最後一段的方向飛入地圖（<see cref="EdgeGate"/>）。
        /// 母基地沒有地圖時墜毀。
        /// </summary>
        public bool TryLandHome()
        {
            MapParent home = Home;
            Map map = home?.Map;
            if (map == null)
            {
                if (Faction == Faction.OfPlayer) { Messages.Message("FFF.Aerocraft.World.NoHome".Translate(Label), new GlobalTargetInfo(Tile), MessageTypeDefOf.NegativeEvent); }
                Lose();
                return false;
            }
            AerocraftExtension ext = Ext;
            float? heading = null;
            Vector3 end = MissileWorldUtility.TileCenter(map.Tile);
            if (MissileMapEntryUtility.HasHorizontalHeading(map.Tile.Layer, map.Tile.Layer, legStart, end))
            {
                heading = EdgeGate.ForHeading(map, MissileMapEntryUtility.EntryHeading(map.Tile.Layer, legStart, end)).OutboundHeading;
            }
            // 自行起降型：跑道降落或迫降（§5.6.2）。
            if (ext?.kind == AerocraftKind.Runway) { return TryLandRunway(map, heading); }
            // 垂直起降型：起降坪、跑道頭、屋頂開著的機庫停機坪，或野外降落（§5.11）。
            if (ext?.kind == AerocraftKind.Vtol) { return TryLandVtol(map, heading); }
            // 回收網（§5.6.1）：有可用的網就沿網的走廊撞網，否則傘降。
            Building_AerocraftRecovery net = ext?.kind == AerocraftKind.Launched ? Building_AerocraftRecovery.FindFor(map, Airframe, Faction, heading) : null;
            ThingDef def = net != null ? ext.landingProjectile ?? ext.parachuteProjectile : ext?.parachuteProjectile ?? ext?.landingProjectile;
            IntVec3 cell = net != null ? net.CatchCell : LandingCell(map);
            if (net != null) { heading = net.ApproachFrom; }
            if (def == null) { return LandOn(map, cell); }
            if (!(MissileProjectileMaker.MakeIncoming(def) is Projectile_AerocraftLanding landing))
            {
                Log.Error($"[Fortified] {def.defName} is not a Projectile_AerocraftLanding; landing {Label} directly.");
                return LandOn(map, cell);
            }
            landing.attacker = Faction;
            landing.bvrHandled = true;
            landing.parachute = def == ext.parachuteProjectile;
            landing.recovery = net;
            if (heading != null) { landing.SetEntryHeading(heading.Value); }
            Thing airframe = Airframe;
            if (!ExclusiveCustody.Transfer(airframe, landing, out string reason))
            {
                Log.Error($"[Fortified] {Label} could not board its landing projectile: {reason}");
                landing.Destroy();
                return LandOn(map, cell);
            }
            GenSpawn.Spawn(landing, cell, map);
            net?.Notify_Incoming(landing, 2500);
            if (Faction == Faction.OfPlayer)
            {
                Messages.Message((net != null ? "FFF.Aerocraft.Recovery.Approach".Translate(airframe.LabelShort, net.LabelShort) : "FFF.Aerocraft.World.Landing".Translate(airframe.LabelShort)),
                    new TargetInfo(cell, map), MessageTypeDefOf.NeutralEvent, historical: false);
            }
            Destroy();
            return true;
        }

        private IntVec3 LandingCell(Map map)
        {
            IntVec3 near = launchCell.IsValid && launchCell.InBounds(map) ? launchCell : DropCellFinder.TradeDropSpot(map);
            if (CellFinder.TryFindRandomCellNear(near, map, 8, c => c.Standable(map) && !c.Roofed(map) && !c.Fogged(map), out IntVec3 cell)) { return cell; }
            return DropCellFinder.TradeDropSpot(map);
        }

        /// <summary>把機體直接放到 <paramref name="map"/> 上並移除世界物件（沒有落下 Def、或開發指令）。失敗時一切不變。</summary>
        public bool LandOn(Map map, IntVec3 cell)
        {
            Thing airframe = Airframe;
            if (!Airborne || map == null) { return false; }
            if (!ExclusiveCustody.Release(airframe, map, cell, Rot4.North, out string reason))
            {
                Log.Warning($"[Fortified] {this} could not land on {map}: {reason}");
                return false;
            }
            AerocraftEvents.RaiseLanded(airframe, map);
            Destroy();
            return true;
        }

        // ── 時間 ────────────────────────────────────────────────────────────

        protected override void TickInterval(int delta)
        {
            base.TickInterval(delta);
            if (!Airborne)
            {
                if (!Destroyed && Airframe == null) { Destroy(); }
                return;
            }
            AerocraftExtension ext = Ext;
            CompAerocraft comp = Comp;
            if (ext == null || comp == null) { return; }
            float burn;
            if (InTransit)
            {
                traveledPct = Mathf.Min(1f, traveledPct + StepPerTick * delta);
                burn = ext.fuelPerTile * delta / Mathf.Max(1f, ext.worldTicksPerTile);
                if (this.IsHashIntervalTick(TileUpdateInterval, delta)) { Tile = ClosestTile(PositionAt(0), Tile); }
                if (traveledPct >= 1f) { Arrive(); }
                if (!Airborne) { return; }
            }
            else
            {
                burn = ext.fuelPerDayLoiter * delta / GenDate.TicksPerDay;
            }
            comp.Tank.Consume(burn);
            if (comp.Tank.Fuel <= 0f && Rand.Chance(AerocraftTuningDef.Current.crashChanceNoFuel))
            {
                if (Faction == Faction.OfPlayer)
                {
                    Messages.Message("FFF.Aerocraft.World.OutOfFuel".Translate(Label), new GlobalTargetInfo(Tile), MessageTypeDefOf.NegativeEvent);
                }
                CrashOnMap();
                Lose();
                return;
            }
            if (this.IsHashIntervalTick(TileUpdateInterval, delta)) { CheckLink(ext, comp); }
            if (!Airborne) { return; }
            if (this.IsHashIntervalTick(BingoCheckInterval, delta)) { CheckBingo(ext, comp); }
            if (!Airborne) { return; }
            TickSite();
            if (!Airborne) { return; }
            TickRunwayLanding();
        }

        /// <summary>回母基地所需油量（含保留）。</summary>
        public float FuelToReturn()
        {
            AerocraftExtension ext = Ext;
            MapParent home = Home;
            if (ext == null || home == null) { return 0f; }
            float tiles = MissileWorldUtility.SurfaceTilesBetween(PositionAt(0), MissileWorldUtility.TileCenter(home.Tile));
            return tiles * ext.fuelPerTile;
        }

        /// <summary>
        /// 資料鏈（docs §5.8）：離開所有在線控制站的範圍（含干擾）就開始失聯；超過 <see cref="AerocraftTuningDef.linkLostGraceTicks"/>
        /// 執行機體的失聯行為。回到範圍內立刻恢復。
        /// </summary>
        private void CheckLink(AerocraftExtension ext, CompAerocraft comp)
        {
            if (!AerocraftLink.Applies(Faction)) { linkLostAt = -1; return; }
            int now = Find.TickManager.TicksGame;
            if (AerocraftLink.InRange(Faction, PositionAt(0), ext, this, out _, out _, out _))
            {
                if (LinkLost)
                {
                    Messages.Message("FFF.Aerocraft.Link.Restored".Translate(Label), new GlobalTargetInfo(this), MessageTypeDefOf.PositiveEvent, historical: false);
                }
                linkLostAt = -1;
                linkLossActed = false;
                return;
            }
            if (!LinkLost)
            {
                linkLostAt = now;
                Messages.Message("FFF.Aerocraft.Link.Lost".Translate(Label, AerocraftTuningDef.Current.linkLostGraceTicks.ToStringTicksToPeriod(),
                    ("FFF.Aerocraft.Link.Behavior." + comp.State.linkLoss).Translate()), new GlobalTargetInfo(this), MessageTypeDefOf.CautionInput, historical: false);
                return;
            }
            if (linkLossActed || now - linkLostAt < AerocraftTuningDef.Current.linkLostGraceTicks) { return; }
            linkLossActed = true;
            switch (comp.State.linkLoss)
            {
                case AerocraftLinkLossBehavior.ReturnHome:
                    if (mode != AerocraftWorldMode.Returning) { ReturnHome(); }
                    break;
                case AerocraftLinkLossBehavior.Loiter:
                    if ((InTransit || OverSite) && mode != AerocraftWorldMode.Returning) { LoiterHere(); }
                    break;
                case AerocraftLinkLossBehavior.SelfDestruct:
                    Messages.Message("FFF.Aerocraft.Link.SelfDestructed".Translate(Label), new GlobalTargetInfo(Tile), MessageTypeDefOf.NegativeEvent);
                    Lose();
                    break;
            }
        }

        private void CheckBingo(AerocraftExtension ext, CompAerocraft comp)
        {
            if (mode == AerocraftWorldMode.Returning || Home == null || Home.Destroyed) { return; }
            // 失聯且設為原地盤旋：盤旋到油盡，不自動返航。
            if (LinkLost && linkLossActed && comp.State.linkLoss == AerocraftLinkLossBehavior.Loiter) { return; }
            float reserve = comp.Tank.Capacity * ext.fuelReserveFactor;
            if (comp.Tank.Fuel > FuelToReturn() + reserve) { bingoWarned = false; return; }
            if (AerocraftTuningDef.Current.autoRtbOnBingo)
            {
                ReturnHome();
                if (Faction == Faction.OfPlayer) { Messages.Message("FFF.Aerocraft.World.Bingo".Translate(Label), new GlobalTargetInfo(this), MessageTypeDefOf.CautionInput); }
            }
            else if (!bingoWarned)
            {
                bingoWarned = true;
                if (Faction == Faction.OfPlayer) { Messages.Message("FFF.Aerocraft.World.BingoWarn".Translate(Label), new GlobalTargetInfo(this), MessageTypeDefOf.CautionInput); }
            }
        }

        public override void Destroy()
        {
            // 升空前發射被取消（發射架在排隊時被毀）：世界物件從未加入世界，機體放回發射架原處。
            if (!Spawned && innerContainer.Count > 0 && launchCell.IsValid)
            {
                Map map = Find.WorldObjects.MapParentAt(originTile)?.Map;
                if (map != null) { ExclusiveCustody.Release(Airframe, map, launchCell, launchRot, out _); }
            }
            // 其餘情況（墜毀、讀檔失去母圖）機體若還在容器裡一併銷毀，不留沒人保管的物件。
            if (innerContainer.Count > 0) { innerContainer.ClearAndDestroyContents(); }
            if (!Destroyed) { base.Destroy(); }
        }

        // ── IThingHolder / IExclusiveHolder ─────────────────────────────────

        public ThingOwner GetDirectlyHeldThings() => innerContainer;

        public void GetChildHolders(List<IThingHolder> outChildren) => ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, GetDirectlyHeldThings());

        public string CustodyLabel => $"{Label} (world #{ID})";

        // ── 介面 ────────────────────────────────────────────────────────────

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo g in base.GetGizmos()) { yield return g; }
            if (Faction != Faction.OfPlayer || !Airborne) { yield break; }
            string noLink = LinkLost ? "FFF.Aerocraft.Link.NoOrders".Translate().ToString() : null;
            Command_Action move = new Command_Action
            {
                defaultLabel = "FFF.Aerocraft.World.MoveTo".Translate(),
                defaultDesc = "FFF.Aerocraft.World.MoveToDesc".Translate(),
                icon = AerocraftTex.FlyTo,
                action = () => Find.WorldTargeter.BeginTargeting(t =>
                {
                    if (!Retarget(t.Tile, out string reason))
                    {
                        if (!reason.NullOrEmpty()) { Messages.Message(reason, MessageTypeDefOf.RejectInput, false); }
                        return false;
                    }
                    return true;
                }, canTargetTiles: true, mouseAttachment: CompLaunchable.TargeterMouseAttachment, closeWorldTabWhenFinished: false,
                onUpdate: () => AerocraftLink.DrawRings(Faction, Ext), extraLabelGetter: t => t.IsValid ? MoveLabel(t.Tile) : null),
            };
            if (noLink != null) { move.Disable(noLink); }
            yield return move;
            Command_Action loiter = new Command_Action
            {
                defaultLabel = "FFF.Aerocraft.World.Loiter".Translate(),
                defaultDesc = "FFF.Aerocraft.World.LoiterDesc".Translate(),
                icon = AerocraftTex.CircleFlight,
                action = LoiterHere,
            };
            if (noLink != null) { loiter.Disable(noLink); }
            yield return loiter;
            Command_Action rtb = new Command_Action
            {
                defaultLabel = "FFF.Aerocraft.World.Return".Translate(),
                defaultDesc = "FFF.Aerocraft.World.ReturnDesc".Translate(),
                icon = !InTransit && Home?.Tile == Tile ? AerocraftTex.Landing : AerocraftTex.HeadBack,
                action = ReturnHome,
            };
            if (Home == null || Home.Destroyed) { rtb.Disable("FFF.Aerocraft.World.NoHomeShort".Translate()); }
            else if (noLink != null) { rtb.Disable(noLink); }
            yield return rtb;
            foreach (Gizmo g in SiteGizmos()) { yield return g; }
            foreach (Gizmo g in StrikeGizmos()) { yield return g; }
            foreach (Gizmo g in AirToAirGizmos()) { yield return g; }
            if (Comp != null) { yield return AerocraftLink.LinkLossCommand(Comp.State); }
            if (DebugSettings.godMode)
            {
                yield return new Command_Action { defaultLabel = "DEV: Arrive now", action = () => { if (InTransit) { Arrive(); } } };
                yield return new Command_Action { defaultLabel = "DEV: Refuel", action = () => Comp?.Tank.Refuel(float.MaxValue) };
                yield return new Command_Action { defaultLabel = "DEV: Land home now", action = () => TryLandHome() };
                yield return new Command_Action { defaultLabel = "DEV: Lose link now", action = () => { linkLostAt = Find.TickManager.TicksGame - AerocraftTuningDef.Current.linkLostGraceTicks; linkLossActed = false; } };
            }
        }

        public override void DrawExtraSelectionOverlays()
        {
            base.DrawExtraSelectionOverlays();
            if (AerocraftLink.Applies(Faction)) { AerocraftLink.DrawRings(Faction, Ext); }
        }

        private string MoveLabel(PlanetTile target)
        {
            AerocraftExtension ext = Ext;
            CompAerocraft comp = Comp;
            if (ext == null || comp == null) { return null; }
            Vector3 here = PositionAt(0);
            Vector3 there = MissileWorldUtility.TileCenter(target);
            float tiles = MissileWorldUtility.SurfaceTilesBetween(here, there);
            float home = Home != null ? MissileWorldUtility.SurfaceTilesBetween(there, MissileWorldUtility.TileCenter(Home.Tile)) : 0f;
            float need = (tiles + home) * ext.fuelPerTile + comp.Tank.Capacity * ext.fuelReserveFactor;
            string label = "FFF.Aerocraft.Sortie.TargetLabel".Translate(tiles.ToString("0.#"), ((tiles + home) * ext.fuelPerTile).ToString("0.#"));
            if (need > comp.Tank.Fuel) { label += "\n" + "FFF.Aerocraft.World.NoFuelToReturn".Translate(); }
            return label;
        }

        public override string GetInspectString()
        {
            StringBuilder sb = new StringBuilder(base.GetInspectString());
            CompAerocraft comp = Comp;
            if (comp != null)
            {
                if (sb.Length > 0) { sb.AppendLine(); }
                sb.Append(comp.CompInspectStringExtra());
                sb.AppendLine().Append("FFF.Aerocraft.Hitpoints".Translate(Airframe.HitPoints, Airframe.MaxHitPoints));
                AerocraftExtension ext = Ext;
                if (ext != null && ext.fuelPerDayLoiter > 0f && Home != null)
                {
                    float spare = comp.Tank.Fuel - FuelToReturn() - comp.Tank.Capacity * ext.fuelReserveFactor;
                    if (spare > 0f)
                    {
                        sb.AppendLine().Append("FFF.Aerocraft.World.Endurance".Translate(((int)(spare / ext.fuelPerDayLoiter * GenDate.TicksPerDay)).ToStringTicksToPeriod()));
                    }
                }
            }
            sb.AppendLine().Append(("FFF.Aerocraft.World.Mode." + mode).Translate());
            string site = SiteInspectLine();
            if (!site.NullOrEmpty()) { sb.AppendLine().Append(site); }
            if (AerocraftLink.Applies(Faction))
            {
                if (LinkLost)
                {
                    int left = AerocraftTuningDef.Current.linkLostGraceTicks - (Find.TickManager.TicksGame - linkLostAt);
                    sb.AppendLine().Append(left > 0 && !linkLossActed
                        ? "FFF.Aerocraft.Link.LostInspect".Translate(left.ToStringTicksToPeriod(), ("FFF.Aerocraft.Link.Behavior." + (Comp?.State.linkLoss ?? AerocraftLinkLossBehavior.ReturnHome)).Translate())
                        : "FFF.Aerocraft.Link.LostActed".Translate());
                }
                else if (AerocraftLink.InRange(Faction, PositionAt(0), Ext, this, out float d, out float r, out WorldObject_Aerocraft relay))
                {
                    sb.AppendLine().Append(relay != null
                        ? "FFF.Aerocraft.Link.OkRelay".Translate(relay.Label, d.ToString("0.#"), r.ToString("0.#"))
                        : "FFF.Aerocraft.Link.Ok".Translate(d.ToString("0.#"), r.ToString("0.#")));
                }
            }
            return sb.ToString();
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref innerContainer, "innerContainer", this);
            Scribe_Deep.Look(ref trackState, "airTrackState");
            Scribe_Values.Look(ref originTile, "originTile", PlanetTile.Invalid);
            Scribe_Values.Look(ref routeRevision, "routeRevision");
            Scribe_Values.Look(ref lost, "lost");
            Scribe_Values.Look(ref legStart, "legStart");
            Scribe_Values.Look(ref destinationTile, "destinationTile", PlanetTile.Invalid);
            Scribe_Values.Look(ref traveledPct, "traveledPct", 1f);
            Scribe_Values.Look(ref mode, "mode", AerocraftWorldMode.Loiter);
            Scribe_Values.Look(ref bingoWarned, "bingoWarned");
            Scribe_Values.Look(ref launchCell, "launchCell", IntVec3.Invalid);
            Scribe_Values.Look(ref launchRot, "launchRot", Rot4.North);
            Scribe_Values.Look(ref linkLostAt, "linkLostAt", -1);
            Scribe_Values.Look(ref linkLossActed, "linkLossActed");
            ExposeStrikeData();
            ExposeSiteData();
            ExposeRunwayData();
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                innerContainer ??= new ThingOwner<Thing>(this, oneStackOnly: true);
                trackState ??= new AirTrackState();
                if (legStart == Vector3.zero) { legStart = MissileWorldUtility.TileCenter(Tile); }
            }
        }
    }

    /// <summary>世界上正在飛的飛行器（不存檔，從航跡登記表重建）。</summary>
    [FFF_Feature(FFF_AerospaceFeatures.Aerocraft)]
    public class WorldComponent_Aerocraft : WorldComponent
    {
        private readonly List<WorldObject_Aerocraft> airborne = new List<WorldObject_Aerocraft>();
        private int cachedTick = -1;

        public WorldComponent_Aerocraft(World world) : base(world) { }

        public static WorldComponent_Aerocraft Current => Find.World?.GetComponent<WorldComponent_Aerocraft>();

        /// <summary>目前在空中的飛行器。</summary>
        public IReadOnlyList<WorldObject_Aerocraft> Airborne
        {
            get
            {
                int now = Find.TickManager.TicksGame;
                if (now != cachedTick)
                {
                    cachedTick = now;
                    airborne.Clear();
                    List<WorldObject> source = AirTrackRegistry.TryGet(out List<WorldObject> registered) ? registered : Find.WorldObjects.AllWorldObjects;
                    for (int i = 0; i < source.Count; i++)
                    {
                        if (source[i] is WorldObject_Aerocraft a && a.Airborne) { airborne.Add(a); }
                    }
                }
                return airborne;
            }
        }
    }
}
