using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace Fortified
{
    /// <summary>
    /// 飛行器降落（傘降、回收網 <see cref="recovery"/>、跑道）：與導彈落下同一套畫面與進場方位，但不進防空（<see cref="Projectile_MissileIncoming.bvrHandled"/>）、
    /// 落地不爆炸，把保管的機體放回地面。下滑的樣子由 Def 的 <see cref="MissileFlightExtension"/> 決定。
    /// </summary>
    public class Projectile_AerocraftLanding : Projectile_MissileIncoming, IExclusiveHolder
    {
        private ThingOwner<Thing> innerContainer;

        /// <summary>傘降：落地時機體受 <see cref="AerocraftTuningDef.parachuteDamageRange"/> 的傷害。</summary>
        public bool parachute;

        /// <summary>要撞的回收網；null = 落在地上（傘降、沒有網）。</summary>
        public Building_AerocraftRecovery recovery;

        /// <summary>落地後的朝向（建築型機體：跑道降落時機頭朝跑道頭）。</summary>
        public Rot4 landingRot = Rot4.North;

        /// <summary>迫降：落地時機體受 <see cref="AerocraftTuningDef.emergencyLandingDamageRange"/> 的傷害。</summary>
        public bool emergency;

        public Projectile_AerocraftLanding()
        {
            innerContainer = new ThingOwner<Thing>(this, oneStackOnly: true);
        }

        public Thing Airframe => innerContainer.Count > 0 ? innerContainer[0] : null;

        public override string Label => Airframe?.LabelShort ?? base.Label;

        /// <summary>機體之外再畫掛點的飛彈與砲莢（<see cref="AerocraftHardpointSpec.graphicData"/>），跟著下滑的位置與機頭方向。</summary>
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            base.DrawAt(drawLoc, flip);
            if (WorldComponent_GravshipController.GravshipRenderInProgess || def.graphicData == null) { return; }
            Vector3 loc = drawLoc;
            GetDrawPositionAndRotation(ref loc, out float extraRotation);
            Graphic g = Graphic;
            float nose = (flip ? Rotation.Opposite : Rotation).AsAngle + extraRotation + (g?.DrawRotatedExtraAngleOffset ?? 0f);
            AerocraftHardpointRenderer.Draw(Airframe?.TryGetComp<CompAerocraft>(), loc, nose, def.graphicData.drawSize.x, AerocraftDrawContext.Flight, DrawColor.a);
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            bvrHandled = true; // 自己的飛機：不登記成來襲物。
            base.SpawnSetup(map, respawningAfterLoad);
        }

        protected override void MissileImpact()
        {
            Map map = Map;
            IntVec3 cell = Position;
            Thing airframe = Airframe;
            MissileFlightExtension f = Flight;
            for (int i = 0; i < 2 * f.motesPerCell; i++) { FleckMaker.ThrowDustPuff(cell.ToVector3Shifted(), map, 1.5f); }
            f.impactSound?.PlayOneShot(SoundInfo.InMap(new TargetInfo(cell, map)));
            if (airframe != null)
            {
                if ((parachute || emergency) && airframe.def.useHitPoints)
                {
                    AerocraftTuningDef tuning = AerocraftTuningDef.Current;
                    int damage = (emergency ? tuning.emergencyLandingDamageRange : tuning.parachuteDamageRange).RandomInRange;
                    airframe.HitPoints = Mathf.Max(1, airframe.HitPoints - damage);
                }
                if (recovery != null && recovery.Spawned && recovery.Map == map && recovery.Catch(airframe, this))
                {
                    if (airframe.Faction == null && airframe.def.CanHaveFaction) { airframe.SetFaction(attacker); }
                    AerocraftEvents.RaiseLanded(airframe, map);
                    if (airframe.Faction == Faction.OfPlayer)
                    {
                        Messages.Message("FFF.Aerocraft.Recovery.Caught".Translate(airframe.LabelShort, recovery.LabelShort), recovery, MessageTypeDefOf.PositiveEvent, historical: false);
                    }
                }
                else
                {
                    PlaceAirframe(airframe, map, cell);
                }
            }
            Destroy();
        }

        /// <summary>放回地面；落點被佔時找附近的格。</summary>
        private void PlaceAirframe(Thing airframe, Map map, IntVec3 cell)
        {
            Rot4 rot = airframe.def.category == ThingCategory.Building ? landingRot : Rot4.North;
            if (airframe.def.category == ThingCategory.Building)
            {
                if (!CanSetDown(airframe, map, cell, rot))
                {
                    foreach (IntVec3 c in GenRadial.RadialCellsAround(cell, 10f, false))
                    {
                        if (CanSetDown(airframe, map, c, rot)) { cell = c; break; }
                    }
                }
            }
            else if (!cell.Standable(map) && CellFinder.TryFindRandomCellNear(cell, map, 6, c => c.Standable(map), out IntVec3 near)) { cell = near; }
            if (ExclusiveCustody.Release(airframe, map, cell, rot, out string reason))
            {
                AerocraftEvents.RaiseLanded(airframe, map);
                if (airframe.Faction == null && airframe.def.CanHaveFaction) { airframe.SetFaction(attacker); }
            }
            else
            {
                Log.Error($"[Fortified] {airframe} could not be placed after landing at {cell}: {reason}");
            }
        }

        /// <summary>建築型機體：整個占地在地圖內、地形承得住、沒有別的 edifice（地上的東西會被推開）。</summary>
        private static bool CanSetDown(Thing airframe, Map map, IntVec3 cell, Rot4 rot)
        {
            CellRect rect = GenAdj.OccupiedRect(cell, rot, airframe.def.size);
            foreach (IntVec3 c in rect)
            {
                if (!c.InBounds(map) || c.GetEdifice(map) != null || !c.Walkable(map)) { return false; }
            }
            return GenConstruct.CanBuildOnTerrain(airframe.def, cell, map, rot, null, airframe.Stuff);
        }

        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            // 沒經過落地就被移除（地圖關閉、護盾等）：還在地圖上就把機體放在原地，否則一併銷毀。
            Thing airframe = Airframe;
            if (airframe != null && Spawned) { PlaceAirframe(airframe, Map, Position); }
            if (innerContainer.Count > 0) { innerContainer.ClearAndDestroyContents(); }
            base.Destroy(mode);
        }

        public ThingOwner GetDirectlyHeldThings() => innerContainer;

        public void GetChildHolders(List<IThingHolder> outChildren) => ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, GetDirectlyHeldThings());

        public string CustodyLabel => $"{Label} (landing {Position})";

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref innerContainer, "innerContainer", this);
            Scribe_Values.Look(ref parachute, "parachute");
            Scribe_References.Look(ref recovery, "recovery");
            Scribe_Values.Look(ref landingRot, "landingRot", Rot4.North);
            Scribe_Values.Look(ref emergency, "emergency");
            if (Scribe.mode == LoadSaveMode.PostLoadInit) { innerContainer ??= new ThingOwner<Thing>(this, oneStackOnly: true); }
        }
    }
}
