using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 垂直起降型的降落（docs §5.11）：選起降坪／跑道頭／屋頂開著的機庫停機坪，近垂直落下，朝向＝停放位置的朝向；
    /// 入圖航向用世界的進場航向。淨空範圍有人時復飛（同跑道型）；都沒有可用位置時野外降落（D15，不受損）；連野外都找不到就墜毀。
    /// 每次垂直降落耗 <see cref="AerocraftVtolSpec.verticalFuelCost"/>。
    /// </summary>
    public partial class WorldObject_Aerocraft
    {
        private bool TryLandVtol(Map map, float? worldFrom)
        {
            Thing airframe = Airframe;
            AerocraftExtension ext = Ext;
            AerocraftTuningDef tuning = AerocraftTuningDef.Current;
            Building spot = AerocraftVtol.FindLandingSpot(map, airframe, Faction, launchCell, out IntVec3 cell, out Rot4 rot, out bool pawnsInWay);
            if (spot != null && pawnsInWay && goArounds < tuning.maxGoArounds)
            {
                goArounds++;
                landingRetryAt = Find.TickManager.TicksGame + tuning.landingRetryTicks;
                if (Faction == Faction.OfPlayer)
                {
                    Messages.Message("FFF.Aerocraft.Runway.GoAround".Translate(Label, spot.LabelShort), spot, MessageTypeDefOf.CautionInput, historical: false);
                }
                return false;
            }
            landingRetryAt = -1;
            goArounds = 0;

            if (spot == null)
            {
                if (!AerocraftVtol.TryFindFieldSpot(map, airframe.def, launchCell, out cell))
                {
                    if (Faction == Faction.OfPlayer)
                    {
                        Messages.Message("FFF.Aerocraft.Runway.NoStrip".Translate(Label), new GlobalTargetInfo(Tile), MessageTypeDefOf.NegativeEvent);
                    }
                    CrashOnMap();
                    Lose();
                    return false;
                }
                rot = Rot4.North;
                if (Faction == Faction.OfPlayer)
                {
                    Messages.Message("FFF.Aerocraft.Vtol.FieldLanding".Translate(Label), new TargetInfo(cell, map), MessageTypeDefOf.CautionInput);
                }
            }
            else if (spot is Building_AerocraftVtolPad pad) { pad.Gate?.Notify_WillUse(2500); }

            if (ext?.vtol != null) { Comp?.Tank.Consume(ext.vtol.verticalFuelCost); }
            ThingDef def = ext?.landingProjectile;
            if (def == null || !(MissileProjectileMaker.MakeIncoming(def) is Projectile_AerocraftLanding landing))
            {
                if (def != null) { Log.Error($"[Fortified] {def.defName} is not a Projectile_AerocraftLanding; landing {Label} directly."); }
                return LandOn(map, cell);
            }
            landing.attacker = Faction;
            landing.bvrHandled = true;
            landing.landingRot = rot;
            if (worldFrom != null) { landing.SetEntryHeading(worldFrom.Value); }
            if (!ExclusiveCustody.Transfer(airframe, landing, out string reason))
            {
                Log.Error($"[Fortified] {Label} could not board its landing projectile: {reason}");
                landing.Destroy();
                return LandOn(map, cell);
            }
            GenSpawn.Spawn(landing, cell, map);
            if (Faction == Faction.OfPlayer && spot != null)
            {
                Messages.Message("FFF.Aerocraft.Runway.Landing".Translate(airframe.LabelShort, spot.LabelShort), new TargetInfo(cell, map), MessageTypeDefOf.NeutralEvent, historical: false);
            }
            Destroy();
            return true;
        }
    }
}
