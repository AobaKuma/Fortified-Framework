using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    public class CompProperties_MissileBodyRenderer : CompProperties
    {
        /// <summary>
        /// 繪製尺寸（格，x = 寬、y = 長）。彈體貼圖多為正方形，兩軸給同值可避免變形。
        /// </summary>
        public Vector2 drawSize = new Vector2(2.2f, 2.2f);

        /// <summary>相對建築中心的繪製偏移（單位：格）。</summary>
        public Vector3 drawOffset = Vector3.zero;

        /// <summary>額外高度偏移（用於微調疊繪層級）。</summary>
        public float altitudeOffset = 0f;

        /// <summary>額外旋轉角度（度，繞 Y 軸）。垂直發射架不旋轉，預設 0。</summary>
        public float rotation = 0f;

        /// <summary>
        /// 選配：平台的上層結構（例如塔式發射架的桁架），畫在建築本體之上、彈體之下，未裝彈時也會畫，
        /// 所以裝填完成的彈體一定看得見。drawOffset 以格為單位、相對建築中心；y 分量不使用。
        /// </summary>
        public GraphicData overlay;

        /// <summary>
        /// 升空彈從架上彈體的繪製位置（<see cref="drawOffset"/>）起飛，而不是從建築中心。
        /// 有出井段（<see cref="MissileFlightExtension.emergeTicks"/>）的彈體不適用。
        /// </summary>
        public bool launchFromRenderedBody;

        /// <summary>升空後這段時間不畫新裝好的彈體（上帝模式會即時重裝，畫面上會像是沒有離架）。</summary>
        public int postLaunchHideTicks;

        public CompProperties_MissileBodyRenderer()
        {
            compClass = typeof(CompMissileBodyRenderer);
        }
    }

    public class CompMissileBodyRenderer : ThingComp
    {
        public CompProperties_MissileBodyRenderer Props => (CompProperties_MissileBodyRenderer)props;

        /// <summary>目前是否應顯示彈體：已裝配完成，且彈體有可用的貼圖。</summary>
        private bool TryGetBodyGraphic(out Graphic graphic)
        {
            graphic = null;

            // 已下令但還在發射排程等時段：彈藥雖已扣除，彈體仍在架上。
            MissileBodyDef queued = MapComponent_MissileLaunchQueue.PendingDepartureBody(parent);
            if (queued != null)
            {
                graphic = queued.incomingSkyfaller?.graphic;
                return graphic != null;
            }
            if (Find.TickManager.TicksGame < hideUntilTick) { return false; }

            CompMissileLauncher_Ballistic launcher = parent?.TryGetComp<CompMissileLauncher_Ballistic>();
            if (launcher == null || !launcher.IsLoaded) { return false; }

            MissileBodyDef body = parent.TryGetComp<CompMissileConfig>()?.config?.body;
            if (body == null) { return false; }

            graphic = body.incomingSkyfaller?.graphic;
            return graphic != null;
        }

        /// <summary>純視覺，不存檔。</summary>
        private int hideUntilTick = -1;

        /// <summary>升空彈已生成（由發射排程呼叫）。</summary>
        public void Notify_LaunchSpawned() => hideUntilTick = Find.TickManager.TicksGame + Props.postLaunchHideTicks;

        /// <summary><paramref name="launchDef"/> 從架上起飛時相對建築中心的偏移。</summary>
        public bool TryGetLaunchOffset(ThingDef launchDef, out Vector3 offset)
        {
            offset = Vector3.zero;
            if (!Props.launchFromRenderedBody) { return false; }
            MissileFlightExtension flight = launchDef?.GetModExtension<MissileFlightExtension>();
            if (flight != null && flight.emergeTicks > 0) { return false; }
            offset = Props.drawOffset;
            offset.y = 0f;
            return true;
        }

        private Graphic overlayGraphic;

        private Graphic OverlayGraphic
        {
            get
            {
                if (overlayGraphic == null && Props.overlay != null)
                {
                    overlayGraphic = Props.overlay.GraphicColoredFor(parent);
                }
                return overlayGraphic;
            }
        }

        public override void Notify_DefsHotReloaded()
        {
            base.Notify_DefsHotReloaded();
            overlayGraphic = null;
        }

        public override void PostDraw()
        {
            base.PostDraw();

            float y = AltitudeLayer.BuildingOnTop.AltitudeFor() + Props.altitudeOffset;

            // 上層結構（桁架）先畫，彈體疊在它上面：裝填完成的彈體一定看得見。
            Graphic top = OverlayGraphic;
            if (top != null)
            {
                Vector3 offset = Props.overlay.drawOffset;
                Vector3 topPos = parent.DrawPos + new Vector3(offset.x, 0f, offset.z);
                topPos.y = y;
                Vector2 size = Props.overlay.drawSize;
                Matrix4x4 topMatrix = Matrix4x4.TRS(topPos, Quaternion.identity, new Vector3(size.x, 1f, size.y));
                Graphics.DrawMesh(MeshPool.GridPlane(Vector2.one), topMatrix, top.MatAt(Rot4.North, parent), 0);
            }

            if (TryGetBodyGraphic(out Graphic graphic))
            {
                // 貼圖一律以北向（彈頭朝上）繪製：垂直發射架不可旋轉，彈體也是立著朝上。
                Vector3 pos = parent.DrawPos + Props.drawOffset;
                pos.y = y + 0.01f;

                Vector3 scale = new Vector3(Props.drawSize.x, 1f, Props.drawSize.y);
                Quaternion quat = Quaternion.Euler(0f, Props.rotation, 0f);
                Matrix4x4 matrix = Matrix4x4.TRS(pos, quat, scale);

                Graphics.DrawMesh(
                    MeshPool.GridPlane(Vector2.one),
                    matrix,
                    graphic.MatAt(Rot4.North, parent),
                    0);
            }
        }
    }
}
