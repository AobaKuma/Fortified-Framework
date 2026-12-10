using System;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 導彈戰鬥部／載荷、攔截殘骸「直接」對單一物件造成的傷害（不經爆炸）。
    /// 一律經過這裡，讓載具相容層（FortifiedVF）把傷害落在離爆心最近的那一格，而不是載具上的隨機格。
    /// 爆炸本身（<see cref="MissileExplosion.Do"/>）走原版 GenExplosion，載具框架自己會分配到格子，不經這裡。
    /// </summary>
    public static class MissileDirectDamage
    {
        /// <summary>
        /// 相容層接手：(受害者, 傷害, 爆心) → 是否已處理。原版為 null。
        /// </summary>
        public static Func<Thing, DamageInfo, IntVec3, bool> Override;

        /// <summary>相容層判斷「載具」：結構傷害（反碉堡）也算在它們身上。原版為 null。</summary>
        public static Predicate<Thing> IsVehicle;

        public static bool Vehicle(Thing thing) => thing != null && IsVehicle != null && IsVehicle(thing);

        /// <summary>對 <paramref name="victim"/> 造成 <paramref name="dinfo"/>；<paramref name="from"/> 是爆心（無效時視為未知方向）。</summary>
        public static void Apply(Thing victim, DamageInfo dinfo, IntVec3 from)
        {
            if (victim == null || victim.Destroyed) { return; }
            if (Override != null && Override(victim, dinfo, from)) { return; }
            victim.TakeDamage(dinfo);
        }
    }
}
