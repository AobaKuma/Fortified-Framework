using HarmonyLib;
using RimWorld;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Fortified
{
	public class CompProperties_UsableForAMO : CompProperties
	{
        public bool canUseOnDead = false;

        public float resurrectChance = 0f;

        public HediffDef addHediff;

        public int useDuration = 180;

        public CompProperties_UsableForAMO()
		{
			compClass = typeof(CompUsableForAMO);
		}
	}

	public class CompUsableForAMO : ThingComp
	{
		public CompProperties_UsableForAMO Props => (CompProperties_UsableForAMO)props;

        public virtual AcceptanceReport CanInteract(Pawn pawn)
        {
            if (pawn != null)
            {
                if (pawn.Dead)
                {
                    return "PawnIsDead".Translate(pawn);
                }
                if (parent.PositionHeld.IsForbidden(pawn) && !pawn.Drafted)
                {
                    return "CannotPrioritizeForbiddenOutsideAllowedArea".Translate() + ": " + pawn.playerSettings.EffectiveAreaRestrictionInPawnCurrentMap.Label;
                }
                if (parent.IsForbidden(pawn) && !pawn.Drafted)
                {
                    return "CannotPrioritizeCellForbidden".Translate();
                }
                if (pawn.Downed)
                {
                    return "MessageRitualPawnDowned".Translate(pawn);
                }
                if (pawn.Deathresting)
                {
                    return "IsDeathresting".Translate(pawn.Named("PAWN"));
                }
                if (!pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation))
                {
                    return "MessageIncapableOfManipulation".Translate(pawn);
                }
                if (!pawn.CanReach(parent.SpawnedParentOrMe, PathEndMode.ClosestTouch, Danger.Deadly))
                {
                    return "CannotReach".Translate();
                }
            }
            return true;
        }

        public virtual AcceptanceReport CanUseOn(Pawn pawn)
        {
            if (Props.canUseOnDead)
            {
                if (!pawn.Dead)
                {
                    return false;
                }
            }
            else
            {
                if (pawn.Dead)
                {
                    return "PawnIsDead".Translate(pawn);
                }
            }
            if (pawn is ArtificialOrganism amo)
            {
                return amo.CanUse(this);
            }
            return "FFF_NotAnAMO".Translate(pawn);
        }

        public override IEnumerable<FloatMenuOption> CompFloatMenuOptions(Pawn selPawn)
        {
            AcceptanceReport acceptanceReport = CanInteract(selPawn);
            if (!acceptanceReport.Accepted)
            {
                yield return new FloatMenuOption("CannotUseReason".Translate(acceptanceReport.Reason), null);
                yield break;
            }
            if (CanUseOn(selPawn))
            {
                FloatMenuOption floatMenuOption = RimWorld.FloatMenuUtility.DecoratePrioritizedTask(new FloatMenuOption("Use".Translate().CapitalizeFirst() + ": " + parent.LabelNoCount, delegate
                {
                    OrderForceTarget(selPawn, selPawn);
                }), selPawn, parent);
                if (!acceptanceReport.Accepted)
                {
                    floatMenuOption.Disabled = true;
                    floatMenuOption.Label = floatMenuOption.Label + " (" + acceptanceReport.Reason.UncapitalizeFirst() + ")";
                }
                yield return floatMenuOption;
            }
            yield return RimWorld.FloatMenuUtility.DecoratePrioritizedTask(new FloatMenuOption("Use".Translate().CapitalizeFirst(), delegate
            {
                bool queueOrder = KeyBindingDefOf.QueueOrder.IsDownEvent;
                Find.Targeter.BeginTargeting(TargetingParameters.ForThing(), delegate (LocalTargetInfo target)
                {
                    if (!target.TryGetPawn(out var targetPawn))
                    {
                        if (Props.canUseOnDead && target.HasThing)
                        {
                            targetPawn = (target.Thing as Corpse)?.InnerPawn;
                        }
                    }
                    AcceptanceReport acceptanceReport = CanUseOn(targetPawn);
                    if (acceptanceReport.Accepted && !selPawn.CanReach(parent.SpawnedParentOrMe, PathEndMode.ClosestTouch, Danger.Deadly))
                    {
                        acceptanceReport = "CannotUseReason".Translate("NoPath".Translate().CapitalizeFirst());
                    }
                    if (!acceptanceReport.Accepted)
                    {
                        Messages.Message(acceptanceReport.Reason, targetPawn, MessageTypeDefOf.RejectInput, historical: false);
                    }
                    else
                    {
                        OrderForceTarget(selPawn, targetPawn.Dead ? targetPawn.Corpse : targetPawn);
                    }
                }, null, delegate (LocalTargetInfo target)
                {
                    if(target.Thing is Corpse corpse && CanUseOn(corpse.InnerPawn))
                    {
                        return true;
                    }
                    if (target.Thing is Pawn pawn && CanUseOn(pawn))
                    {
                        return true;
                    }
                    return false;
                });
            }), selPawn, parent);
        }

        public virtual void OrderForceTarget(Pawn pawn, Thing target)
        {
            Job job = JobMaker.MakeJob(FFF_DefOf.FFF_Use_AMO, parent, target);
            pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
        }

        public virtual void UsedBy(ArtificialOrganism amo)
        {
            if(amo.Dead && Rand.Chance(Props.resurrectChance))
            {
                ResurrectionUtility.TryResurrect(amo);
            }
            if(Props.addHediff != null)
            {
                Hediff hediff = amo.health.GetOrAddHediff(Props.addHediff);
            }
            parent.Destroy();
        }
    }
}
