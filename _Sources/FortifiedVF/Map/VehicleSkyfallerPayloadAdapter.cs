using System.Collections.Generic;
using System.Linq;
using Fortified;
using RimWorld;
using Vehicles;
using Verse;

namespace FortifiedVF
{
    /// <summary>
    /// 讓地圖層防空認得 VF 的降落物（<see cref="VehicleSkyfaller_Arriving"/>，被 <see cref="Patch_VehicleSkyfallerSpawn"/> 收起的那個）：
    /// 載具上的乘員、載具陣營、載具 def 上的 <see cref="AirTargetExtension"/>，以及被攔截時改成 VF 的墜毀演出
    /// （<see cref="VehicleSkyfaller_Crashing"/>，與 VF 的 <c>ArrivalAction_CrashInMap</c> 同樣的做法），載具先受一次攔截傷害。
    /// </summary>
    public sealed class VehicleSkyfallerPayloadAdapter : IAirPayloadAdapter
    {
        public static readonly VehicleSkyfallerPayloadAdapter Instance = new VehicleSkyfallerPayloadAdapter();

        private VehicleSkyfallerPayloadAdapter() { }

        public bool Handles(Thing payload)
            => payload is VehicleSkyfaller_Arriving sf && !(payload is VehicleSkyfaller_Crashing) && sf.vehicle != null;

        public IEnumerable<Pawn> PawnsAboard(Thing payload)
            => ((VehicleSkyfaller)payload).vehicle?.AllPawnsAboard ?? Enumerable.Empty<Pawn>();

        public Faction FactionOf(Thing payload) => ((VehicleSkyfaller)payload).vehicle?.Faction;

        public AirTargetExtension TargetProps(Thing payload)
            => ((VehicleSkyfaller)payload).vehicle?.VehicleDef.GetModExtension<AirTargetExtension>();

        public string Label(Thing payload) => ((VehicleSkyfaller)payload).vehicle?.LabelCap;

        public bool TryResolveIntercept(AirDefenseTarget target, Map map, IntVec3 debrisCell)
        {
            VehicleSkyfaller_Arriving sf = target.Payload as VehicleSkyfaller_Arriving;
            VehiclePawn vehicle = sf?.vehicle;
            ThingDef crashDef = vehicle?.CompVehicleLauncher?.Props.skyfallerCrashing;
            if (vehicle == null || crashDef == null) { return false; }

            target.skyfaller.Remove(sf);
            AerialVehicleHitUtility.Damage(vehicle);

            VehicleSkyfaller_Crashing crash = (VehicleSkyfaller_Crashing)ThingMaker.MakeThing(crashDef);
            crash.vehicle = vehicle;
            crash.rotCrashing = Rot4.East;
            IntVec3 cell = target.position.IsValid && target.position.InBounds(map) ? target.position : DropCellFinder.RandomDropSpot(map);
            GenSpawn.Spawn(crash, cell, map, sf.Rotation.IsValid ? sf.Rotation : Rot4.North);
            sf.vehicle = null;
            if (!sf.Destroyed) { sf.Destroy(); }

            if (vehicle.Faction == Faction.OfPlayer || map.IsPlayerHome)
            {
                Messages.Message("FFF.VF.VehicleLandingIntercepted".Translate(vehicle.LabelShort),
                    new TargetInfo(cell, map), vehicle.Faction == Faction.OfPlayer ? MessageTypeDefOf.NegativeEvent : MessageTypeDefOf.PositiveEvent);
            }
            return true;
        }
    }
}
