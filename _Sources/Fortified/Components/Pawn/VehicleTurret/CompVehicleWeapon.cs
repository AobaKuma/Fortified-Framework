using System;
using System.Collections.Generic;
using Verse;
using UnityEngine;
using RimWorld;
using HarmonyLib;

namespace Fortified
{
    public class CompVehicleWeapon : ThingComp
    {
        public Pawn pawn;

        public float CurrentAngle => _currentAngle;
        public float TargetAngle
        {
            get
            {
                if (pawn.stances.curStance is Stance_Busy busy && busy.focusTarg.IsValid)
                {
                    Vector3 targetPos;
                    if (busy.focusTarg.HasThing)
                    {
                        targetPos = busy.focusTarg.Thing.DrawPos;
                    }
                    else
                    {
                        targetPos = busy.focusTarg.Cell.ToVector3Shifted();
                    }
                    return (targetPos - pawn.DrawPos).AngleFlat();
                }
                return _turretFollowingAngle;
            }
        }

        private float _turretFollowingAngle = 0f;
        private float _turretAnglePerFrame = 0.1f;
        private float _currentAngle = 0f;
        private float _rotationSpeed = 0f;
        private Rot4 _lastRotation;

        public static readonly Dictionary<Pawn, CompVehicleWeapon> cachedVehicldesPawns = new Dictionary<Pawn, CompVehicleWeapon>();

        public CompProperties_VehicleWeapon Props => (CompProperties_VehicleWeapon)props;

        public override void PostSpawnSetup(bool respawningAfterLoad)
        {
            base.PostSpawnSetup(respawningAfterLoad);
            pawn = parent as Pawn;
            _carrierPaint = Props.inheritCarrierPaint ? parent.GetComp<CompPaintable>() : null;

            if (pawn == null)
            {
                Log.Error("The CompVehicleWeapon is set on a non-pawn object.");
                return;
            }
            if (pawn.equipment.Primary == null && Props.defaultWeapon != null)
            {
                Thing weapon = ThingMaker.MakeThing(Props.defaultWeapon);
                pawn.equipment.AddEquipment((ThingWithComps)weapon);
            }
            // 直接覆寫:pawn 若因非常規路徑(重試生成、跳過 PostDeSpawn 的搬移)已在快取中,Add 會丟 ArgumentException
            cachedVehicldesPawns[pawn] = this;
        }

        public override void PostDeSpawn(Map map, DestroyMode destroyMode = DestroyMode.Vanish)
        {
            base.PostDeSpawn(map);
            cachedVehicldesPawns.Remove((Pawn)parent);
        }

        public override void PostDestroy(DestroyMode mode, Map previousMap)
        {
            base.PostDestroy(mode, previousMap);
            cachedVehicldesPawns.Remove((Pawn)parent);
        }

        public override void CompTickInterval(int delta)
        {
            base.CompTickInterval(delta);
            if (pawn == null) return;

            if (Props.turretRotationFollowPawn)
            {
                _turretFollowingAngle = pawn.Rotation.AsAngle + Props.drawData.RotationOffsetForRot(pawn.Rotation);
            }
            else
            {
                _turretFollowingAngle += _turretAnglePerFrame;
            }
            if (_lastRotation != pawn.Rotation)
            {
                _lastRotation = pawn.Rotation;
                _currentAngle = _turretFollowingAngle;
            }
            _currentAngle = Mathf.SmoothDampAngle(_currentAngle, TargetAngle, ref _rotationSpeed, Props.rotationSmoothTime * delta);
        }

        public override void CompTickRare()
        {
            base.CompTickRare();
            _turretAnglePerFrame = Rand.Range(-0.5f, 0.5f);
        }

        private CompPaintable _carrierPaint;
        private PaintedGraphicCache _turretGraphic;

        /// <summary>
        /// 砲塔武器要繪製的圖形。啟用 inheritCarrierPaint 時，沒有自己塗裝的武器會套用載體的塗裝。
        /// </summary>
        public Graphic TurretGraphicFor(Thing weapon)
        {
            Graphic source = weapon.Graphic;
            if (_carrierPaint == null) return source;

            PaintScheme scheme = null;
            // 載體沒有上色時，武器維持自己的預設色
            if (!_carrierPaint.IsBlank && !_carrierPaint.IsDefaultPaint && weapon.TryGetComp<CompPaintable>() is { IsDefaultPaint: true })
            {
                scheme = _carrierPaint.Scheme;
            }
            return _turretGraphic.Get(source, scheme);
        }

        public Vector3 GetOffsetByRot()
        {
            if (Props.drawData != null)
            {
                return Props.drawData.OffsetForRot(pawn.Rotation);
            }
            return Vector3.zero;
        }
    }

    public class CompProperties_VehicleWeapon : CompProperties
    {
        public CompProperties_VehicleWeapon()
        {
            this.compClass = typeof(CompVehicleWeapon);
        }
        public DrawData drawData;
        public bool turretRotationFollowPawn = false;
        public bool horizontalFlip = false;
        public float rotationSmoothTime = 0.12f;
        public ThingDef defaultWeapon;
        public float drawSize = 0f;
        // 武器與載體都有 CompPaintable，且武器沒有另外上色時，砲塔套用載體的塗裝
        public bool inheritCarrierPaint = false;
    }

    [HarmonyPatch(typeof(MechRepairUtility), nameof(MechRepairUtility.GenerateWeapon))]
    internal static class Patch_MechRepairUtility_GenerateWeapon
    {
        static bool Prefix(Pawn mech)
        {
            if (!mech.TryGetComp<CompVehicleWeapon>(out var comp)) return true;
            if (comp.Props.defaultWeapon == null) return true;
            if (!MechRepairUtility.IsMissingWeapon(mech)) return false;
            // 使用预定义武器恢复
            Thing weapon = ThingMaker.MakeThing(comp.Props.defaultWeapon);
            mech.equipment.AddEquipment((ThingWithComps)weapon);
            return false;
        }
    }
}
