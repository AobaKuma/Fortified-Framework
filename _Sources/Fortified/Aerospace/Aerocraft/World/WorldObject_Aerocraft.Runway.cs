using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 自行起降型的跑道降落（docs §5.6.2）：選跑道頭 → 從淨空區遠端進來、反向下滑，停在跑道頭正前方、機頭朝跑道頭。
    /// 淨空區有人時復飛（<see cref="AerocraftTuningDef.landingRetryTicks"/> 後再試，最多 <see cref="AerocraftTuningDef.maxGoArounds"/> 次，之後強制降落）；
    /// 沒有可用跑道就在母圖找一段夠長的淨空直線迫降（受損）；找不到就墜毀。
    /// </summary>
    public partial class WorldObject_Aerocraft
    {
        private int landingRetryAt = -1;
        private int goArounds;

        private static readonly List<IntVec3> tmpStripBlockers = new List<IntVec3>();

        public int GoArounds => goArounds;
        public bool WaitingToLand => landingRetryAt >= 0;

        private bool TryLandRunway(Map map, float? worldFrom)
        {
            Thing airframe = Airframe;
            AerocraftExtension ext = Ext;
            AerocraftTuningDef tuning = AerocraftTuningDef.Current;
            Building_AerocraftRunwayHead head = Building_AerocraftRunwayHead.FindFor(map, airframe, Faction, worldFrom, out bool pawnsInWay);
            if (head != null && pawnsInWay && goArounds < tuning.maxGoArounds)
            {
                goArounds++;
                landingRetryAt = Find.TickManager.TicksGame + tuning.landingRetryTicks;
                if (Faction == Faction.OfPlayer)
                {
                    Messages.Message("FFF.Aerocraft.Runway.GoAround".Translate(Label, head.LabelShort), head, MessageTypeDefOf.CautionInput, historical: false);
                }
                return false;
            }
            landingRetryAt = -1;
            goArounds = 0;

            IntVec3 cell;
            Rot4 rot;
            float from;
            bool emergency = false;
            if (head != null)
            {
                cell = head.LandingCell(airframe.def);
                rot = head.LandingRotation;
                from = head.ApproachFrom;
                head.Gate?.Notify_WillUse(2500);
            }
            else if (TryFindEmergencyStrip(map, airframe, out cell, out rot, out from))
            {
                emergency = true;
                if (Faction == Faction.OfPlayer)
                {
                    Messages.Message("FFF.Aerocraft.Runway.Emergency".Translate(Label), new TargetInfo(cell, map), MessageTypeDefOf.NegativeEvent);
                }
            }
            else
            {
                if (Faction == Faction.OfPlayer)
                {
                    Messages.Message("FFF.Aerocraft.Runway.NoStrip".Translate(Label), new GlobalTargetInfo(Tile), MessageTypeDefOf.NegativeEvent);
                }
                CrashOnMap();
                Lose();
                return false;
            }

            ThingDef def = ext.landingProjectile;
            if (def == null || !(MissileProjectileMaker.MakeIncoming(def) is Projectile_AerocraftLanding landing))
            {
                if (def != null) { Log.Error($"[Fortified] {def.defName} is not a Projectile_AerocraftLanding; landing {Label} directly."); }
                return LandOn(map, cell);
            }
            landing.attacker = Faction;
            landing.bvrHandled = true;
            landing.landingRot = rot;
            landing.emergency = emergency;
            landing.SetEntryHeading(from);
            if (!ExclusiveCustody.Transfer(airframe, landing, out string reason))
            {
                Log.Error($"[Fortified] {Label} could not board its landing projectile: {reason}");
                landing.Destroy();
                return LandOn(map, cell);
            }
            GenSpawn.Spawn(landing, cell, map);
            if (Faction == Faction.OfPlayer && !emergency)
            {
                Messages.Message("FFF.Aerocraft.Runway.Landing".Translate(airframe.LabelShort, head.LabelShort), new TargetInfo(cell, map), MessageTypeDefOf.NeutralEvent, historical: false);
            }
            Destroy();
            return true;
        }

        /// <summary>
        /// 迫降帶：機頭朝向 <paramref name="rot"/> 停在 <paramref name="cell"/>，機尾後方有一段長 <c>landingRunCells × 0.6</c>、寬＝機寬的淨空直線（阻礙定義同跑道淨空區）。
        /// 從發射點（沒有就地圖中心）往外找最近的一段。
        /// </summary>
        public bool TryFindEmergencyStrip(Map map, Thing airframe, out IntVec3 cell, out Rot4 rot, out float from)
        {
            cell = IntVec3.Invalid;
            rot = Rot4.North;
            from = 0f;
            AerocraftExtension ext = AerocraftExtension.Of(airframe.def);
            IntVec2 size = airframe.def.size;
            int length = Mathf.Max(size.z, Mathf.CeilToInt((ext?.landingRunCells ?? 10) * 0.6f));
            GateCorridorSpec spec = new GateCorridorSpec { length = length, width = size.x, climbLength = 8f };
            IntVec3 anchor = launchCell.IsValid && launchCell.InBounds(map) ? launchCell : map.Center;
            List<IntVec3> candidates = new List<IntVec3>();
            for (int x = 4; x < map.Size.x - 4; x += 3)
            {
                for (int z = 4; z < map.Size.z - 4; z += 3) { candidates.Add(new IntVec3(x, 0, z)); }
            }
            candidates.SortBy(c => c.DistanceToSquared(anchor));
            int tested = 0;
            foreach (IntVec3 c in candidates)
            {
                if (++tested > 1500) { break; }
                if (c.Fogged(map)) { continue; }
                for (int r = 0; r < 4; r++)
                {
                    Rot4 nose = new Rot4(r);
                    if (!StripClear(map, airframe, c, nose, spec)) { continue; }
                    cell = c;
                    rot = nose;
                    from = (nose.AsAngle + 180f) % 360f;
                    return true;
                }
            }
            return false;
        }

        private static bool StripClear(Map map, Thing airframe, IntVec3 cell, Rot4 nose, GateCorridorSpec spec)
        {
            CellRect rect = GenAdj.OccupiedRect(cell, nose, airframe.def.size);
            foreach (IntVec3 c in rect)
            {
                if (!c.InBounds(map) || c.GetEdifice(map) != null || GateCorridor.BlocksGround(map, c)) { return false; }
            }
            // 機尾後方：從占地的後緣往回延伸。
            float back = (nose.AsAngle + 180f) % 360f;
            IntVec3 tail = cell + new IntVec3(0, 0, -(airframe.def.size.z / 2 + 1)).RotatedBy(nose);
            return GateCorridor.Check(map, tail, back, spec, tmpStripBlockers).Accepted;
        }

        /// <summary>復飛後再試。</summary>
        private void TickRunwayLanding()
        {
            if (landingRetryAt < 0 || Find.TickManager.TicksGame < landingRetryAt) { return; }
            // 復飛期間改飛別處（BeginLeg 也會清掉）就不再降落。
            if (InTransit) { landingRetryAt = -1; goArounds = 0; return; }
            landingRetryAt = -1;
            TryLandHome();
        }

        private void ExposeRunwayData()
        {
            Scribe_Values.Look(ref landingRetryAt, "landingRetryAt", -1);
            Scribe_Values.Look(ref goArounds, "goArounds");
        }
    }
}
