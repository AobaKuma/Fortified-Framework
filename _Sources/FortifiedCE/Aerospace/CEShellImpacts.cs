using System.Collections.Generic;
using System.Runtime.CompilerServices;
using CombatExtended;
using Fortified;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace FortifiedCE
{
    /// <summary>來襲 CE 砲彈的預計落點，供末端落點標記使用（唯讀，每幀呼叫）。</summary>
    internal static class CEShellImpacts
    {
        /// <summary>從地圖外飛來的砲彈由高空進場（CE 預設 200）；同地圖的迫擊砲從砲口高度發射，不算來襲標記。</summary>
        private const float OffMapShotHeight = 100f;

        public static void Collect(Map map, List<ShellImpact> into)
        {
            CollectOnMap(map, into);
            CollectOnWorld(map, into);
        }

        private static void CollectOnMap(Map map, List<ShellImpact> into)
        {
            List<Thing> projectiles = map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile);
            for (int i = 0; i < projectiles.Count; i++)
            {
                // globalTargetInfo 有效 = 正要離開這張地圖的砲彈。
                if (!(projectiles[i] is ProjectileCE shell) || shell.landed || shell.globalTargetInfo.IsValid || !FromOffMap(shell, map)) { continue; }
                into.Add(new ShellImpact
                {
                    cell = new IntVec3(Mathf.FloorToInt(shell.Destination.x), 0, Mathf.FloorToInt(shell.Destination.y)),
                    attacker = shell.LauncherFaction,
                    ticksToImpact = shell.ticksToImpact,
                });
            }
        }

        private static bool FromOffMap(ProjectileCE shell, Map map)
        {
            if (!(shell.def.projectile is ProjectilePropertiesCE props) || props.isInstant || !props.flyOverhead) { return false; }
            if (shell.shotHeight >= OffMapShotHeight) { return true; }
            // arrivedAtSameProps 的砲彈沿用砲口高度進場，改看發射者在不在這張地圖上。
            return shell.launcher != null && !shell.launcher.Destroyed && shell.launcher.MapHeld != map;
        }

        /// <summary>還在世界上飛的 CE 砲彈：玩家已偵測到的，或玩家自己打的。</summary>
        private static void CollectOnWorld(Map map, List<ShellImpact> into)
        {
            WorldComponent_AirDefenseNetwork network = WorldComponent_AirDefenseNetwork.Current;
            if (network == null) { return; }
            List<WorldObject> objects = Find.WorldObjects.AllWorldObjects;
            for (int i = 0; i < objects.Count; i++)
            {
                if (!(objects[i] is TravelingShell shell) || shell.DestinationTile != map.Tile || !CETravelingShellTrack.Trackable(shell)) { continue; }
                IntVec3 cell = shell.globalTarget.Cell;
                if (!cell.IsValid || !cell.InBounds(map)) { continue; }
                IAirDefenseTrack track = network.TrackOf(shell);
                if (track == null) { continue; }
                bool own = shell.Faction != null && shell.Faction.IsPlayer;
                if (!own && track.State.detectedByFaction != Faction.OfPlayer) { continue; }
                into.Add(new ShellImpact
                {
                    cell = cell,
                    attacker = shell.Faction,
                    ticksToImpact = track.TicksToArrival + MapFlightTicks(shell, cell, map),
                });
            }
        }

        /// <summary>進入地圖後還要飛多久。進場點的算法同 TravelingShell.TryShell。</summary>
        private static int MapFlightTicks(TravelingShell shell, IntVec3 cell, Map map)
        {
            var props = (ProjectilePropertiesCE)shell.shellDef.projectile;
            Vector3 toSource = (Find.WorldGrid.GetTileCenter(shell.StartTile) - Find.WorldGrid.GetTileCenter(shell.DestinationTile)).normalized;
            Vector3 size = map.Size.ToVector3();
            size.y = Mathf.Max(size.x, size.z);
            Ray ray = new Ray(cell.ToVector3(), -toSource);
            new Bounds((size / 2f).Yto0(), size).IntersectRay(ray, out float distance);
            Vector3 source = ray.GetPoint(distance * 0.75f).ToIntVec3().ToVector3().WithY(shell.arrivedShotHeight);

            // CanReachPos 不寫日誌；ShotAngle 在射程不足時每次都會警告，不能每幀呼叫。
            float speed = Mathf.Max(shell.arrivedShotSpeed, props.speed);
            return props.TrajectoryWorker.CanReachPos(props, speed, source, cell.ToVector3Shifted(), out int ticks) ? Mathf.Max(0, ticks) : 0;
        }
    }

    /// <summary>
    /// 據點還擊的 CE 砲彈只有目標世界格，落點要到抵達那一刻才抽。這裡在飛行中就用 CE 自己的方法抽好並寫回砲彈，
    /// 預警期間才有落點可標；抵達時 CE 看到有效的格子就直接用它。在 tick 裡做，亂數與存檔都一致。
    /// </summary>
    [HarmonyPatch(typeof(TravelingThing), nameof(TravelingThing.TickInterval))]
    public static class Patch_TravelingShell_ResolveImpactCell
    {
        /// <summary>每發只試一次：找不到可用格時 CE 的搜尋很慢，不能每 tick 重試（留給抵達時處理）。</summary>
        private static readonly ConditionalWeakTable<TravelingShell, object> tried = new ConditionalWeakTable<TravelingShell, object>();

        public static void Prefix(TravelingThing __instance)
        {
            if (!(__instance is TravelingShell shell) || shell.globalTarget.Cell.IsValid) { return; }
            if (tried.TryGetValue(shell, out _) || !CETravelingShellTrack.Trackable(shell)) { return; }
            Map map = Current.Game.FindMap(shell.DestinationTile);
            if (map == null) { return; }
            tried.Add(shell, shell);
            IntVec3 cell = ShellingUtility.FindRandomImpactCell(map, shell.shellDef);
            if (cell.IsValid && cell.InBounds(map)) { shell.globalTarget = new GlobalTargetInfo(cell, map); }
        }
    }
}
