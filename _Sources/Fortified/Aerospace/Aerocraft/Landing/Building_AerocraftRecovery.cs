using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 回收網（docs §5.6.1）：發射架型飛行器返航時，降落彈從網前的進場走廊（<see cref="CompAirGate"/>，<see cref="AirGateKind.Recover"/>）
    /// 沿入場航向下滑撞網，機體進入網的容器；網是低優先的儲存，殖民者照一般搬運把機體搬回發射架。
    /// 可用條件：通電（有電力元件時）、沒壞、網上沒有機體、沒有別架正在進場、走廊淨空。
    /// </summary>
    public class Building_AerocraftRecovery : Building_MissileRack, IExclusiveHolder
    {
        private CompAirGate gateInt;
        private CompPowerTrader powerInt;

        /// <summary>正在進場、要落在這張網上的降落彈。</summary>
        private Projectile_AerocraftLanding incoming;

        public CompAirGate Gate => gateInt ??= GetComp<CompAirGate>();
        private CompPowerTrader Power => powerInt ??= GetComp<CompPowerTrader>();

        public Thing Airframe => innerContainer.InnerListForReading.FirstOrDefault(t => t.TryGetComp<CompAerocraft>() != null);

        public string CustodyLabel => $"{LabelCap} {Position}";

        public bool Reserved => incoming != null && incoming.Spawned && !incoming.Destroyed;

        /// <summary>降落彈從哪個方位進入地圖（0 = 北、順時針，「從哪裡來」）：走廊那一側。</summary>
        public float ApproachFrom => Gate == null ? 0f : (Gate.InboundHeading + 180f) % 360f;

        /// <summary>撞網的格子。</summary>
        public IntVec3 CatchCell => Gate?.Origin ?? Position;

        public bool CanRecover(Thing airframe, out string reason)
        {
            reason = null;
            if (!Spawned) { reason = "FFF.Aerocraft.Gate.NoMap".Translate(); return false; }
            if (Gate == null || Gate.Kind == AirGateKind.Launch) { reason = "no recovery gate"; return false; }
            if (Power != null && !Power.PowerOn) { reason = "NoPower".Translate(); return false; }
            if (this.IsBrokenDown()) { reason = "BrokenDown".Translate(); return false; }
            if (StoredCount > 0 || Reserved) { reason = "FFF.Aerocraft.Recovery.Occupied".Translate(); return false; }
            if (airframe != null)
            {
                if (!Gate.Accepts(airframe, out reason)) { return false; }
                if (!GetStoreSettings().AllowedToAccept(airframe)) { reason = "FFF.Aerocraft.Recovery.NotAllowed".Translate(airframe.LabelShort); return false; }
            }
            AcceptanceReport clear = Gate.CheckClear(out _);
            if (!clear.Accepted) { reason = clear.Reason; return false; }
            return true;
        }

        /// <summary>
        /// 找 <paramref name="faction"/> 在 <paramref name="map"/> 上能接 <paramref name="airframe"/> 的網；
        /// 有世界進場方位時，選走廊方向最接近它的那張。
        /// </summary>
        public static Building_AerocraftRecovery FindFor(Map map, Thing airframe, Faction faction, float? worldApproachFrom)
        {
            MapComponent_AirGates gates = map?.GetComponent<MapComponent_AirGates>();
            if (gates == null) { return null; }
            Building_AerocraftRecovery best = null;
            float bestDiff = float.MaxValue;
            foreach (IAirGate gate in gates.Gates)
            {
                if (!(gate.Parent is Building_AerocraftRecovery net) || net.Faction != faction) { continue; }
                if (!net.CanRecover(airframe, out _)) { continue; }
                float diff = worldApproachFrom.HasValue ? Mathf.Abs(Mathf.DeltaAngle(net.ApproachFrom, worldApproachFrom.Value)) : 0f;
                if (best == null || diff < bestDiff)
                {
                    best = net;
                    bestDiff = diff;
                }
            }
            return best;
        }

        public void Notify_Incoming(Projectile_AerocraftLanding landing, int ticks)
        {
            incoming = landing;
            Gate?.Notify_WillUse(ticks);
        }

        /// <summary>降落彈落地：機體進網。失敗時回傳 false，由呼叫者放在地上。</summary>
        public bool Catch(Thing airframe, Projectile_AerocraftLanding landing)
        {
            if (incoming == landing) { incoming = null; }
            if (airframe == null || !Spawned || StoredCount > 0) { return false; }
            if (!ExclusiveCustody.Transfer(airframe, this, out string reason))
            {
                Log.Warning($"[Fortified] {this} could not catch {airframe}: {reason}");
                return false;
            }
            AerocraftTuningDef tuning = AerocraftTuningDef.Current;
            if (airframe.def.useHitPoints && Rand.Chance(tuning.recoveryDamageChance))
            {
                airframe.HitPoints = Mathf.Max(1, airframe.HitPoints - tuning.recoveryDamageRange.RandomInRange);
            }
            return true;
        }

        public override string GetInspectString()
        {
            string s = base.GetInspectString();
            if (Reserved)
            {
                string line = "FFF.Aerocraft.Recovery.Incoming".Translate(incoming.Label);
                s = s.NullOrEmpty() ? line : s + "\n" + line;
            }
            return s;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref incoming, "incomingLanding");
        }
    }
}
