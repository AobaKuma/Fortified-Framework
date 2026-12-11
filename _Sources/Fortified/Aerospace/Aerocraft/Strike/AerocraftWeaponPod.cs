using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 砲莢／炸彈架（docs/固定翼UAV_出擊回收_實作計畫.md §5.4）：裝在接受砲莢的掛點（<see cref="AerocraftHardpointSpec.acceptsPods"/>），
    /// 在站點上空「掃射」時排一次 CAS 飛越（<see cref="AirSupportPlanner.PlanStrafe"/>）。欄位與 <see cref="AirSupportComp_StrafeII"/> 同名同義。
    /// </summary>
    public class AerocraftWeaponPodDef : Def
    {
        public ThingDef projectileDef;
        /// <summary>飛越物（<see cref="FlyByThing"/>）；null = 用機體的 <see cref="AerocraftExtension.passFlyBy"/>。</summary>
        public ThingDef flyByThingDef;
        /// <summary>裝滿時可以掃射幾趟。</summary>
        public int passes = 3;
        /// <summary>整補用的彈藥物品與每趟用量（P7 整補才扣）。</summary>
        public ThingDef ammoDef;
        public int ammoPerPass;

        public float spreadRadius = 5f;
        public float intendedTargetChance = 0.25f;
        public int burstCount = 6;
        public int burstInterval = 5;
        public int singleBurstCount = 1;
        public IntRange delayRange = new IntRange(120, 150);
        public IntRange lastShotDelayRange = new IntRange(30, 70);
        public SoundDef soundDef;
        public List<Vector3> projOffsets = new List<Vector3> { Vector3.zero };

        public StrafeParams Params(ThingDef flyBy) => new StrafeParams
        {
            projectileDef = projectileDef,
            flyByThingDef = flyByThingDef ?? flyBy,
            spreadRadius = spreadRadius,
            intendedTargetChance = intendedTargetChance,
            burstCount = burstCount,
            burstInterval = burstInterval,
            singleBurstCount = singleBurstCount,
            delayRange = delayRange,
            lastShotDelayRange = lastShotDelayRange,
            soundDef = soundDef,
            projOffsets = projOffsets,
        };

        public override IEnumerable<string> ConfigErrors()
        {
            foreach (string e in base.ConfigErrors()) { yield return e; }
            if (projectileDef == null) { yield return "projectileDef is null"; }
            if (passes <= 0) { yield return "passes must be positive"; }
            if (projOffsets.NullOrEmpty()) { yield return "projOffsets needs at least one entry"; }
        }
    }

    /// <summary>
    /// UAV 掃射的單發：記下發動飛越的飛行器；觸發時飛行器已不在空中（被擊落、已降落）就不發射。
    /// 發射者照 CAS：沒有觸發者時用陣營的虛擬小人。
    /// </summary>
    public class AerocraftPodShotData : AirSupportData_LaunchProjectileFromPlane
    {
        public WorldObject_Aerocraft aerocraft;

        public override void Trigger()
        {
            if (aerocraft == null || !aerocraft.Airborne) { return; }
            base.Trigger();
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref aerocraft, "aerocraft");
        }
    }
}
