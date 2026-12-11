using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 站點地圖上沒有選取任何東西時，在畫面下方顯示上空無人機的攻擊指令，不必回世界地圖重新選取無人機。沒有存檔狀態。
    /// </summary>
    [FFF_Feature(FFF_AerospaceFeatures.Aerocraft)]
    public class MapComponent_SiteAircraft : MapComponent
    {
        /// <summary>指令列的左緣：讓開左下角的游標資訊。</summary>
        private const float GizmoStartX = 300f;

        private static readonly List<WorldObject_Aerocraft> overhead = new List<WorldObject_Aerocraft>();
        private static readonly List<Gizmo> gizmos = new List<Gizmo>();

        public MapComponent_SiteAircraft(Map map) : base(map) { }

        public override void MapComponentOnGUI()
        {
            if (Event.current.type == EventType.Layout || map.IsPlayerHome) { return; }
            if (Find.UIRoot.screenshotMode.FiltersCurrentEvent) { return; }
            if (Find.Selector.NumSelected > 0 || Find.MainTabsRoot.OpenTab != null || Find.Targeter.IsTargeting || Find.DesignatorManager.SelectedDesignator != null) { return; }
            overhead.Clear();
            List<WorldObject> all = Find.WorldObjects.AllWorldObjects;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i] is WorldObject_Aerocraft a && a.Airborne && a.Faction == Faction.OfPlayer && a.SiteMap == map) { overhead.Add(a); }
            }
            if (overhead.Count == 0) { return; }
            gizmos.Clear();
            foreach (WorldObject_Aerocraft a in overhead)
            {
                foreach (Gizmo g in a.SiteMapGizmos())
                {
                    if (g is Command c)
                    {
                        // 每架各自一組指令，不合併。
                        c.groupable = false;
                        if (overhead.Count > 1) { c.defaultLabel = a.Label + "\n" + c.defaultLabel; }
                    }
                    gizmos.Add(g);
                }
            }
            GizmoGridDrawer.DrawGizmoGrid(gizmos, GizmoStartX, out Gizmo hovered);
            hovered?.GizmoUpdateOnMouseover();
        }
    }
}
