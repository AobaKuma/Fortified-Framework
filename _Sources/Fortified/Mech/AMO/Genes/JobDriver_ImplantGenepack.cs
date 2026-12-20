using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace Fortified
{
	/// <summary>走到基因包 → 原地作業 implantDurationTicks → 重新驗證後植入。</summary>
	public class JobDriver_ImplantGenepack : JobDriver
	{
		private Genepack Genepack => job.GetTarget(TargetIndex.A).Thing as Genepack;

		private CompAMOGeneHost Comp => pawn.TryGetComp<CompAMOGeneHost>();

		public override bool TryMakePreToilReservations(bool errorOnFailed)
		{
			return pawn.Reserve(job.GetTarget(TargetIndex.A), job, 1, -1, null, errorOnFailed);
		}

		protected override IEnumerable<Toil> MakeNewToils()
		{
			this.FailOnDespawnedNullOrForbidden(TargetIndex.A);
			this.FailOn(() => Comp == null);

			yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.ClosestTouch);

			Toil implant = Toils_General.Wait(Comp?.Props.implantDurationTicks ?? 0, TargetIndex.A);
			implant.WithProgressBarToilDelay(TargetIndex.A);
			implant.FailOnCannotTouch(TargetIndex.A, PathEndMode.ClosestTouch);
			yield return implant;

			// TryImplant 內部會再跑一次 Evaluate：等待期間可能已進入汰換期或基因包內容改變。
			yield return Toils_General.Do(delegate
			{
				Comp.TryImplant(Genepack);
			});
		}
	}
}
