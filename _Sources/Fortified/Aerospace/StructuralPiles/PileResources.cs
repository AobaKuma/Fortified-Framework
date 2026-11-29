using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 結構樁相關的圖示、疊加層材質與顏色。
    /// </summary>
    [StaticConstructorOnStartup]
    public static class PileResources
    {
        public static readonly Texture2D BuildBeamIcon = Icon("BuildBeam");

        public static readonly Texture2D DismantleBeamIcon = Icon("DismantleBeam");

        public static readonly Texture2D CancelBeamIcon = Icon("CancelBeam");

        public static readonly Texture2D LinkSelectedIcon = Icon("LinkSelectedPiles");

        public static readonly Texture2D SelectNetworkIcon = Icon("SelectNetwork");

        public static readonly Texture2D PlanTransferIcon = Icon("PlanTransfer");

        public static readonly Texture2D AbortTransferIcon = Icon("AbortTransfer");

        public static readonly Texture2D LaunchTransferIcon = Icon("LaunchTransfer");

        public static readonly Texture2D ShowFootprintIcon = Icon("ShowFootprint");

        public static readonly Texture2D PlanImpactIcon = Icon("PlanImpact");

        public static readonly Color FootprintColor = new Color(0.55f, 0.85f, 1f);

        public static readonly Color ExhaustZoneColor = new Color(1f, 0.6f, 0.15f);

        public static readonly Color CoverageGhostColor = new Color(0.55f, 0.85f, 1f);

        public static readonly Color LinkRangeColor = new Color(1f, 1f, 1f, 0.35f);

        public static readonly Color ContestedColor = ColorLibrary.Orange;

        public static readonly Color TornApartColor = Color.red;

        public static readonly Color UnlinkedPileColor = Color.yellow;

        /// <summary>已完工連結（選取時在地面上層顯示，讓有地板處也看得到）。</summary>
        public static readonly Material LinkLineMat = MaterialPool.MatFrom(GenDraw.LineTexPath, ShaderDatabase.Transparent, new Color(1f, 1f, 1f, 0.85f));

        /// <summary>選取目標時，範圍內可連結的候選樁。</summary>
        public static readonly Material CandidateLineMat = MaterialPool.MatFrom(GenDraw.LineTexPath, ShaderDatabase.Transparent, new Color(1f, 1f, 1f, 0.25f));

        public static readonly Material ValidTargetLineMat = MaterialPool.MatFrom(GenDraw.LineTexPath, ShaderDatabase.Transparent, new Color(0.3f, 1f, 0.3f, 0.9f));

        public static readonly Material InvalidTargetLineMat = MaterialPool.MatFrom(GenDraw.LineTexPath, ShaderDatabase.Transparent, new Color(1f, 0.25f, 0.25f, 0.9f));

        /// <summary>待施工鋼樑（藍圖色）。</summary>
        public static readonly Material PendingBuildLineMat = MaterialPool.MatFrom(GenDraw.LineTexPath, ShaderDatabase.Transparent, new Color(0.45f, 0.72f, 1f, 0.55f));

        /// <summary>施工進度。</summary>
        public static readonly Material BuildProgressLineMat = MaterialPool.MatFrom(GenDraw.LineTexPath, ShaderDatabase.Transparent, new Color(0.8f, 0.92f, 1f, 0.9f));

        /// <summary>待拆除鋼樑。</summary>
        public static readonly Material PendingDismantleLineMat = MaterialPool.MatFrom(GenDraw.LineTexPath, ShaderDatabase.Transparent, new Color(1f, 0.55f, 0.2f, 0.6f));

        public static float OverlayAltitude => AltitudeLayer.MetaOverlays.AltitudeFor();

        /// <summary>
        /// 圖示放在 1.7/Odyssey（只在 Odyssey 啟用時載入）；未啟用時改用 BadTex，避免啟動時報找不到貼圖。
        /// </summary>
        private static Texture2D Icon(string name)
        {
            return ModsConfig.OdysseyActive ? ContentFinder<Texture2D>.Get("UI/Fortified/Transfer/" + name) : BaseContent.BadTex;
        }
    }
}
