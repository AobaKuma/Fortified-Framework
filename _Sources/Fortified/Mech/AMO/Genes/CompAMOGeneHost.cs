using System.Collections.Generic;
using System.Linq;
using System.Text;
using RimWorld;
using Verse;

namespace Fortified
{
	public class CompProperties_AMOGeneHost : CompProperties
	{
		/// <summary>可承載的基因複雜度總和上限。</summary>
		public int maxComplexity = 12;

		/// <summary>是否允許植入需要 archite 的基因。</summary>
		public bool allowArchite = false;

		/// <summary>植入作業本身花費的時間（tick）。</summary>
		public int implantDurationTicks = 600;

		/// <summary>代謝汰換期：基礎時長（tick）。</summary>
		public int turnoverBaseTicks = 60000;

		/// <summary>代謝汰換期：本次植入每點複雜度追加的時長（tick）。</summary>
		public int turnoverTicksPerComplexity = 15000;

		/// <summary>隱性基因的代謝值是否計入。預設不計，避免拿無副作用的基因刷代謝。</summary>
		public bool inertGenesCountMetabolism = false;

		/// <summary>隱性基因的複雜度是否佔用容量。預設佔用，作為保留它們的代價。</summary>
		public bool inertGenesCountComplexity = true;

		/// <summary>額外禁止植入的基因。</summary>
		public List<GeneDef> geneBlacklist;

		/// <summary>代謝汰換期使用的 hediff；未指定時用 FFF_MetabolicTurnover。</summary>
		public HediffDef turnoverHediff;

		public CompProperties_AMOGeneHost()
		{
			compClass = typeof(CompAMOGeneHost);
		}

		public override void ResolveReferences(ThingDef parentDef)
		{
			base.ResolveReferences(parentDef);
			// ITab_Genes 是 Hidden 頁籤，只能透過 OpenTab 開啟，而 OpenTab 只會在 def 已登記的頁籤裡找。
			// ThingDef.ResolveReferences 先解析頁籤再呼叫 comps，所以這裡補登記仍來得及，下游 def 不必手動加。
			if (!ModsConfig.BiotechActive) return;
			parentDef.inspectorTabs ??= new List<System.Type>();
			if (parentDef.inspectorTabs.Contains(typeof(ITab_Genes))) return;
			parentDef.inspectorTabs.Add(typeof(ITab_Genes));
			parentDef.inspectorTabsResolved ??= new List<InspectTabBase>();
			parentDef.inspectorTabsResolved.Add(InspectTabManager.GetSharedInstance(typeof(ITab_Genes)));
		}

		public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
		{
			foreach (string error in base.ConfigErrors(parentDef))
			{
				yield return error;
			}
			if (parentDef.race == null)
			{
				yield return "CompAMOGeneHost requires a pawn ThingDef.";
			}
			if (maxComplexity < 0)
			{
				yield return "maxComplexity must be >= 0.";
			}
			if (turnoverBaseTicks < 0 || turnoverTicksPerComplexity < 0)
			{
				yield return "turnover ticks must be >= 0.";
			}
		}
	}

	/// <summary>
	/// 讓 AMO 透過基因包取得 Biotech 基因效果。
	/// 顯性基因寫入 pawn.genes（原版各處以 genes != null 讀取效果）；
	/// 外觀與成癮類只記在本 comp，從不進 tracker，因此不會觸發 Notify_GenesChanged 的 pawn.story 存取。
	/// pawn.genes 延遲到首次植入才建立，避開 PawnGenerator 對 genes != null 的異種型／外觀生成流程。
	/// </summary>
	public class CompAMOGeneHost : ThingComp
	{
		private List<GeneDef> inertGenes = new List<GeneDef>();

		public CompProperties_AMOGeneHost Props => (CompProperties_AMOGeneHost)props;

		private Pawn Pawn => parent as Pawn;

		public List<GeneDef> InertGenesForReading => inertGenes;

		public HediffDef TurnoverHediffDef => Props.turnoverHediff ?? FFF_DefOf.FFF_MetabolicTurnover;

