using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    // 起飛與降落時畫出飛行者本人，而不是運輸艙貼圖。
    // 畫法和原版跳躍背包的 PawnFlyer 相同：在 DynamicDrawPhaseAt 把各繪製階段轉給容器裡的 pawn。
    // 位置沿用 Skyfaller 的 DrawPos + GetDrawPositionAndRotation，所以軌跡由 SkyfallerDef 的
    // movementType、speed、zPositionCurve 等欄位調整；排氣、effecter、飛行者旋轉與縮放由
    // WorldFlightEffectExtension 調整。容器裡找不到 pawn 時退回原版繪製。
    internal static class WorldFlightUtility
    {
        public static Pawn FindPawn(ThingOwner container)
        {
            if (container == null)
            {
                return null;
            }
            for (int i = 0; i < container.Count; i++)
            {
                Thing thing = container[i];
                if (thing is Pawn pawn)
                {
                    return pawn;
                }
                if (thing is IActiveTransporter transporter && transporter.Contents != null)
                {
                    Pawn inner = FindPawn(transporter.Contents.innerContainer);
                    if (inner != null)
                    {
                        return inner;
                    }
                }
            }
            return null;
        }

        /// <summary>沒有 WorldFlightEffectExtension.flecks 時的預設排氣。</summary>
        public static void ThrowExhaust(Vector3 pos, Map map)
        {
            if (map == null || !pos.ShouldSpawnMotesAt(map))
            {
                return;
            }
            FleckMaker.ThrowFireGlow(pos, map, 0.6f);
            FleckMaker.ThrowSmoke(pos, map, 0.8f);
        }
    }

    public class WorldFlightLeaving : FlyShipLeaving, IWorldFlightPawnTransform
    {
        private Pawn cachedPawn;
        private WorldFlightPresentation presentation;

        private Pawn FlyingPawn => cachedPawn ??= WorldFlightUtility.FindPawn(innerContainer);

        private WorldFlightPresentation Presentation => presentation ??= new WorldFlightPresentation(this);

        private Vector3 FlightPos(out float extraRotation)
        {
            Vector3 pos = DrawPos;
            GetDrawPositionAndRotation(ref pos, out extraRotation);
            return pos;
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            Presentation.Notify_Spawned(map, respawningAfterLoad);
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            Presentation.Cleanup();
            base.DeSpawn(mode);
        }

        public override void DynamicDrawPhaseAt(DrawPhase phase, Vector3 drawLoc, bool flip = false)
        {
            Pawn pawn = FlyingPawn;
            if (pawn != null)
            {
                Vector3 pos = drawLoc;
                GetDrawPositionAndRotation(ref pos, out _);
                pawn.DynamicDrawPhaseAt(phase, pos);
            }
            base.DynamicDrawPhaseAt(phase, drawLoc, flip);
        }

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (FlyingPawn == null)
            {
                base.DrawAt(drawLoc, flip);
                return;
            }
            DrawDropSpotShadow();
        }

        protected override void Tick()
        {
            if (Spawned)
            {
                Presentation.Tick(FlightPos(out _), TimeInAnimation);
            }
            base.Tick();
        }

        public bool TryGetPawnTransform(out float extraAngle, out float scale)
        {
            FlightPos(out float extraRotation);
            return Presentation.TryGetPawnTransform(extraRotation, TimeInAnimation, out extraAngle, out scale);
        }
    }

    // 不繼承 DropPodIncoming：它的 Impact 寫死了運輸艙的塵土與閃光，這裡改由
    // WorldFlightEffectExtension.vanillaImpactEffects 決定。其餘行為（Contents、SpawnThings）與 DropPodIncoming 相同。
    public class WorldFlightIncoming : Skyfaller, IActiveTransporter, IWorldFlightPawnTransform
    {
        private Pawn cachedPawn;
        private WorldFlightPresentation presentation;

        public ActiveTransporterInfo Contents
        {
            get => ((ActiveTransporter)innerContainer[0]).Contents;
            set => ((ActiveTransporter)innerContainer[0]).Contents = value;
        }

        private Pawn FlyingPawn => cachedPawn ??= WorldFlightUtility.FindPawn(innerContainer);

        private WorldFlightPresentation Presentation => presentation ??= new WorldFlightPresentation(this);

        private Vector3 FlightPos(out float extraRotation)
        {
            Vector3 pos = DrawPos;
            GetDrawPositionAndRotation(ref pos, out extraRotation);
            return pos;
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            Presentation.Notify_Spawned(map, respawningAfterLoad);
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            Presentation.Cleanup();
            base.DeSpawn(mode);
        }

        public override void DynamicDrawPhaseAt(DrawPhase phase, Vector3 drawLoc, bool flip = false)
        {
            Pawn pawn = FlyingPawn;
            if (pawn != null)
            {
                Vector3 pos = drawLoc;
                GetDrawPositionAndRotation(ref pos, out _);
                pawn.DynamicDrawPhaseAt(phase, pos);
            }
            base.DynamicDrawPhaseAt(phase, drawLoc, flip);
        }

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (FlyingPawn == null)
            {
                base.DrawAt(drawLoc, flip);
                return;
            }
            DrawDropSpotShadow();
        }

        protected override void Tick()
        {
            if (Spawned)
            {
                Presentation.Tick(FlightPos(out _), TimeInAnimation);
            }
            base.Tick();
        }

        protected override void SpawnThings()
        {
            if (!Contents.spawnWipeMode.HasValue)
            {
                base.SpawnThings();
                return;
            }
            for (int i = innerContainer.Count - 1; i >= 0; i--)
            {
                GenSpawn.Spawn(innerContainer[i], Position, Map, Contents.spawnWipeMode.Value);
            }
        }

        protected override void Impact()
        {
            if (Presentation.Ext.vanillaImpactEffects)
            {
                for (int i = 0; i < 6; i++)
                {
                    FleckMaker.ThrowDustPuff(Position.ToVector3Shifted() + Gen.RandomHorizontalVector(1f), Map, 1.2f);
                }
                FleckMaker.ThrowLightningGlow(Position.ToVector3Shifted(), Map, 2f);
            }
            GenClamor.DoClamor(this, 15f, ClamorDefOf.Impact);
            Presentation.Notify_Impact(Map);
            base.Impact();
        }

        public bool TryGetPawnTransform(out float extraAngle, out float scale)
        {
            FlightPos(out float extraRotation);
            return Presentation.TryGetPawnTransform(extraRotation, TimeInAnimation, out extraAngle, out scale);
        }
    }
}
