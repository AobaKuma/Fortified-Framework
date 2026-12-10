using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Vehicles;
using Vehicles.World;
using Verse;

namespace FortifiedVF
{
    /// <summary>
    /// 世界層攔截命中 VF 飛行載具時的傷害與擊落規則（VehicleDef 上沒寫時用預設值）。
    /// <code>
    /// &lt;modExtensions&gt;
    ///   &lt;li Class="FortifiedVF.VFAirInterceptExtension"&gt;
    ///     &lt;hitDamage&gt;80&lt;/hitDamage&gt;
    ///     &lt;downChancePerHit&gt;0.5&lt;/downChancePerHit&gt;
    ///   &lt;/li&gt;
    /// &lt;/modExtensions&gt;
    /// </code>
    /// 雷達特徵（速度、高度、隱身）另外寫在同一個 VehicleDef 的 <c>Fortified.AirTargetExtension</c>。
    /// </summary>
    public class VFAirInterceptExtension : DefModExtension
    {
        /// <summary>每次命中對載具造成的傷害（打在隨機的機體格上，經 VF 的裝甲與元件結算）。</summary>
        public float hitDamage = 60f;

        /// <summary>命中的傷害種類；null = 爆炸（Bomb）。</summary>
        public DamageDef hitDamageDef;

        /// <summary>命中的穿甲值（原版刻度）；負值 = 傷害種類的預設穿甲，沒有預設時為傷害 × 0.015（原版投射物的算法）。</summary>
        public float hitArmorPenetration = -1f;

        /// <summary>機體仍能飛時，每次命中額外被擊落的機率。</summary>
        public float downChancePerHit = 0.6f;

        public static readonly VFAirInterceptExtension Default = new VFAirInterceptExtension();
    }

    /// <summary>
    /// 攔截命中 VF 飛行載具：機體先依 <see cref="VFAirInterceptExtension"/> 受傷；毀損、失去動力或擲中擊落機率時墜毀。
    /// 墜毀走 VF 自己的流程（<see cref="AerialVehicleInFlight.InitiateCrashEvent"/>：墜機地圖、乘員、援軍與信件），
    /// 除非是 NPC 載具且下方沒有地圖——那時不為它產生墜機地圖，直接連同乘員銷毀。
    /// 地圖世界層攔截（航跡）與封鎖攔截共用。
    /// </summary>
    public static class AerialVehicleHitUtility
    {
        public static void ApplyHit(AerialVehicleInFlight aerial, Faction by)
        {
            VehiclePawn vehicle = aerial?.Vehicle;
            if (aerial == null || aerial.Destroyed || vehicle == null || !aerial.Flying) { return; }

            VFAirInterceptExtension ext = ExtensionOf(vehicle);
            Damage(vehicle);

            bool down = vehicle.Destroyed || vehicle.Dead || !vehicle.CanMoveFinal
                || vehicle.CompVehicleLauncher == null || vehicle.CompVehicleLauncher.FlightSpeed <= 0f
                || Rand.Chance(ext.downChancePerHit);
            if (!down)
            {
                if (by == Faction.OfPlayer || vehicle.Faction == Faction.OfPlayer)
                {
                    Messages.Message("FFF.VF.AerialVehicleHit".Translate(vehicle.LabelShort, by?.Name ?? "?"),
                        new GlobalTargetInfo(aerial), MessageTypeDefOf.ThreatSmall, historical: false);
                }
                return;
            }
            ShootDown(aerial, by);
        }

        public static VFAirInterceptExtension ExtensionOf(VehiclePawn vehicle)
            => vehicle.VehicleDef.GetModExtension<VFAirInterceptExtension>() ?? VFAirInterceptExtension.Default;

        /// <summary>
        /// 一次攔截命中的傷害（不判定擊落）。世界層與地圖層共用：兩邊的載具都不在地圖上
        /// （飛行中，或地圖層的降落物被防空收起時）。
        /// </summary>
        public static void Damage(VehiclePawn vehicle)
        {
            VFAirInterceptExtension ext = ExtensionOf(vehicle);
            if (ext.hitDamage <= 0f) { return; }
            DamageDef damageDef = ext.hitDamageDef ?? DamageDefOf.Bomb;
            DamageInfo dinfo = new DamageInfo(damageDef, ext.hitDamage, ArmorPenetration(ext, damageDef));
            // 不在地圖上的載具：VF 的 TakeDamage(dinfo) 會用地圖外的座標（-1000）當命中格，另一個多載又會依
            // vehicle.Rotation 旋轉（沒生成過的載具方向無效），兩者都讓命中格被 IntVec2.IsValid 擋掉而完全不受傷。
            // 直接在機體自己的占地（機體座標、相對中心）上隨機挑一格交給 ApplyDamage，跳過地圖座標換算與旋轉。
            CellRect footprint = GenAdj.OccupiedRect(IntVec3.Zero, Rot4.North, vehicle.VehicleDef.Size);
            IntVec3 cell = footprint.RandomCell;
            vehicle.statHandler.ApplyDamage(dinfo, new IntVec2(cell.x, cell.z));
        }