		public Hediff TurnoverHediff => Pawn?.health?.hediffSet?.GetFirstHediffOfDef(TurnoverHediffDef);

		public bool InTurnover => TurnoverHediff != null;

		public int TurnoverTicksLeft => TurnoverHediff?.TryGetComp<HediffComp_Disappears>()?.ticksToDisappear ?? 0;

		public bool HasAnyGenes => inertGenes.Count > 0 || (Pawn?.genes != null && Pawn.genes.GenesListForReading.Count > 0);

		public bool HasGene(GeneDef def)
		{
			return inertGenes.Contains(def) || Pawn?.genes?.GetGene(def) != null;
		}

		public int CurrentComplexity
		{
			get
			{
				int sum = 0;
				List<Gene> genes = Pawn?.genes?.GenesListForReading;
				if (genes != null)
				{
					for (int i = 0; i < genes.Count; i++)
					{
						sum += genes[i].def.biostatCpx;
					}
				}
				if (Props.inertGenesCountComplexity)
				{
					for (int i = 0; i < inertGenes.Count; i++)
					{
						sum += inertGenes[i].biostatCpx;
					}
				}
				return sum;
			}
		}

		/// <summary>計算規則對齊 Need_Food：被覆蓋的基因不計。</summary>
		public int CurrentMetabolism
		{
			get
			{
				int sum = 0;
				List<Gene> genes = Pawn?.genes?.GenesListForReading;
				if (genes != null)
				{
					for (int i = 0; i < genes.Count; i++)
					{
						if (!genes[i].Overridden)
						{
							sum += genes[i].def.biostatMet;
						}
					}
				}
				if (Props.inertGenesCountMetabolism)
				{
					for (int i = 0; i < inertGenes.Count; i++)
					{
						sum += inertGenes[i].biostatMet;
					}
				}
				return sum;
			}
		}

		public static float EnergyUsageFactorFor(int metabolism)
		{
			return GeneTuning.MetabolismToFoodConsumptionFactorCurve.Evaluate(metabolism);
		}

		/// <summary>在通用分類之上套用本 comp 的黑名單與 archite 限制。</summary>
		public AMOGeneCategory ClassifyFor(GeneDef def)
		{
			if (Props.geneBlacklist != null && Props.geneBlacklist.Contains(def)) return AMOGeneCategory.Incompatible;
			if (def.biostatArc > 0 && !Props.allowArchite) return AMOGeneCategory.Incompatible;
			return AMOGeneClassifier.Classify(def);
		}

