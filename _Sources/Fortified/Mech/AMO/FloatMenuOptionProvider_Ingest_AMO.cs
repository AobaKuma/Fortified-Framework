using RimWorld;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Verse;
using Verse.AI;

namespace Fortified
{
    public class FloatMenuOptionProvider_Ingest_AMO : FloatMenuOptionProvider
    {
        protected override bool Drafted => true;

        protected override bool Undrafted => true;

        protected override bool Multiselect => false;

        protected override bool MechanoidCanDo => true;

        protected override FloatMenuOption GetSingleOptionFor(Thing clickedThing, FloatMenuContext context)
        {
            if (clickedThing.def.ingestible == null || !clickedThing.def.ingestible.showIngestFloatOption || clickedThing is Plant)
            {
                return null;
            }
            if (!(context.FirstSelectedPawn is ArtificialOrganism amo))
            {
                return null;
            }
            if (!clickedThing.IngestibleNow || clickedThing.GetStatValue(StatDefOf.Nutrition) <= 0)
            {
                return null;
            }
            string text = ((!clickedThing.def.ingestible.ingestCommandString.NullOrEmpty()) ? ((string)clickedThing.def.ingestible.ingestCommandString.Formatted(clickedThing.LabelShort)) : ((string)"ConsumeThing".Translate(clickedThing.LabelShort, clickedThing)));
            if (clickedThing.def.IsDrug)
            {
                return new FloatMenuOption(text + ": " + "DrugNotSuitable".Translate().CapitalizeFirst(), null);
            }
            if (!clickedThing.def.ingestible.nonDrugIngestibleWithoutFoodNeed && clickedThing.def.ingestible.preferability.HasFlag(FoodPreferability.NeverForNutrition))
            {
                return new FloatMenuOption(text + ": " + "FoodNotSuitable".Translate().CapitalizeFirst(), null);
            }
            if (!amo.CanReach(clickedThing, PathEndMode.OnCell, Danger.Deadly))
            {
                return new FloatMenuOption(text + ": " + "NoPath".Translate().CapitalizeFirst(), null);
            }
            int maxAmountToPickup = FoodUtility.GetMaxAmountToPickup(clickedThing, amo, JobGiver_GetFoodAMO.WillIngestStackCountOf(context.FirstSelectedPawn, clickedThing.def, clickedThing.GetStatValue(StatDefOf.Nutrition)));
            FloatMenuOption floatMenuOption = RimWorld.FloatMenuUtility.DecoratePrioritizedTask(new FloatMenuOption(text, delegate
            {
                int maxAmountToPickup2 = FoodUtility.GetMaxAmountToPickup(clickedThing, context.FirstSelectedPawn, JobGiver_GetFoodAMO.WillIngestStackCountOf(context.FirstSelectedPawn, clickedThing.def, clickedThing.GetStatValue(StatDefOf.Nutrition)));
                if (maxAmountToPickup2 != 0)
                {
                    clickedThing.SetForbidden(value: false);
                    Job job = JobMaker.MakeJob(FFF_DefOf.FFF_Ingest_AMO, clickedThing);
                    job.count = maxAmountToPickup2;
                    context.FirstSelectedPawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                }
            }, (clickedThing is Corpse) ? MenuOptionPriority.Low : MenuOptionPriority.Default), context.FirstSelectedPawn, clickedThing);
            if (maxAmountToPickup == 0)
            {
                floatMenuOption.action = null;
            }
            return floatMenuOption;
        }
    }
}
