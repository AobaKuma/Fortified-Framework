using System.Collections.Generic;
using HarmonyLib;
using RimWorld.Planet;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 世界上所有實作 <see cref="IAirTrack"/> 的世界物件，依加入世界的順序（與 <see cref="WorldObjectsHolder.AllWorldObjects"/> 中的相對順序相同）。
    /// 網路列舉航跡時走這份清單，不必每次走過全部世界物件（據點常有數百個）。
    /// 由 <see cref="WorldObjectsHolder"/> 的快取維護：<c>AddToCache</c>／<c>RemoveFromCache</c> 加減、<c>Recache</c>（讀檔）先清空。
    /// 清單屬於某一個 <see cref="WorldObjectsHolder"/>；換了世界（新遊戲、讀檔）時視為失效，<see cref="TryGet"/> 回傳 false，呼叫者改走全部世界物件。
    /// </summary>
    public static class AirTrackRegistry
    {
        private static readonly List<WorldObject> tracks = new List<WorldObject>();
        private static readonly HashSet<WorldObject> members = new HashSet<WorldObject>();
        private static WorldObjectsHolder owner;

        /// <summary>目前世界的航跡物件清單（含已銷毀但尚未移除者，呼叫者自行略過）。清單無效時回傳 false。</summary>
        public static bool TryGet(out List<WorldObject> list)
        {
            WorldObjectsHolder current = Find.World?.worldObjects;
            if (current != null && current == owner)
            {
                list = tracks;
                return true;
            }
            list = null;
            return false;
        }

        internal static void Reset(WorldObjectsHolder holder)
        {
            tracks.Clear();
            members.Clear();
            owner = holder;
        }

        internal static void Added(WorldObjectsHolder holder, WorldObject o)
        {
            // 任何世界物件加入都綁定到這個世界（新遊戲第一個物件通常是據點，不是航跡）。
            if (holder != owner) { Reset(holder); }
            if (o is IAirTrack && members.Add(o)) { tracks.Add(o); }
        }

        internal static void Removed(WorldObjectsHolder holder, WorldObject o)
        {
            if (holder != owner || !(o is IAirTrack)) { return; }
            if (members.Remove(o)) { tracks.Remove(o); }
        }

        /// <summary>開發模式自我檢查：登記表與全部世界物件逐一比對，回傳不一致的描述；一致時回傳 null。</summary>
        public static string Verify()
        {
            WorldObjectsHolder holder = Find.World?.worldObjects;
            if (holder == null) { return null; }
            if (holder != owner) { return "registry not bound to the current world"; }
            int expected = 0;
            List<WorldObject> all = holder.AllWorldObjects;
            for (int i = 0; i < all.Count; i++)
            {
                if (!(all[i] is IAirTrack)) { continue; }
                expected++;
                if (!members.Contains(all[i])) { return $"missing {all[i]} (#{all[i].ID})"; }
            }
            return expected == tracks.Count ? null : $"registry has {tracks.Count} entries, world has {expected} tracks";
        }
    }

    [HarmonyPatch(typeof(WorldObjectsHolder), "AddToCache")]
    [HarmonyPatchCategory(FFF_AerospaceFeatures.MissilePatches)]
    public static class Patch_AirTrackRegistry_Add
    {
        public static void Postfix(WorldObjectsHolder __instance, WorldObject o) => AirTrackRegistry.Added(__instance, o);
    }

    [HarmonyPatch(typeof(WorldObjectsHolder), "RemoveFromCache")]
    [HarmonyPatchCategory(FFF_AerospaceFeatures.MissilePatches)]
    public static class Patch_AirTrackRegistry_Remove
    {
        public static void Postfix(WorldObjectsHolder __instance, WorldObject o) => AirTrackRegistry.Removed(__instance, o);
    }

    [HarmonyPatch(typeof(WorldObjectsHolder), "Recache")]
    [HarmonyPatchCategory(FFF_AerospaceFeatures.MissilePatches)]
    public static class Patch_AirTrackRegistry_Recache
    {
        public static void Prefix(WorldObjectsHolder __instance) => AirTrackRegistry.Reset(__instance);
    }
}
