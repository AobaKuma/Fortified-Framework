using RimWorld;
using Verse;
using Verse.AI;

namespace Fortified
{
	/// <summary>選取帶 CompAMOGeneHost 的 AMO，右鍵地上的基因包 →「植入基因包」。</summary>
	public class FloatMenuOptionProvider_ImplantGenepack : FloatMenuOptionProvider
	{
		protected override bool Drafted => true;

		protected override bool Undrafted => true;

		protected override bool Multiselect => false;

		protected override bool MechanoidCanDo => true;

		protected override bool AppliesInt(FloatMenuContext context)
		{
			Pawn pawn = context.FirstSelectedPawn;
			return ModsConfig.BiotechActive
				&& pawn.Faction == Faction.OfPlayer
				&& pawn.TryGetComp<CompAMOGeneHost>() != null;
		}

		public override bool TargetThingValid(Thing thing, FloatMenuContext context)
		{
			return base.TargetThingValid(thing, context) && thing is Genepack;
		}

		protected override FloatMenuOption GetSingleOptionFor(Thing clickedThing, FloatMenuContext context)
		{
			Pawn pawn = context.FirstSelectedPawn;
			CompAMOGeneHost comp = pawn.TryGetComp<CompAMOGeneHost>();
			if (comp == null || !(clickedThing is Genepack genepack)) return null;

			string label = "FFF.AMOGene.Order".Translate(genepack.LabelShort);
			AMOGeneImplantReport report = comp.Evaluate(genepack);
			if (!report.Accepted)
			{
				return new FloatMenuOption(label + ": " + report.Reason, null);
			}
			if (!pawn.CanReach(genepack, PathEndMode.ClosestTouch, Danger.Deadly))
			{
				return new FloatMenuOption(label + ": " + "NoPath".Translate().CapitalizeFirst(), null);
			}
			if (!pawn.CanReserve(genepack, 1, -1, null, ignoreOtherReservations: true))
			{
				Pawn other = pawn.Map.reservationManager.FirstRespectedReserver(genepack, pawn);
				string reason = other != null ? "ReservedBy".Translate(other.LabelShort, other) : "Reserved".Translate();
				return new FloatMenuOption(label + ": " + reason, null);
			}

			return RimWorld.FloatMenuUtility.DecoratePrioritizedTask(new FloatMenuOption(label, delegate
			{
				Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(comp.ImplantConfirmationText(report), delegate
				{
					Job job = JobMaker.MakeJob(FFF_DefOf.FFF_ImplantGenepack, genepack);
					pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
				}));
			}), pawn, genepack);
		}
	}
}
