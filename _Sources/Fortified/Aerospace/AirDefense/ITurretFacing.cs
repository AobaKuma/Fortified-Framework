using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 會轉向的砲塔頭／發射架：瞄準、升空角度、CIWS 與砲擊的「轉到了沒」都經過它。
    /// 出貨的 <see cref="CompTurretFacingRenderer"/> 自己畫砲塔頭；FortifiedVF 的載具版本改轉 VF 的砲塔。
    /// 畫在架上的導彈位置（ammo offset）仍只屬於 <see cref="CompTurretFacingRenderer"/>。
    /// </summary>
    public interface ITurretFacing
    {
        /// <summary>目前的朝向（度，0 = 北，順時針）。</summary>
        float CurRotation { get; }

        /// <summary>轉速（度／tick），決定「已對準」的容許角度。</summary>
        float TurnSpeedDegPerTick { get; }

        /// <summary>現在能轉（裝置可運作；不要求可運作的砲頭一律可轉）。</summary>
        bool CanTurn { get; }

        /// <summary>在 <paramref name="holdTicks"/> 內朝向 <paramref name="pos"/>；下達者每 tick 續期。</summary>
        void ForceFaceTarget(Vector3 pos, int holdTicks = 2);

        /// <summary>與 <paramref name="pos"/> 方位的夾角不超過 <paramref name="toleranceDeg"/>。</summary>
        bool IsFacing(Vector3 pos, float toleranceDeg);
    }

    public static class TurretFacing
    {
        /// <summary><paramref name="thing"/> 上第一個 <see cref="ITurretFacing"/> comp；沒有則 null。</summary>
        public static ITurretFacing For(Thing thing)
        {
            if (!(thing is ThingWithComps twc)) { return null; }
            var comps = twc.AllComps;
            for (int i = 0; i < comps.Count; i++)
            {
                if (comps[i] is ITurretFacing facing) { return facing; }
            }
            return null;
        }
    }
}
