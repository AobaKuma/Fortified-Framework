using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace Fortified
{
    // 替武器或服裝上色。穿戴中的裝備直接在穿戴者身上施工，穿戴者可以是自己
    public class JobDriver_PaintItem : JobDriver
    {
        private const TargetIndex ItemInd = TargetIndex.A;
        private const TargetIndex DyeInd = TargetIndex.B;
        private const TargetIndex WearerInd = TargetIndex.C;

        private const int WorkTicks = 300;

        private Thing Item => job.GetTarget(ItemInd).Thing;
        private Pawn Wearer => job.GetTarget(WearerInd).Thing as Pawn;

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return pawn.Reserve((LocalTargetInfo)(Wearer ?? Item), job, errorOnFailed: errorOnFailed)
                && pawn.Reserve(job.GetTarget(DyeInd), job, errorOnFailed: errorOnFailed);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            Pawn wearer = Wearer;
            TargetIndex standInd = wearer == null ? ItemInd : WearerInd;

            this.FailOn(() => Item.DestroyedOrNull() || Item.TryGetComp<CompPaintable>() is not { activePaintRequest: true } || EquipmentPaint.WearerOf(Item) != wearer);
            this.FailOnDespawnedOrNull(standInd);
            if (wearer == null) this.FailOnForbidden(ItemInd);
            else if (wearer != pawn) this.FailOn(() => wearer.Drafted);

            yield return Toils_Goto.GotoThing(DyeInd, PathEndMode.ClosestTouch)
                .FailOnDespawnedNullOrForbidden(DyeInd)
                .FailOnSomeonePhysicallyInteracting(DyeInd);
            yield return Toils_Haul.StartCarryThing(DyeInd);

            if (wearer != pawn)
            {
                yield return Toils_Goto.GotoThing(standInd, PathEndMode.Touch);
                if (wearer != null) yield return Toils_General.Do(() => PaintWork.MakeWait(wearer, pawn));
            }

            Toil work = wearer == pawn ? Toils_General.Wait(WorkTicks) : Toils_General.Wait(WorkTicks, standInd);
            work.WithProgressBarToilDelay(standInd);
            if (SoundDefOf.Interact_RecolorApparel != null) work.PlaySustainerOrSound(SoundDefOf.Interact_RecolorApparel);
            yield return work;

            yield return Toils_General.Do(delegate
            {
                PaintWork.ConsumeDye(pawn, job.GetTarget(DyeInd).Thing, job.count);
                Item.TryGetComp<CompPaintable>().ApplyPaintRequest();
                if (wearer != pawn) PaintWork.EndWait(wearer);
            });
        }
    }
}