		/// <summary>判定能否植入此基因包。不改變任何狀態。</summary>
		public AMOGeneImplantReport Evaluate(Genepack genepack)
		{
			AMOGeneImplantReport report = new AMOGeneImplantReport();
			Pawn pawn = Pawn;
			if (!ModsConfig.BiotechActive || pawn == null || pawn.Dead)
			{
				return report.Reject("FFF.AMOGene.CannotImplant".Translate());
			}
			if (InTurnover)
			{
				return report.Reject("FFF.AMOGene.InTurnover".Translate(TurnoverTicksLeft.ToStringTicksToPeriod()));
			}
			List<GeneDef> packGenes = genepack?.GeneSet?.GenesListForReading;
			if (packGenes.NullOrEmpty())
			{
				return report.Reject("FFF.AMOGene.EmptyPack".Translate());
			}

			for (int i = 0; i < packGenes.Count; i++)
			{
				GeneDef def = packGenes[i];
				if (HasGene(def))
				{
					report.duplicates.Add(def);
					continue;
				}
				switch (ClassifyFor(def))
				{
					case AMOGeneCategory.Effective:
						report.effective.Add(def);
						break;
					case AMOGeneCategory.Inert:
						report.inert.Add(def);
						break;
					default:
						report.incompatible.Add(def);
						break;
				}
			}

			if (report.incompatible.Count > 0)
			{
				return report.Reject("FFF.AMOGene.HasIncompatible".Translate(LabelList(report.incompatible)));
			}
			if (report.effective.Count == 0 && report.inert.Count == 0)
			{
				return report.Reject("FFF.AMOGene.AllOwned".Translate());
			}
			for (int i = 0; i < report.effective.Count; i++)
			{
				GeneDef prerequisite = report.effective[i].prerequisite;
				if (prerequisite != null && !HasGene(prerequisite) && !packGenes.Contains(prerequisite))
				{
					return report.Reject("FFF.AMOGene.MissingPrerequisite".Translate(report.effective[i].LabelCap, prerequisite.LabelCap));
				}
			}

			int addedComplexity = 0;
			int addedMetabolism = 0;
			int turnoverComplexity = 0;
			for (int i = 0; i < report.effective.Count; i++)
			{
				addedComplexity += report.effective[i].biostatCpx;
				addedMetabolism += report.effective[i].biostatMet;
				turnoverComplexity += System.Math.Max(0, report.effective[i].biostatCpx);
			}
			for (int i = 0; i < report.inert.Count; i++)
			{
				if (Props.inertGenesCountComplexity) addedComplexity += report.inert[i].biostatCpx;
				if (Props.inertGenesCountMetabolism) addedMetabolism += report.inert[i].biostatMet;
				turnoverComplexity += System.Math.Max(0, report.inert[i].biostatCpx);
			}

			report.complexityAfter = CurrentComplexity + addedComplexity;
			if (report.complexityAfter > Props.maxComplexity)
			{
				return report.Reject("FFF.AMOGene.TooComplex".Translate(report.complexityAfter, Props.maxComplexity));
			}
			// 與原版異種胚芽警告相同，用加總估算；衝突覆蓋的實際結果由 CheckForOverrides 決定。
			report.metabolismBefore = CurrentMetabolism;
			report.metabolismAfter = report.metabolismBefore + addedMetabolism;
			IntRange metabolismRange = GeneTuning.BiostatRange;
			if (report.metabolismAfter < metabolismRange.min || report.metabolismAfter > metabolismRange.max)
			{
				return report.Reject("FFF.AMOGene.MetabolismOutOfRange".Translate(report.metabolismAfter, metabolismRange.min, metabolismRange.max));
			}

			List<Gene> existing = pawn.genes?.GenesListForReading;
			if (existing != null)
			{
				for (int i = 0; i < existing.Count; i++)
				{
					GeneDef existingDef = existing[i].def;
					if (existingDef.RandomChosen || report.conflicting.Contains(existingDef)) continue;
					for (int j = 0; j < report.effective.Count; j++)
					{
						if (report.effective[j].ConflictsWith(existingDef))
						{
							report.conflicting.Add(existingDef);
							break;
						}
					}
				}
			}

			report.turnoverTicks = Props.turnoverBaseTicks + Props.turnoverTicksPerComplexity * turnoverComplexity;
			return report;
		}

		/// <summary>實際植入：寫入基因、進入代謝汰換期、消耗基因包。</summary>
		public bool TryImplant(Genepack genepack)
		{
			AMOGeneImplantReport report = Evaluate(genepack);
			Pawn pawn = Pawn;
			if (!report.Accepted)
			{
				Messages.Message(report.Reason, pawn, MessageTypeDefOf.RejectInput, historical: false);
				return false;
			}

			EnsureTrackers(pawn);
			for (int i = 0; i < report.effective.Count; i++)
			{
				pawn.genes.AddGene(report.effective[i], xenogene: true);
			}
			inertGenes.AddRange(report.inert);
			ApplyTurnover(pawn, report.turnoverTicks);

			string packLabel = genepack.LabelCap;
			genepack.Destroy();
			if (PawnUtility.ShouldSendNotificationAbout(pawn))
			{
				Messages.Message("FFF.AMOGene.Implanted".Translate(pawn.Named("PAWN"), packLabel), pawn, MessageTypeDefOf.PositiveEvent);
			}
			return true;
		}

		private static void EnsureTrackers(Pawn pawn)
		{
			pawn.genes ??= new Pawn_GeneTracker(pawn);
			// 原版只在 ShouldHaveAbilityTracker 時建立；沒有它的話 AddGene 會靜默略過基因能力。
			pawn.abilities ??= new Pawn_AbilityTracker(pawn);
		}

