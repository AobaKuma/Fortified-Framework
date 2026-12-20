using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace Fortified
{
	/// <summary>基因在 AMO 身上的表現方式。</summary>
	public enum AMOGeneCategory
	{
		/// <summary>寫入 pawn.genes，正常生效。</summary>
		Effective,
		/// <summary>只記錄在 CompAMOGeneHost，不進 tracker、不產生任何效果（外觀、成癮）。</summary>
		Inert,
		/// <summary>依賴 AMO 沒有的系統（技能、特質、資源、社交…），禁止植入。</summary>
		Incompatible
	}

	/// <summary>掛在 GeneDef 上強制指定分類，優先於自動判定。給下游模組修正誤判用。</summary>
	public class ModExtension_AMOGeneCompat : DefModExtension
	{
		public AMOGeneCategory category = AMOGeneCategory.Effective;
	}

	/// <summary>
	/// 判定 GeneDef 對 AMO 的分類。結果只取決於 def，啟動後不變，所以全域快取。
	/// 隱性判定優先於不相容：隱性基因根本不會進 tracker，就算同時帶有特質或技能修正也碰不到 pawn。
	/// </summary>
	public static class AMOGeneClassifier
	{
		private static readonly Dictionary<GeneDef, AMOGeneCategory> cache = new Dictionary<GeneDef, AMOGeneCategory>();

		public static AMOGeneCategory Classify(GeneDef def)
		{
			if (!cache.TryGetValue(def, out AMOGeneCategory category))
			{
				category = Compute(def);
				cache[def] = category;
			}
			return category;
		}

		private static AMOGeneCategory Compute(GeneDef def)
		{
			ModExtension_AMOGeneCompat ext = def.GetModExtension<ModExtension_AMOGeneCompat>();
			if (ext != null) return ext.category;
			if (IsCosmetic(def) || IsAddictionRelated(def)) return AMOGeneCategory.Inert;
			if (IsIncompatible(def)) return AMOGeneCategory.Incompatible;
			return AMOGeneCategory.Effective;
		}

		/// <summary>
		/// 外觀類：Pawn_GeneTracker.Notify_GenesChanged 遇到這些欄位會直接寫 pawn.story
		///（非人形 AMO 為 null → NRE；人形 AMO 則會被改掉外觀），一律視為隱性。
		/// </summary>
		public static bool IsCosmetic(GeneDef def)
		{
			return def.HasDefinedGraphicProperties
				|| def.skinIsHairColor
				|| def.skinColorBase.HasValue
				|| def.skinColorOverride.HasValue
				|| def.hairColorOverride.HasValue
				|| def.bodyType.HasValue
				|| !def.forcedHeadTypes.NullOrEmpty()
				|| def.forcedHair != null
				|| def.hairTagFilter != null
				|| def.beardTagFilter != null
				|| def.fur != null
				|| !def.tattoosVisible
				|| def.neverGrayHair
				|| def.womenCanHaveBeards
				|| def.minMelanin >= 0f
				|| def.soundCall != null
				|| def.soundDeath != null
				|| def.soundWounded != null;
		}

		/// <summary>成癮類：化學依賴、成癮抗性／免疫等所有綁定 ChemicalDef 的基因。</summary>
		public static bool IsAddictionRelated(GeneDef def)
		{
			return def.chemical != null || typeof(Gene_ChemicalDependency).IsAssignableFrom(def.geneClass);
		}

		/// <summary>依賴技能、特質、需求或血原質／死眠等人類專屬循環的基因。</summary>
		public static bool IsIncompatible(GeneDef def)
		{
			if (def.passionMod != null) return true;
			if (!def.enablesNeeds.NullOrEmpty()) return true;
			if (!def.forcedTraits.NullOrEmpty() || !def.suppressedTraits.NullOrEmpty()) return true;
			Type geneClass = def.geneClass;
			if (geneClass == null) return true;
			return typeof(Gene_Resource).IsAssignableFrom(geneClass)
				|| typeof(IGeneResourceDrain).IsAssignableFrom(geneClass)
				|| typeof(Gene_Deathrest).IsAssignableFrom(geneClass)
				|| typeof(Gene_PsychicBonding).IsAssignableFrom(geneClass)
				|| typeof(Gene_Bloodfeeder).IsAssignableFrom(geneClass);
		}
	}
}
