using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>玩家自訂的塗裝預設。機體、建築、武器、服裝共用；迷彩與疊加層只記 defName，缺少模組時仍保留在檔案裡。</summary>
    public class PaintPreset
    {
        public const string RootName = "PaintPreset";

        public string name;
        public Color color1 = Color.white;
        public Color color2 = Color.white;
        public Color color3 = Color.white;
        public float brightness;
        public string camoDefName;
        public string overlayDefName;

        public string filePath;

        public PaintPreset() { }

        public PaintPreset(Color color1, Color color2, Color color3, FFF_CamoDef camo, float brightness, FFF_OverlayDef overlay)
        {
            this.color1 = color1;
            this.color2 = color2;
            this.color3 = color3;
            this.brightness = brightness;
            camoDefName = camo?.defName;
            overlayDefName = overlay?.defName;
        }

        public FFF_CamoDef Camo => Resolve<FFF_CamoDef>(camoDefName);
        public FFF_OverlayDef Overlay => Resolve<FFF_OverlayDef>(overlayDefName);

        private static T Resolve<T>(string defName) where T : Def => defName.NullOrEmpty() ? null : DefDatabase<T>.GetNamedSilentFail(defName);

        public XDocument ToXml() => new XDocument(new XElement(RootName,
            new XElement("name", name),
            new XElement("color1", Write(color1)),
            new XElement("color2", Write(color2)),
            new XElement("color3", Write(color3)),
            new XElement("brightness", brightness.ToString("R", CultureInfo.InvariantCulture)),
            camoDefName.NullOrEmpty() ? null : new XElement("camoDef", camoDefName),
            overlayDefName.NullOrEmpty() ? null : new XElement("overlayDef", overlayDefName)));

        /// <summary>不是塗裝預設檔時回傳 null；內容壞掉時擲出例外，由呼叫端記錄。</summary>
        public static PaintPreset FromXml(string path)
        {
            XElement root = XDocument.Load(path).Root;
            if (root == null || root.Name.LocalName != RootName) return null;
            string name = ((string)root.Element("name"))?.Trim();
            float.TryParse((string)root.Element("brightness"), NumberStyles.Float, CultureInfo.InvariantCulture, out float brightness);
            return new PaintPreset
            {
                filePath = path,
                name = name.NullOrEmpty() ? Path.GetFileNameWithoutExtension(path) : name,
                color1 = Read(root, "color1"),
                color2 = Read(root, "color2"),
                color3 = Read(root, "color3"),
                brightness = Mathf.Clamp01(brightness),
                camoDefName = ((string)root.Element("camoDef"))?.Trim(),
                overlayDefName = ((string)root.Element("overlayDef"))?.Trim(),
            };
        }

        // 與 Def 相同的 0–255 寫法，方便手動編輯
        private static string Write(Color32 c) => $"({c.r}, {c.g}, {c.b})";

        private static Color Read(XElement root, string element)
        {
            string text = (string)root.Element(element);
            if (text.NullOrEmpty()) return Color.white;
            byte[] rgb = text.Trim().Trim('(', ')').Split(',').Select(s => byte.Parse(s.Trim(), CultureInfo.InvariantCulture)).ToArray();
            if (rgb.Length < 3) throw new FormatException(element + ": " + text);
            return new Color32(rgb[0], rgb[1], rgb[2], 255);
        }
    }

    /// <summary>塗裝預設庫：<c>Config/FFF_PaintPresets/*.xml</c>，一個預設一檔。不進存檔，換存檔、開新局都在。</summary>
    public static class PaintPresetDatabase
    {
        private static List<PaintPreset> all;

        public static string FolderPath => Path.Combine(GenFilePaths.ConfigFolderPath, "FFF_PaintPresets");

        public static IReadOnlyList<PaintPreset> All
        {
            get
            {
                if (all == null) Reload();
                return all;
            }
        }

        public static PaintPreset FindByName(string name) =>
            All.FirstOrDefault(p => string.Equals(p.name, name, StringComparison.OrdinalIgnoreCase));

        public static void Reload()
        {
            var loaded = new List<PaintPreset>();
            all = loaded;
            try
            {
                if (!Directory.Exists(FolderPath)) return;
                foreach (string path in Directory.GetFiles(FolderPath, "*.xml"))
                {
                    try
                    {
                        PaintPreset preset = PaintPreset.FromXml(path);
                        if (preset != null) loaded.Add(preset);
                        else Log.Warning("[Fortified] Skipped paint preset file (not a PaintPreset): " + path);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning("[Fortified] Skipped unreadable paint preset file " + path + ": " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[Fortified] Could not read paint preset folder: " + ex.Message);
            }
            loaded.SortBy(p => p.name);
        }

        /// <summary>以指定名稱寫入。已有檔案的預設寫回原檔，其餘同名者覆蓋（呼叫端先確認）。</summary>
        public static bool Save(PaintPreset preset, string name, out string error)
        {
            error = null;
            string oldName = preset.name;
            try
            {
                Directory.CreateDirectory(FolderPath);
                string path = preset.filePath ?? FindByName(name)?.filePath ?? NewFilePath(name);
                preset.name = name;
                // 先寫到暫存檔，寫到一半失敗時不會弄壞原本的預設
                string temp = path + ".tmp";
                preset.ToXml().Save(temp);
                File.Copy(temp, path, true);
                File.Delete(temp);
                Reload();
                return true;
            }
            catch (Exception ex)
            {
                preset.name = oldName;
                error = ex.Message;
                Log.Warning("[Fortified] Failed to save paint preset: " + ex);
                return false;
            }
        }

        public static bool Delete(PaintPreset preset, out string error)
        {
            error = null;
            try
            {
                File.Delete(preset.filePath);
                Reload();
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Warning("[Fortified] Failed to delete paint preset " + preset.filePath + ": " + ex.Message);
                return false;
            }
        }

        private static string NewFilePath(string name)
        {
            string safe = GenFile.SanitizedFileName(name);
            if (safe.Length > 40) safe = safe.Substring(0, 40);
            return Path.Combine(FolderPath, safe + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".xml");
        }
    }
}
