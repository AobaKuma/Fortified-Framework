using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using RimWorld;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 掛載組合：一整架飛機每個掛點的「指定」（<see cref="AerocraftSlotOrder"/>）。來源有兩種：機體 Def 的
    /// <see cref="AerocraftExtension.loadouts"/>（預設組合），以及玩家存在 <c>Config/FFF_AerocraftLoadouts</c> 的方案
    /// （<see cref="AerocraftLoadoutBlueprint"/>）。套用只改指定，殖民者再照指定卸下、掛彈、裝砲莢。
    /// </summary>
    public static class AerocraftLoadouts
    {
        /// <summary>飛彈物品 Def 預設構型的彈種鍵（與 <see cref="AerocraftHardpoints.GroupKey"/> 相同的格式）。</summary>
        public static string KeyFor(ThingDef missile)
        {
            MissileConfig config = DefaultConfig(missile);
            return config != null ? StrikeRoundUtility.GroupKey(config, null) : missile?.defName;
        }

        private static MissileConfig DefaultConfig(ThingDef missile)
        {
            MissileBodyDef body = missile?.GetCompProperties<CompProperties_MissileConfig>()?.defaultBody
                                  ?? missile?.GetModExtension<MissileItemExtension>()?.body;
            return body != null ? MissileConfig.NewWithDefaults(body) : null;
        }

        /// <summary>彈種鍵還原成構型：「彈體|部件|…」或沒有構型的物品 defName；解不出來為 null。</summary>
        public static MissileConfig ConfigForKey(string key)
        {
            if (key.NullOrEmpty()) { return null; }
            string[] bits = key.Split('|');
            MissileBodyDef body = DefDatabase<MissileBodyDef>.GetNamedSilentFail(bits[0]);
            if (body == null) { return DefaultConfig(DefDatabase<ThingDef>.GetNamedSilentFail(key)); }
            MissileConfig config = new MissileConfig(body);
            for (int i = 1; i < bits.Length; i++)
            {
                if (bits[i].NullOrEmpty()) { continue; }
                MissilePartDef part = DefDatabase<MissilePartDef>.GetNamedSilentFail(bits[i]);
                if (part == null) { return null; }
                config.parts.Add(part);
            }
            return config;
        }

        /// <summary>彈種鍵的顯示名稱；解不出來時用 <paramref name="fallback"/>。</summary>
        public static string LabelForKey(string key, string fallback)
        {
            MissileConfig config = ConfigForKey(key);
            return config?.body != null ? StrikeRoundUtility.GroupLabel(config, null) : fallback ?? key;
        }

        /// <summary>這筆指定放得進這架飛機的掛點嗎（掛點規格、可空射、砲莢清單）。</summary>
        public static bool Fits(AerocraftExtension ext, AerocraftLoadoutSlot s, out string reason)
        {
            reason = null;
            AerocraftHardpointSpec spec = AerocraftHardpoints.SpecFor(ext, s.slot);
            if (spec == null) { reason = "no such hardpoint"; return false; }
            switch (s.kind)
            {
                case AerocraftSlotOrderKind.Missile:
                    MissileBodyDef body = ConfigForKey(s.Key)?.body;
                    if (body == null) { reason = "unknown missile " + (s.Key ?? "(none)"); return false; }
                    if (!spec.Accepts(body)) { reason = "hardpoint does not take " + body.defName; return false; }
                    return true;
                case AerocraftSlotOrderKind.AnyStrike:
                    if (!spec.AcceptsMissiles) { reason = "hardpoint takes no missiles"; return false; }
                    return true;
                case AerocraftSlotOrderKind.Pod:
                    if (s.pod == null || !spec.acceptsPods || !ext.podOptions.Contains(s.pod)) { reason = "hardpoint does not take pod " + (s.pod?.defName ?? "(none)"); return false; }
                    return true;
                default:
                    return true;
            }
        }

        /// <summary>
        /// 套用到一架飛機：列到的掛點照指定，沒列到的卸空。放不進去的筆數回傳在 <paramref name="skipped"/>
        /// （掛點研究未完成時，飛彈的指定也略過）。
        /// </summary>
        public static void Apply(CompAerocraft comp, IEnumerable<AerocraftLoadoutSlot> slots, out int skipped)
        {
            skipped = 0;
            AerocraftExtension ext = comp?.Ext;
            if (ext == null) { return; }
            int count = ext.HardpointCount;
            var bySlot = new Dictionary<int, AerocraftLoadoutSlot>();
            foreach (AerocraftLoadoutSlot s in slots ?? Enumerable.Empty<AerocraftLoadoutSlot>())
            {
                if (s == null) { continue; }
                bool missile = s.kind == AerocraftSlotOrderKind.Missile || s.kind == AerocraftSlotOrderKind.AnyStrike;
                if (s.slot < 0 || s.slot >= count || !Fits(ext, s, out _) || (missile && !ext.HardpointsUnlocked)) { skipped++; continue; }
                bySlot[s.slot] = s;
            }
            for (int i = 0; i < count; i++)
            {
                if (!bySlot.TryGetValue(i, out AerocraftLoadoutSlot s))
                {
                    comp.State.SetOrder(i, AerocraftSlotOrderKind.Empty);
                    continue;
                }
                string key = s.kind == AerocraftSlotOrderKind.Missile ? s.Key : null;
                string label = key != null ? LabelForKey(key, s.groupLabel) : null;
                comp.State.SetOrder(i, s.kind, key, label, s.kind == AerocraftSlotOrderKind.Pod ? s.pod : null);
            }
        }

        /// <summary>
        /// 目前的掛載組合：有指定的掛點照指定；「不指定」的掛點照現在掛著的東西（空的記成卸空）。
        /// </summary>
        public static List<AerocraftLoadoutSlot> Capture(CompAerocraft comp)
        {
            var list = new List<AerocraftLoadoutSlot>();
            int count = comp?.Ext?.HardpointCount ?? 0;
            for (int i = 0; i < count; i++)
            {
                AerocraftSlotOrder o = comp.State.OrderAt(i);
                if (o != null && o.kind != AerocraftSlotOrderKind.Keep)
                {
                    list.Add(new AerocraftLoadoutSlot { slot = i, kind = o.kind, groupKey = o.groupKey, groupLabel = o.groupLabel, pod = o.pod });
                    continue;
                }
                Thing store = AerocraftHardpoints.StoreAt(comp, i);
                AerocraftHardpoint pod = AerocraftHardpoints.PodAt(comp, i);
                if (store != null && !store.Destroyed)
                {
                    list.Add(new AerocraftLoadoutSlot { slot = i, kind = AerocraftSlotOrderKind.Missile, groupKey = AerocraftHardpoints.GroupKey(store), groupLabel = AerocraftHardpoints.GroupLabel(store) });
                }
                else if (pod != null)
                {
                    list.Add(new AerocraftLoadoutSlot { slot = i, kind = AerocraftSlotOrderKind.Pod, pod = pod.pod });
                }
                else
                {
                    list.Add(new AerocraftLoadoutSlot { slot = i, kind = AerocraftSlotOrderKind.Empty });
                }
            }
            return list;
        }
    }

    /// <summary>
    /// 玩家存的掛載方案：機體 defName＋每個掛點的指定，存成 Config 目錄下的一個 XML 檔（跨存檔、可分享）。
    /// 只存字串，套用時才解析：Def 不在了的掛點略過，不會壞掉其他方案。
    /// </summary>
    public class AerocraftLoadoutBlueprint
    {
        public const int CurrentVersion = 1;

        public class Entry
        {
            public int slot;
            public AerocraftSlotOrderKind kind;
            public string groupKey;
            public string groupLabel;
            public string podDefName;
        }

        public int version = CurrentVersion;
        public string name;
        public string airframeDefName;
        public List<Entry> entries = new List<Entry>();
        public string savedByModVersion;
        public string filePath;

        public ThingDef Airframe => DefDatabase<ThingDef>.GetNamedSilentFail(airframeDefName ?? string.Empty);

        /// <summary>轉成指定；砲莢 Def 不在了的那筆變成 null（套用時計入略過）。</summary>
        public List<AerocraftLoadoutSlot> ToSlots()
        {
            var list = new List<AerocraftLoadoutSlot>();
            foreach (Entry e in entries)
            {
                AerocraftWeaponPodDef pod = e.podDefName.NullOrEmpty() ? null : DefDatabase<AerocraftWeaponPodDef>.GetNamedSilentFail(e.podDefName);
                if (e.kind == AerocraftSlotOrderKind.Pod && pod == null) { list.Add(null); continue; }
                list.Add(new AerocraftLoadoutSlot { slot = e.slot, kind = e.kind, groupKey = StrikeRoundUtility.CurrentGroupKey(e.groupKey), groupLabel = e.groupLabel, pod = pod });
            }
            return list;
        }

        public static AerocraftLoadoutBlueprint From(CompAerocraft comp, string name)
        {
            return new AerocraftLoadoutBlueprint
            {
                name = name,
                airframeDefName = comp.parent.def.defName,
                entries = AerocraftLoadouts.Capture(comp).Select(s => new Entry
                {
                    slot = s.slot, kind = s.kind, groupKey = s.groupKey, groupLabel = s.groupLabel, podDefName = s.pod?.defName,
                }).ToList(),
                savedByModVersion = LoadedModManager.GetMod<FortifiedMod>()?.Content?.ModMetaData?.ModVersion ?? "1.7-dev",
            };
        }

        public XDocument ToXml()
        {
            XElement root = new XElement("AerocraftLoadoutBlueprint",
                new XElement("version", version),
                new XElement("name", name ?? string.Empty),
                new XElement("airframe", airframeDefName ?? string.Empty),
                new XElement("slots", entries.Select(e =>
                {
                    XElement li = new XElement("li", new XElement("slot", e.slot), new XElement("kind", e.kind.ToString()));
                    if (!e.groupKey.NullOrEmpty()) { li.Add(new XElement("groupKey", e.groupKey)); }
                    if (!e.groupLabel.NullOrEmpty()) { li.Add(new XElement("groupLabel", e.groupLabel)); }
                    if (!e.podDefName.NullOrEmpty()) { li.Add(new XElement("pod", e.podDefName)); }
                    return li;
                })),
                new XElement("savedByModVersion", savedByModVersion ?? string.Empty));
            return new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        }

        /// <summary>讀一個方案檔；不是方案檔時回傳 null。</summary>
        public static AerocraftLoadoutBlueprint FromXml(string path)
        {
            XElement root = XDocument.Load(path).Root;
            if (root == null || root.Name.LocalName != "AerocraftLoadoutBlueprint") { return null; }
            var bp = new AerocraftLoadoutBlueprint
            {
                filePath = path,
                version = int.TryParse((string)root.Element("version"), out int v) ? v : CurrentVersion,
                name = (string)root.Element("name"),
                airframeDefName = (string)root.Element("airframe"),
                savedByModVersion = (string)root.Element("savedByModVersion"),
            };
            foreach (XElement li in root.Element("slots")?.Elements("li") ?? Enumerable.Empty<XElement>())
            {
                if (!int.TryParse((string)li.Element("slot"), out int slot)) { continue; }
                if (!Enum.TryParse((string)li.Element("kind"), out AerocraftSlotOrderKind kind)) { continue; }
                bp.entries.Add(new Entry
                {
                    slot = slot,
                    kind = kind,
                    groupKey = (string)li.Element("groupKey"),
                    groupLabel = (string)li.Element("groupLabel"),
                    podDefName = (string)li.Element("pod"),
                });
            }
            return bp;
        }
    }

    /// <summary>掛載方案庫：<c>Config/FFF_AerocraftLoadouts/*.xml</c>，一方案一檔，不進存檔。第一次讀取時才載入。</summary>
    public static class AerocraftLoadoutDatabase
    {
        private static List<AerocraftLoadoutBlueprint> all;

        public static string FolderPath => Path.Combine(GenFilePaths.ConfigFolderPath, "FFF_AerocraftLoadouts");

        public static IReadOnlyList<AerocraftLoadoutBlueprint> All
        {
            get
            {
                if (all == null) { Reload(); }
                return all;
            }
        }

        /// <summary>這種機體的方案（依名稱排序）。</summary>
        public static IEnumerable<AerocraftLoadoutBlueprint> For(ThingDef airframe)
            => All.Where(b => airframe != null && b.airframeDefName == airframe.defName);

        public static AerocraftLoadoutBlueprint Find(ThingDef airframe, string name)
            => name.NullOrEmpty() ? null : For(airframe).FirstOrDefault(b => b.name == name);

        public static void Reload()
        {
            all = new List<AerocraftLoadoutBlueprint>();
            if (!Directory.Exists(FolderPath)) { return; }
            foreach (string path in Directory.GetFiles(FolderPath, "*.xml"))
            {
                try
                {
                    AerocraftLoadoutBlueprint bp = AerocraftLoadoutBlueprint.FromXml(path);
                    if (bp != null) { all.Add(bp); }
                    else { Log.Warning("[Fortified] Skipped aircraft loadout file (not an AerocraftLoadoutBlueprint): " + path); }
                }
                catch (Exception ex)
                {
                    Log.Warning("[Fortified] Skipped unreadable aircraft loadout file " + path + ": " + ex.Message);
                }
            }
            all.SortBy(b => b.name ?? string.Empty);
        }

        /// <summary>寫入方案；同機體同名者覆蓋原檔（呼叫端先確認）。</summary>
        public static bool Save(AerocraftLoadoutBlueprint bp, out string error)
        {
            error = null;
            try
            {
                Directory.CreateDirectory(FolderPath);
                AerocraftLoadoutBlueprint existing = Find(bp.Airframe, bp.name);
                string path = existing?.filePath ?? NewFilePath(bp.airframeDefName + "_" + bp.name);
                bp.ToXml().Save(path);
                bp.filePath = path;
                Reload();
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Warning("[Fortified] Failed to save aircraft loadout: " + ex);
                return false;
            }
        }

        public static bool Delete(AerocraftLoadoutBlueprint bp)
        {
            if (bp?.filePath == null) { return false; }
            try
            {
                if (File.Exists(bp.filePath)) { File.Delete(bp.filePath); }
                Reload();
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning("[Fortified] Failed to delete aircraft loadout " + bp.filePath + ": " + ex.Message);
                return false;
            }
        }

        private static string NewFilePath(string name)
        {
            string safe = GenFile.SanitizedFileName(name.NullOrEmpty() ? "loadout" : name);
            if (safe.Length > 48) { safe = safe.Substring(0, 48); }
            string hash = ((uint)(name ?? string.Empty).GetHashCode() ^ (uint)DateTime.UtcNow.Ticks).ToString("x8").Substring(0, 6);
            return Path.Combine(FolderPath, safe + "_" + hash + ".xml");
        }
    }
}
