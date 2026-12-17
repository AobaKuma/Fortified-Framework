using System.Collections.Generic;
using Verse;

namespace Fortified
{
    /// <summary>拖車自動歸位時避開跑道淨空區與飛機停放位（<see cref="TowCartFinder.KeepClearRules"/>）。</summary>
    [StaticConstructorOnStartup]
    public static class AirGateKeepClear
    {
        private static readonly List<IntVec3> ground = new List<IntVec3>();

        static AirGateKeepClear()
        {
            TowCartFinder.KeepClearRules.Add(Covers);
        }

        private static bool Covers(Map map, CellRect rect)
        {
            foreach (IntVec3 c in rect)
            {
                if (!c.InBounds(map)) { continue; }
                List<Thing> things = c.GetThingList(map);
                for (int i = 0; i < things.Count; i++)
                {
                    if (things[i] is Building_AerocraftHangarPad || things[i] is Building_AerocraftRunwayHead || things[i] is Building_AerocraftVtolPad) { return true; }
                }
            }
            MapComponent_AirGates gates = map.GetComponent<MapComponent_AirGates>();
            if (gates == null) { return false; }
            foreach (IAirGate gate in gates.Gates)
            {
                if (gate.Corridor == null || gate.Corridor.vertical) { continue; }
                GateCorridor.Cells(map, gate.Origin, gate.OutboundHeading, gate.Corridor, ground, null);
                for (int i = 0; i < ground.Count; i++)
                {
                    if (rect.Contains(ground[i])) { return true; }
                }
            }
            return false;
        }
    }
}
