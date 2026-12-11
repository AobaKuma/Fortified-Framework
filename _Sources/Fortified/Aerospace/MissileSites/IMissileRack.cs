using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 「可以裝飛彈的平台」的抽象。存在的理由：飛彈平台有兩種實作——
    ///   1) <see cref="Building_MissileRack"/>：建築本身就是容器（IThingHolder 在建築上）；
    ///   2) <see cref="CompMissileRackStorage"/>：容器在 comp 上，掛在別種建築（例如
    ///      <see cref="Building_TurretGun"/> 的野戰防空砲）身上。
    /// 任務、ITab、自動填充都只依賴這組成員，不再寫死建築型別。
    /// </summary>
    public interface IMissileRack : IThingHolder, IStoreSettingsParent
    {
        /// <summary>平台本體（建築）。需要 Faction／Map／def 時用它，不要假設介面本身就是 Thing。</summary>
        Thing RackThing { get; }

        /// <summary>容量／量級／發射模式／渲染選項（可能為 null）。</summary>
        MissileRackExtension RackExt { get; }

        /// <summary>最大可存放數量。</summary>
        int MaxStored { get; }

        /// <summary>目前存放的飛彈。</summary>
        IReadOnlyList<Thing> HeldThings { get; }

        /// <summary>存放的飛彈枚數（以堆疊數計，不是 Thing 數）。</summary>
        int StoredCount { get; }

        bool Full { get; }

        /// <summary>渲染 comp（沒有則為 null）。</summary>
        CompMissileRackRenderer Renderer { get; }

        bool Accepts(Thing t);

        int SpaceRemainingFor(ThingDef def);
    }

    /// <summary>平台暫時不能裝彈（例如跑道頭上停著飛機）：<see cref="CompMissileRackStorage.Full"/> 視為已滿。</summary>
    public interface IMissileRackLoadGate
    {
        bool LoadBlocked { get; }
    }

    /// <summary>從任意 Thing 取得飛彈平台（建築自帶容器，或掛了 <see cref="CompMissileRackStorage"/> 的建築）。</summary>
    public static class MissileRackUtility
    {
        public static IMissileRack Of(Thing t)
        {
            if (t == null) { return null; }
            if (t is IMissileRack direct) { return direct; }
            return t.TryGetComp<CompMissileRackStorage>();
        }

        // 飛彈 def 的 stackLimit 都是 1，但堆疊模組（Stack XXL 等）放寬上限後，同一個 Thing 可能是一整疊，
        // 容器 TryAdd 也會把同種飛彈合併成一疊。以下兩個工具讓裝填與發射都以「枚」為單位。

        /// <summary>從儲存架搬往 <paramref name="target"/> 的數量：最多填滿剩餘空位，至少 1。</summary>
        public static int LoadCount(Thing missile, IMissileRack target)
            => Mathf.Clamp(target.SpaceRemainingFor(missile.def), 1, missile.stackCount);

        /// <summary>發射時消耗一枚；整疊直接 Remove＋Destroy 會把整疊當一發用掉。</summary>
        public static void ConsumeOne(Thing missile)
            => missile.SplitOff(1).Destroy(DestroyMode.Vanish);

        /// <summary>
        /// 升空用的朝向：垂直發射（<see cref="MissileLaunchMode.Vertical"/>）一律朝北（畫面上的「向上」），
        /// 不隨建築旋轉；其餘沿用建築朝向。讓可旋轉的垂直發射架（例如地面豎立發射架）不會把導彈橫著射出去。
        /// </summary>
        public static Rot4 LaunchRotationOf(Thing launcher)
        {
            if (launcher == null) { return Rot4.North; }
            MissileRackExtension ext = launcher.def.GetModExtension<MissileRackExtension>();
            return ext != null && ext.launchMode == MissileLaunchMode.Vertical ? Rot4.North : launcher.Rotation;
        }
    }
}
