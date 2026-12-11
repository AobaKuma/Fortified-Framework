using System.Collections.Generic;
using System.Linq;
using System.Text;
using LudeonTK;
using RimWorld.Planet;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 獨占保管者：同一時間只能有一個保管者持有某個物件（例：機庫裡的無人機、世界上正在飛的無人機、發射架上的彈）。
    /// 物件在保管者之間的移動一律走 <see cref="ExclusiveCustody.Transfer"/>，不能先放進新保管者再留一份在舊的。
    /// </summary>
    public interface IExclusiveHolder : IThingHolder
    {
        /// <summary>在開發清單上顯示的名稱。</summary>
        string CustodyLabel { get; }
    }

    /// <summary>
    /// 物件在保管者之間的唯一搬移入口。順序固定為：先建好新保管者 → 搬過去 → 成功後才由呼叫者銷毀舊保管者。
    /// 搬移失敗時物件留在原處並記錄錯誤，不會消失也不會複製。
    /// </summary>
    public static class ExclusiveCustody
    {
        /// <summary>
        /// 把 <paramref name="thing"/> 從目前位置（地圖上或任一 <see cref="ThingOwner"/>）移到 <paramref name="to"/>。
        /// 地圖上的物件以 <see cref="DestroyMode.WillReplace"/> 移出（不掉落、不觸發銷毀效果）。
        /// 回傳 false 時物件沒有移動，<paramref name="failReason"/> 說明原因。
        /// </summary>
        public static bool Transfer(Thing thing, IThingHolder to, out string failReason)
        {
            failReason = null;
            if (thing == null || thing.Destroyed) { failReason = "thing is null or destroyed"; return false; }
            ThingOwner dest = to?.GetDirectlyHeldThings();
            if (dest == null) { failReason = "destination has no container"; return false; }
            if (thing.holdingOwner == dest) { return true; }
            if (!dest.CanAcceptAnyOf(thing, false)) { failReason = "destination cannot accept " + thing.LabelShort; return false; }

            // 記下原位置，加入失敗時放回。
            bool wasSpawned = thing.Spawned;
            Map map = thing.Map;
            IntVec3 pos = thing.Position;
            Rot4 rot = thing.Rotation;
            ThingOwner previous = thing.holdingOwner;

            if (wasSpawned) { thing.DeSpawn(DestroyMode.WillReplace); }
            else if (previous != null) { previous.Remove(thing); }

            if (dest.TryAdd(thing, false)) { return true; }

            failReason = "destination refused " + thing.LabelShort;
            bool restored = wasSpawned
                ? GenSpawn.Spawn(thing, pos, map, rot, WipeMode.FullRefund) != null
                : previous == null || previous.TryAdd(thing, false);
            Log.Error($"[Fortified] custody transfer of {thing} to {to} failed ({failReason}); restored={restored}");
            return false;
        }

        /// <summary>
        /// 把保管中的 <paramref name="thing"/> 放到地圖上（落地、回收）。生成失敗時物件放回原容器。
        /// </summary>
        public static bool Release(Thing thing, Map map, IntVec3 cell, Rot4 rot, out string failReason)
        {
            failReason = null;
            if (thing == null || thing.Destroyed) { failReason = "thing is null or destroyed"; return false; }
            if (map == null || !cell.InBounds(map)) { failReason = "invalid map cell"; return false; }
            if (thing.Spawned) { failReason = "thing is already spawned"; return false; }
            ThingOwner previous = thing.holdingOwner;
            previous?.Remove(thing);
            Thing spawned = null;
            try { spawned = GenSpawn.Spawn(thing, cell, map, rot, WipeMode.VanishOrMoveAside); }
            catch (System.Exception e) { failReason = e.Message; }
            if (spawned != null && thing.Spawned) { return true; }
            failReason ??= "spawn failed";
            bool restored = previous == null || thing.Spawned || previous.TryAdd(thing, false);
            Log.Error($"[Fortified] custody release of {thing} to {map} {cell} failed ({failReason}); restored={restored}");
            return false;
        }

        // ── 開發工具 ─────────────────────────────────────────────────────────

        /// <summary>世界與所有地圖上的獨占保管者（世界物件、地圖元件、地圖物件與其元件）。</summary>
        public static IEnumerable<IExclusiveHolder> AllHolders()
        {
            if (Find.World != null)
            {
                foreach (WorldObject o in Find.WorldObjects.AllWorldObjects)
                {
                    if (o is IExclusiveHolder h) { yield return h; }
                }
            }
            if (Find.Maps == null) { yield break; }
            foreach (Map map in Find.Maps)
            {
                List<MapComponent> mapComps = map.components;
                for (int i = 0; i < mapComps.Count; i++)
                {
                    if (mapComps[i] is IExclusiveHolder hm) { yield return hm; }
                }
                foreach (Thing t in map.listerThings.AllThings)
                {
                    if (t is IExclusiveHolder h) { yield return h; }
                    if (t is ThingWithComps twc)
                    {
                        List<ThingComp> comps = twc.AllComps;
                        for (int i = 0; i < comps.Count; i++)
                        {
                            if (comps[i] is IExclusiveHolder hc) { yield return hc; }
                        }
                    }
                }
            }
        }

        /// <summary>檢查一致性：同一物件被多個保管者持有（重複），或保管者容器裡的物件指回別的容器、已銷毀（孤兒）。</summary>
        public static List<string> Problems(out int holders, out int held)
        {
            List<string> problems = new List<string>();
            Dictionary<Thing, IExclusiveHolder> owner = new Dictionary<Thing, IExclusiveHolder>();
            holders = 0;
            held = 0;
            foreach (IExclusiveHolder h in AllHolders())
            {
                holders++;
                ThingOwner container = h.GetDirectlyHeldThings();
                if (container == null) { continue; }
                for (int i = 0; i < container.Count; i++)
                {
                    Thing t = container[i];
                    held++;
                    if (t == null || t.Destroyed) { problems.Add($"orphan: destroyed thing in {h.CustodyLabel}"); continue; }
                    if (t.holdingOwner != container) { problems.Add($"orphan: {t} in {h.CustodyLabel} points to another container"); }
                    if (t.Spawned) { problems.Add($"duplicate: {t} in {h.CustodyLabel} is also spawned on {t.Map}"); }
                    if (owner.TryGetValue(t, out IExclusiveHolder other)) { problems.Add($"duplicate: {t} held by {other.CustodyLabel} and {h.CustodyLabel}"); }
                    else { owner[t] = h; }
                }
            }
            return problems;
        }

        [DebugAction("FFF Custody", "List custody holders", allowedGameStates = AllowedGameStates.Playing)]
        private static void ListHolders()
        {
            List<string> problems = Problems(out int holders, out int held);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine($"[Fortified] custody: {holders} holders, {held} held things, {problems.Count} problems");
            foreach (IExclusiveHolder h in AllHolders())
            {
                ThingOwner container = h.GetDirectlyHeldThings();
                string contents = container == null || container.Count == 0 ? "(empty)" : string.Join(", ", container.Select(t => t?.ToString() ?? "null"));
                sb.AppendLine($"  {h.CustodyLabel}: {contents}");
            }
            foreach (string p in problems) { sb.AppendLine("  <color=red>" + p + "</color>"); }
            if (problems.Count > 0) { Log.Error(sb.ToString().TrimEnd()); }
            else { Log.Message(sb.ToString().TrimEnd()); }
        }
    }
}
