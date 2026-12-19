using Fortified;
using RimWorld;
using RimWorld.Planet;
using Vehicles.World;
using Verse;

namespace FortifiedVF
{
    /// <summary>
    /// 玩家的 VF 飛行器飛越中立陣營：對方的防空照常偵測，但不鎖定也不發射（<see cref="Exempt"/>）；
    /// 第一次被偵測到時扣一次好感。每趟飛行每個陣營只扣一次（防空網路的情報紀錄隨存檔保存，讀檔不會重扣）。
    /// 從對方據點起飛，或以對方據點為目的地，是往來不是飛越，不扣。
    /// 扣到變成敵對後，對方就照敵對規則接戰。
    /// </summary>
    public sealed class NeutralOverflight : AirCombatListener
    {
        public const int GoodwillPenalty = 5;

        public static readonly NeutralOverflight Instance = new NeutralOverflight();

        /// <summary>玩家的飛行器對上中立的 NPC 陣營：這個陣營不對它開火。</summary>
        public static bool Exempt(Faction attacker, Faction defender)
            => attacker != null && defender != null && attacker.IsPlayer && !defender.IsPlayer
               && defender.RelationWith(attacker, allowNull: true)?.kind == FactionRelationKind.Neutral;

        public override void Notify(AirCombatEvent e)
        {
            if (e.Kind != AirCombatEventKind.TrackDetected || e.Layer != AirCombatLayer.World) { return; }
            if (!(e.Track is AerialVehicleAirTrack track) || !Exempt(track.Attacker, e.Defender)) { return; }
            if (OwnedBy(track.Origin, e.Defender) || OwnedBy(track.Destination, e.Defender)) { return; }
            AerialVehicleInFlight aerial = track.Aerial;
            if (!e.Defender.TryAffectGoodwillWith(track.Attacker, RequestFor(e.Defender, track.Attacker), canSendMessage: false, canSendHostilityLetter: true)) { return; }
            Messages.Message("FFF.VF.NeutralOverflight".Translate(aerial.Label, e.Defender.NameColored, GoodwillPenalty),
                new GlobalTargetInfo(aerial), MessageTypeDefOf.NegativeEvent);
        }

        /// <summary>原版會依自然好感把扣分放大最多四分之一；回傳放大後剛好等於 <see cref="GoodwillPenalty"/> 的原始值。</summary>
        private static int RequestFor(Faction faction, Faction player)
        {
            for (int change = -GoodwillPenalty; change < 0; change++)
            {
                if (faction.CalculateAdjustedGoodwillChange(player, change) == -GoodwillPenalty) { return change; }
            }
            return -GoodwillPenalty;
        }

        private static bool OwnedBy(PlanetTile tile, Faction faction)
            => tile.Valid && Find.WorldObjects.MapParentAt(tile)?.Faction == faction;
    }
}
