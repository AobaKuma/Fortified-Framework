using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    public class CompProperties_AirGate : CompProperties
    {
        public AirGateKind kind = AirGateKind.Both;
        public GateCorridorSpec corridor = new GateCorridorSpec();

        /// <summary>滑跑起點相對建築中心的偏移（以朝北為準，隨建築旋轉）。</summary>
        public IntVec3 originOffset = IntVec3.Zero;

        /// <summary>起飛方位相對建築朝向的偏移（度）。</summary>
        public float headingOffset;

        /// <summary>降落方位相對起飛方位的偏移（度）；0 = 沿同一方向落地。</summary>
        public float inboundOffset;

        /// <summary>只接受這幾種機體；空 = 依機體類型判斷。</summary>
        public List<ThingDef> allowedAirframes;

        public CompProperties_AirGate()
        {
            compClass = typeof(CompAirGate);
        }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string e in base.ConfigErrors(parentDef)) { yield return e; }
            if (corridor == null) { yield return "corridor is null"; }
            else if (corridor.vertical ? corridor.radius <= 0f : corridor.width <= 0f || corridor.length < 0f) { yield return "corridor size must be positive"; }
        }
    }

    /// <summary>
    /// 建築上的出擊閘門（發射架、跑道頭、起降墊）。選取時畫出淨空範圍與擋路的格子；登記在 <see cref="MapComponent_AirGates"/>，
    /// 有排定起降而淨空不足時由 <see cref="Alert_AirGateBlocked"/> 警示。
    /// </summary>
    public class CompAirGate : ThingComp, IAirGate
    {
        public CompProperties_AirGate Props => (CompProperties_AirGate)props;

        private int inUseUntil = -1;
        private int clearCheckedTick = -1;
        private AcceptanceReport clearCached;
        private readonly List<IntVec3> blockerCache = new List<IntVec3>();

        public Thing Parent => parent;
        public Map Map => parent.MapHeld;
        public AirGateKind Kind => Props.kind;
        public GateCorridorSpec Corridor => Props.corridor;
        public IntVec3 Origin => parent.Position + Props.originOffset.RotatedBy(parent.Rotation);
        public float OutboundHeading => Norm(parent.Rotation.AsAngle + Props.headingOffset);
        public float InboundHeading => Norm(OutboundHeading + Props.inboundOffset);
        public bool InUse => Find.TickManager.TicksGame <= inUseUntil;

        private static float Norm(float h) => (h % 360f + 360f) % 360f;

        /// <summary>排定接下來 <paramref name="ticks"/> 內會使用這個閘門（起飛排程、返航進場）。</summary>
        public void Notify_WillUse(int ticks) => inUseUntil = Mathf.Max(inUseUntil, Find.TickManager.TicksGame + ticks);

        public bool Accepts(Thing aircraft, out string reason)
        {
            reason = null;
            if (aircraft == null) { reason = "null"; return false; }
            if (!Props.allowedAirframes.NullOrEmpty() && !Props.allowedAirframes.Contains(aircraft.def))
            {
                reason = "FFF.Aerocraft.Gate.WrongAirframe".Translate(aircraft.LabelShort);
                return false;
            }
            AerocraftExtension ext = AerocraftExtension.Of(aircraft.def);
            if (ext == null) { reason = "FFF.Aerocraft.Gate.NotAerocraft".Translate(aircraft.LabelShort); return false; }
            if (Corridor.vertical != (ext.kind == AerocraftKind.Vtol))
            {
                reason = "FFF.Aerocraft.Gate.WrongKind".Translate(aircraft.LabelShort);
                return false;
            }
            if (!Corridor.vertical && ext.kind == AerocraftKind.Runway && Corridor.length < Mathf.Max(ext.takeoffRunCells, ext.landingRunCells))
            {
                reason = "FFF.Aerocraft.Gate.TooShort".Translate(aircraft.LabelShort, Mathf.Max(ext.takeoffRunCells, ext.landingRunCells));
                return false;
            }
            return true;
        }

        public AcceptanceReport CheckClear(out List<IntVec3> blockers)
        {
            int now = Find.TickManager.TicksGame;
            if (clearCheckedTick != now)
            {
                clearCheckedTick = now;
                clearCached = Map == null ? (AcceptanceReport)"FFF.Aerocraft.Gate.NoMap".Translate()
                    : GateCorridor.Check(Map, Origin, OutboundHeading, Corridor, blockerCache, ignore: parent);
            }
            blockers = new List<IntVec3>(blockerCache);
            return clearCached;
        }

        /// <summary>只讀最近一次檢查的結果，不配置新清單（Alert 用）。</summary>
        public AcceptanceReport CheckClearCached(out IntVec3 firstBlocker)
        {
            CheckClear(out _);
            firstBlocker = blockerCache.Count > 0 ? blockerCache[0] : IntVec3.Invalid;
            return clearCached;
        }

        public void DrawCorridor(bool withBlockers) => GateCorridor.Draw(Map, Origin, OutboundHeading, Corridor, withBlockers, parent);

        public override void PostSpawnSetup(bool respawningAfterLoad)
        {
            base.PostSpawnSetup(respawningAfterLoad);
            parent.Map.GetComponent<MapComponent_AirGates>()?.Register(this);
        }

        public override void PostDeSpawn(Map map, DestroyMode mode = DestroyMode.Vanish)
        {
            base.PostDeSpawn(map, mode);
            map.GetComponent<MapComponent_AirGates>()?.Deregister(this);
        }

        public override void PostDrawExtraSelectionOverlays()
        {
            base.PostDrawExtraSelectionOverlays();
            DrawCorridor(true);
        }

        public override string CompInspectStringExtra()
        {
            if (!parent.Spawned) { return null; }
            AcceptanceReport clear = CheckClearCached(out _);
            return clear.Accepted ? "FFF.Aerocraft.Gate.Clear".Translate() : (string)clear.Reason;
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Values.Look(ref inUseUntil, "inUseUntil", -1);
        }
    }

    /// <summary>地圖上所有建築閘門（不含地圖邊閘門）。</summary>
    [FFF_Feature(FFF_AerospaceFeatures.Aerocraft)]
    public class MapComponent_AirGates : MapComponent
    {
        private readonly List<IAirGate> gates = new List<IAirGate>();

        public MapComponent_AirGates(Map map) : base(map) { }

        public IReadOnlyList<IAirGate> Gates => gates;

        public void Register(IAirGate gate)
        {
            if (gate != null && !gates.Contains(gate)) { gates.Add(gate); }
        }

        public void Deregister(IAirGate gate) => gates.Remove(gate);
    }

    /// <summary>有排定起降的閘門淨空不足（屋頂、建築、樹、碎石擋住滑跑或爬升區）。</summary>
    [FFF_Feature(FFF_AerospaceFeatures.Aerocraft)]
    public class Alert_AirGateBlocked : Alert
    {
        private readonly List<GlobalTargetInfo> culprits = new List<GlobalTargetInfo>();

        public Alert_AirGateBlocked()
        {
            defaultLabel = "FFF.Aerocraft.Gate.AlertLabel".Translate();
            defaultPriority = AlertPriority.High;
        }

        private List<GlobalTargetInfo> Culprits()
        {
            culprits.Clear();
            List<Map> maps = Find.Maps;
            for (int m = 0; m < maps.Count; m++)
            {
                if (!maps[m].IsPlayerHome) { continue; }
                MapComponent_AirGates comp = maps[m].GetComponent<MapComponent_AirGates>();
                if (comp == null) { continue; }
                foreach (IAirGate gate in comp.Gates)
                {
                    if (!gate.InUse) { continue; }
                    AcceptanceReport clear;
                    IntVec3 first = IntVec3.Invalid;
                    if (gate is CompAirGate comps) { clear = comps.CheckClearCached(out first); }
                    else
                    {
                        clear = gate.CheckClear(out List<IntVec3> blockers);
                        if (blockers.Count > 0) { first = blockers[0]; }
                    }
                    if (clear.Accepted) { continue; }
                    culprits.Add(first.IsValid ? new GlobalTargetInfo(first, gate.Map) : (GlobalTargetInfo)gate.Parent);
                }
            }
            return culprits;
        }

        public override TaggedString GetExplanation() => "FFF.Aerocraft.Gate.AlertDesc".Translate();

        public override AlertReport GetReport() => AlertReport.CulpritsAre(Culprits());
    }
}
