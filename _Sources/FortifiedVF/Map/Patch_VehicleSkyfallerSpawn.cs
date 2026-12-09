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
            if (respawningAfterLoad || AirDefenseTarget.Releasing) { return; }
            if (!(__result is VehicleSkyfaller_Arriving sf) || sf is VehicleSkyfaller_Crashing || !sf.Spawned) { return; }
            TryCapture(sf, map);
        }

        /// <summary>收起成功（已交給地圖層防空）時回傳 true。</summary>
        public static bool TryCapture(VehicleSkyfaller_Arriving sf, Map map)
        {
            Faction faction = sf.vehicle?.Faction;
            MapComponent_AirDefense comp = map?.GetComponent<MapComponent_AirDefense>();
            if (faction == null || comp == null) { return false; }
            Faction defender = comp.ResolveDefender(faction);
            if (defender == null || comp.ComputeWarningWindow(sf, 1, defender) < 0) { return false; }

            IntVec3 pos = sf.Position;
            sf.DeSpawn();
            comp.RegisterIncoming(sf, pos, defender);
            return true;
        }
    }
}
