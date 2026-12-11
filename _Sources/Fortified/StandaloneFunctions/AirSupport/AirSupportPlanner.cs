using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>掃射一趟的參數（<see cref="AirSupportComp_StrafeII"/> 的欄位）。</summary>
    public class StrafeParams
    {
        public ThingDef projectileDef, flyByThingDef;
        public float spreadRadius = 5f, intendedTargetChance = 0.25f;
        public int burstCount = 1, burstInterval = 5, singleBurstCount = 1;
        public IntRange delayRange = new IntRange(120, 150), lastShotDelayRange = new IntRange(30, 70);
        public SoundDef soundDef;
        public List<Vector3> projOffsets = new List<Vector3> { Vector3.zero };
    }

    /// <summary>CAS 掃射的排程：<see cref="AirSupportComp_StrafeII"/> 與飛行器的砲莢共用。</summary>
    public static class AirSupportPlanner
    {
        //                   bursts       totalBurstingTime
        //  |----delayRange----|---|---|---|---|---|---lastshotdelay---|
        //                       |---------vehicleFlightTick-----------|
        //summon tick     vehicle spawn or first               actualFlyByTick
        //                shot, whichever comes first

        /// <summary>
        /// 排一趟掃射：飛越物從 <paramref name="origin"/> 沿直線飛過 <paramref name="target"/>，沿途開火。
        /// <paramref name="makeShot"/> 產生飛越物上的單發（預設 <see cref="AirSupportData_LaunchProjectileFromPlane"/>）。
        /// 回傳飛越物的生成資料（已排入 <see cref="GameComponent_CAS"/>）；<paramref name="p"/> 沒有飛越物時 null。
        /// </summary>
        public static AirSupportData_SpawnFlyBy PlanStrafe(StrafeParams p, Vector3 origin, Map map, LocalTargetInfo target, Thing triggerer, Faction faction,
            Func<AirSupportData_LaunchProjectileFromPlane> makeShot = null)
        {
            if (p?.flyByThingDef == null) { return null; }
            int totalBurstingTime = (p.burstCount - 1) * p.burstInterval;
            int vehicleFlightTime = (int)((target.Cell.ToVector3Shifted() - origin).Yto0().magnitude * 60 / p.flyByThingDef.skyfaller.speed);
            int actualFlyByTick = Find.TickManager.TicksGame + p.delayRange.RandomInRange + Mathf.Max(vehicleFlightTime, totalBurstingTime);

            var vehicleSpawnTick = actualFlyByTick - vehicleFlightTime;
            var d = new AirSupportData_SpawnFlyBy()
            {
                thingDef = p.flyByThingDef,
                map = map,
                target = target.Cell,
                triggerTick = vehicleSpawnTick,
                triggerer = triggerer,
                triggerFaction = faction,
                origin = origin
            };
            var c = GenRadial.NumCellsInRadius(p.spreadRadius);

            int delay = actualFlyByTick - p.lastShotDelayRange.RandomInRange;

            for (int i = 0; i < p.burstCount; i++)
            {
                for (int j = 0; j < p.singleBurstCount; j++)
                {
                    LocalTargetInfo tg = GenRadial.RadialPattern[Rand.RangeInclusive(0, c)] + target.Cell;

                    if (target.HasThing && Rand.Chance(p.intendedTargetChance))
                    {
                        tg = target;
                    }

                    if (!tg.Cell.InBounds(map))
                    {
                        j--;
                        continue;
                    }
                    var index = (i * p.singleBurstCount + j) % p.projOffsets.Count;

                    if (delay > vehicleSpawnTick)
                    {
                        AirSupportData_LaunchProjectileFromPlane shot = makeShot?.Invoke() ?? new AirSupportData_LaunchProjectileFromPlane();
                        shot.projectileDef = p.projectileDef;
                        shot.map = map;
                        shot.target = tg;
                        shot.triggerTick = delay;
                        shot.triggerer = triggerer;
                        shot.triggerFaction = faction;
                        shot.origin = origin;
                        shot.soundDef = p.soundDef;
                        shot.offset = p.projOffsets[index];
                        d.attachedDatas.Add(shot);
                    }
                    else
                    {
                        var ang = (target.Cell.ToVector3Shifted() - origin).Yto0().AngleFlat();
                        GameComponent_CAS.AddData(new AirSupportData_LaunchProjectileOnEdge()
                        {
                            projectileDef = p.projectileDef,
                            map = map,
                            target = tg,
                            triggerTick = delay,
                            triggerer = triggerer,
                            triggerFaction = faction,
                            origin = origin + p.projOffsets[index].RotatedBy(ang),
                            soundDef = p.soundDef,
                        });
                    }
                }
                delay -= p.burstInterval;
            }
            GameComponent_CAS.AddData(d);
            return d;
        }
    }
}
