using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 飛彈平台的容器：容量（<see cref="IMissileRack.SpaceRemainingFor"/>）寫死在容器本身。
    ///
    /// 堆疊模組（Stack XXL 等）放寬 stackLimit 後，一個 Thing 可能是一整疊。原版搬運
    ///（<c>HaulAIUtility.HaulToContainerJob</c> 以 <see cref="GetCountCanAccept"/> 決定 job.count）、
    /// 我們自己的裝填工作或其他模組只要把整疊塞進來，就會超過容量。這裡在容器層把多出來的部分
    /// 從整疊分離出去：只收得下的枚數進容器，剩下的留在原本那疊（與原版「部分合併」相同的回傳語意）。
    /// </summary>
    public class MissileRackContainer : ThingOwner<Thing>
    {
        public MissileRackContainer() { }

        public MissileRackContainer(IThingHolder owner) : base(owner, oneStackOnly: false) { }

        /// <summary>剩餘枚數；擁有者不是飛彈平台時不設限。</summary>
        private int Space => owner is IMissileRack rack ? rack.SpaceRemainingFor(null) : int.MaxValue;

        public override int GetCountCanAccept(Thing item, bool canMergeWithExistingStacks = true)
            => Mathf.Min(base.GetCountCanAccept(item, canMergeWithExistingStacks), Space);

        public override bool TryAdd(Thing item, bool canMergeWithExistingStacks = true)
        {
            // 參數不合法的情況交給基底處理（含警告）。
            if (item == null || item.holdingOwner != null || Contains(item))
            {
                return base.TryAdd(item, canMergeWithExistingStacks);
            }
            int space = Space;
            if (space <= 0) { return false; }
            if (item.stackCount <= space) { return base.TryAdd(item, canMergeWithExistingStacks); }

            // 只收 space 枚；剩餘留在 item，回傳 false 讓呼叫者（TryTransferToContainer、TryAdd(item, count)）收回。
            Thing piece = item.SplitOff(space);
            if (!base.TryAdd(piece, canMergeWithExistingStacks) && !piece.Destroyed && piece.stackCount > 0 && !Contains(piece))
            {
                item.TryAbsorbStack(piece, respectStackLimit: false);
            }
            return false;
        }

        /// <summary>
        /// 舊存檔或未經容器上限放進來的超量導彈：多出的枚數從整疊分離，放在平台旁的地上。
        /// </summary>
        public void DropOverflow(IntVec3 near, Map map)
        {
            if (map == null || !(owner is IMissileRack rack)) { return; }
            int aiming = MapComponent_MissileLaunchQueue.AimingCountFor(rack.RackThing);
            int overflow = rack.StoredCount + aiming - rack.MaxStored;
            for (int i = Count - 1; i >= 0 && overflow > 0; i--)
            {
                Thing t = GetAt(i);
                int n = Mathf.Min(overflow, t.stackCount);
                if (TryDrop(t, near, map, ThingPlaceMode.Near, n, out _))
                {
                    overflow -= n;
                }
            }
        }
    }
}