		private void ApplyTurnover(Pawn pawn, int ticks)
		{
			if (ticks <= 0) return;
			Hediff hediff = HediffMaker.MakeHediff(TurnoverHediffDef, pawn);
			hediff.TryGetComp<HediffComp_Disappears>()?.SetDuration(ticks);
			pawn.health.AddHediff(hediff);
		}

		public TaggedString ImplantConfirmationText(AMOGeneImplantReport report)
		{
			StringBuilder sb = new StringBuilder();
			sb.AppendLine("FFF.AMOGene.Confirm.Header".Translate(parent.LabelShort));
			AppendSection(sb, "FFF.AMOGene.Confirm.Effective", report.effective);
			AppendSection(sb, "FFF.AMOGene.Confirm.Inert", report.inert);
			AppendSection(sb, "FFF.AMOGene.Confirm.Duplicate", report.duplicates);
			AppendSection(sb, "FFF.AMOGene.Confirm.Conflicting", report.conflicting);
			sb.AppendLine();
			sb.AppendLine("FFF.AMOGene.Confirm.Metabolism".Translate(
				report.metabolismBefore.ToStringWithSign(),
				report.metabolismAfter.ToStringWithSign(),
				EnergyUsageFactorFor(report.metabolismAfter).ToStringPercent()));
			sb.AppendLine("FFF.AMOGene.Confirm.Complexity".Translate(report.complexityAfter, Props.maxComplexity));
			sb.AppendLine("FFF.AMOGene.Confirm.Turnover".Translate(report.turnoverTicks.ToStringTicksToPeriod()));
			sb.AppendLine();
			sb.Append("FFF.AMOGene.Confirm.Consumed".Translate());
			return sb.ToString();
		}

		private static void AppendSection(StringBuilder sb, string key, List<GeneDef> genes)
		{
			if (genes.Count == 0) return;
			sb.AppendLine();
			sb.AppendLine(key.Translate());
			sb.AppendLine(genes.Select(g => g.label).ToLineList("  - ", capitalizeItems: true));
		}

		private static string LabelList(List<GeneDef> genes)
		{
			return genes.Select(g => g.label).ToCommaList();
		}

		public override IEnumerable<Gizmo> CompGetGizmosExtra()
		{
			if (Pawn?.genes == null || parent.Faction != Faction.OfPlayer) yield break;
			yield return new Command_Action
			{
				defaultLabel = "InspectGenes".Translate() + "...",
				defaultDesc = "FFF.AMOGene.InspectDesc".Translate(),
				icon = GeneSetHolderBase.GeneticInfoTex.Texture,
				action = delegate
				{
					InspectPaneUtility.OpenTab(typeof(ITab_Genes));
				}
			};
		}

		public override string CompInspectStringExtra()
		{
			if (parent.Faction != Faction.OfPlayer) return null;
			List<string> lines = new List<string>();
			if (Pawn?.genes != null)
			{
				int metabolism = CurrentMetabolism;
				lines.Add("FFF.AMOGene.InspectMetabolism".Translate(metabolism.ToStringWithSign(), EnergyUsageFactorFor(metabolism).ToStringPercent()));
			}
			if (inertGenes.Count > 0)
			{
				lines.Add("FFF.AMOGene.InspectInert".Translate(LabelList(inertGenes)));
			}
			if (InTurnover)
			{
				lines.Add("FFF.AMOGene.InspectTurnover".Translate(TurnoverTicksLeft.ToStringTicksToPeriod()));
			}
			return lines.Count > 0 ? string.Join("\n", lines) : null;
		}

		public override void PostExposeData()
		{
			base.PostExposeData();
			Scribe_Collections.Look(ref inertGenes, "inertGenes", LookMode.Def);
			if (Scribe.mode == LoadSaveMode.PostLoadInit)
			{
				inertGenes ??= new List<GeneDef>();
				inertGenes.RemoveAll(g => g == null); // 來源模組被移除
			}
		}
	}
}
