using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 拖行的共用運動學（純繪製）：被拖物的中心保持在拉的人後方固定距離（拖車約束：沿「中心 → 拉的人」的連線收回），
    /// 正面朝向拉的人。建築推移（<see cref="MapComponent_RelocationTransit"/>）與導彈拖車（<see cref="MissileTowUtility"/>）共用。
    /// 角度慣例同 <see cref="Vector3Utility.AngleFlat"/>：0 = 北、順時針。
    /// </summary>
    public static class TowKinematics
    {
        /// <summary>角度 → 水平單位向量（0 = 北 +z、90 = 東 +x）。</summary>
        public static Vector3 Heading(float angle) => Quaternion.AngleAxis(angle, Vector3.up) * Vector3.forward;

        /// <summary>
        /// 走一步。<paramref name="directions"/> &gt; 0 時朝向取最接近的離散方向（離開目前方向超過半格再加 5° 才換，避免在邊界來回跳）；
        /// ≤ 0 為連續朝向。輸入輸出的 y 都是 0。
        /// </summary>
        public static void Step(ref Vector3 center, ref float angle, Vector3 puller, float reach, int directions)
        {
            puller.y = 0f;
            center.y = 0f;
            Vector3 toPuller = puller - center;
            float dist = toPuller.MagnitudeHorizontal();
            if (dist > reach)
            {
                center = puller - toPuller.normalized * reach;
            }
            if (dist <= 0.05f) { return; }
            float want = toPuller.AngleFlat();
            if (directions <= 0)
            {
                angle = want;
                return;
            }
            float step = 360f / directions;
            if (Mathf.Abs(Mathf.DeltaAngle(angle, want)) > step * 0.5f + 5f)
            {
                angle = Mathf.Repeat(Mathf.Round(want / step) * step, 360f);
            }
        }
    }
}
