using System.Collections.Generic;
using System.Linq;
using Verse;
using Verse.AI.Group;

namespace Fortified;

/// <summary>
/// 清掉沒有成員的集群（Lord）。原版只在集群失去小人或建築時檢查 ShouldExist，所以「建立後從沒拿到成員」或
/// 「成員被別的模組用 RemovePawn 直接搬走」的集群會永遠留著；每個都要 LordTick，找工作時也要逐一檢查。
/// 這裡定期用原版自己的 ShouldExist／Destroy 收掉它們，讀檔後也立刻掃一次，已經累積的存檔也會恢復。
/// Removes lords with no members. Vanilla only checks ShouldExist when a lord loses a pawn or building, so a lord that
/// never got members, or whose pawns another mod moved out with RemovePawn, lives forever and is ticked and scanned
/// every tick. This sweeps them with vanilla's own ShouldExist/Destroy, also right after loading so bloated saves recover.
/// </summary>
public class GameComponent_EmptyLordSweeper : GameComponent
{
    private const int SweepInterval = 2500;

    private bool sweepAfterLoad;

    public GameComponent_EmptyLordSweeper(Game game)
    {
    }

    public override void LoadedGame()
    {
        base.LoadedGame();
        sweepAfterLoad = true;
    }

    public override void GameComponentTick()
    {
        // 讀檔後的第一個 tick 才掃：此時地圖、任務與延遲生成都已就緒。
        // Sweep on the first tick after loading, once maps, quests and deferred spawns are all in place.
        if (!sweepAfterLoad && Find.TickManager.TicksGame % SweepInterval != 0) return;
        sweepAfterLoad = false;
        SweepAllMaps();
    }

    public static int SweepAllMaps()
    {
        Dictionary<string, int> removedByJob = null;
        int removed = 0;
        foreach (Map map in Find.Maps)
        {
            List<Lord> lords = map.lordManager?.lords;
            if (lords == null) continue;
            for (int i = lords.Count - 1; i >= 0; i--)
            {
                Lord lord = lords[i];
                if (lord == null || lord.ownedPawns.Count > 0 || lord.LordJob == null || lord.ShouldExist) continue;
                string job = lord.LordJob.GetType().Name;
                lord.Destroy();
                removed++;
                removedByJob ??= new Dictionary<string, int>();
                removedByJob.TryGetValue(job, out int count);
                removedByJob[job] = count + 1;
            }
        }
        if (removed > 0)
        {
            string detail = string.Join(", ", removedByJob.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} x{kv.Value}"));
            Log.Message($"[FFF] Removed {removed} empty lord(s): {detail}");
        }
        return removed;
    }
}
