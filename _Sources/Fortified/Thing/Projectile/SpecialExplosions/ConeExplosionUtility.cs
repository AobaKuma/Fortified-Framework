using System.Collections.Generic;
using System.Linq;
using Verse;

namespace Fortified
{
    public static class ConeExplosionUtility
    {
        /// <summary>
        /// 原版 DamageWorker.ExplosionCellsToHit 直接拿 -180~180 的格子角度與範圍比較，不處理繞圈，
        /// 因此朝西的扇形跨過 ±180° 時，超出的那一側會整片消失。
        /// 跨界時把範圍平移一圈再查一次並合併，結果交給 GenExplosion 的 overrideCells；
        /// 沒有跨界則回傳 null，維持原版流程。
        /// </summary>
        public static List<IntVec3> WrappedConeCells(IntVec3 center, Map map, float radius, DamageDef damage, FloatRange angle, float? direction = null)
        {
            float shift;
            if (angle.max > 180f) shift = -360f;
            else if (angle.min < -180f) shift = 360f;
            else return null;

            if (map == null || damage == null) return null;

            IntVec3? losCell1 = null;
            IntVec3? losCell2 = null;
            if (direction.HasValue)
                GenExplosion.CalculateNeededLOSToCells(center, map, direction.Value, out losCell1, out losCell2);

            // ExplosionCellsToHit 重複使用內部的靜態清單，必須先轉成獨立清單再查第二次
            List<IntVec3> cells = damage.Worker.ExplosionCellsToHit(center, map, radius, losCell1, losCell2, angle).ToList();
            FloatRange wrapped = new FloatRange(angle.min + shift, angle.max + shift);
            cells.AddRange(damage.Worker.ExplosionCellsToHit(center, map, radius, losCell1, losCell2, wrapped));
            return cells.Distinct().ToList();
        }
    }
}
