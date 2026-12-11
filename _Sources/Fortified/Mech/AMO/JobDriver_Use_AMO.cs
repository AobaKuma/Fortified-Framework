using RimWorld;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using Verse;
using Verse.AI;
using static Unity.IO.LowLevel.Unsafe.AsyncReadManagerMetrics;

namespace Fortified
{
    public class JobDriver_Use_AMO : JobDriver
    {
        private int useDuration = -1;

        private bool selfUse;

        private Thing Usable => job.GetTarget(TargetIndex.A).Thing;

        private Thing Target => job.GetTarget(TargetIndex.B).Thing;

        private ArtificialOrganism AMO
        {
            get
            {
                if (job.GetTarget(TargetIndex.B).Thing is ArtificialOrganism amo)
                {
                    return amo;
                }
                if(job.GetTarget(TargetIndex.B).Thing is Corpse corpse && corpse.InnerPawn is ArtificialOrganism amo2)
                {
                    return amo2;
                }
                return null;
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref selfUse, "selfUse", defaultValue: false);
            Scribe_Values.Look(ref useDuration, "useDuration", 0);
        }

        public override void Notify_Starting()
        {
            base.Notify_Starting();
            selfUse = pawn == AMO;
            useDuration = job.GetTarget(TargetIndex.A).Thing.TryGetComp<CompUsableForAMO>().Props.useDuration;
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            if(!pawn.Reserve(Usable, job, 10, 1, null, errorOnFailed))
            {
                return false;
            }
            return Target == pawn || pawn.Reserve(Target, job, 10, 1, null, errorOnFailed);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDestroyedNullOrForbidden(TargetIndex.A);
            this.FailOnDestroyedOrNull(TargetIndex.B);
            this.FailOnIncapable(PawnCapacityDefOf.Manipulation);
            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.ClosestTouch);
            Toil toil1 = ToilMaker.MakeToil("PickupItem");
            toil1.initAction = delegate
            {
                Pawn actor = toil1.actor;
                Job curJob = actor.jobs.curJob;
                Thing thing = Usable;
                actor.carryTracker.TryStartCarry(thing, 1);
                if (thing != actor.carryTracker.CarriedThing && actor.Map.reservationManager.ReservedBy(thing, actor, curJob))
                {
                    actor.Map.reservationManager.Release(thing, actor, curJob);
                }
                actor.jobs.curJob.targetA = actor.carryTracker.CarriedThing;
            };
            toil1.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return toil1;
            if (!selfUse)
            {
                yield return Toils_Goto.GotoThing(TargetIndex.B, PathEndMode.ClosestTouch);
            }
            Toil toil2 = (selfUse ? Toils_General.Wait(useDuration, TargetIndex.A) : Toils_General.WaitWith(TargetIndex.B, useDuration, maintainPosture: true, maintainSleep: true));
            toil2.WithProgressBarToilDelay(selfUse ? TargetIndex.A : TargetIndex.B);
            toil2.handlingFacing = true;
            toil2.tickAction = delegate
            {
                if (!selfUse)
                {
                    pawn.rotationTracker.FaceTarget(Target);
                }
            };
            yield return toil2;
            Toil use = ToilMaker.MakeToil("Use");
            use.initAction = delegate
            {
                CompUsableForAMO comp = Usable.TryGetComp<CompUsableForAMO>();
                comp.UsedBy(AMO);
            };
            use.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return use;
        }
    }
}
