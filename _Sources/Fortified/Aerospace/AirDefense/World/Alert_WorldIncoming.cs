using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    [FFF_Feature(FFF_AerospaceFeatures.Missiles)]
    public class Alert_WorldIncoming : Alert
    {
        private int jumpIndex = -1;
        private static List<IAirDefenseTrack> Targets => WorldComponent_AirDefenseNetwork.Current?.PlayerIncoming.ToList()
            ?? new List<IAirDefenseTrack>();
        public override AlertReport GetReport() => Targets.Count > 0 ? AlertReport.Active : AlertReport.Inactive;
        public override string GetLabel()
        {
            var targets = Targets;
            if (targets.Count == 0) { return "FFF.BVR.World.IncomingAlert".Translate(); }
            var lines = new List<string>();
            // 依抵達時間排序：每一種的第一筆就是最早抵達的。
            var missiles = targets.Where(t => !t.IsShell).ToList();
            var shells = targets.Where(t => t.IsShell).ToList();
            if (missiles.Count > 0) { lines.Add("FFF.BVR.World.IncomingLabel".Translate(missiles.Count, missiles[0].TicksToArrival.ToStringTicksToPeriod())); }
            if (shells.Count > 0) { lines.Add("FFF.BVR.World.IncomingShellLabel".Translate(shells.Count, shells[0].TicksToArrival.ToStringTicksToPeriod())); }
            return string.Join("\n", lines);
        }
        public override TaggedString GetExplanation()
        {
            var targets = Targets;
            string text = string.Join("\n\n", targets.Select(Describe)) + "\n\n";
            // 砲彈不能攔截：只有砲彈時不提操作位。
            return targets.All(t => t.IsShell) ? text + "FFF.BVR.World.ShellClickHint".Translate()
                : text + CrewWarning + "FFF.BVR.World.ClickHint".Translate();
        }

        private static string Describe(IAirDefenseTrack t) => t.IsShell
            ? "FFF.BVR.World.ShellEntry".Translate(t.Self.LabelCap, WorldComponent_FactionAirDefenseAlert.TargetSite(t)?.LabelCap ?? "?",
                t.TicksToArrival.ToStringTicksToPeriod()).ToString()
            : t.Self.Label + "\n" + t.Self.GetInspectString();

        private static string CrewWarning
        {
            get
            {
                string crew = AirDefenseReadiness.VacantWarning(HomeMap);
                return crew == null ? string.Empty : crew + "\n\n";
            }
        }

        private static Map HomeMap => Find.CurrentMap != null && Find.CurrentMap.IsPlayerHome ? Find.CurrentMap : Find.AnyPlayerHomeMap;
        protected override void OnClick()
        {
            var targets = Targets;
            if (targets.Count == 0) return;
            // 先輪到空著的操作位，再輪到來襲導彈。
            List<CompMannable> vacant = HomeMap == null || targets.All(t => t.IsShell) ? new List<CompMannable>() : AirDefenseReadiness.For(HomeMap).VacantPosts;
            jumpIndex = GenMath.PositiveMod(jumpIndex + (Event.current.button == 1 ? -1 : 1), vacant.Count + targets.Count);
            if (jumpIndex < vacant.Count) { CameraJumper.TryJumpAndSelect(vacant[jumpIndex].parent); }
            else { CameraJumper.TryJump(new GlobalTargetInfo(targets[jumpIndex - vacant.Count].Self)); }
        }
    }

    /// <summary>Available on all map parents, including existing saves; no core XML patch required.</summary>
    [HarmonyLib.HarmonyPatch(typeof(MapParent), nameof(MapParent.GetGizmos))]
    [HarmonyLib.HarmonyPatchCategory(FFF_AerospaceFeatures.MissilePatches)]
    public static class Patch_MapParent_BVRCoverage
    {
        public static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result, MapParent __instance)
        {
            foreach (var gizmo in __result) yield return gizmo;
            if (__instance.Faction != Faction.OfPlayer || WorldComponent_AirDefenseNetwork.Current == null) yield break;
            var network = WorldComponent_AirDefenseNetwork.Current;
            yield return new Command_Toggle
            {
                defaultLabel = "FFF.BVR.World.ShowCoverage".Translate(),
                defaultDesc = "FFF.BVR.World.ShowCoverageDesc".Translate(),
                icon = ContentFinder<Texture2D>.Get("UI/Fortified/BVR/Coverage"),
                isActive = () => network.ShowAllCoverage,
                toggleAction = () => network.ShowAllCoverage = !network.ShowAllCoverage
            };
        }
    }
}
