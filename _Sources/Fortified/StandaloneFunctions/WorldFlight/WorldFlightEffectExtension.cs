using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 大地圖飛行起飛／降落 skyfaller 的演出設定，掛在 skyfaller 的 ThingDef 上。沒有掛時和預設行為相同。
    /// 軌跡（速度、高度、角度、時長、音效、陰影、鏡頭震動）仍由 skyfaller 欄位決定；這裡管軌跡以外的效果。
    /// 曲線的 x 都是 skyfaller 的 TimeInAnimation，和 zPositionCurve 相同：起飛、降落都是 0→1
    /// （起飛在 ticksToImpactRange 的地面等待期間略小於 0；SimpleCurve 超出範圍取端點值）。
    /// </summary>
    public class WorldFlightEffectExtension : DefModExtension
    {
        /// <summary>飛行中持續產生的 fleck。null = 預設排氣（火光＋煙）；空清單 = 不產生。</summary>
        public List<WorldFlightFleck> flecks;

        /// <summary>飛行中持續維持的 effecter，跟著飛行者的位置。</summary>
        public EffecterDef flightEffecter;

        /// <summary>skyfaller 出現時在地面格子播一次（起飛：起飛點；降落：落點，開始下降時）。</summary>
        public EffecterDef spawnEffecter;

        /// <summary>降落著地時在落點播一次（只對降落有效）。</summary>
        public EffecterDef impactEffecter;

        /// <summary>降落著地時保留原版運輸艙的塵土與閃光。</summary>
        public bool vanillaImpactEffects = true;

        /// <summary>把 skyfaller 的旋轉（rotationCurve、rotateGraphicTowardsDirection）套用到飛行者身上。</summary>
        public bool rotatePawn = false;

        /// <summary>額外的飛行者旋轉角度（度）。</summary>
        public SimpleCurve pawnRotationCurve;

        /// <summary>飛行者的繪製縮放。</summary>
        public SimpleCurve pawnScaleCurve;

        public bool TransformsPawn => rotatePawn || pawnRotationCurve != null || pawnScaleCurve != null;

        public override IEnumerable<string> ConfigErrors()
        {
            foreach (string error in base.ConfigErrors())
            {
                yield return error;
            }
            if (flecks != null)
            {
                foreach (WorldFlightFleck fleck in flecks)
                {
                    if (fleck?.fleckDef == null)
                    {
                        yield return "WorldFlightEffectExtension: a fleck entry has no fleckDef.";
                    }
                }
            }
        }
    }

    public class WorldFlightFleck
    {
        public FleckDef fleckDef;

        /// <summary>每幾個 tick 產生一次。</summary>
        public int interval = 2;

        /// <summary>每次產生的數量。</summary>
        public int count = 1;

        public FloatRange scale = FloatRange.One;

        /// <summary>相對於飛行者（或地面格子）的位移，世界座標（x 右、z 上）。</summary>
        public Vector3 offset = Vector3.zero;

        /// <summary>在地面的起飛／落點格子產生，而不是跟著飛行者。</summary>
        public bool atGround = false;

        /// <summary>只在 TimeInAnimation 落在這個範圍時產生。</summary>
        public FloatRange timeRange = new FloatRange(0f, 1f);

        public FloatRange velocityAngle = FloatRange.Zero;
        public FloatRange velocitySpeed = FloatRange.Zero;
        public FloatRange rotationRate = FloatRange.Zero;
        public FloatRange rotation = FloatRange.Zero;
    }

    /// <summary>容器裡飛行者的繪製變形；由起飛／降落 skyfaller 實作，給 PawnRenderer 補丁查詢。</summary>
    public interface IWorldFlightPawnTransform
    {
        bool TryGetPawnTransform(out float extraAngle, out float scale);
    }

    // 每個起飛／降落 skyfaller 各帶一份，處理 fleck、effecter 與飛行者變形。
    internal class WorldFlightPresentation
    {
        private static readonly WorldFlightEffectExtension Default = new WorldFlightEffectExtension();

        private readonly Skyfaller owner;
        private WorldFlightEffectExtension ext;
        private Effecter flightEffecter;

        public WorldFlightPresentation(Skyfaller owner)
        {
            this.owner = owner;
        }

        public WorldFlightEffectExtension Ext => ext ??= owner.def.GetModExtension<WorldFlightEffectExtension>() ?? Default;

        public void Notify_Spawned(Map map, bool respawningAfterLoad)
        {
            if (!respawningAfterLoad && Ext.spawnEffecter != null)
            {
                Ext.spawnEffecter.SpawnMaintained(owner.Position, map);
            }
        }

        public void Notify_Impact(Map map)
        {
            if (Ext.impactEffecter != null && map != null)
            {
                Ext.impactEffecter.SpawnMaintained(owner.Position, map);
            }
        }

        public void Tick(Vector3 flightPos, float timeInAnimation)
        {
            Map map = owner.Map;
            if (map == null)
            {
                return;
            }
            if (Ext.flecks == null)
            {
                if (owner.IsHashIntervalTick(2))
                {
                    WorldFlightUtility.ThrowExhaust(flightPos, map);
                }
            }
            else
            {
                for (int i = 0; i < Ext.flecks.Count; i++)
                {
                    WorldFlightFleck fleck = Ext.flecks[i];
                    if (fleck?.fleckDef == null || !owner.IsHashIntervalTick(Mathf.Max(1, fleck.interval)) || !fleck.timeRange.Includes(timeInAnimation))
                    {
                        continue;
                    }
                    Vector3 origin = fleck.atGround ? owner.Position.ToVector3Shifted() : flightPos;
                    for (int n = 0; n < fleck.count; n++)
                    {
                        ThrowFleck(fleck, origin + fleck.offset, map);
                    }
                }
            }
            if (Ext.flightEffecter != null)
            {
                flightEffecter ??= Ext.flightEffecter.Spawn();
                flightEffecter.offset = flightPos - owner.DrawPos;
                flightEffecter.EffectTick(owner, TargetInfo.Invalid);
            }
        }

        public void Cleanup()
        {
            flightEffecter?.Cleanup();
            flightEffecter = null;
        }

        private static void ThrowFleck(WorldFlightFleck fleck, Vector3 pos, Map map)
        {
            if (!pos.ShouldSpawnMotesAt(map))
            {
                return;
            }
            FleckCreationData data = FleckMaker.GetDataStatic(pos, map, fleck.fleckDef, fleck.scale.RandomInRange);
            data.rotation = fleck.rotation.RandomInRange;
            data.rotationRate = fleck.rotationRate.RandomInRange;
            data.velocityAngle = fleck.velocityAngle.RandomInRange;
            data.velocitySpeed = fleck.velocitySpeed.RandomInRange;
            map.flecks.CreateFleck(data);
        }

        /// <param name="skyfallerRotation">skyfaller 本身的額外旋轉（GetDrawPositionAndRotation 的 extraRotation）。</param>
        public bool TryGetPawnTransform(float skyfallerRotation, float timeInAnimation, out float extraAngle, out float scale)
        {
            WorldFlightEffectExtension e = Ext;
            extraAngle = 0f;
            scale = 1f;
            if (!e.TransformsPawn)
            {
                return false;
            }
            if (e.rotatePawn)
            {
                extraAngle += skyfallerRotation;
            }
            if (e.pawnRotationCurve != null)
            {
                extraAngle += e.pawnRotationCurve.Evaluate(timeInAnimation);
            }
            if (e.pawnScaleCurve != null)
            {
                scale = Mathf.Max(0.01f, e.pawnScaleCurve.Evaluate(timeInAnimation));
            }
            return true;
        }
    }

    // ── 飛行者旋轉與縮放 ──────────────────────────────────────────
    // 原版 PawnRenderer 沒有旋轉／縮放站立 pawn 的入口，所以在 GetDrawParms 改繪製矩陣。
    // 人形 pawn 平常用快取的貼圖集（不經過矩陣），要變形時關掉快取。
    // 只有不在地圖上、而且容器鏈上有 IWorldFlightPawnTransform 的 pawn 會受影響；
    // 用容器鏈查詢而不是共用表，因為這兩個方法在繪製的平行執行緒上跑。
    internal static class WorldFlightRender
    {
        public static bool TryGetTransform(Pawn pawn, out float extraAngle, out float scale)
        {
            extraAngle = 0f;
            scale = 1f;
            if (pawn == null || pawn.Spawned)
            {
                return false;
            }
            IThingHolder holder = pawn.ParentHolder;
            for (int depth = 0; depth < 4 && holder != null; depth++)
            {
                if (holder is IWorldFlightPawnTransform transform)
                {
                    return transform.TryGetPawnTransform(out extraAngle, out scale);
                }
                holder = holder.ParentHolder;
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(PawnRenderer), "ParallelGetPreRenderResults")]
    [HarmonyPatchCategory(WorldFlightFeature.HarmonyCategory)]
    public static class Patch_WorldFlightPawnNoCache
    {
        public static void Prefix(Pawn ___pawn, ref bool disableCache)
        {
            if (!disableCache && WorldFlightRender.TryGetTransform(___pawn, out _, out _))
            {
                disableCache = true;
            }
        }
    }

    [HarmonyPatch(typeof(PawnRenderer), "GetDrawParms")]
    [HarmonyPatchCategory(WorldFlightFeature.HarmonyCategory)]
    public static class Patch_WorldFlightPawnMatrix
    {
        public static void Postfix(Pawn ___pawn, Vector3 rootLoc, float angle, ref PawnDrawParms __result)
        {
            if (WorldFlightRender.TryGetTransform(___pawn, out float extraAngle, out float scale))
            {
                __result.matrix = Matrix4x4.TRS(
                    rootLoc + ___pawn.ageTracker.CurLifeStage.bodyDrawOffset,
                    Quaternion.AngleAxis(angle + extraAngle, Vector3.up),
                    new Vector3(scale, 1f, scale));
            }
        }
    }
}
