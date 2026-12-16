using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Fortified
{
    /// <summary>
    /// 掛彈車拖行的外觀與速度。車身是方向貼圖（_north／_east／_south，西向鏡像東向；可附 CutoutComplex 遮罩），
    /// 拖桿與握把是單張貼圖，以「北 = 拉的人」繪製。
    /// 掛在 <see cref="MissileSizeClassDef.tow"/>（分級預設）或 <see cref="MissileTowExtension.tow"/>（個別物品）。
    /// </summary>
    public class MissileTowProps
    {
        /// <summary>掛彈車方向貼圖（Graphic_Multi，正方形畫布）。</summary>
        public string cartTexPath = "Things/MissileTow/vehicle";
        /// <summary>車身長度佔畫布邊長的比例（vehicle 491 / 512 px、vehicleSmall 363 / 512 px）；換貼圖時一併調整。</summary>
        public float cartTexLengthFraction = 0.96f;
        /// <summary>車身相對彈體的 z 位移（畫面上下，負值往下），以畫布邊長的比例計；不隨朝向旋轉，讓彈體看起來架在車上。</summary>
        public float cartOffsetZ = -0.05f;
        /// <summary>車架、拖桿與握把的塗色（車身只染遮罩的紅色區域，輪胎不染）。</summary>
        public Color color = new Color32(232, 120, 28, 255);
        /// <summary>固定車長（格），<see cref="cartLengthFactor"/> ≤ 0 時使用。車寬依貼圖比例。</summary>
        public float cartLength = 2f;
        /// <summary>車長 = 彈長（物品 drawSize.y × <see cref="missileScale"/>）× 此值；≤ 0 用 <see cref="cartLength"/>。</summary>
        public float cartLengthFactor = 0.6f;
        /// <summary>拖桿貼圖（直條，沿長度拉伸）。</summary>
        public string handleTexPath = "Things/MissileTow/vehicle_Handle";
        public float handleWidth = 0.37f;
        /// <summary>掛鉤到手的拖桿長度（格）。</summary>
        public float handleLength = 0.75f;
        /// <summary>握把貼圖（畫在手的位置）；空字串 = 不畫。</summary>
        public string gripTexPath = "Things/MissileTow/vehicle_Grip";
        public float gripSize = 0.45f;
        /// <summary>導彈貼圖相對原物品 drawSize 的縮放。</summary>
        public float missileScale = 1f;
        /// <summary>導彈沿車身的位移（格，正值往掛鉤方向）。</summary>
        public float missileOffset;
        /// <summary>車身（與彈體）朝向的離散方向數，預設八方向；≤ 0 為連續轉向。拖桿一律連續接到手上。</summary>
        public int directions = 8;
        /// <summary>拖車時的移動速度倍率。</summary>
        public float moveSpeedFactor = 0.6f;

        private Graphic cartGraphic;
        private Material handleMat, gripMat;
        private bool matsResolved;

        /// <summary>彈頭在貼圖中離中心的比例（貼圖上下留白後，彈頭約在半高的 0.94）。</summary>
        public float missileNoseFraction = 0.47f;

        public float MissileLengthFor(Thing thing) => (thing?.Graphic?.drawSize.y ?? cartLength) * missileScale;

        public float CartLengthFor(Thing thing)
        {
            if (cartLengthFactor <= 0f) { return cartLength; }
            return Mathf.Max(0.5f, MissileLengthFor(thing) * cartLengthFactor);
        }

        /// <summary>車身中心到最前端（掛鉤或彈頭，取較遠者）的距離。</summary>
        public float FrontFor(Thing thing)
            => Mathf.Max(CartLengthFor(thing) * 0.5f, MissileLengthFor(thing) * missileNoseFraction + missileOffset);

        /// <summary>拉距：最前端之外再留 <see cref="handleLength"/>，拖桿不會被彈頭蓋住、彈頭也不會戳進拉的人。</summary>
        public float ReachFor(Thing thing) => FrontFor(thing) + handleLength;

        /// <summary>車身貼圖的繪製邊長（正方形畫布）。</summary>
        internal float CartCanvasFor(Thing thing) => CartLengthFor(thing) / Mathf.Max(0.1f, cartTexLengthFraction);

        internal void ResolveMats()
        {
            if (matsResolved) { return; }
            matsResolved = true;
            cartGraphic = cartTexPath.NullOrEmpty() ? null : GraphicDatabase.Get<Graphic_Multi>(cartTexPath, ShaderDatabase.CutoutComplex, Vector2.one, color);
            handleMat = handleTexPath.NullOrEmpty() ? null : MaterialPool.MatFrom(handleTexPath, ShaderDatabase.Cutout, color);
            gripMat = gripTexPath.NullOrEmpty() ? null : MaterialPool.MatFrom(gripTexPath, ShaderDatabase.Cutout, color);
        }

        internal Graphic CartGraphic => cartGraphic;
        internal Material HandleMat => handleMat;
        internal Material GripMat => gripMat;
    }

    /// <summary>物品層覆寫：給特定導彈另一台車，或 <see cref="disabled"/> 讓它照原版手持。</summary>
    public class MissileTowExtension : DefModExtension
    {
        public MissileTowProps tow;
        public bool disabled;
    }

    /// <summary>
    /// 導彈搬運時的拖車外觀：不改任何搬運工作，只要人手上拿的是可拖的導彈，就把「手持」換成
    /// 人在前面握著拖桿、後面拖著掛彈車與彈體（拖行約束同 <see cref="TowKinematics"/>），並放慢移動。
    /// 原版搬運、裝填、裝彈、其他模組的搬運都走 carryTracker，因此一律生效。
    /// </summary>
    public static class MissileTowUtility
    {
        private class TowState
        {
            public Vector3 center;
            public float angle;
            public int lastFrame;
            public Thing thing;
        }

        private static readonly Dictionary<Pawn, TowState> states = new Dictionary<Pawn, TowState>();
        private static readonly List<Pawn> tmpStale = new List<Pawn>();

        /// <summary>物品的拖車設定：物品擴充優先，其次彈體分級；null = 手持。</summary>
        public static MissileTowProps PropsFor(Thing thing)
        {
            if (thing == null) { return null; }
            MissileTowExtension ext = thing.def.GetModExtension<MissileTowExtension>();
            if (ext != null)
            {
                if (ext.disabled) { return null; }
                if (ext.tow != null) { return ext.tow; }
            }
            MissileBodyDef body = MissileItemExtension.BodyOf(thing);
            if (body == null) { return null; }
            return (body.sizeClass ?? MissileSizeClassDefOf.Medium)?.tow;
        }

        public static MissileTowProps PropsForCarrier(Pawn pawn) => PropsFor(pawn?.carryTracker?.CarriedThing);

        /// <summary>最近一次繪製的車身中心（y = 0）與朝向；沒有在畫時回傳 false。供除錯與自動測試。</summary>
        public static bool TryGetPose(Pawn pawn, out Vector3 center, out float angle)
        {
            if (pawn != null && states.TryGetValue(pawn, out TowState s) && Time.frameCount - s.lastFrame <= 30)
            {
                center = s.center;
                angle = s.angle;
                return true;
            }
            center = Vector3.zero;
            angle = 0f;
            return false;
        }

        /// <summary>這件導彈拖行時的拉距（車身中心到拉的人）。</summary>
        public static float ReachFor(Thing thing, MissileTowProps props) => props.ReachFor(thing);

        // 排序：車 < 拖桿 < 彈 < 握把（拖桿從彈頭下方伸出），全在站立的人之下。
        private static float BaseAltitude => AltitudeLayer.LayingPawn.AltitudeFor();

        /// <summary>車身朝向用哪張方向貼圖：東西向 ±22.5° 內用側面貼圖，其餘（含斜向）用俯視的南北貼圖再轉過去。</summary>
        private static Rot4 CartRotFor(float angle)
        {
            if (Mathf.Abs(Mathf.DeltaAngle(angle, 90f)) <= 22.5f) { return Rot4.East; }
            if (Mathf.Abs(Mathf.DeltaAngle(angle, 270f)) <= 22.5f) { return Rot4.West; }
            return Mathf.Abs(Mathf.DeltaAngle(angle, 0f)) <= 90f ? Rot4.North : Rot4.South;
        }

        /// <summary>畫拖車；回傳 false 表示這不是世界中的繪製（例如肖像），交回原版。</summary>
        public static bool TryDraw(Pawn pawn, Vector3 drawLoc, Thing thing, MissileTowProps props)
        {
            if (!pawn.Spawned || pawn.Map != Find.CurrentMap) { return false; }
            Vector3 puller = pawn.DrawPos;
            // 肖像等離屏繪製的位置不在人身上。
            if ((new Vector3(drawLoc.x, 0f, drawLoc.z) - new Vector3(puller.x, 0f, puller.z)).sqrMagnitude > 4f) { return false; }

            props.ResolveMats();
            float cartLength = props.CartLengthFor(thing);
            float reach = props.ReachFor(thing);
            int frame = Time.frameCount;
            if (!states.TryGetValue(pawn, out TowState s) || s.thing != thing || frame - s.lastFrame > 30)
            {
                // 剛拿起（或很久沒畫）：從人背後接著拖。
                s ??= new TowState();
                s.thing = thing;
                s.angle = pawn.Rotation.AsAngle;
                s.center = puller - TowKinematics.Heading(s.angle) * reach;
                states[pawn] = s;
                if (states.Count > 64) { PruneStale(frame); }
            }
            s.lastFrame = frame;
            TowKinematics.Step(ref s.center, ref s.angle, puller, reach, props.directions);

            Vector3 fwd = TowKinematics.Heading(s.angle);
            Quaternion rot = Quaternion.AngleAxis(s.angle, Vector3.up);
            float y = BaseAltitude;

            // 掛彈車：中心比彈體略低（畫面下方），掛鉤跟著車身
            float canvas = props.CartCanvasFor(thing);
            Vector3 cartCenter = s.center + new Vector3(0f, 0f, props.cartOffsetZ * canvas);
            Graphic cart = props.CartGraphic;
            if (cart != null)
            {
                Vector3 loc = cartCenter;
                loc.y = y;
                Rot4 cartRot = CartRotFor(s.angle);
                // 方向貼圖本身已朝向該方位，只補上與實際角度的差。
                Quaternion cartQuat = Quaternion.AngleAxis(Mathf.DeltaAngle(cartRot.AsAngle, s.angle), Vector3.up);
                Mesh cartMesh = cartRot == Rot4.West && cart.WestFlipped ? MeshPool.plane10Flip : MeshPool.plane10;
                Graphics.DrawMesh(cartMesh, Matrix4x4.TRS(loc, cartQuat, new Vector3(canvas, 1f, canvas)), cart.MatAt(cartRot), 0);
            }

            // 彈體
            Graphic g = thing.Graphic;
            Material missileMat = g?.MatSingleFor(thing);
            if (missileMat != null)
            {
                Vector3 loc = s.center + fwd * props.missileOffset;
                loc.y = y + 0.002f;
                Vector2 size = g.drawSize * props.missileScale;
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(loc, rot, new Vector3(size.x, 1f, size.y)), missileMat, 0);
            }

            // 拖桿：掛鉤（前橫樑，比輪胎前緣略縮）→ 手
            Vector3 hitch = cartCenter + fwd * (cartLength * 0.46f);
            hitch.y = 0f;
            Vector3 p0 = new Vector3(puller.x, 0f, puller.z);
            Vector3 toHand = p0 - hitch;
            float len = toHand.MagnitudeHorizontal();
            Vector3 hand = len > 0.25f ? p0 - toHand.normalized * 0.15f : p0;
            if (props.HandleMat != null && len > 0.05f)
            {
                Vector3 d = hand - hitch;
                float l = d.MagnitudeHorizontal();
                Vector3 mid = (hitch + hand) * 0.5f;
                mid.y = y + 0.001f;
                Quaternion hRot = Quaternion.AngleAxis(d.AngleFlat(), Vector3.up);
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(mid, hRot, new Vector3(props.handleWidth, 1f, l)), props.HandleMat, 0);
            }
            if (props.GripMat != null)
            {
                Vector3 loc = hand;
                loc.y = y + 0.006f;
                Quaternion gRot = Quaternion.AngleAxis((hand - hitch).AngleFlat(), Vector3.up);
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(loc, gRot, new Vector3(props.gripSize, 1f, props.gripSize)), props.GripMat, 0);
            }
            return true;
        }

        private static void PruneStale(int frame)
        {
            tmpStale.Clear();
            foreach (KeyValuePair<Pawn, TowState> kv in states)
            {
                if (kv.Key == null || frame - kv.Value.lastFrame > 30) { tmpStale.Add(kv.Key); }
            }
            for (int i = 0; i < tmpStale.Count; i++) { states.Remove(tmpStale[i]); }
            tmpStale.Clear();
        }
    }

    /// <summary>手上是可拖的導彈：不畫在手上，改畫拖車。</summary>
    [HarmonyPatchCategory(FFF_AerospaceFeatures.MissilePatches)]
    [HarmonyPatch(typeof(PawnRenderUtility), nameof(PawnRenderUtility.DrawCarriedThing))]
    public static class Patch_DrawCarriedThing_MissileTow
    {
        public static bool Prefix(Pawn pawn, Vector3 drawLoc, Thing carriedThing)
        {
            MissileTowProps props = MissileTowUtility.PropsFor(carriedThing);
            if (props == null) { return true; }
            return !MissileTowUtility.TryDraw(pawn, drawLoc, carriedThing, props);
        }
    }

    /// <summary>拖著掛彈車走得比較慢。</summary>
    [HarmonyPatchCategory(FFF_AerospaceFeatures.MissilePatches)]
    [HarmonyPatch(typeof(Pawn_PathFollower), "CostToMoveIntoCell", new[] { typeof(Pawn), typeof(IntVec3) })]
    public static class Patch_MissileTowMoveCost
    {
        public static void Postfix(Pawn pawn, ref float __result)
        {
            Thing carried = pawn.carryTracker?.CarriedThing;
            if (carried == null) { return; }
            MissileTowProps props = MissileTowUtility.PropsFor(carried);
            if (props != null && props.moveSpeedFactor > 0f) { __result /= props.moveSpeedFactor; }
        }
    }
}
