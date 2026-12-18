using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 把掛點上的飛彈與砲莢畫在機體上（掛點規格的 <see cref="AerocraftHardpointSpec.graphicData"/>／<see cref="AerocraftHardpointSpec.rackGraphicData"/>，
    /// 原版 <see cref="GraphicData"/>）。停放的建築型機體印進地圖網格（<see cref="Print"/>），起飛滑跑、降落動畫與發射軌上的機體每幀畫（<see cref="Draw"/>）。
    /// </summary>
    public static class AerocraftHardpointRenderer
    {
        /// <summary>drawOffset 的 y 為 0 時，掛載物比機體貼圖高這麼多（避免與機體同高互相蓋）。</summary>
        private const float LayerOffset = 0.004f;

        private struct Piece
        {
            public Vector3 pos;
            public float angle;
            public Vector2 size;
            public Material mat;
        }

        private static readonly List<Piece> pieces = new List<Piece>();

        /// <summary>
        /// 每幀畫。<paramref name="center"/>：機體貼圖中心（y 為機體的高度）；<paramref name="angle"/>：機頭方位（度，0 = 北）；
        /// <paramref name="drawnWidth"/>：這一幀機體貼圖的寬度（用來縮放座標與大小）。
        /// </summary>
        public static void Draw(CompAerocraft comp, Vector3 center, float angle, float drawnWidth, AerocraftDrawContext context, float alpha = 1f)
        {
            if (alpha <= 0.001f || !Collect(comp, center, angle, drawnWidth, context)) { return; }
            for (int i = 0; i < pieces.Count; i++)
            {
                Piece p = pieces[i];
                Material mat = alpha < 0.999f ? FadedMaterialPool.FadedVersionOf(p.mat, alpha) : p.mat;
                Matrix4x4 m = Matrix4x4.TRS(p.pos, Quaternion.AngleAxis(p.angle, Vector3.up), new Vector3(p.size.x, 1f, p.size.y));
                Graphics.DrawMesh(MeshPool.plane10, m, mat, 0);
            }
        }

        /// <summary>印進地圖網格（停放的建築型機體）。掛點內容變動時由 <see cref="AerocraftHardpoints.NotifyChanged"/> 重印。</summary>
        public static void Print(SectionLayer layer, CompAerocraft comp, Vector3 center, float angle, float drawnWidth)
        {
            if (!Collect(comp, center, angle, drawnWidth, AerocraftDrawContext.Parked)) { return; }
            for (int i = 0; i < pieces.Count; i++)
            {
                Piece p = pieces[i];
                Printer_Plane.PrintPlane(layer, p.pos, p.size, p.mat, p.angle);
            }
        }

        private static bool Collect(CompAerocraft comp, Vector3 center, float angle, float drawnWidth, AerocraftDrawContext context)
        {
            pieces.Clear();
            AerocraftExtension ext = comp?.Ext;
            List<AerocraftHardpoint> hardpoints = comp?.State.hardpoints;
            if (ext == null || hardpoints == null || hardpoints.Count == 0) { return false; }
            // graphicData 的座標對應展開後的機體（HardpointReferenceSize）；rackGraphicData 對應架上機體物品自己的貼圖。
            float flightFactor = drawnWidth > 0f ? drawnWidth / ext.HardpointReferenceSize(comp.parent.def) : 1f;
            float rackFactor = drawnWidth > 0f ? drawnWidth / Mathf.Max(0.01f, comp.parent.def.graphicData?.drawSize.x ?? 1f) : 1f;
            for (int i = 0; i < hardpoints.Count; i++)
            {
                AerocraftHardpoint h = hardpoints[i];
                AerocraftHardpointSpec spec = AerocraftHardpoints.SpecFor(ext, h.slot);
                GraphicData data = spec?.GraphicFor(context);
                if (data == null) { continue; }
                float factor = spec.UsesRackGraphic(context) ? rackFactor : flightFactor;
                Thing thing = null;
                Graphic g = data.texPath.NullOrEmpty() ? MountedGraphic(h, out thing) : data.Graphic;
                if (g == null) { continue; }
                Vector3 offset = OffsetAt(data, angle);
                Vector3 pos = center + new Vector3(offset.x * factor, 0f, offset.z * factor);
                pos.y = center.y + (offset.y != 0f ? offset.y : LayerOffset);
                pieces.Add(new Piece
                {
                    pos = pos,
                    angle = angle + g.DrawRotatedExtraAngleOffset,
                    size = MountedSize(data, g) * factor,
                    mat = g.MatAt(Rot4.North, thing),
                });
            }
            return pieces.Count > 0;
        }

        /// <summary>
        /// 掛載物畫多大：沒指定 texPath 時 drawSize 是倍率，乘上掛載物自己貼圖的 drawSize（1 = 與放在地上、架上時同大）；
        /// 指定 texPath 時 drawSize 就是那張貼圖的大小。
        /// </summary>
        private static Vector2 MountedSize(GraphicData data, Graphic g)
            => data.texPath.NullOrEmpty() ? Vector2.Scale(g.drawSize, data.drawSize) : data.drawSize;

        /// <summary>
        /// 機頭朝 <paramref name="angle"/> 時的位移：剛好朝東／南／西且寫了該方向的 drawOffsetEast/South/West 時直接用它（同原版建築），
        /// 否則把朝北的位移（drawOffsetNorth，沒有時 drawOffset）轉到機頭方向。y 不轉。
        /// </summary>
        private static Vector3 OffsetAt(GraphicData data, float angle)
        {
            float a = GenMath.PositiveMod(angle, 360f);
            Rot4 rot = Rot4.FromAngleFlat(a);
            if (Mathf.Abs(Mathf.DeltaAngle(a, rot.AsAngle)) < 0.01f && rot != Rot4.North && HasOverride(data, rot))
            {
                return data.DrawOffsetForRot(rot);
            }
            Vector3 north = data.DrawOffsetForRot(Rot4.North);
            Vector3 flat = Quaternion.AngleAxis(a, Vector3.up) * new Vector3(north.x, 0f, north.z);
            flat.y = north.y;
            return flat;
        }

        private static bool HasOverride(GraphicData data, Rot4 rot) => rot.AsInt switch
        {
            Rot4.EastInt => data.drawOffsetEast.HasValue,
            Rot4.SouthInt => data.drawOffsetSouth.HasValue,
            Rot4.WestInt => data.drawOffsetWest.HasValue,
            _ => data.drawOffsetNorth.HasValue,
        };

        /// <summary>掛載物自己的貼圖：飛彈物品的貼圖；砲莢先用 <see cref="AerocraftWeaponPodDef.mountedGraphicData"/>，其次砲莢物品。</summary>
        private static Graphic MountedGraphic(AerocraftHardpoint h, out Thing thing)
        {
            thing = null;
            if (h.store != null && !h.store.Destroyed)
            {
                thing = h.store;
                return h.store.def.graphicData != null ? h.store.Graphic : null;
            }
            if (h.pod == null) { return null; }
            if (h.pod.mountedGraphicData != null) { return h.pod.mountedGraphicData.Graphic; }
            if (h.podItem != null && h.podItem.def.graphicData != null) { thing = h.podItem; return h.podItem.Graphic; }
            return h.pod.itemDef?.graphicData?.Graphic;
        }
    }
}
