using System;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

// 飛行器（固定翼／垂直起降）的共用介面。只依賴 FFF 型別。
namespace Fortified
{
    /// <summary>世界上的一架飛行器（無人機、之後的有人機）。防空、感測、打擊規劃透過這個介面看它，不必知道具體類別。</summary>
    public interface IAerocraft
    {
        WorldObject Self { get; }

        /// <summary>機體本身（保管在世界物件的容器裡）。</summary>
        Thing Airframe { get; }

        Faction Faction { get; }

        /// <summary>從現在起 <paramref name="ticksAhead"/> 後的位置（世界座標）。</summary>
        Vector3 PositionAt(int ticksAhead);

        /// <summary>預測窗口（ticks）：大於 0、有上限（預設 2500）。防空的航跡預測不會超過它。</summary>
        int PredictionHorizonTicks { get; }

        float AltitudeAt(int ticksAhead);

        AirTrackSignature Signature { get; }

        HoldFireClassDef HoldFireClass { get; }

        /// <summary>每次改航 +1；在飛的攔截彈對不上就落空。</summary>
        int RouteRevision { get; }

        /// <summary>被擊中：扣血、墜毀或閃避。</summary>
        AirHitOutcome ApplyHit(AirHit hit);

        /// <summary>還在空中（沒有落地、沒有墜毀）。</summary>
        bool Airborne { get; }
    }

    public enum AirHitOutcome
    {
        Evaded,
        Damaged,
        Destroyed,
    }

    /// <summary>一次命中：誰打的、多少傷害。</summary>
    public struct AirHit
    {
        public Faction by;
        public float damage;
        public DamageDef damageDef;

        public AirHit(Faction by, float damage, DamageDef damageDef = null)
        {
            this.by = by;
            this.damage = damage;
            this.damageDef = damageDef;
        }
    }

    /// <summary>飛行器事件。處理者丟出的例外會被記錄，不中斷其他處理者。</summary>
    public static class AerocraftEvents
    {
        public static event Action<IAerocraft> RouteChanged;
        public static event Action<IAerocraft, AirHit, AirHitOutcome> Hit;
        public static event Action<Thing, Map> Landed;
        public static event Action<IAerocraft> Lost;
        /// <summary>從掛點發射了一枚飛彈（世界航跡已加入世界）。</summary>
        public static event Action<IAerocraft, WorldObject> Fired;
        /// <summary>在站點上空把掛點飛彈射入站點地圖（地圖上的來襲導彈）。</summary>
        public static event Action<IAerocraft, Thing> FiredOnMap;
        /// <summary>在有地圖的格上墜毀：地圖、殘骸落點、掛點飛彈是否殉爆。</summary>
        public static event Action<IAerocraft, Map, IntVec3, bool> CrashedOnMap;

        internal static void RaiseRouteChanged(IAerocraft a) => Safe(() => RouteChanged?.Invoke(a));
        internal static void RaiseHit(IAerocraft a, AirHit hit, AirHitOutcome outcome) => Safe(() => Hit?.Invoke(a, hit, outcome));
        internal static void RaiseLanded(Thing airframe, Map map) => Safe(() => Landed?.Invoke(airframe, map));
        internal static void RaiseLost(IAerocraft a) => Safe(() => Lost?.Invoke(a));
        internal static void RaiseFired(IAerocraft a, WorldObject missile) => Safe(() => Fired?.Invoke(a, missile));
        internal static void RaiseFiredOnMap(IAerocraft a, Thing missile) => Safe(() => FiredOnMap?.Invoke(a, missile));
        internal static void RaiseCrashedOnMap(IAerocraft a, Map map, IntVec3 cell, bool cookedOff) => Safe(() => CrashedOnMap?.Invoke(a, map, cell, cookedOff));

        private static void Safe(Action action)
        {
            try { action(); }
            catch (Exception e) { Log.Error("[Fortified] aerocraft event handler threw: " + e); }
        }
    }
}
