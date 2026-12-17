using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Fortified
{
    /// <summary>
    /// 拖車停放點：一點停一台，車的朝向 = 停放點的朝向。掛在非 edifice 的地面建築上，車直接停在它上面。
    /// </summary>
    public class CompProperties_TowCartSpot : CompProperties
    {
        /// <summary>接受的拖車類別（<see cref="CompProperties_TowCart.tags"/>，任一符合）；空白 = 全收。</summary>
        public List<string> acceptTags = new List<string>();

        public CompProperties_TowCartSpot()
        {
            compClass = typeof(CompTowCartSpot);
        }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string e in base.ConfigErrors(parentDef)) { yield return e; }
            if (parentDef.category != ThingCategory.Building || parentDef.IsEdifice()) { yield return "CompTowCartSpot needs a non-edifice building (building.isEdifice = false)"; }
            if (!parentDef.rotatable) { yield return "CompTowCartSpot needs a rotatable building"; }
        }
    }

    public class CompTowCartSpot : ThingComp
    {
        public CompProperties_TowCartSpot Props => (CompProperties_TowCartSpot)props;

        /// <summary>停在上面的拖車；沒有則 null。</summary>
        public CompTowCart ParkedCart
        {
            get
            {
                if (!parent.Spawned) { return null; }
                foreach (IntVec3 c in parent.OccupiedRect())
                {
                    CompTowCart cart = c.GetEdifice(parent.Map)?.TryGetComp<CompTowCart>();
                    if (cart != null) { return cart; }
                }
                return null;
            }
        }

        /// <summary>類別符合、占地容得下（不看現在有沒有空）。</summary>
        public bool Accepts(CompTowCart cart)
            => cart != null && (Props.acceptTags.NullOrEmpty() || Props.acceptTags.SharesElementWith(cart.Props.tags)) && ParkCellFor(cart).IsValid;

        /// <summary>這台車停進來時的位置：整台在停放點內、最靠近中央；容不下 = Invalid。</summary>
        public IntVec3 ParkCellFor(CompTowCart cart)
        {
            IntVec2 size = cart.parent.def.size;
            if (size == parent.def.size) { return parent.Position; }
            CellRect spot = parent.OccupiedRect();
            Vector3 center = parent.TrueCenter();
            IntVec3 best = IntVec3.Invalid;
            float bestDist = float.MaxValue;
            foreach (IntVec3 c in spot)
            {
                if (!GenAdj.OccupiedRect(c, parent.Rotation, size).FullyContainedWithin(spot)) { continue; }
                float d = (GenThing.TrueCenter(c, parent.Rotation, size, 0f) - center).MagnitudeHorizontalSquared();
                if (d < bestDist - 0.001f) { best = c; bestDist = d; }
            }
            return best;
        }

        /// <summary>
        /// 這台車現在能不能停進來：沒有別的建築、藍圖或框架擋著，也沒有搬移命令要用這塊地。
        /// 給了 <paramref name="pawn"/> 時另外檢查禁用與保留；不檢查走不走得到。
        /// </summary>
        public bool CanParkNow(CompTowCart cart, out IntVec3 cell, Pawn pawn = null)
        {
            cell = IntVec3.Invalid;
            if (!parent.Spawned || !Accepts(cart)) { return false; }
            if (pawn != null && (parent.IsForbidden(pawn) || !pawn.CanReserve(parent))) { return false; }
            Thing t = cart.parent;
            IntVec3 at = ParkCellFor(cart);
            Map map = parent.Map;
            if (!GenConstruct.CanPlaceBlueprintAt_NewTemp(t.def, at, parent.Rotation, map, false, t, t, t.Stuff).Accepted) { return false; }
            CellRect rect = GenAdj.OccupiedRect(at, parent.Rotation, t.def.size);
            if (map.GetComponent<MapComponent_RelocationTransit>()?.TargetedByOrder(rect, t) == true) { return false; }
            cell = at;
            return true;
        }

        public override void PostSpawnSetup(bool respawningAfterLoad)
        {
            base.PostSpawnSetup(respawningAfterLoad);
            parent.Map.GetComponent<MapComponent_RelocationTransit>()?.RegisterSpot(this);
        }

        public override void PostDeSpawn(Map map, DestroyMode mode = DestroyMode.Vanish)
        {
            base.PostDeSpawn(map, mode);
            map.GetComponent<MapComponent_RelocationTransit>()?.DeregisterSpot(this);
        }

        public override void PostDrawExtraSelectionOverlays()
        {
            base.PostDrawExtraSelectionOverlays();
            if (parent.Spawned) { DrawFacing(parent.TrueCenter(), parent.Rotation); }
        }

        internal static void DrawFacing(Vector3 center, Rot4 rot)
        {
            center.y = AltitudeLayer.MetaOverlays.AltitudeFor();
            GenDraw.DrawArrowRotated(center, rot.AsAngle, ghost: false);
        }

        public override string CompInspectStringExtra()
        {
            CompTowCart cart = ParkedCart;
            return cart != null ? "FFF.TowCart.SpotParked".Translate(cart.parent.LabelShort) : "FFF.TowCart.SpotEmpty".Translate();
        }
    }

    /// <summary>放停放點時畫出朝向；停放點之間不能重疊（原版允許非 edifice 疊放）。</summary>
    public class PlaceWorker_TowCartSpot : PlaceWorker
    {
        public override AcceptanceReport AllowsPlacing(BuildableDef checkingDef, IntVec3 loc, Rot4 rot, Map map, Thing thingToIgnore = null, Thing thing = null)
        {
            foreach (IntVec3 c in GenAdj.OccupiedRect(loc, rot, checkingDef.Size))
            {
                if (!c.InBounds(map)) { continue; }
                List<Thing> things = c.GetThingList(map);
                for (int i = 0; i < things.Count; i++)
                {
                    if (things[i] == thingToIgnore) { continue; }
                    if ((GenConstruct.BuiltDefOf(things[i].def) as ThingDef)?.GetCompProperties<CompProperties_TowCartSpot>() != null)
                    {
                        return "FFF.TowCart.SpotOverlap".Translate();
                    }
                }
            }
            return true;
        }

        public override void DrawGhost(ThingDef def, IntVec3 center, Rot4 rot, Color ghostCol, Thing thing = null)
            => CompTowCartSpot.DrawFacing(GenThing.TrueCenter(center, rot, def.size, 0f), rot);
    }
}
