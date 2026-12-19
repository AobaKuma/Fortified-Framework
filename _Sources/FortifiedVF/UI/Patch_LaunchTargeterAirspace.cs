using System.Collections.Generic;
using Fortified;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Vehicles;
using Vehicles.World;
using Verse;

namespace FortifiedVF
{
    /// <summary>
    /// VF 起飛規劃（<see cref="LaunchTargeter"/>）：計畫航線（出發點 → 已選的節點 → 游標）穿越防空封鎖圈時，
    /// 在游標下方顯示警告（比照轉移船的航線檢查）。只警告、不阻止起飛：飛行中會被封鎖據點接戰。
    /// 航線不變時沿用上次的結果，不每一幀重算。
    /// </summary>
    [HarmonyPatch(typeof(LaunchTargeter), nameof(LaunchTargeter.TargeterOnGUI))]
    [HarmonyPatchCategory(VFCompatBootstrap.PatchCategory)]
    public static class Patch_LaunchTargeterAirspace
    {
        private static readonly List<PlanetTile> route = new List<PlanetTile>();
        private static readonly List<PlanetTile> cachedRoute = new List<PlanetTile>();
        private static int cachedZoneCount = -1;
        private static string cachedWarning;
        private static int cachedFrame = -1;

        /// <summary>封鎖圈可能在規劃中變動（據點警戒、彈藥），隔一段時間就重算。</summary>
        private const int RecheckFrames = 60;

        [HarmonyPostfix]
        public static void Postfix(LaunchTargeter __instance)
        {
            if (!__instance.IsTargeting || Mouse.IsInputBlockedNow || Event.current.type != EventType.Repaint) { return; }
            int zoneCount = AirspaceRestrictionUtility.ActiveZones.Count;
            if (zoneCount == 0) { return; }

            route.Clear();
            route.Add(VFReflection.TargeterOrigin(__instance));
            foreach (FlightNode node in LaunchTargeter.FlightPath) { route.Add(node.Tile); }
            PlanetTile mouse = GenWorld.MouseTile();
            if (mouse.Valid) { route.Add(mouse); }

            string warning = Warning(zoneCount);
            if (warning.NullOrEmpty()) { return; }

            using TextBlock font = new TextBlock(GameFont.Small);
            Vector2 mousePos = Event.current.mousePosition;
            Vector2 size = Text.CalcSize(warning);
            float width = Mathf.Min(size.x, 420f);
            float height = Text.CalcHeight(warning, width);
            Rect rect = new Rect(mousePos.x, mousePos.y + 72f, width, height);
            GUI.DrawTexture(rect.ExpandedBy(4f, 2f), TexUI.GrayTextBG);
            using (new TextBlock(ColorLibrary.RedReadable))
            {
                Widgets.Label(rect, warning);
            }
        }

        private static string Warning(int zoneCount)
        {
            if (zoneCount == cachedZoneCount && Time.frameCount - cachedFrame < RecheckFrames && SameRoute()) { return cachedWarning; }
            cachedFrame = Time.frameCount;
            cachedRoute.Clear();
            cachedRoute.AddRange(route);
            cachedZoneCount = zoneCount;
            cachedWarning = null;
            for (int i = 1; i < route.Count; i++)
            {
                AirspaceRestriction restriction = AirspaceRestrictionUtility.CheckRoute(Faction.OfPlayer, route[i - 1], route[i],
                    zone => NeutralOverflight.Exempt(Faction.OfPlayer, zone.faction));
                if (restriction.Restricted)
                {
                    cachedWarning = "FFF.VF.LaunchAirspaceWarning".Translate(restriction.Reason);
                    break;
                }
            }
            return cachedWarning;
        }

        private static bool SameRoute()
        {
            if (cachedRoute.Count != route.Count) { return false; }
            for (int i = 0; i < route.Count; i++)
            {
                if (cachedRoute[i] != route[i]) { return false; }
            }
            return true;
        }
    }
}
