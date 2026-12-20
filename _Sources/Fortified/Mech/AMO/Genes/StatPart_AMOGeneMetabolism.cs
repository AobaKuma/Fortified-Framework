using RimWorld;
using Verse;

namespace Fortified
{
	/// <summary>
	/// 掛在 MechEnergyUsageFactor 上：AMO 的「飢餓」就是機械能量消耗，
	/// 以與 Need_Food 相同的代謝曲線換算，口糧消耗頻率也會隨之改變。
	/// 只在已植入過基因（pawn.genes 存在）的 AMO 上生效。
	/// </summary>
	public class StatPart_AMOGeneMetabolism : StatPart
	{
		public override void TransformValue(StatRequest req, ref float val)
		{
			if (TryGetMetabolism(req, out int metabolism))
			{
				val *= CompAMOGeneHost.EnergyUsageFactorFor(metabolism);
			}
		}

		public override string ExplanationPart(StatRequest req)
		{
			if (!TryGetMetabolism(req, out int metabolism)) return null;
			return "FFF.AMOGene.StatPartMetabolism".Translate(metabolism.ToStringWithSign())
				+ ": x" + CompAMOGeneHost.EnergyUsageFactorFor(metabolism).ToStringPercent();
		}

		private static bool TryGetMetabolism(StatRequest req, out int metabolism)
		{
			metabolism = 0;
			if (!ModsConfig.BiotechActive || !(req.Thing is Pawn pawn) || pawn.genes == null) return false;
			CompAMOGeneHost comp = pawn.TryGetComp<CompAMOGeneHost>();
			if (comp == null) return false;
			metabolism = comp.CurrentMetabolism;
			return true;
		}
	}
}
