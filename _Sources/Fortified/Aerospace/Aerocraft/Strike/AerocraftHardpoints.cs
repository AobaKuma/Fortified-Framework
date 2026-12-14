using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 掛點：每個掛點掛一枚飛彈物品（docs/固定翼UAV_出擊回收_實作計畫.md §4.2）。飛彈物品保管在 <see cref="CompAerocraft.Stores"/>，
    /// <see cref="AerocraftState.hardpoints"/> 記哪個掛點掛哪一枚。掛點編號依 <see cref="AerocraftExtension.hardpoints"/> 展開（count 個連號）。
    /// </summary>
    public static class AerocraftHardpoints
    {
        /// <summary>第 <paramref name="slot"/> 個掛點的規格；超出範圍為 null。</summary>
        public static AerocraftHardpointSpec SpecFor(AerocraftExtension ext, int slot) => SpecFor(ext, slot, out _);

        /// <summary>第 <paramref name="slot"/> 個掛點的規格，<paramref name="local"/> 是它在該規格 count 裡的順序（0 起）。</summary>
        public static AerocraftHardpointSpec SpecFor(AerocraftExtension ext, int slot, out int local)
        {
            local = -1;
            if (ext == null || slot < 0) { return null; }
            int n = 0;
            foreach (AerocraftHardpointSpec h in ext.hardpoints)
            {
                if (h == null) { continue; }
                if (slot < n + h.count) { local = slot - n; return h; }
                n += h.count;
            }
            return null;
        }

        /// <summary>掛點內容變了：停放中的建築型機體重畫（掛載物印在地圖網格上）。</summary>
        public static void NotifyChanged(CompAerocraft comp)
        {
            if (comp?.parent is Building b && b.Spawned) { b.DirtyMapMesh(b.Map); }
        }

        public static Thing StoreAt(CompAerocraft comp, int slot) => comp?.State.hardpoints.Find(h => h.slot == slot)?.store;

        public static AerocraftHardpoint PodAt(CompAerocraft comp, int slot) => comp?.State.hardpoints.Find(h => h.slot == slot && h.pod != null);

        /// <summary>掛點上的砲莢（依掛點編號）。</summary>
        public static IEnumerable<AerocraftHardpoint> Pods(CompAerocraft comp)
        {
            if (comp == null) { yield break; }
            foreach (AerocraftHardpoint h in comp.State.hardpoints.OrderBy(h => h.slot))
            {
                if (h.pod != null) { yield return h; }
            }
        }

        /// <summary>掛點上的武器砲莢（不含中繼莢艙）。</summary>
        public static IEnumerable<AerocraftHardpoint> WeaponPods(CompAerocraft comp) => Pods(comp).Where(h => h.pod.IsWeapon);

        /// <summary>還有彈藥的武器砲莢。</summary>
        public static IEnumerable<AerocraftHardpoint> ArmedPods(CompAerocraft comp) => WeaponPods(comp).Where(h => h.podPasses > 0);

        /// <summary>掛點上中繼莢艙的最大中繼距離（世界格）；沒有為 0。</summary>
        public static float RelayRange(CompAerocraft comp)
        {
            float r = 0f;
            foreach (AerocraftHardpoint h in Pods(comp)) { if (h.pod.IsRelay && h.pod.relayRangeTiles > r) { r = h.pod.relayRangeTiles; } }
            return r;
        }

        /// <summary>掛點上砲莢的一行說明：武器顯示剩餘趟數，中繼顯示距離。</summary>
        public static string PodStatus(AerocraftHardpoint h)
            => h.pod.IsWeapon ? "FFF.Aerocraft.Refit.PodPasses".Translate(h.podPasses, h.pod.passes).ToString()
                : "FFF.Aerocraft.Link.RelayPod".Translate(h.pod.relayRangeTiles.ToString("0.#")).ToString();

        /// <summary>這個掛點能不能裝 <paramref name="pod"/>：掛點接受砲莢、空著。</summary>
        public static bool CanMountPod(CompAerocraft comp, AerocraftWeaponPodDef pod, int slot, out string reason)
        {
            reason = null;
            AerocraftHardpointSpec spec = SpecFor(comp?.Ext, slot);
            if (spec == null || pod == null) { reason = "FFF.Aerocraft.Arm.NoSlot".Translate(); return false; }
            if (!spec.acceptsPods) { reason = "FFF.Aerocraft.Pod.NotAccepted".Translate(); return false; }
            if (StoreAt(comp, slot) != null || PodAt(comp, slot) != null) { reason = "FFF.Aerocraft.Arm.SlotTaken".Translate(); return false; }
            return true;
        }

        /// <summary>直接裝上砲莢並裝滿彈藥（不用物品；開發與測試用，整補走 <see cref="MountPodItem"/>）。</summary>
        public static bool MountPod(CompAerocraft comp, AerocraftWeaponPodDef pod, int slot, out string reason)
        {
            if (!CanMountPod(comp, pod, slot, out reason)) { return false; }
            comp.State.hardpoints.RemoveAll(h => h.slot == slot);
            comp.State.hardpoints.Add(new AerocraftHardpoint { slot = slot, pod = pod, podPasses = pod.passes });
            NotifyChanged(comp);
            return true;
        }

        /// <summary>
        /// 整補裝上砲莢：<paramref name="item"/> 是砲莢物品（<see cref="AerocraftWeaponPodDef.itemDef"/> 為 null 時傳 null），收進機體容器。
        /// 要補彈藥的砲莢裝上時是空的。
        /// </summary>
        public static bool MountPodItem(CompAerocraft comp, AerocraftWeaponPodDef pod, Thing item, int slot, out string reason)
        {
            if (!CanMountPod(comp, pod, slot, out reason)) { return false; }
            if ((pod.itemDef != null) != (item != null) || (item != null && item.def != pod.itemDef)) { reason = "FFF.Aerocraft.Arm.Failed".Translate(); return false; }
            Thing one = item;
            if (item != null && (one = Stow(comp, item)) == null) { reason = "FFF.Aerocraft.Arm.Failed".Translate(); return false; }
            comp.State.hardpoints.RemoveAll(h => h.slot == slot);
            comp.State.hardpoints.Add(new AerocraftHardpoint { slot = slot, pod = pod, podItem = one, podPasses = pod.NeedsAmmo ? 0 : pod.passes });
            NotifyChanged(comp);
            return true;
        }

        /// <summary>
        /// 拆下砲莢：回傳砲莢物品（沒有物品的砲莢為 null），<paramref name="ammo"/> 是剩餘彈藥還原成的物品（沒有為 null）。呼叫端負責放到地上。
        /// </summary>
        public static Thing TakePod(CompAerocraft comp, int slot, out Thing ammo)
        {
            ammo = null;
            AerocraftHardpoint h = comp?.State.hardpoints.Find(x => x.slot == slot && x.pod != null);
            if (h == null) { return null; }
            comp.State.hardpoints.Remove(h);
            NotifyChanged(comp);
            if (h.pod.NeedsAmmo && h.podPasses > 0)
            {
                ammo = ThingMaker.MakeThing(h.pod.ammoDef);
                ammo.stackCount = h.podPasses * h.pod.ammoPerPass;
            }
            Thing item = h.podItem;
            if (item != null && comp.Stores.Contains(item)) { comp.Stores.Remove(item); }
            return item;
        }

        /// <summary>拆下砲莢，不留物品（開發與測試用）。</summary>
        public static bool UnmountPod(CompAerocraft comp, int slot)
        {
            if (PodAt(comp, slot) == null) { return false; }
            TakePod(comp, slot, out Thing ammo)?.Destroy();
            ammo?.Destroy();
            return true;
        }

        /// <summary>這個砲莢還要補幾個彈藥物品才滿。</summary>
        public static int AmmoNeeded(AerocraftHardpoint h) => h?.pod != null && h.pod.NeedsAmmo ? Mathf.Max(0, h.pod.passes - h.podPasses) * h.pod.ammoPerPass : 0;

        /// <summary>補彈：<paramref name="ammo"/> 堆裡取整趟的量，回傳用掉的數量。</summary>
        public static int LoadPodAmmo(AerocraftHardpoint h, Thing ammo)
        {
            if (h?.pod == null || !h.pod.NeedsAmmo || ammo == null || ammo.def != h.pod.ammoDef) { return 0; }
            int passes = Mathf.Min(h.pod.passes - h.podPasses, ammo.stackCount / h.pod.ammoPerPass);
            if (passes <= 0) { return 0; }
            int used = passes * h.pod.ammoPerPass;
            h.podPasses += passes;
            ammo.SplitOff(used).Destroy();
            return used;
        }

        /// <summary>機體的掛點總數。</summary>
        public static int SlotCount(AerocraftExtension ext)
        {
            int n = 0;
            if (ext?.hardpoints == null) { return 0; }
            foreach (AerocraftHardpointSpec h in ext.hardpoints) { n += Mathf.Max(0, h?.count ?? 0); }
            return n;
        }

        /// <summary>補滿所有不需要彈藥物品的砲莢（要彈藥的由殖民者補）。</summary>
        public static void RefillPods(CompAerocraft comp)
        {
            foreach (AerocraftHardpoint h in Pods(comp))
            {
                if (!h.pod.NeedsAmmo) { h.podPasses = h.pod.passes; }
            }
        }

        /// <summary>掛點上現有的飛彈（依掛點編號）。</summary>
        public static IEnumerable<AerocraftHardpoint> Loaded(CompAerocraft comp)
        {
            if (comp == null) { yield break; }
            foreach (AerocraftHardpoint h in comp.State.hardpoints.OrderBy(h => h.slot))
            {
                if (h.store != null && !h.store.Destroyed) { yield return h; }
            }
        }

        public static int LoadedCount(CompAerocraft comp) => Loaded(comp).Count();

        /// <summary>這枚飛彈物品本身能不能掛在飛行器上（不看掛點是否有空）。</summary>
        public static bool IsAirLaunchable(Thing missile)
        {
            MissileBodyDef body = MissileItemExtension.BodyOf(missile);
            return body != null && body.AirLaunchable && MissileItemExtension.ConfigFor(missile) != null;
        }

        /// <summary>這架飛行器有沒有任何掛點收這個彈體（不看掛點是否有空）。</summary>
        public static bool AnyHardpointAccepts(AerocraftExtension ext, MissileBodyDef body)
            => ext?.hardpoints != null && ext.hardpoints.Any(h => h != null && h.Accepts(body));

        /// <summary>這枚飛彈能不能掛在第 <paramref name="slot"/> 個掛點的規格上（不看掛點上有沒有東西、研究）。</summary>
        public static bool SlotAccepts(AerocraftExtension ext, Thing missile, int slot)
            => IsAirLaunchable(missile) && SpecFor(ext, slot) is AerocraftHardpointSpec spec && spec.Accepts(MissileItemExtension.BodyOf(missile));

        /// <summary>掛上去有用：對地彈，或能空對空的攔截彈。</summary>
        public static bool IsUsableFromAir(Thing missile)
            => IsAirLaunchable(missile) && (MissileRoleExtension.CanStrike(missile) || WorldObject_Aerocraft.CanAirToAir(missile));

        /// <summary>這枚飛彈能不能掛到第 <paramref name="slot"/> 個掛點。</summary>
        public static bool CanMount(CompAerocraft comp, Thing missile, int slot, out string reason)
        {
            reason = null;
            AerocraftHardpointSpec spec = SpecFor(comp?.Ext, slot);
            if (spec == null) { reason = "FFF.Aerocraft.Arm.NoSlot".Translate(); return false; }
            if (StoreAt(comp, slot) != null || PodAt(comp, slot) != null) { reason = "FFF.Aerocraft.Arm.SlotTaken".Translate(); return false; }
            if (!IsAirLaunchable(missile))
            {
                reason = "FFF.Aerocraft.Arm.NotAirLaunchable".Translate(missile?.LabelShort ?? "?");
                return false;
            }
            MissileBodyDef body = MissileItemExtension.BodyOf(missile);
            if (!spec.Accepts(body)) { reason = "FFF.Aerocraft.Arm.WrongSize".Translate(body.sizeClass?.label ?? body.label); return false; }
            return true;
        }

        /// <summary>第一個能掛這枚飛彈的空掛點；沒有為 -1。</summary>
        public static int FirstFreeSlotFor(CompAerocraft comp, Thing missile)
        {
            int slots = comp?.Ext?.HardpointCount ?? 0;
            for (int i = 0; i < slots; i++)
            {
                if (CanMount(comp, missile, i, out _)) { return i; }
            }
            return -1;
        }

        public static bool HasFreeSlot(CompAerocraft comp)
        {
            int slots = comp?.Ext?.HardpointCount ?? 0;
            for (int i = 0; i < slots; i++)
            {
                if (SpecFor(comp.Ext, i) is AerocraftHardpointSpec spec && spec.AcceptsMissiles && StoreAt(comp, i) == null && PodAt(comp, i) == null) { return true; }
            }
            return false;
        }

        /// <summary>從 <paramref name="thing"/>（地圖上或任何容器裡）取一個收進機體容器。不和已掛的同類物品疊在一起：每個掛點要對應自己的那一個。</summary>
        private static Thing Stow(CompAerocraft comp, Thing thing)
        {
            // 只剩一個時 SplitOff 會自己離開地圖或原容器。
            Thing one = thing.SplitOff(1);
            return comp.Stores.TryAdd(one, canMergeWithExistingStacks: false) ? one : null;
        }

        /// <summary>
        /// 掛上一枚（堆疊只取一枚）。飛彈可以在地圖上、在任何容器裡（小人手上、彈架）。成功回傳掛上的那一枚。
        /// </summary>
        public static Thing Mount(CompAerocraft comp, Thing missile, int slot, out string reason)
        {
            if (!CanMount(comp, missile, slot, out reason)) { return null; }
            Thing one = Stow(comp, missile);
            if (one == null) { reason = "FFF.Aerocraft.Arm.Failed".Translate(); return null; }
            comp.State.hardpoints.RemoveAll(h => h.slot == slot);
            comp.State.hardpoints.Add(new AerocraftHardpoint { slot = slot, store = one });
            NotifyChanged(comp);
            return one;
        }

        /// <summary>從掛點取下（不放到任何地方：呼叫端負責交給下一個保管者或銷毀）。</summary>
        public static Thing Unmount(CompAerocraft comp, int slot)
        {
            AerocraftHardpoint h = comp?.State.hardpoints.Find(x => x.slot == slot && x.pod == null);
            if (h == null) { return null; }
            comp.State.hardpoints.Remove(h);
            NotifyChanged(comp);
            Thing t = h.store;
            if (t != null && comp.Stores.Contains(t)) { comp.Stores.Remove(t); }
            return t;
        }

        /// <summary>把所有掛點上的飛彈放到地上（<paramref name="cell"/> 附近）。回傳放下的數量。</summary>
        public static int DropAll(CompAerocraft comp, IntVec3 cell, Map map)
        {
            int n = 0;
            foreach (AerocraftHardpoint h in Loaded(comp).ToList())
            {
                Thing t = Unmount(comp, h.slot);
                if (t != null && GenPlace.TryPlaceThing(t, cell, map, ThingPlaceMode.Near)) { n++; }
            }
            return n;
        }

        /// <summary>同一種彈（彈體＋零件相同）的分組鍵。</summary>
        public static string GroupKey(Thing missile) => StrikeRoundUtility.GroupKey(MissileItemExtension.ConfigFor(missile), missile);

        public static string GroupLabel(Thing missile) => StrikeRoundUtility.GroupLabel(MissileItemExtension.ConfigFor(missile), missile);

        private static List<ThingDef> missileDefs;

        /// <summary>可能是飛彈物品的 ThingDef（有裝配設定或宣告了彈體）。</summary>
        public static List<ThingDef> MissileItemDefs => missileDefs ??= DefDatabase<ThingDef>.AllDefsListForReading
            .Where(d => d.category == ThingCategory.Item && (d.HasComp(typeof(CompMissileConfig)) || d.HasModExtension<MissileItemExtension>()))
            .ToList();

        /// <summary>地圖上（地面與玩家的純儲存彈架裡）可以掛上飛行器而且有用（對地或空對空）的飛彈。</summary>
        public static IEnumerable<Thing> AvailableOnMap(Map map)
        {
            if (map == null) { yield break; }
            foreach (ThingDef d in MissileItemDefs)
            {
                foreach (Thing t in map.listerThings.ThingsOfDef(d))
                {
                    if (t.Spawned && IsUsableFromAir(t)) { yield return t; }
                }
            }
            IReadOnlyList<IMissileRack> racks = MapComponent_MissileRacks.For(map)?.Racks;
            if (racks == null) { yield break; }
            for (int i = 0; i < racks.Count; i++)
            {
                Thing b = racks[i].RackThing;
                if (b == null || !b.Spawned || b.Faction != Faction.OfPlayer || WorkGiver_LoadMissileLauncher.IsLauncher(b) || b is Building_AerocraftLauncher) { continue; }
                foreach (Thing t in racks[i].HeldThings)
                {
                    if (IsUsableFromAir(t)) { yield return t; }
                }
            }
        }
    }
}
