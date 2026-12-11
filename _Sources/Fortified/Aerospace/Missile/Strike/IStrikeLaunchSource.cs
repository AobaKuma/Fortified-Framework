using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 波次打擊的發射源（docs/固定翼UAV_出擊回收_實作計畫.md §5.12.2）：本圖的世界選靶發射架
    /// （<see cref="CompMissileLauncher_WorldTargeting"/>），或在空、在線的玩家飛行器（<see cref="CompAerocraft"/>）。
    /// 指揮台只經這個介面排程、驗證與發射；<see cref="StrikeSlot.launcher"/> 存的仍是平台／機體本身。
    /// </summary>
    public interface IStrikeLaunchSource
    {
        /// <summary>平台建築或機體（存進 <see cref="StrikeSlot.launcher"/>）。</summary>
        ThingWithComps Parent { get; }

        /// <summary>規劃視窗與戰果信上的發射者名稱。</summary>
        string Label { get; }

        /// <summary>射程與飛行時間的起點：發射架所在地圖，或飛行器當下所在格。</summary>
        PlanetTile OriginTile { get; }

        /// <summary>現在能發射（發射架：有電、有彈；飛行器：在空、在線）。</summary>
        bool Active { get; }

        /// <summary>可供打擊的彈（含被保留的）。</summary>
        IEnumerable<Thing> StrikeRounds { get; }

        bool OnCooldown(int now);

        int CooldownTicksRemaining(int now);

        /// <summary>同一波內同一發射源各枚的間隔。</summary>
        int SalvoIntervalTicks { get; }

        /// <summary>時間軸估算用：發射後多久才能再發。</summary>
        int CooldownTicksAfterLaunch { get; }

        bool OwnsRound(Thing round);

        MissileConfig BuildFiringConfig(Thing round);

        /// <summary>下令到升空彈生成的瞄準時間。</summary>
        int AimTicks { get; }

        /// <summary>升空到世界航跡出現的時間（飛行器為 0：彈直接從空中出發）。</summary>
        int DepartureTicksFor(MissileConfig config, PlanetTile target);

        /// <summary>這枚要佔本圖火控的打擊導引通道數（飛行器用自己的資料鏈，為 0）。</summary>
        int MapChannelCost(MissileConfig config);

        /// <summary>機載解算：不需要指揮台算彈道（人工版不計工作量，目標移動也不作廢）。</summary>
        bool OnboardSolution { get; }

        /// <summary>從 <see cref="OriginTile"/> 打得到 <paramref name="target"/>（射程、跨圖層導引）。</summary>
        bool CanEngage(MissileConfig config, PlanetTile target, out string reason);

        /// <summary>排入佇列的這一枚到時是否暫時不能發（留在本波等補射，不略過）。</summary>
        bool QueuedLaunchBlocked(int now, bool salvoContinuation);

        /// <summary>發射一枚已排入佇列的彈（導引通道已由指揮台預訂）。失敗回傳 null 與原因。</summary>
        WorldObject_OutgoingMissile TryLaunch(GlobalTargetInfo target, Thing round, bool salvoContinuation, out string reason);
    }

    public static class StrikeLaunchSources
    {
        /// <summary>平台或機體上的發射源元件；沒有時為 null。</summary>
        public static IStrikeLaunchSource For(ThingWithComps thing)
        {
            if (thing == null) { return null; }
            List<ThingComp> comps = thing.AllComps;
            for (int i = 0; i < comps.Count; i++)
            {
                if (comps[i] is IStrikeLaunchSource source) { return source; }
            }
            return null;
        }

        /// <summary>槽位的發射源（快取在槽位上，不存檔）。</summary>
        public static IStrikeLaunchSource For(StrikeSlot slot)
        {
            if (slot?.launcher == null) { return null; }
            if (slot.source == null || slot.source.Parent != slot.launcher) { slot.source = For(slot.launcher); }
            return slot.source;
        }

        /// <summary>
        /// 某地圖的指揮台可用的發射源：本圖該陣營的世界選靶發射架；本圖有在線的 UAV 控制站時，
        /// 再加上該陣營在空、在線、掛著打擊彈的飛行器。
        /// </summary>
        public static IEnumerable<IStrikeLaunchSource> OnMap(Map map, Faction faction)
        {
            MapComponent_StrikePlanner planner = map?.GetComponent<MapComponent_StrikePlanner>();
            if (planner == null) { yield break; }
            foreach (CompMissileLauncher_WorldTargeting launcher in planner.launchers
                .Where(l => l.parent.Faction == faction).OrderBy(l => l.parent.thingIDNumber))
            {
                yield return launcher;
            }
            if (!AerocraftLink.Applies(faction) || !AerocraftLink.OnlineStations(faction).Any(s => s.parent.Map == map)) { yield break; }
            var seen = new HashSet<CompAerocraft>();
            // 本圖指揮台的出擊編組（含草稿）：還停在地面的也列，起點是計畫的發射點
            foreach (StrikeSortie sortie in StrikeSorties.OnMap(map))
            {
                CompAerocraft comp = sortie.Comp;
                if (comp != null && seen.Add(comp)) { yield return comp; }
            }
            IReadOnlyList<WorldObject_Aerocraft> airborne = WorldComponent_Aerocraft.Current?.Airborne;
            if (airborne == null) { yield break; }
            foreach (WorldObject_Aerocraft craft in airborne.OrderBy(c => c.ID))
            {
                if (craft.Faction != faction || craft.LinkLost || craft.Comp == null || seen.Contains(craft.Comp)) { continue; }
                if (craft.Comp.StrikeRounds.Any()) { yield return craft.Comp; }
            }
        }
    }
}
