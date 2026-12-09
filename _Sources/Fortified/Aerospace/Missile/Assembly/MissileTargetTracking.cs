using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Fortified
{
    /// <summary>
    /// 導引頭鎖定移動目標（DMSE docs/軍刀單兵發射_升空再入計畫.md §9）：導引頭選好落點後鎖定該格上的目標本身，
    /// BVR 窗口內與可見飛行中跟著目標移動，最後一段依目標目前的路徑預測提前量。
    /// 只有 <see cref="GuidanceType.LocksOnTarget"/> 的導引頭會鎖定。
    /// </summary>
    public static class MissileTargetTracking
    {
        /// <summary>預測提前量的上限（ticks）：再遠的路徑預測不可靠。</summary>
        public const int MaxLeadTicks = 240;

        /// <summary>可見飛行中，落點每隔多少 ticks 最多移動一格。</summary>
        public const int FlightStepTicks = 3;

        private static MissileSeekContext Context(MissileConfig config, Map map, Faction attacker) => new MissileSeekContext
        {
            Loadout = config,
            PayloadCapacity = config?.PayloadCapacity ?? 1f,
            Map = map,
            Attacker = attacker,
            CanPenetrateThickRoof = config?.PenetratesThickRoof ?? false,
        };

        /// <summary>導引頭會鎖定目標本身（而不只是格）。</summary>
        public static bool Locks(MissileConfig config) => config?.TargetingGuidance?.LocksOnTarget == true;

        /// <summary><paramref name="cell"/> 上可以鎖定的目標；導引頭不鎖定或沒有目標時 null。</summary>
        public static Thing FindLockable(MissileConfig config, Map map, Faction attacker, IntVec3 cell)
        {
            GuidanceType guidance = config?.TargetingGuidance;
            if (guidance == null || !guidance.LocksOnTarget || map == null || !cell.IsValid || !cell.InBounds(map)) { return null; }
            MissileSeekContext context = Context(config, map, attacker);
            List<Thing> things = map.thingGrid.ThingsListAtFast(cell);
            for (int i = 0; i < things.Count; i++)
            {
                if (things[i] is Pawn && guidance.CanKeepLock(context, things[i])) { return things[i]; }
            }
            return null;
        }

        /// <summary>還能繼續追蹤 <paramref name="target"/>：仍在 <paramref name="map"/> 上，且導引頭看得到、打得到。</summary>
        public static bool CanKeepLock(MissileConfig config, Faction attacker, Thing target, Map map)
        {
            GuidanceType guidance = config?.TargetingGuidance;
            if (guidance == null || !guidance.LocksOnTarget || target == null || map == null) { return false; }
            if (target.Destroyed || !target.Spawned || target.Map != map) { return false; }
            return guidance.CanKeepLock(Context(config, map, attacker), target);
        }

        /// <summary>
        /// 目標在 <paramref name="leadTicks"/> 後預計所在的格：移動中的 pawn 沿目前路徑往前推算，
        /// 其餘（站著、建築、沒有路徑）為目前位置。
        /// </summary>
        public static IntVec3 Predict(Thing target, int leadTicks)
        {
            IntVec3 here = target.Position;
            if (leadTicks <= 0 || !(target is Pawn pawn)) { return here; }
            Pawn_PathFollower pather = pawn.pather;
            PawnPath path = pather?.curPath;
            if (pather == null || !pather.Moving || path == null || !path.Found) { return here; }
            int left = path.NodesLeftCount;
            if (left <= 0) { return here; }
            float ticksPerCell = Mathf.Max(1f, pawn.TicksPerMoveCardinal);
            int ahead = Mathf.Min(Mathf.FloorToInt(Mathf.Min(leadTicks, MaxLeadTicks) / ticksPerCell), left - 1);
            if (ahead <= 0) { return pather.nextCell.IsValid ? pather.nextCell : here; }
            return path.Peek(ahead);
        }

        /// <summary>追蹤的落點：預測位置加上命中偏移，限制在地圖內。</summary>
        public static IntVec3 AimCell(Thing target, IntVec3 offset, int leadTicks, Map map)
        {
            IntVec3 cell = Predict(target, leadTicks) + offset;
            return cell.InBounds(map) ? cell : cell.ClampInsideMap(map);
        }

        /// <summary>從 <paramref name="from"/> 往 <paramref name="to"/> 走一格（含斜向）。</summary>
        public static IntVec3 StepToward(IntVec3 from, IntVec3 to)
            => from + new IntVec3(System.Math.Sign(to.x - from.x), 0, System.Math.Sign(to.z - from.z));
    }
}
