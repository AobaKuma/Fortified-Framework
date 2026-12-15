using System.Collections.Generic;
using Verse;
using Verse.AI;
using RimWorld;

namespace Fortified
{
    // 机械体涂装Job
    public class JobDriver_PaintMech : JobDriver
    {
        // TargetA = 机械体
        // TargetB = 染料

        private const int WorkTicks = 300;

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return pawn.Reserve(TargetA, job, errorOnFailed: errorOnFailed)
                && pawn.Reserve(TargetB, job, errorOnFailed: errorOnFailed);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedOrNull(TargetIndex.A);

            // 前往染料
            yield return Toils_Goto.GotoThing(TargetIndex.B, PathEndMode.ClosestTouch)
                .FailOnDespawnedNullOrForbidden(TargetIndex.B)
                .FailOnSomeonePhysicallyInteracting(TargetIndex.B);

            // 拿起染料
            yield return Toils_Haul.StartCarryThing(TargetIndex.B);

            // 前往机械体
            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);

            // 下达等待任务
            yield return Toils_General.Do(delegate
            {
                PaintWork.MakeWait(TargetA.Thing as Pawn, pawn);
            });

            // 执行着色工作
            yield return Toils_General.Wait(WorkTicks, TargetIndex.A)
                .WithProgressBarToilDelay(TargetIndex.A)
                .WithEffect(EffecterDefOf.ConstructMetal, TargetIndex.A);

            // 完成着色任务
            yield return Toils_General.Do(delegate
            {
                Thing target = TargetA.Thing;
                // 按体型/格子计算染料消耗
                PaintWork.ConsumeDye(pawn, TargetB.Thing, PaintWork.DyeCost(target));

                // 应用颜色
                target.TryGetComp<CompPaintable>()?.ApplyPaintRequest();

                // 结束等待Job
                PaintWork.EndWait(target as Pawn);
            });
        }
    }
}
