using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 機械體分頁的能量欄直接讀 pawn.needs.energy，沒有判空。
    /// 需求列表沒有及時刷新時（例如讀檔、陣營或監管狀態剛改變），列在分頁裡的機械體可能還沒有 MechEnergy 需求，整個視窗就會報 NullReferenceException。
    /// 這裡先嘗試刷新需求；刷新後仍然沒有能量需求就留空，不畫這一格。
    /// </summary>
    [HarmonyPatch(typeof(PawnColumnWorker_Energy), nameof(PawnColumnWorker_Energy.DoCell))]
    public static class Patch_PawnColumnWorker_Energy
    {
        public static bool Prefix(Pawn pawn)
        {
            if (pawn?.needs == null)
            {
                return false;
            }
            if (pawn.needs.energy == null)
            {
                pawn.needs.AddOrRemoveNeedsAsAppropriate();
            }
            return pawn.needs.energy != null;
        }
    }
}
