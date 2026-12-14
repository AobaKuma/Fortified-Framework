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
        /// <summary>掃射的彈；null = 不是武器（例如中繼莢艙）。</summary>
        public ThingDef projectileDef;
        /// <summary>中繼莢艙：在空中、直接連上控制站的機體，把資料鏈延伸到身邊這個距離（世界格）內的其他機體。0 = 不是中繼。</summary>
        public float relayRangeTiles;

        public bool IsWeapon => projectileDef != null;
        public bool IsRelay => relayRangeTiles > 0f;
        /// <summary>飛越物（<see cref="FlyByThing"/>）；null = 用機體的 <see cref="AerocraftExtension.passFlyBy"/>。</summary>
        public ThingDef flyByThingDef;
        /// <summary>裝滿時可以掃射幾趟。</summary>
        public int passes = 3;
        /// <summary>砲莢本身的物品：有指定時要有這個物品才裝得上，拆下時還原；null = 不需要物品。</summary>
        public ThingDef itemDef;
        /// <summary>裝在機體上時的貼圖（朝北）；null = 用砲莢物品的貼圖。</summary>
        public GraphicData mountedGraphicData;
        /// <summary>彈藥物品與每趟用量：有指定時裝上後是空的，由殖民者補彈；null = 出擊時自動補滿。</summary>
        public ThingDef ammoDef;
        public int ammoPerPass = 1;

        public bool NeedsAmmo => ammoDef != null && ammoPerPass > 0;

        public float spreadRadius = 5f;
        public float intendedTargetChance = 0.25f;
        public int burstCount = 6;
        public int burstInterval = 5;
        public int singleBurstCount = 1;
        public IntRange delayRange = new IntRange(120, 150);
        public IntRange lastShotDelayRange = new IntRange(30, 70);
        /// <summary>每一發的射擊聲。</summary>
        public SoundDef soundDef;
        /// <summary>下令後飛機進場的聲音。</summary>
        public SoundDef passSound;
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
            if (projectileDef == null && !IsRelay) { yield return "projectileDef is null (and the pod is not a relay)"; }
            if (IsWeapon && passes <= 0) { yield return "passes must be positive"; }
            if (projOffsets.NullOrEmpty()) { yield return "projOffsets needs at least one entry"; }
            if (itemDef != null && itemDef.category != ThingCategory.Item) { yield return "itemDef must be an item"; }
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
