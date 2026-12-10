using Fortified;
using SmashTools;
using UnityEngine;
using Vehicles;
using Verse;

namespace FortifiedVF
{
    /// <summary>
    /// 載具上的砲塔頭（P3-4）：實作核心的 <see cref="ITurretFacing"/>，轉的是 VF 的砲塔（<see cref="CompProperties_VehicleTurretFacing.turretKey"/>），
    /// 不另外畫圖。核心的瞄準流程（導彈發射車的人工瞄準與升空角度、CIWS、砲擊）都經過這個介面，所以會轉到 VF 的砲塔上。
    /// <list type="bullet">
    /// <item>只在部署時轉（<see cref="CompVehicleDeployment"/>）。</item>
    /// <item>有外部瞄準指令時朝指令；否則（<see cref="CompProperties_VehicleTurretFacing.trackAirTargets"/>）朝本陣營最近的被收起目標；
    /// 再沒有就依 <see cref="CompProperties_VehicleTurretFacing.idleSpinDegPerTick"/> 空轉（雷達天線）。</item>
    /// <item>角度用 VF 自己的換算（0 = 北、順時針，與原版相同），同時寫入砲塔的目前角度與目標角度，免得 VF 自己的轉向把它轉回去。</item>
    /// </list>
    /// </summary>
    public class CompProperties_VehicleTurretFacing : CompProperties
    {
        /// <summary>VF 砲塔的 key（VehicleTurret.key）。</summary>
        public string turretKey;

        public float rotationSpeedDegPerTick = 3f;

        /// <summary>沒有瞄準指令時，朝本陣營最近的被收起空中目標。</summary>
        public bool trackAirTargets = true;

        /// <summary>沒有目標時每 tick 空轉的角度（雷達天線）；0 = 不轉。</summary>
        public float idleSpinDegPerTick = 0f;

        public CompProperties_VehicleTurretFacing() { compClass = typeof(CompVehicleTurretFacing); }
    }

    public class CompVehicleTurretFacing : ThingComp, ITurretFacing
    {
        private Vector3 aimPos;
        private int aimUntilTick = -1;

        public CompProperties_VehicleTurretFacing Props => (CompProperties_VehicleTurretFacing)props;

        private VehicleTurret Turret => (parent as VehiclePawn)?.CompVehicleTurrets?.GetTurret(Props.turretKey);

        public float CurRotation => Turret?.TurretRotation ?? parent.Rotation.AsAngle;

        public float TurnSpeedDegPerTick => Props.rotationSpeedDegPerTick;

        public bool CanTurn => Turret != null && CompVehicleDeployment.IsDeployed(parent);

        public void ForceFaceTarget(Vector3 pos, int holdTicks = 2)
        {
            aimPos = pos;
            aimUntilTick = Find.TickManager.TicksGame + Mathf.Max(1, holdTicks);
        }

        public bool IsFacing(Vector3 pos, float toleranceDeg)
        {
            VehicleTurret turret = Turret;
            return turret != null && Mathf.Abs(Mathf.DeltaAngle(turret.TurretRotation, turret.TurretLocation.AngleToPoint(pos))) <= toleranceDeg;
        }

        public override void CompTick()
        {
            base.CompTick();
            if (!parent.Spawned || !CanTurn) { return; }
            VehicleTurret turret = Turret;
            float current = turret.TurretRotation;
            float next;
            Vector3? point = Find.TickManager.TicksGame <= aimUntilTick ? aimPos : Props.trackAirTargets ? NearestHeldTarget() : null;
            if (point.HasValue)
            {
                float desired = turret.TurretLocation.AngleToPoint(point.Value);
                next = Mathf.MoveTowardsAngle(current, desired, Props.rotationSpeedDegPerTick);
            }
            else if (Props.idleSpinDegPerTick != 0f)
            {
                next = current + Props.idleSpinDegPerTick;
            }
            else
            {
                return;
            }
            next = (next % 360f + 360f) % 360f;
            turret.TurretRotation = next;
            turret.TurretRotationTargeted = next;
        }

        private Vector3? NearestHeldTarget()
        {
            MapComponent_AirDefense comp = parent.Map?.GetComponent<MapComponent_AirDefense>();
            if (comp == null) { return null; }
            Vector3? best = null;
            float bestDist = float.MaxValue;
            foreach (AirDefenseWave wave in comp.Waves)
            {
                if (wave.defenderFaction != parent.Faction) { continue; }
                foreach (AirDefenseTarget target in wave.targets)
                {
                    float d = (target.position - parent.Position).LengthHorizontalSquared;
                    if (d < bestDist) { bestDist = d; best = target.position.ToVector3Shifted(); }
                }
            }
            return best;
        }
    }
}
