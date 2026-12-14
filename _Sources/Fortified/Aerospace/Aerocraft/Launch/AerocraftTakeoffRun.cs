using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace Fortified
{
    /// <summary>跑道起飛動畫的參數（掛在 <see cref="AerocraftExtension.takeoffRun"/> 指到的 ThingDef 上）。速度單位：格／tick。</summary>
    public class AerocraftTakeoffExtension : DefModExtension
    {
        /// <summary>停在跑道頭上推油門的時間。</summary>
        public int spoolTicks = 240;
        /// <summary>滑行距離（格）；0＝取機體的 <see cref="AerocraftExtension.takeoffRunCells"/>。沒有機體資料的（跑道起飛的巡飛彈）要填。</summary>
        public float runCells;
        /// <summary>離地速度；滑行距離取機體的 <see cref="AerocraftExtension.takeoffRunCells"/>，等加速到這個速度。</summary>
        public float liftoffSpeed = 0.2f;
        /// <summary>離地後的加速度與最大速度。</summary>
        public float climbAccel = 0.0015f;
        public float maxSpeed = 0.5f;
        /// <summary>爬升率（畫面高度，格／tick），離地後 <see cref="rotateTicks"/> 內從 0 拉到全額。</summary>
        public float climbRate = 0.03f;
        public int rotateTicks = 90;
        public float maxAltitude = 10f;
        /// <summary>爬升段最長時間：大地圖上飛不出邊界時，最後 <see cref="fadeTicks"/> 淡出。</summary>
        public int maxClimbTicks = 900;
        public int fadeTicks = 90;
        /// <summary>出發方位和跑道方向相差超過這個角度：飛出地圖後轉回來，從上空通場飛向出發方位。</summary>
        public float passTurnAngle = 90f;
        /// <summary>飛出地圖到通場進入之間的時間（畫面外轉彎）。</summary>
        public int turnTicks = 180;
        public float passSpeed = 0.55f;
        public float passAltitude = 7f;
        /// <summary>機體隨高度放大（每格高度的比例），上限 <see cref="maxScale"/>。</summary>
        public float scalePerAltitude = 0.03f;
        public float maxScale = 1.35f;
        /// <summary>機尾在機頭方向的位置（格，負值＝機身後方），引擎熱氣與煙從這裡噴出。</summary>
        public float tailOffset = -2.5f;
        public string shadowTexPath;
        public Vector2 shadowSize = new Vector2(6f, 6f);
        /// <summary>開始推油門、開始滑行時的音效（可省略）。</summary>
        public SoundDef spoolSound;
        public SoundDef rollSound;
    }

    public enum TakeoffPhase
    {
        /// <summary>停在跑道頭推油門。</summary>
        Spool,
        /// <summary>沿跑道加速滑行。</summary>
        Roll,
        /// <summary>離地爬升，直線飛出地圖。</summary>
        Climb,
        /// <summary>在畫面外轉彎（出發方位和跑道方向相反時）。</summary>
        Turn,
        /// <summary>從上空通場飛向出發方位。</summary>
        Pass,
    }

    /// <summary>
    /// 跑道型飛機的起飛動畫：推油門 → 沿跑道滑行加速 → 離地沿跑道方向爬升直到飛出地圖；出發方位和跑道方向相反時，
    /// 在畫面外轉彎後從上空通場（經過跑道頭上方）飛向出發方位。動畫結束時把世界上的飛行器加入世界（同升空彈的離場）。
    /// 純視覺：不擋路、不能被攔截。
    /// </summary>
    public class AerocraftTakeoffRun : FlyByThing
    {
        public WorldObject worldObject;
        public TakeoffPhase phase;
        public int phaseTicks;
        public float speed;
        public float rolled;
        public float runCells = 20f;
        public float altitude;
        public float heading;
        public bool hasDeparture;
        public float departureHeading;
        /// <summary>起飛點（跑道頭）：通場從它上空經過。</summary>
        public IntVec3 origin;
        public Vector3 passOrigin;
        public float passTravel;
        public float passLength;
        private bool handedOver;

        private Material shadowMat;

        private AerocraftTakeoffExtension Props => def.GetModExtension<AerocraftTakeoffExtension>() ?? DefaultProps;
        private static readonly AerocraftTakeoffExtension DefaultProps = new AerocraftTakeoffExtension();

        private bool Hidden => phase == TakeoffPhase.Turn;

        private bool NeedsPass => hasDeparture && Mathf.Abs(Mathf.DeltaAngle(heading, departureHeading)) > Props.passTurnAngle;

        /// <summary>沒有通場時的動畫長度估計（時間軸用）：推油門＋滑行＋爬升到出圖（以 80 格估）。</summary>
        public static int EstimateTicks(ThingDef def, AerocraftExtension aircraft)
        {
            AerocraftTakeoffExtension p = def?.GetModExtension<AerocraftTakeoffExtension>() ?? DefaultProps;
            float run = p.runCells > 0f ? p.runCells : Mathf.Max(1f, aircraft?.takeoffRunCells ?? 20);
            int roll = Mathf.CeilToInt(2f * run / Mathf.Max(0.01f, p.liftoffSpeed));
            int climb = Mathf.CeilToInt(80f / Mathf.Max(0.05f, (p.liftoffSpeed + p.maxSpeed) * 0.5f));
            return p.spoolTicks + roll + Mathf.Min(climb, p.maxClimbTicks);
        }

        /// <summary>在跑道頭生成起飛動畫。<paramref name="departure"/>：世界航跡的出發方位（null = 不通場）。</summary>
        public static AerocraftTakeoffRun Begin(ThingDef def, Map map, ThingDef aircraft, IntVec3 cell, Rot4 rotation, WorldObject worldObject, float? departure)
        {
            var run = (AerocraftTakeoffRun)ThingMaker.MakeThing(def);
            run.worldObject = worldObject;
            run.heading = rotation.AsAngle;
            run.hasDeparture = departure != null;
            run.departureHeading = departure ?? 0f;
            float propRun = def.GetModExtension<AerocraftTakeoffExtension>()?.runCells ?? 0f;
            run.runCells = propRun > 0f ? propRun : Mathf.Max(1f, AerocraftExtension.Of(aircraft)?.takeoffRunCells ?? 20);
            run.vector = MissileMapEntryUtility.HeadingVector(run.heading);
            run.origin = cell;
            run.exactPos = GenThing.TrueCenter(cell, rotation, aircraft.size, 0f);
            GenSpawn.Spawn(run, cell, map, rotation);
            return run;
        }

        /// <summary>還在跑道上（推油門或滑行）的起飛動畫。</summary>
        private static readonly List<AerocraftTakeoffRun> spawned = new List<AerocraftTakeoffRun>();
        private static Game spawnedGame;

        /// <summary>換了遊戲（回主選單再讀檔）時清掉舊局留下的項目。</summary>
        private static List<AerocraftTakeoffRun> Active
        {
            get
            {
                if (spawnedGame != Current.Game) { spawned.Clear(); spawnedGame = Current.Game; }
                return spawned;
            }
        }

        public bool OnRunway => phase == TakeoffPhase.Spool || phase == TakeoffPhase.Roll;

        /// <summary>從 <paramref name="origin"/> 起飛、還在跑道上的動畫：跑道頭在這段時間不能再起飛。</summary>
        public static bool RunwayBusy(Map map, IntVec3 origin)
        {
            List<AerocraftTakeoffRun> list = Active;
            for (int i = 0; i < list.Count; i++)
            {
                AerocraftTakeoffRun r = list[i];
                if (r.Spawned && r.Map == map && r.origin == origin && r.OnRunway) { return true; }
            }
            return false;
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            Active.Remove(this);
            base.DeSpawn(mode);
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            if (!Active.Contains(this)) { Active.Add(this); }
            angle = phase == TakeoffPhase.Pass ? departureHeading : heading;
            if (!Props.shadowTexPath.NullOrEmpty()) { shadowMat = MaterialPool.MatFrom(Props.shadowTexPath, ShaderDatabase.Transparent); }
            if (!respawningAfterLoad) { Props.spoolSound?.PlayOneShot(new TargetInfo(Position, map)); }
        }

        public override void InitAge() => ageTicks = 0f;

        public override bool ShouldDiscard => false;

        public override Vector3 DrawPos => exactPos + new Vector3(0f, 0f, altitude);

        public override Vector3 ShadowDrawPos => exactPos;

        private float Alpha
        {
            get
            {
                if (Hidden) { return 0f; }
                if (phase == TakeoffPhase.Climb && phaseTicks > Props.maxClimbTicks - Props.fadeTicks)
                {
                    return Mathf.Clamp01((Props.maxClimbTicks - phaseTicks) / (float)Mathf.Max(1, Props.fadeTicks));
                }
                return 1f;
            }
        }

        protected override void Tick()
        {
            if (!Spawned) { return; }
            ageTicks++;
            phaseTicks++;
            AerocraftTakeoffExtension p = Props;
            Vector3 dir = MissileMapEntryUtility.HeadingVector(heading);
            switch (phase)
            {
                case TakeoffPhase.Spool:
                    EngineEffects(dir, p, rolling: false);
                    if (phaseTicks >= p.spoolTicks) { NextPhase(TakeoffPhase.Roll); p.rollSound?.PlayOneShot(new TargetInfo(Position, Map)); }
                    break;
                case TakeoffPhase.Roll:
                    float accel = p.liftoffSpeed * p.liftoffSpeed / (2f * runCells);
                    speed = Mathf.Min(p.liftoffSpeed, speed + accel);
                    exactPos += dir * speed;
                    rolled += speed;
                    EngineEffects(dir, p, rolling: true);
                    if (rolled >= runCells) { NextPhase(TakeoffPhase.Climb); }
                    break;
                case TakeoffPhase.Climb:
                    speed = Mathf.Min(p.maxSpeed, speed + p.climbAccel);
                    exactPos += dir * speed;
                    altitude = Mathf.Min(p.maxAltitude, altitude + p.climbRate * Mathf.Clamp01(phaseTicks / (float)Mathf.Max(1, p.rotateTicks)));
                    if (OffMap(exactPos, 6f) || phaseTicks >= p.maxClimbTicks)
                    {
                        if (NeedsPass) { NextPhase(TakeoffPhase.Turn); }
                        else { Finish(); return; }
                    }
                    break;
                case TakeoffPhase.Turn:
                    if (phaseTicks >= p.turnTicks) { StartPass(p); }
                    break;
                case TakeoffPhase.Pass:
                    Vector3 passDir = MissileMapEntryUtility.HeadingVector(departureHeading);
                    passTravel += p.passSpeed;
                    exactPos = passOrigin + passDir * passTravel;
                    if (passTravel >= passLength) { Finish(); return; }
                    break;
            }
            exactPos.y = Altitudes.AltitudeFor(def.altitudeLayer);
            IntVec3 cell = exactPos.ToIntVec3();
            Position = new IntVec3(Mathf.Clamp(cell.x, 0, Map.Size.x - 1), 0, Mathf.Clamp(cell.z, 0, Map.Size.z - 1));
            // 尾跡（DMS 飛越物的噴流發射器）：畫面外不噴
            if (!Hidden && !OffMap(exactPos, 0f))
            {
                for (int i = 0; i < AllComps.Count; i++) { AllComps[i].CompTick(); }
            }
        }

        private void NextPhase(TakeoffPhase next)
        {
            phase = next;
            phaseTicks = 0;
        }

        /// <summary>從跑道頭上空的反方向邊界外進場，沿出發方位飛越跑道頭上空，飛出另一邊。</summary>
        private void StartPass(AerocraftTakeoffExtension p)
        {
            Vector3 dir = MissileMapEntryUtility.HeadingVector(departureHeading);
            Vector3 over = (origin.IsValid && origin.InBounds(Map) ? origin : Map.Center).ToVector3Shifted();
            float back = ExitDistance(over, -dir, Map.Size) + 10f;
            float fwd = ExitDistance(over, dir, Map.Size) + 10f;
            passOrigin = over - dir * back;
            passLength = back + fwd;
            passTravel = 0f;
            altitude = p.passAltitude;
            angle = departureHeading;
            exactPos = passOrigin;
            NextPhase(TakeoffPhase.Pass);
        }

        /// <summary>從地圖內的 <paramref name="from"/> 沿 <paramref name="dir"/> 到地圖邊界的距離。</summary>
        private static float ExitDistance(Vector3 from, Vector3 dir, IntVec3 size)
        {
            float tx = dir.x > 0.0001f ? (size.x - from.x) / dir.x : dir.x < -0.0001f ? -from.x / dir.x : float.MaxValue;
            float tz = dir.z > 0.0001f ? (size.z - from.z) / dir.z : dir.z < -0.0001f ? -from.z / dir.z : float.MaxValue;
            return Mathf.Max(0f, Mathf.Min(tx, tz));
        }

        private bool OffMap(Vector3 pos, float margin)
        {
            IntVec3 size = Map.Size;
            return pos.x < -margin || pos.z < -margin || pos.x > size.x + margin || pos.z > size.z + margin;
        }

        /// <summary>引擎：機尾熱氣與煙；滑行時加上跑道揚塵。</summary>
        private void EngineEffects(Vector3 dir, AerocraftTakeoffExtension p, bool rolling)
        {
            Map map = Map;
            Vector3 tail = exactPos + dir * p.tailOffset;
            if (!tail.ToIntVec3().InBounds(map)) { return; }
            float throttle = rolling ? 1f : Mathf.Clamp01(phaseTicks / (float)Mathf.Max(1, p.spoolTicks));
            if (phaseTicks % 6 == 0) { FleckMaker.ThrowHeatGlow(tail.ToIntVec3(), map, 1.2f + throttle); }
            if (Rand.Chance(0.15f + 0.35f * throttle)) { FleckMaker.ThrowSmoke(tail + dir * -0.5f, map, 0.8f + throttle); }
            if (rolling && Rand.Chance(0.5f))
            {
                Vector3 side = new Vector3(dir.z, 0f, -dir.x) * Rand.Range(-1.5f, 1.5f);
                FleckMaker.ThrowDustPuffThick(tail + side, map, Rand.Range(1.2f, 2.2f), new Color(0.6f, 0.58f, 0.52f, 0.6f));
            }
        }

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            float alpha = Alpha;
            if (alpha <= 0.001f) { return; }
            AerocraftTakeoffExtension p = Props;
            float scale = Mathf.Min(p.maxScale, 1f + altitude * p.scalePerAltitude);
            Quaternion rot = Quaternion.AngleAxis(angle, Vector3.up);
            if (shadowMat != null)
            {
                Vector3 shadowPos = exactPos;
                shadowPos.y = Altitudes.AltitudeFor(AltitudeLayer.Item);
                if (GenCelestial.IsDaytime(GenCelestial.CurCelestialSunGlow(Map)))
                {
                    Vector2 sun = GenCelestial.GetLightSourceInfo(Map, GenCelestial.LightType.LightingSun).vector;
                    shadowPos += new Vector3(sun.x, 0f, sun.y) * (0.15f + altitude * 0.3f);
                }
                float shadowAlpha = alpha * Mathf.Lerp(0.85f, 0.3f, Mathf.Clamp01(altitude / Mathf.Max(1f, p.maxAltitude)));
                Matrix4x4 sm = Matrix4x4.TRS(shadowPos, rot, new Vector3(p.shadowSize.x, 1f, p.shadowSize.y));
                Graphics.DrawMesh(MeshPool.plane10, sm, FadedMaterialPool.FadedVersionOf(shadowMat, shadowAlpha), 0);
            }
            Vector3 planePos = DrawPos;
            planePos.y = Altitudes.AltitudeFor(def.altitudeLayer);
            Vector2 size = def.graphicData.drawSize * scale;
            Material mat = Graphic.MatSingle;
            if (alpha < 0.999f) { mat = FadedMaterialPool.FadedVersionOf(mat, alpha); }
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(planePos, rot, new Vector3(size.x, 1f, size.y)), mat, 0);
            AerocraftHardpointRenderer.Draw((worldObject as WorldObject_Aerocraft)?.Comp, planePos, angle, size.x, AerocraftDrawContext.Flight, alpha);
        }

        /// <summary>動畫結束：世界上的飛行器加入世界。</summary>
        private void Finish()
        {
            HandOver();
            if (!Destroyed) { Destroy(); }
        }

        private void HandOver()
        {
            if (handedOver) { return; }
            handedOver = true;
            if (worldObject != null && !worldObject.Destroyed) { Find.WorldObjects.Add(worldObject); }
        }

        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            // 地圖被移除等提前結束：飛行器照樣出發
            HandOver();
            base.Destroy(mode);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref worldObject, "worldObject");
            Scribe_Values.Look(ref phase, "phase");
            Scribe_Values.Look(ref phaseTicks, "phaseTicks");
            Scribe_Values.Look(ref speed, "speed");
            Scribe_Values.Look(ref rolled, "rolled");
            Scribe_Values.Look(ref runCells, "runCells", 20f);
            Scribe_Values.Look(ref altitude, "altitude");
            Scribe_Values.Look(ref heading, "heading");
            Scribe_Values.Look(ref hasDeparture, "hasDeparture");
            Scribe_Values.Look(ref departureHeading, "departureHeading");
            Scribe_Values.Look(ref origin, "origin", IntVec3.Invalid);
            Scribe_Values.Look(ref passOrigin, "passOrigin");
            Scribe_Values.Look(ref passTravel, "passTravel");
            Scribe_Values.Look(ref passLength, "passLength");
            Scribe_Values.Look(ref handedOver, "handedOver");
        }
    }
}