        /// <summary>
        /// 命中的穿甲值。VF 的裝甲判定直接拿 DamageInfo 的穿甲值相減，負值不會換成預設值（-1 時對 0.2 裝甲有六成機率完全彈開），
        /// 所以沒有指定時先用傷害種類的預設穿甲，再沒有就照原版投射物的算法（傷害 × 0.015）。
        /// </summary>
        public static float ArmorPenetration(VFAirInterceptExtension ext, DamageDef damageDef)
        {
            if (ext.hitArmorPenetration >= 0f) { return ext.hitArmorPenetration; }
            if (damageDef.defaultArmorPenetration >= 0f) { return damageDef.defaultArmorPenetration; }
            return ext.hitDamage * 0.015f;
        }

        private static void ShootDown(AerialVehicleInFlight aerial, Faction by)
        {
            VehiclePawn vehicle = aerial.Vehicle;
            PlanetTile below = NearestTile(aerial);
            bool hasMap = below.Valid && Find.WorldObjects.MapParentAt(below)?.Map != null;
            if (vehicle.Faction == Faction.OfPlayer || hasMap)
            {
                AvoidMaplessSite(aerial);
                aerial.InitiateCrashEvent(Culprit(aerial, by), "FFF.VF.ShotDownReason".Translate(by?.Name ?? "?"));
                return;
            }
            if (by == Faction.OfPlayer)
            {
                Messages.Message("FFF.VF.AerialVehicleDestroyed".Translate(vehicle.LabelShort, by.Name),
                    new GlobalTargetInfo(below), MessageTypeDefOf.PositiveEvent);
            }
            KillCrew(vehicle);
            // 連同載具一起銷毀（AerialVehicleInFlight.Destroy 會呼叫 DestroyVehicleAndPawns；乘員已先移出）。
            aerial.Destroy();
        }

        /// <summary>
        /// 乘員死於墜機：移出載具、交給世界 pawn 後殺死，不直接銷毀——命中時可能已打傷或打死乘員並記下故事（tale），
        /// 銷毀被故事引用的 pawn 會讓下次存檔出現未存的參照。死掉的世界 pawn 由原版的 GC 決定留或丟。
        /// </summary>
        private static void KillCrew(VehiclePawn vehicle)
        {
            foreach (Pawn pawn in vehicle.AllPawnsAboard.ToList())
            {
                vehicle.RemovePawn(pawn);
                if (pawn.Destroyed) { continue; }
                if (!pawn.IsWorldPawn()) { Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.Decide); }
                if (!pawn.Dead) { pawn.Kill(null); }
            }
        }

        private static readonly List<PlanetTile> neighbors = new List<PlanetTile>();

        /// <summary>
        /// VF 的墜機事件（IncidentWorker_ShuttleDowned）在載具所在格有沒地圖的世界物件（例如還沒生成地圖的據點）時，
        /// 會生成那個物件的地圖、再把它當墜機地點（CrashSite）用而丟出 NullReferenceException，載具也不會墜下。
        /// 擊落在據點正上方（飛向被封鎖的據點時常見）就會這樣，所以先把載具挪到旁邊沒有世界物件的陸地格，墜在據點旁。
        /// VF 墜機時以畫面位置重算所在格（InitiateCrashEvent：Tile = 最靠近 DrawPos 的格），所以挪的是位置
        /// （航段起點 position、進度 transition 歸零），不是 Tile。
        /// </summary>
        private static void AvoidMaplessSite(AerialVehicleInFlight aerial)
        {
            PlanetTile tile = WorldHelper.GetNearestTile(aerial.DrawPos);
            MapParent site = tile.Valid ? Find.WorldObjects.MapParentAt(tile) : null;
            if (site == null || site.HasMap) { return; }
            neighbors.Clear();
            Find.WorldGrid.GetTileNeighbors(tile, neighbors);
            PlanetTile free = neighbors.Where(t => t.Valid && !Find.World.Impassable(t) && !Find.WorldObjects.AnyWorldObjectAt(t))
                .DefaultIfEmpty(PlanetTile.Invalid).First();
            if (!free.Valid) { return; }
            aerial.position = Find.WorldGrid.GetTileCenter(free);
            VFReflection.Transition(aerial) = 0f;
            aerial.Tile = free;
        }

        private static PlanetTile NearestTile(AerialVehicleInFlight aerial)
        {
            PlanetTile tile = WorldHelper.GetNearestTile(aerial.DrawPos);
            return tile.Valid ? tile : aerial.Tile;
        }

        /// <summary>擊落者：<paramref name="by"/> 最靠近載具的據點（VF 的墜機信件與援軍以它為準）；找不到時為 null。</summary>
        private static WorldObject Culprit(AerialVehicleInFlight aerial, Faction by)
        {
            if (by == null) { return null; }
            Vector3 here = aerial.DrawPos;
            return Find.WorldObjects.MapParents
                .Where(p => p.Faction == by && p.Tile.Valid && p.Tile.Layer == aerial.Tile.Layer)
                .OrderBy(p => Vector3.Distance(p.DrawPos, here)).FirstOrDefault();
        }
    }
}
