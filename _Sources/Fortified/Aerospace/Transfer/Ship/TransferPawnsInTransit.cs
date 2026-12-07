using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 轉移船搬船體（分離、降落、旋轉）時，pawn 會先全部 DeSpawn、再逐一 Spawn 到新位置。
    /// Pawn.SpawnSetup 會呼叫 Ideo.RecacheColonistBelieverCount，而計數只看地圖、商隊與運輸艙上的 pawn，
    /// 還沒放回去的人不算在內：前幾個 pawn 生成時信徒數不足，職位（如傳教者）被停用，後面的人放回來又重新啟用。
    /// 原版逆重船的作法是讓 PawnsFinder.AllCaravansAndTravellingTransporters_AliveOrDead 把
    /// Find.CurrentGravship 上未生成的 pawn 也算進去；這裡比照，把搬運途中的 pawn 加進同一份清單。
    /// </summary>
    public static class TransferPawnsInTransit
    {
        private static readonly List<Pawn> pawns = new List<Pawn>();

        public static void Add(Pawn pawn)
        {
            if (pawn != null && !pawns.Contains(pawn))
            {
                pawns.Add(pawn);
            }
        }

        public static void Clear()
        {
            pawns.Clear();
        }

        [HarmonyPatch(typeof(PawnsFinder), nameof(PawnsFinder.AllCaravansAndTravellingTransporters_AliveOrDead), MethodType.Getter)]
        [HarmonyPatchCategory(FFF_AerospaceFeatures.TransferPatches)]
        public static class Patch_PawnsFinder_AllCaravansAndTravellingTransporters_AliveOrDead
        {
            [HarmonyPostfix]
            public static void Postfix(List<Pawn> __result)
            {
                if (pawns.Count == 0 || __result == null)
                {
                    return;
                }
                for (int i = 0; i < pawns.Count; i++)
                {
                    Pawn p = pawns[i];
                    // 與原版 CurrentGravship 相同：只補上尚未生成（也不在任何已生成容器內）的 pawn
                    if (!p.Destroyed && !p.SpawnedOrAnyParentSpawned && !__result.Contains(p))
                    {
                        __result.Add(p);
                    }
                }
            }
        }
    }
}
