using System.Collections.Generic;
using RimWorld;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 地圖層來襲物不是原版 <see cref="Skyfaller"/>（也不是導彈）時，由相容組件說明它是什麼：載著誰、屬於哪個陣營、
    /// 目標特性，以及被攔截時怎麼收場。來襲物本身的型別屬於別的 mod、無法實作 <see cref="IAirPayloadHolder"/> 或
    /// <see cref="IInterceptResolver"/> 時用這個（例如 Vehicle Framework 的 VehicleSkyfaller，見 FortifiedVF）。
    /// 以 <see cref="AirPayloadAdapters.Register"/> 註冊；沒有轉接器認得的來襲物照原本的規則處理。
    /// </summary>
    public interface IAirPayloadAdapter
    {
        /// <summary>這個轉接器負責 <paramref name="payload"/>（<see cref="AirDefenseTarget.Payload"/>，被收起的來襲物本身）。</summary>
        bool Handles(Thing payload);

        /// <summary>來襲物上的 pawn（判定陣營、攔截後處置）。</summary>
        IEnumerable<Pawn> PawnsAboard(Thing payload);

        /// <summary>來襲物的陣營；null 時改看乘員。</summary>
        Faction FactionOf(Thing payload);

        /// <summary>目標特性（雷達特徵、領域、末端攔截倍率）；null = 預設。</summary>
        AirTargetExtension TargetProps(Thing payload);

        /// <summary>警報裡的名稱；null 或空字串用來襲物的 def 名稱。</summary>
        string Label(Thing payload);

        /// <summary>
        /// 被攔截（<see cref="AirDefenseTarget.SpawnDebris(Map, IntVec3)"/> 或 <see cref="AirDefenseTarget.Discard"/>）時由它收場，
        /// 例如生成墜毀演出。回傳 true 表示已處理：須自己把來襲物從 <see cref="AirDefenseTarget.skyfaller"/> 取出，預設流程不再執行。
        /// <paramref name="debrisCell"/> 是預測的殘骸落點，沒有時為 <see cref="IntVec3.Invalid"/>。
        /// </summary>
        bool TryResolveIntercept(AirDefenseTarget target, Map map, IntVec3 debrisCell);
    }

    public static class AirPayloadAdapters
    {
        private static readonly List<IAirPayloadAdapter> adapters = new List<IAirPayloadAdapter>();

        /// <summary>同一個轉接器只會加一次。</summary>
        public static void Register(IAirPayloadAdapter adapter)
        {
            if (adapter != null && !adapters.Contains(adapter)) { adapters.Add(adapter); }
        }

        /// <summary>負責 <paramref name="payload"/> 的轉接器；沒有時回傳 null。</summary>
        public static IAirPayloadAdapter For(Thing payload)
        {
            if (payload == null || adapters.Count == 0) { return null; }
            for (int i = 0; i < adapters.Count; i++)
            {
                if (adapters[i].Handles(payload)) { return adapters[i]; }
            }
            return null;
        }
    }
}
