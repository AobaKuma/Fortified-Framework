using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>拖車的外觀參數（拖桿、握把、車身比例）。掛在 <see cref="CompProperties_TowCart.draw"/>；車身貼圖是拖車建築自己的。</summary>
    public class TowCartDrawProps
    {
        /// <summary>拖桿貼圖（直條，沿長度拉伸）；空字串 = 不畫。</summary>
        public string handleTexPath = "Things/MissileTow/vehicle_Handle";
        public float handleWidth = 0.37f;
        /// <summary>車頭到拉的人的距離（格）。</summary>
        public float handleLength = 0.75f;
        /// <summary>握把貼圖（畫在手的位置）；空字串 = 不畫。</summary>
        public string gripTexPath = "Things/MissileTow/vehicle_Grip";
        public float gripSize = 0.45f;
        /// <summary>貼圖中心到車頭、車尾的距離，佔貼圖邊長的比例；換貼圖時一併調整。前後可以不對稱。</summary>
        public float frontFraction = 0.48f;
        public float rearFraction = 0.48f;
        /// <summary>貼圖中心到掛鉤（拖桿起點）的距離，佔貼圖邊長的比例。</summary>
        public float hitchFraction = 0.44f;
        /// <summary>車身朝向的離散方向數；≤ 0 為連續轉向。拖桿一律連續接到手上。</summary>
        public int directions = 8;
        /// <summary>
        /// <see cref="TowCartMount.Tug"/>：被拉的建築朝向的離散方向數。預設連續：建築越長，取整方向時前緣偏離車越遠，看起來會像沒接上。
        /// <see cref="TowCartMount.Carry"/> 用建築自己的 <see cref="CompProperties_Relocatable.towDirections"/>。
        /// </summary>
        public int loadDirections = 0;
        /// <summary><see cref="TowCartMount.Carry"/>：車固定在建築前緣（位置同 <see cref="loadGap"/>），而不是正中央；例如夾住機頭的牽引架。</summary>
        public bool carryAtFront;
        /// <summary>車尾到建築前緣的間隔（格）；負值 = 建築前緣伸進車身（例如叉住機頭的牽引架）。</summary>
        public float loadGap = 0.25f;
        /// <summary><see cref="TowCartMount.Tug"/>：在車尾與建築之間畫牽引桿。車身本身就扣住建築時關掉。</summary>
        public bool drawLink = true;

        private static float Canvas(Thing cart) => cart.Graphic?.drawSize.y ?? cart.def.size.z;

        /// <summary>車中心到車頭、車尾、掛鉤的距離（格）。</summary>
        public float Front(Thing cart) => Canvas(cart) * frontFraction;
        public float Rear(Thing cart) => Canvas(cart) * rearFraction;
        public float Hitch(Thing cart) => Canvas(cart) * hitchFraction;
    }

    /// <summary>畫拖車：車身、拖桿、握把。導彈拖車（<see cref="MissileTowUtility"/>）與建築拖車（<see cref="MapComponent_RelocationTransit"/>）共用。</summary>
    public static class TowCartRenderer
    {
        // 同一組拖車由下往上：車 < 拖桿 < 載的東西 < 握把，全在站立的人之下。
        public const float HandleLayer = 0.001f;
        public const float LoadLayer = 0.002f;
        public const float GripLayer = 0.006f;

        public static float BaseAltitude => AltitudeLayer.LayingPawn.AltitudeFor();

        /// <summary>車身朝向用哪張方向貼圖：東西向 ±22.5° 內用側面貼圖，其餘（含斜向）用俯視的南北貼圖再轉過去。</summary>
        public static Rot4 CartRotFor(float angle)
        {
            if (Mathf.Abs(Mathf.DeltaAngle(angle, 90f)) <= 22.5f) { return Rot4.East; }
            if (Mathf.Abs(Mathf.DeltaAngle(angle, 270f)) <= 22.5f) { return Rot4.West; }
            return Mathf.Abs(Mathf.DeltaAngle(angle, 0f)) <= 90f ? Rot4.North : Rot4.South;
        }

        /// <summary>車身；<paramref name="size"/> 是朝北時的繪製尺寸。單張貼圖視為朝北，直接旋轉。</summary>
        public static void DrawBody(Graphic graphic, Vector3 center, float angle, Vector2 size, float y, Thing thing = null)
        {
            if (graphic == null) { return; }
            Rot4 rot = graphic is Graphic_Multi ? CartRotFor(angle) : Rot4.North;
            // 方向貼圖本身已朝向該方位，只補上與實際角度的差。
            Quaternion quat = Quaternion.AngleAxis(Mathf.DeltaAngle(rot.AsAngle, angle), Vector3.up);
            Mesh mesh = rot == Rot4.West && graphic.WestFlipped ? MeshPool.plane10Flip : MeshPool.plane10;
            Vector3 scale = rot.IsHorizontal ? new Vector3(size.y, 1f, size.x) : new Vector3(size.x, 1f, size.y);
            center.y = y;
            Graphics.DrawMesh(mesh, Matrix4x4.TRS(center, quat, scale), graphic.MatAt(rot, thing), 0);
        }

        /// <summary>拖桿從掛鉤連到手上，握把畫在手的位置。材質為 null 的部分不畫。</summary>
        public static void DrawHandle(Vector3 hitch, Vector3 puller, Material handle, float handleWidth, Material grip, float gripSize, float y)
        {
            hitch.y = 0f;
            puller.y = 0f;
            Vector3 toHand = puller - hitch;
            float len = toHand.MagnitudeHorizontal();
            Vector3 hand = len > 0.25f ? puller - toHand.normalized * 0.15f : puller;
            if (len > 0.05f) { DrawBar(hitch, hand, handle, handleWidth, y + HandleLayer); }
            if (grip != null)
            {
                Vector3 loc = hand;
                loc.y = y + GripLayer;
                Quaternion rot = Quaternion.AngleAxis((hand - hitch).AngleFlat(), Vector3.up);
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(loc, rot, new Vector3(gripSize, 1f, gripSize)), grip, 0);
            }
        }

        private static void DrawBar(Vector3 from, Vector3 to, Material mat, float width, float y)
        {
            if (mat == null) { return; }
            Vector3 d = to - from;
            Vector3 mid = (from + to) * 0.5f;
            mid.y = y;
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(mid, Quaternion.AngleAxis(d.AngleFlat(), Vector3.up), new Vector3(width, 1f, d.MagnitudeHorizontal())), mat, 0);
        }

        // ── 建築拖車 ─────────────────────────────────────────────────────

        /// <summary>一次要轉超過一格方向時，每格之間的最短時間（秒）：大角度調頭看得出在轉，不會一幀翻面。</summary>
        private const float TurnInterval = 0.06f;
        /// <summary>連續轉向時每秒最多轉幾度（隨遊戲速度加快）。</summary>
        private const float TurnRate = 360f;

        private static void StepPose(ref Vector3 pos, ref float angle, ref float nextTurn, Vector3 puller, float reach, int directions, float startAngle)
        {
            puller.y = 0f;
            if (float.IsNaN(angle)) { angle = startAngle; }
            // 讀檔後：從拉的人正後方接著拖
            if (pos == Vector3.zero) { pos = puller - TowKinematics.Heading(angle) * reach; }
            float want = angle;
            TowKinematics.Step(ref pos, ref want, puller, reach, directions);
            if (directions > 0)
            {
                float delta = Mathf.DeltaAngle(angle, want), step = 360f / directions;
                if (Mathf.Abs(delta) < 0.01f) { return; }
                if (Time.time < nextTurn) { return; }
                nextTurn = Time.time + TurnInterval;
                if (Mathf.Abs(delta) > step * 1.01f) { want = Mathf.Repeat(angle + Mathf.Sign(delta) * step, 360f); }
            }
            else { want = Mathf.Repeat(Mathf.MoveTowardsAngle(angle, want, TurnRate * Mathf.Max(1f, Find.TickManager.TickRateMultiplier) * Time.deltaTime), 360f); }
            angle = want;
        }

        /// <summary>
        /// 更新並畫出一筆用到拖車的搬運：空車、<see cref="TowCartMount.Carry"/>（建築架在車上）、<see cref="TowCartMount.Tug"/>（車在前面拉）。
        /// <paramref name="puller"/> 為 null = 中斷，停在原處。
        /// </summary>
        public static void DrawRig(RelocationEntry e, Vector3? puller)
        {
            Thing cart = e.CartThing;
            CompProperties_TowCart props = cart.TryGetComp<CompTowCart>()?.Props;
            if (props == null) { return; }
            TowCartDrawProps draw = props.draw;
            float front = draw.Front(cart), rear = draw.Rear(cart);
            bool loaded = e.cart != null, tug = loaded && props.mount == TowCartMount.Tug;
            // Carry：車中心在建築中心前方多遠。
            float cartForward = loaded && !tug && draw.carryAtFront ? e.building.def.size.z * 0.5f + draw.loadGap + rear : 0f;
            float y = BaseAltitude;
            // 中斷：姿態不動；讀檔後沒有姿態，就當作拉的人站在最後的位置。
            bool frozen = puller == null && e.drawPos != Vector3.zero && !float.IsNaN(e.drawAngle) && (!tug || (e.cartPos != Vector3.zero && !float.IsNaN(e.cartAngle)));
            Vector3 pull = puller ?? e.lastCell.ToVector3Shifted();
            int loadDirections = Mathf.Max(1, e.building.TryGetComp<CompRelocatable>()?.Props.towDirections ?? 8);
            float startAngle = e.originRot.AsAngle;

            if (!frozen)
            {
                if (!loaded)
                {
                    StepPose(ref e.drawPos, ref e.drawAngle, ref e.nextTurn, pull, front + draw.handleLength, draw.directions, startAngle);
                }
                else if (tug)
                {
                    StepPose(ref e.cartPos, ref e.cartAngle, ref e.cartNextTurn, pull, front + draw.handleLength, draw.directions, startAngle);
                    StepPose(ref e.drawPos, ref e.drawAngle, ref e.nextTurn, e.cartPos, rear + draw.loadGap + e.building.def.size.z * 0.5f, draw.loadDirections, startAngle);
                }
                else
                {
                    StepPose(ref e.drawPos, ref e.drawAngle, ref e.nextTurn, pull, Mathf.Max(0f, cartForward + front, e.building.def.size.z * 0.5f) + draw.handleLength, loadDirections, startAngle);
                }
            }
            if (loaded && !tug)
            {
                e.cartPos = e.drawPos + TowKinematics.Heading(e.drawAngle) * cartForward;
                e.cartAngle = e.drawAngle;
            }

            Vector3 cartPos = loaded ? e.cartPos : e.drawPos;
            float cartAngle = loaded ? e.cartAngle : e.drawAngle;
            Graphic body = cart.Graphic;
            if (body != null) { DrawBody(body, cartPos, cartAngle, body.drawSize, y, cart); }

            Material handle = draw.handleTexPath.NullOrEmpty() ? null : MaterialPool.MatFrom(draw.handleTexPath, ShaderDatabase.Cutout, cart.DrawColor);
            Material grip = draw.gripTexPath.NullOrEmpty() ? null : MaterialPool.MatFrom(draw.gripTexPath, ShaderDatabase.Cutout, cart.DrawColor);
            Vector3 fwd = TowKinematics.Heading(cartAngle);
            if (puller != null)
            {
                DrawHandle(cartPos + fwd * draw.Hitch(cart), pull, handle, draw.handleWidth, grip, draw.gripSize, y);
            }
            if (loaded)
            {
                Vector3 loc = e.drawPos;
                // 牽引桿：車尾接到建築前緣略內側，畫在兩者底下，轉彎時也不會斷開。
                if (tug && draw.drawLink) { DrawBar(e.drawPos + TowKinematics.Heading(e.drawAngle) * (e.building.def.size.z * 0.4f), cartPos - fwd * (rear * 0.92f), handle, draw.handleWidth, y - HandleLayer); }
                loc.y = y + LoadLayer;
                e.building.Graphic?.Draw(loc, Rot4.North, e.building, e.drawAngle);
            }
            if (puller == null)
            {
                tmpCells.Clear();
                AddFootprint(e.building, e.drawPos, e.drawAngle);
                if (loaded) { AddFootprint(cart, cartPos, cartAngle); }
                GenDraw.DrawFieldEdges(tmpCells, Color.yellow);
            }
        }

        private static readonly List<IntVec3> tmpCells = new List<IntVec3>();

        private static void AddFootprint(Thing t, Vector3 center, float angle)
        {
            Rot4 rot = Rot4.FromAngleFlat(angle);
            IntVec2 size = rot.IsHorizontal ? t.def.size.Rotated() : t.def.size;
            // 從實際畫的中心推回占地的左下角。
            int x = Mathf.RoundToInt(center.x - size.x * 0.5f), z = Mathf.RoundToInt(center.z - size.z * 0.5f);
            foreach (IntVec3 c in new CellRect(x, z, size.x, size.z))
            {
                if (!tmpCells.Contains(c)) { tmpCells.Add(c); }
            }
        }
    }
}
