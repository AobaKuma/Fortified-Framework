using Fortified;
using UnityEngine;
using Vehicles;
using Verse;

namespace FortifiedVF
{
    /// <summary>
    /// 導彈戰鬥部／載荷與攔截殘骸對 VF 載具的直接傷害（<see cref="MissileDirectDamage"/>）。
    /// VF 的 <c>PreApplyDamage</c> 在不知道來源格時打在載具的隨機格（或離發射建築最近的格，可能在別張地圖）；
    /// 這裡改成離爆心最近的格，並把傷害方向設成「爆心 → 載具」，讓 VF 從那一側往內穿透元件。
    /// 與 VF 自己把爆炸傷害改道到格子上的做法相同（<c>VehiclePawn.TryTakeDamage</c>），元件裝甲照常計算。
    /// </summary>
    public static class VehicleDirectDamage
    {
        public static bool IsVehicle(Thing thing) => thing is VehiclePawn;

        public static bool Apply(Thing victim, DamageInfo dinfo, IntVec3 from)
        {
            if (!(victim is VehiclePawn vehicle) || !vehicle.Spawned) { return false; }
            CellRect rect = vehicle.OccupiedRect();
            IntVec3 cell = from.IsValid ? rect.ClosestCellTo(from) : rect.RandomCell;
            if (from.IsValid)
            {
                Vector3 direction = vehicle.TrueCenter() - from.ToVector3Shifted();
                direction.y = 0f;
                if (direction.sqrMagnitude > 0.01f) { dinfo.SetAngle(direction); }
            }
            return vehicle.TryTakeDamage(dinfo, cell, out _);
        }
    }
}
