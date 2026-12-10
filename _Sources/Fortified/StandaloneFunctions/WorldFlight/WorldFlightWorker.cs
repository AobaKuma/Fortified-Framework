using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    // 飛行條件。CompProperties_WorldFlight.workers 可以疊多個，全部都要通過才能起飛：
    // 最大距離取所有 worker 的最小值，起飛時每個 worker 依實際距離各自扣成本。
    // 外部模組繼承這個類別，就能加上自己的前置需求（例如電力、特定基因、研究）。
    public abstract class WorldFlightWorker
    {
        public virtual IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            yield break;
        }

        /// <summary>和距離無關的起飛條件（含「連最短距離都付不起」）。</summary>
        public virtual AcceptanceReport CanFly(Pawn pawn, ThingWithComps item) => true;

        /// <summary>這個條件允許的最大飛行距離（大地圖格數）。</summary>
        public virtual int MaxDistance(Pawn pawn, ThingWithComps item) => int.MaxValue;

        /// <summary>選目的地時顯示的成本；null 表示不顯示。</summary>
        public virtual string CostLabel(Pawn pawn, ThingWithComps item, int distance) => null;

        /// <summary>起飛時扣除成本；此時飛行者還在地圖上。</summary>
        public virtual void PayCost(Pawn pawn, ThingWithComps item, int distance)
        {
        }

        /// <summary>附加到指令說明的條件說明；null 表示不顯示。</summary>
        public virtual string ExtraDescription(Pawn pawn, ThingWithComps item) => null;

        // ── 一起起飛（地圖上多選後按飛行指令，WorldFlightGroup）──────────────
        // members 是帶著同一種飛行物品（同一組 workers）的所有飛行者，至少一人。
        // 預設每人各算各的；要讓全隊共用成本的 worker 覆寫這幾個方法。只有一人時結果應該和單人版本相同。

        /// <summary>一起起飛時每個成員自己的條件。預設和 CanFly 相同；成本由全隊分攤的 worker 在這裡只查個人條件，成本改在 CanGroupFly 查。</summary>
        public virtual AcceptanceReport CanFlyInGroup(Pawn pawn, ThingWithComps item) => CanFly(pawn, item);

        /// <summary>一起起飛時全隊的條件。</summary>
        public virtual AcceptanceReport CanGroupFly(IReadOnlyList<CompWorldFlight> members) => true;

        /// <summary>一起起飛時全隊的最大距離。預設取每個成員各自上限的最小值。</summary>
        public virtual int GroupMaxDistance(IReadOnlyList<CompWorldFlight> members)
        {
            int max = int.MaxValue;
            for (int i = 0; i < members.Count; i++)
            {
                max = Mathf.Min(max, MaxDistance(members[i].Holder, members[i].parent));
            }
            return max;
        }

        /// <summary>一起起飛時選目的地顯示的成本。預設顯示第一位成員的（每人的成本相同）。</summary>
        public virtual string GroupCostLabel(IReadOnlyList<CompWorldFlight> members, int distance)
        {
            return CostLabel(members[0].Holder, members[0].parent, distance);
        }

        /// <summary>一起起飛時扣除成本，此時全員還在地圖上。預設每人各付各的。</summary>
        public virtual void PayGroupCost(IReadOnlyList<CompWorldFlight> members, int distance)
        {
            for (int i = 0; i < members.Count; i++)
            {
                PayCost(members[i].Holder, members[i].parent, distance);
            }
        }

        /// <summary>附加到地圖上飛行指令說明、關於一起起飛的說明；null 表示不顯示。</summary>
        public virtual string GroupDescription() => null;

        protected static int DistanceAffordable(float budget, float baseCost, float costPerTile)
        {
            if (costPerTile <= 0f)
            {
                return budget >= baseCost ? int.MaxValue : -1;
            }
            float left = budget - baseCost;
            return left < 0f ? -1 : Mathf.FloorToInt(left / costPerTile + 0.0001f);
        }
    }

    // 需要靈能連結；飛行距離換算成靈能熵，最大距離由剩餘的熵容量決定。
    // 熵會乘上飛行者的 PsychicEntropyGain，和原版施放靈能時一樣。
    public class WorldFlightWorker_PsychicEntropy : WorldFlightWorker
    {
        public int minPsylinkLevel = 1;
        public float baseEntropy = 0f;
        public float entropyPerTile = 5f;
        /// <summary>允許超過熵上限（會進入過載），此時不限制距離。</summary>
        public bool allowOverLimit = false;

        private float RawCost(int distance) => baseEntropy + entropyPerTile * distance;

        private static float Gain(Pawn pawn) => pawn.GetStatValue(StatDefOf.PsychicEntropyGain);

        public override AcceptanceReport CanFly(Pawn pawn, ThingWithComps item)
        {
            if (pawn.psychicEntropy == null || pawn.GetPsylinkLevel() < minPsylinkLevel)
            {
                return "FFF.WorldFlight.NeedPsylink".Translate(minPsylinkLevel);
            }
            if (!allowOverLimit && pawn.psychicEntropy.WouldOverflowEntropy(RawCost(0) * Gain(pawn)))
            {
                return "FFF.WorldFlight.NotEnoughEntropy".Translate();
            }
            return true;
        }

        public override int MaxDistance(Pawn pawn, ThingWithComps item)
        {
            if (allowOverLimit || pawn.psychicEntropy == null)
            {
                return int.MaxValue;
            }
            float gain = Gain(pawn);
            float room = pawn.psychicEntropy.MaxEntropy - pawn.psychicEntropy.EntropyValue;
            return DistanceAffordable(room, baseEntropy * gain, entropyPerTile * gain);
        }

        public override string CostLabel(Pawn pawn, ThingWithComps item, int distance)
        {
            return "FFF.WorldFlight.EntropyCost".Translate((RawCost(distance) * Gain(pawn)).ToString("0.#"));
        }

        public override void PayCost(Pawn pawn, ThingWithComps item, int distance)
        {
            // 範圍已在選目的地時檢查過，這裡一定要扣到
            pawn.psychicEntropy?.TryAddEntropy(RawCost(distance), item, scale: true, overLimit: true);
        }

        public override string ExtraDescription(Pawn pawn, ThingWithComps item)
        {
            return "FFF.WorldFlight.EntropyDesc".Translate(minPsylinkLevel, entropyPerTile.ToString("0.#"));
        }

        // ── 一起起飛：全隊分攤靈能熵 ──
        // 全隊的熵（每人一份 RawCost）按各人剩餘熵容量的比例分給每個人，所以每個人加上的熵佔自己剩餘容量的比例
        // 都相同；能飛多遠由全員平均的剩餘容量決定。比較和分配都用乘上 PsychicEntropyGain 之前的量，
        // 加到身上時再乘上各自的增益，所以只有一人時和單獨飛行相同。

        /// <summary>增益過小（或為 0）時的下限，避免除以零；這種人等於能替全隊吸收很多熵。</summary>
        private const float MinGain = 0.01f;

        /// <summary>這個人還能承受多少（乘上增益前的）熵。</summary>
        private static float RawRoom(Pawn pawn)
        {
            Pawn_PsychicEntropyTracker tracker = pawn.psychicEntropy;
            if (tracker == null)
            {
                return 0f;
            }
            return Mathf.Max(0f, tracker.MaxEntropy - tracker.EntropyValue) / Mathf.Max(Gain(pawn), MinGain);
        }

        private static float TotalRawRoom(IReadOnlyList<CompWorldFlight> members)
        {
            float total = 0f;
            for (int i = 0; i < members.Count; i++)
            {
                total += RawRoom(members[i].Holder);
            }
            return total;
        }

        public override AcceptanceReport CanFlyInGroup(Pawn pawn, ThingWithComps item)
        {
            if (pawn.psychicEntropy == null || pawn.GetPsylinkLevel() < minPsylinkLevel)
            {
                return "FFF.WorldFlight.NeedPsylink".Translate(minPsylinkLevel);
            }
            return true;
        }

        public override AcceptanceReport CanGroupFly(IReadOnlyList<CompWorldFlight> members)
        {
            if (!allowOverLimit && GroupMaxDistance(members) < 0)
            {
                return "FFF.WorldFlight.NotEnoughEntropy".Translate();
            }
            return true;
        }

        public override int GroupMaxDistance(IReadOnlyList<CompWorldFlight> members)
        {
            if (allowOverLimit)
            {
                return int.MaxValue;
            }
            return DistanceAffordable(TotalRawRoom(members) / members.Count, baseEntropy, entropyPerTile);
        }

        public override string GroupCostLabel(IReadOnlyList<CompWorldFlight> members, int distance)
        {
            if (members.Count == 1)
            {
                return CostLabel(members[0].Holder, members[0].parent, distance);
            }
            float room = TotalRawRoom(members);
            float share = room > 0f ? RawCost(distance) * members.Count / room : 1f;
            return "FFF.WorldFlight.EntropyCostGroup".Translate(share.ToStringPercent());
        }

        public override void PayGroupCost(IReadOnlyList<CompWorldFlight> members, int distance)
        {
            // 先算好每個人的份額再加，加熵會改變剩餘容量
            float total = RawCost(distance) * members.Count;
            float[] rooms = new float[members.Count];
            float room = 0f;
            for (int i = 0; i < members.Count; i++)
            {
                rooms[i] = RawRoom(members[i].Holder);
                room += rooms[i];
            }
            for (int i = 0; i < members.Count; i++)
            {
                // 全員都沒有剩餘容量（只有 allowOverLimit 才會到這裡）時平分
                float amount = room > 0f ? total * rooms[i] / room : total / members.Count;
                members[i].Holder.psychicEntropy?.TryAddEntropy(amount, members[i].parent, scale: true, overLimit: true);
            }
        }

        public override string GroupDescription()
        {
            return "FFF.WorldFlight.EntropyGroupDesc".Translate();
        }
    }

    // 物品本身要裝填，依飛行距離消耗次數。裝填與自動補充由原版處理。支援兩種充能來源：
    //   服裝：CompApparelReloadable（原版跳躍背包那套）。
    //   裝備：CompEquippableAbilityReloadable（充能存在它的能力上）。原版的自動裝填只認主手裝備本身是
    //   IReloadableComp 的情況，所以掛在武器上的 CompApparelReloadable（例如 FFF 的 CompProperties_WeaponReloadable）
    //   能扣次數，但不會被裝填。
    public class WorldFlightWorker_Reloadable : WorldFlightWorker
    {
        public int baseCharges = 1;
        public float chargesPerTile = 1f;

        private int Cost(int distance) => baseCharges + Mathf.CeilToInt(chargesPerTile * distance);

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            CompProperties_ApparelReloadable apparelProps = parentDef.GetCompProperties<CompProperties_ApparelReloadable>();
            CompProperties_EquippableAbilityReloadable abilityProps = parentDef.GetCompProperties<CompProperties_EquippableAbilityReloadable>();
            if (apparelProps == null && abilityProps == null)
            {
                yield return "WorldFlightWorker_Reloadable needs CompProperties_ApparelReloadable (apparel) or CompProperties_EquippableAbilityReloadable (equipment).";
            }
            if (apparelProps != null && apparelProps.destroyOnEmpty)
            {
                yield return "WorldFlightWorker_Reloadable: destroyOnEmpty would destroy the item during takeoff.";
            }
            if (apparelProps != null && !parentDef.IsApparel)
            {
                yield return "WorldFlightWorker_Reloadable: CompApparelReloadable on equipment is never reloaded by vanilla; use CompProperties_EquippableAbilityReloadable.";
            }
        }

        private static bool TryGetCharges(ThingWithComps item, out int remaining)
        {
            CompApparelReloadable apparel = item.GetComp<CompApparelReloadable>();
            if (apparel != null)
            {
                remaining = apparel.RemainingCharges;
                return true;
            }
            CompEquippableAbilityReloadable ability = item.GetComp<CompEquippableAbilityReloadable>();
            if (ability?.AbilityForReading != null)
            {
                remaining = ability.RemainingCharges;
                return true;
            }
            remaining = 0;
            return false;
        }

        private static void Consume(ThingWithComps item, int count)
        {
            CompApparelReloadable apparel = item.GetComp<CompApparelReloadable>();
            if (apparel != null)
            {
                for (int i = 0; i < count && apparel.RemainingCharges > 0; i++)
                {
                    apparel.UsedOnce();
                }
                return;
            }
            CompEquippableAbilityReloadable ability = item.GetComp<CompEquippableAbilityReloadable>();
            if (ability?.AbilityForReading != null)
            {
                ability.RemainingCharges = Mathf.Max(0, ability.RemainingCharges - count);
                // 原版在充能歸零時由這裡開始 replenishAfterCooldown 的倒數
                ability.UsedOnce();
            }
        }

        public override AcceptanceReport CanFly(Pawn pawn, ThingWithComps item)
        {
            if (!TryGetCharges(item, out int remaining))
            {
                return false;
            }
            if (remaining < Cost(0))
            {
                return "FFF.WorldFlight.NotEnoughCharges".Translate(item.LabelShort);
            }
            return true;
        }

        public override int MaxDistance(Pawn pawn, ThingWithComps item)
        {
            // 剩餘次數減基本成本是整數，所以 floor 出來的距離在 Cost() 取 Ceil 之後也一定付得起
            return TryGetCharges(item, out int remaining) ? DistanceAffordable(remaining, baseCharges, chargesPerTile) : -1;
        }

        public override string CostLabel(Pawn pawn, ThingWithComps item, int distance)
        {
            return TryGetCharges(item, out int remaining) ? "FFF.WorldFlight.ChargeCost".Translate(Cost(distance), remaining).ToString() : null;
        }

        public override void PayCost(Pawn pawn, ThingWithComps item, int distance)
        {
            Consume(item, Cost(distance));
        }

        public override string ExtraDescription(Pawn pawn, ThingWithComps item)
        {
            return "FFF.WorldFlight.ChargeDesc".Translate(baseCharges, chargesPerTile.ToString("0.##"));
        }
    }
}
