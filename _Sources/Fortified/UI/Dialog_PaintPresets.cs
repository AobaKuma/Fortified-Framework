using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>塗裝預設清單，由調色視窗開啟：保存目前的設定，或把預設載入到預覽。</summary>
    public class Dialog_PaintPresets : Window
    {
        private const float RowHeight = 44f;

        private readonly Action<PaintPreset> onPick;
        private readonly Func<PaintPreset> current;
        private Vector2 scrollPos;

        public override Vector2 InitialSize => new Vector2(560f, 560f);

        public Dialog_PaintPresets(Action<PaintPreset> onPick, Func<PaintPreset> current)
        {
            this.onPick = onPick;
            this.current = current;
            forcePause = true;
            doCloseX = true;
            closeOnAccept = false;
            absorbInputAroundWindow = true;
            PaintPresetDatabase.Reload();
        }

        public override void DoWindowContents(Rect inRect)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(inRect.x, inRect.y, inRect.width - 30f, 32f), "FFF_PaintPresets".Translate());
            Text.Font = GameFont.Small;

            float bottom = inRect.yMax - 36f;
            if (Widgets.ButtonText(new Rect(inRect.x, bottom, inRect.width, 36f), "FFF_SavePaintPreset".Translate())) SaveNew();
            bottom -= 8f;

            Rect outRect = new Rect(inRect.x, inRect.y + 38f, inRect.width, bottom - inRect.y - 38f);
            Widgets.DrawMenuSection(outRect);
            outRect = outRect.ContractedBy(4f);

            // 按鈕會重新載入清單，先取得這一輪的參考
            IReadOnlyList<PaintPreset> presets = PaintPresetDatabase.All;
            if (presets.Count == 0)
            {
                Text.Anchor = TextAnchor.MiddleCenter;
                GUI.color = Color.gray;
                Widgets.Label(outRect, "FFF_NoPaintPresets".Translate());
                GUI.color = Color.white;
                Text.Anchor = TextAnchor.UpperLeft;
                return;
            }

            Rect viewRect = new Rect(0f, 0f, outRect.width - 16f, presets.Count * RowHeight);
            Widgets.BeginScrollView(outRect, ref scrollPos, viewRect);
            for (int i = 0; i < presets.Count; i++)
                DrawRow(new Rect(0f, i * RowHeight, viewRect.width, RowHeight), presets[i], i);
            Widgets.EndScrollView();
        }

        private void DrawRow(Rect row, PaintPreset preset, int index)
        {
            if (index % 2 == 1) Widgets.DrawLightHighlight(row);
            Widgets.DrawHighlightIfMouseover(row);

            // 沒有迷彩時只會用到第一色
            float x = row.x + 6f;
            int swatches = preset.camoDefName.NullOrEmpty() ? 1 : 3;
            for (int i = 0; i < swatches; i++)
            {
                Rect swatch = new Rect(x + i * 24f, row.y + 12f, 20f, 20f);
                Widgets.DrawBoxSolid(swatch, i == 0 ? preset.color1 : i == 1 ? preset.color2 : preset.color3);
                Widgets.DrawBox(swatch);
            }
            x += 80f;

            float right = row.xMax - 6f;
            if (IconButton(ref right, row, TexButton.Delete, "FFF_DeletePaintPreset")) ConfirmDelete(preset);
            if (IconButton(ref right, row, TexButton.Rename, "FFF_RenamePaintPreset")) Rename(preset);
            if (IconButton(ref right, row, TexButton.Save, "FFF_OverwritePaintPreset")) ConfirmOverwrite(preset.name, () => Overwrite(preset));

            Rect pickRect = new Rect(right - 84f, row.y + 7f, 80f, 30f);
            if (Widgets.ButtonText(pickRect, "FFF_LoadPaintPreset".Translate()))
            {
                Close();
                onPick(preset);
            }

            float textW = pickRect.x - x - 6f;
            Text.WordWrap = false;
            Widgets.Label(new Rect(x, row.y + 2f, textW, 24f), preset.name.Truncate(textW));
            Text.Font = GameFont.Tiny;
            GUI.color = Color.gray;
            string detail = Detail(preset);
            Widgets.Label(new Rect(x, row.y + 23f, textW, 20f), detail.Truncate(textW));
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
            Text.WordWrap = true;
            TooltipHandler.TipRegion(new Rect(x, row.y, textW, row.height), preset.name + "\n" + detail);
        }

        private static bool IconButton(ref float right, Rect row, Texture2D icon, string tipKey)
        {
            Rect rect = new Rect(right - 24f, row.y + 10f, 24f, 24f);
            right -= 30f;
            TooltipHandler.TipRegion(rect, tipKey.Translate());
            return Widgets.ButtonImage(rect, icon);
        }

        private static string Detail(PaintPreset preset)
        {
            string text = preset.camoDefName.NullOrEmpty() ? (string)"FFF_CamoStandard".Translate() : DefLabel(preset.Camo, preset.camoDefName);
            if (!preset.overlayDefName.NullOrEmpty()) text += " / " + DefLabel(preset.Overlay, preset.overlayDefName);
            return text;
        }

        private static string DefLabel(Def def, string defName) =>
            def == null ? (string)"FFF_PaintPresetMissing".Translate(defName) : def.label ?? def.defName;

        private void SaveNew()
        {
            int n = PaintPresetDatabase.All.Count;
            string name;
            do name = "FFF_PaintPresetDefaultName".Translate(++n);
            while (PaintPresetDatabase.FindByName(name) != null);

            Find.WindowStack.Add(new Dialog_NamePaintPreset(name, chosen =>
            {
                if (PaintPresetDatabase.FindByName(chosen) is { } existing) ConfirmOverwrite(chosen, () => Overwrite(existing));
                else Save(current(), chosen);
            }));
        }

        private void Overwrite(PaintPreset existing)
        {
            PaintPreset preset = current();
            preset.filePath = existing.filePath;
            Save(preset, existing.name);
        }

        private static void Rename(PaintPreset preset)
        {
            Find.WindowStack.Add(new Dialog_NamePaintPreset(preset.name, chosen => Save(preset, chosen),
                chosen => PaintPresetDatabase.FindByName(chosen) is { } other && other.filePath != preset.filePath));
        }

        private static void ConfirmOverwrite(string name, Action action) =>
            Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("FFF_ConfirmOverwritePaintPreset".Translate(name), action));

        private static void ConfirmDelete(PaintPreset preset) =>
            Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("FFF_ConfirmDeletePaintPreset".Translate(preset.name), () =>
            {
                if (!PaintPresetDatabase.Delete(preset, out string error)) Failed(error);
            }, destructive: true));

        private static void Save(PaintPreset preset, string name)
        {
            if (PaintPresetDatabase.Save(preset, name, out string error))
                Messages.Message("FFF_PaintPresetSaved".Translate(name), MessageTypeDefOf.TaskCompletion, false);
            else Failed(error);
        }

        private static void Failed(string error) =>
            Messages.Message("FFF_PaintPresetFileError".Translate(error), MessageTypeDefOf.RejectInput, false);
    }

    public class Dialog_NamePaintPreset : Dialog_Rename<IRenameable>
    {
        private readonly Action<string> onAccept;
        private readonly Predicate<string> nameTaken;

        protected override int MaxNameLength => 41;

        public Dialog_NamePaintPreset(string initialName, Action<string> onAccept, Predicate<string> nameTaken = null) : base(null)
        {
            this.onAccept = onAccept;
            this.nameTaken = nameTaken;
            curName = initialName;
        }

        protected override AcceptanceReport NameIsValid(string name)
        {
            name = name.Trim();
            if (name.Length == 0) return false;
            if (nameTaken != null && nameTaken(name)) return "NameIsInUse".Translate();
            return true;
        }

        protected override void OnRenamed(string name) => onAccept(name.Trim());
    }
}
