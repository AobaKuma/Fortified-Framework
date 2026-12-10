using System.Linq;
using Fortified;
using HarmonyLib;
using RimWorld;
using Vehicles;
using Verse;

namespace FortifiedVF
{
    /// <summary>
    /// VF 載具降落到地圖（<see cref="VehicleSkyfaller_Arriving"/> 生成）時，若地圖上有敵對陣營運作中的搜索雷達，
    /// 把降落物收起交給地圖層防空（<see cref="MapComponent_AirDefense.RegisterIncoming"/>），與空投艙相同：
    /// 沒被攔截時在原落點重新生成、照常降落（<see cref="AirDefenseTarget.Releasing"/> 期間不再收起）；
    /// 被攔截時由 <see cref="VehicleSkyfallerPayloadAdapter"/> 改成墜毀。
    /// VF 所有降落路徑（中央、邊緣、指定落點、LandToCell）都經 <see cref="GenSpawn.Spawn(Thing, IntVec3, Map, Rot4, WipeMode, bool, bool)"/>，
    /// 呼叫端生成後就返回，所以在這裡收起不影響它們。墜毀（<see cref="VehicleSkyfaller_Crashing"/>）不攔。
    /// <para>
    /// VF 的傘兵突襲（<c>ParatrooperDrop</c>）：運輸機只是聲音、沒有地圖上的物件，打不到；每個傘兵各自是一個原版
    /// <see cref="Skyfaller"/>（<see cref="AirdropSkyfaller"/>，裝著 pawn），同樣經這裡生成，照空投艙的規則收起：
    /// 未攔截在原落點重新降下，攔截時由核心處理（乘員死亡、屍體以殘骸空投落下）。只裝物資的空投包沒有陣營，不攔。
    /// </para>
    /// </summary>
    [HarmonyPatch(typeof(GenSpawn), nameof(GenSpawn.Spawn),
        new[] { typeof(Thing), typeof(IntVec3), typeof(Map), typeof(Rot4), typeof(WipeMode), typeof(bool), typeof(bool) })]
    [HarmonyPatchCategory(VFCompatBootstrap.PatchCategory)]
    public static class Patch_VehicleSkyfallerSpawn
    {
        /// <summary>
        /// 放行時（<see cref="AirDefenseTarget.Resolve"/> 經 ThingOwner.TryDrop）原版用預設方向（北）生成；
        /// 載具降落的方向決定占地與落地朝向，改用收起前的方向（DeSpawn 後保留在 Rotation，存檔也有）。
        /// </summary>
        [HarmonyPrefix]
        public static void Prefix(Thing newThing, ref Rot4 rot)
        {
            if (AirDefenseTarget.Releasing && newThing is VehicleSkyfaller_Arriving && !newThing.Spawned && newThing.Rotation.IsValid)
            {
                rot = newThing.Rotation;
            }
        }

        [HarmonyPostfix]
        public static void Postfix(Thing __result, Map map, bool respawningAfterLoad)
        {
            if (respawningAfterLoad || AirDefenseTarget.Releasing || __result == null || !__result.Spawned) { return; }
            if (__result is AirdropSkyfaller drop)
            {
                TryCaptureAirdrop(drop, map);
                return;
            }
            if (!(__result is VehicleSkyfaller_Arriving sf) || sf is VehicleSkyfaller_Crashing) { return; }
            TryCapture(sf, map);
        }

        /// <summary>傘兵（裝著有陣營 pawn 的 <see cref="AirdropSkyfaller"/>）；收起成功時回傳 true。</summary>
        public static bool TryCaptureAirdrop(AirdropSkyfaller drop, Map map)
        {
            Faction faction = drop.innerContainer.Select(AirDefenseDetectionUtility.GetDropFaction).FirstOrDefault(f => f != null);
            return Capture(drop, faction, map);
        }

        /// <summary>收起成功（已交給地圖層防空）時回傳 true。</summary>
        public static bool TryCapture(VehicleSkyfaller_Arriving sf, Map map)
        {
            return Capture(sf, sf.vehicle?.Faction, map);
        }

        private static bool Capture(Thing faller, Faction faction, Map map)
        {
            MapComponent_AirDefense comp = map?.GetComponent<MapComponent_AirDefense>();
            if (faction == null || comp == null) { return false; }
            Faction defender = comp.ResolveDefender(faction);
            if (defender == null || comp.ComputeWarningWindow(faller, 1, defender) < 0) { return false; }

            IntVec3 pos = faller.Position;
            faller.DeSpawn();
            comp.RegisterIncoming(faller, pos, defender);
            return true;
        }
    }
}
