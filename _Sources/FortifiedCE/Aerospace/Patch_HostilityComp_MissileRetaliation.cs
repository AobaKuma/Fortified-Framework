using CombatExtended.WorldObjects;
using Fortified;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;

namespace FortifiedCE
{
    /// <summary>
    /// 導彈陣地被世界砲擊時用導彈還擊。CE 自己的火砲（TravelingShell）與 FFF 火砲打沒有地圖的據點
    /// （<see cref="CECombatCompat.TryStrikeUnloaded"/>）都會呼叫這個方法，所以掛在這裡兩種都收得到。
    /// 規則在 <see cref="WorldObjectComp_MissileBase.Notify_Bombarded"/>；CE 的反砲擊與反襲擊由站點的
    /// WorldObjectHostilityExtension 關閉。
    /// </summary>
    [HarmonyPatch(typeof(HostilityComp), nameof(HostilityComp.TryHostilityResponse))]
    public static class Patch_HostilityComp_MissileRetaliation
    {
        public static void Postfix(HostilityComp __instance, Faction attackingFaction, GlobalTargetInfo sourceInfo)
        {
            __instance.parent?.GetComponent<WorldObjectComp_MissileBase>()?.Notify_Bombarded(attackingFaction, sourceInfo.Tile);
        }
    }
}
