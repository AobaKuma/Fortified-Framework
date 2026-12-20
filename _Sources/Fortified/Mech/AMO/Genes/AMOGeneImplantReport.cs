using System.Collections.Generic;
using Verse;

namespace Fortified
{
	/// <summary>
	/// CompAMOGeneHost.Evaluate 的結果：純資料，不改任何狀態。
	/// 選單、確認視窗與 JobDriver 共用同一份判定，避免三處規則不一致。
	/// </summary>
	public class AMOGeneImplantReport
	{
		public AcceptanceReport acceptance = AcceptanceReport.WasAccepted;

		/// <summary>會寫入 pawn.genes 的基因。</summary>
		public readonly List<GeneDef> effective = new List<GeneDef>();

		/// <summary>只記錄、不生效的基因。</summary>
		public readonly List<GeneDef> inert = new List<GeneDef>();

		/// <summary>AMO 已擁有、將被略過的基因。</summary>
		public readonly List<GeneDef> duplicates = new List<GeneDef>();

		/// <summary>無法植入的基因；非空即整包拒絕。</summary>
		public readonly List<GeneDef> incompatible = new List<GeneDef>();

		/// <summary>現有基因中與本次顯性基因衝突者；由原版 CheckForOverrides 決定哪一方被覆蓋。</summary>
		public readonly List<GeneDef> conflicting = new List<GeneDef>();

		public int metabolismBefore;
		public int metabolismAfter;
		public int complexityAfter;
		public int turnoverTicks;

		public bool Accepted => acceptance.Accepted;

		public string Reason => acceptance.Reason;

		public AMOGeneImplantReport Reject(string reason)
		{
			acceptance = new AcceptanceReport(reason);
			return this;
		}
	}
}
