using System.Collections.Generic;
using Fortified;
using RimWorld;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>導彈可自定義的部件類別（裝配槽位）。</summary>


    /// <summary>
    /// 發射方式。純建造限制＋視覺：垂直發射架不可建於重力船基structure 且為單一朝向；
    /// 傾斜發射架可旋轉。不影響彈道數值。Both 表示彈體本身可被任一型發射平台使用。
    /// </summary>
    public enum MissileLaunchMode
    {
        Tilt,       // 傾斜發射（可旋轉、可上重力船）
        Vertical,   // 垂直發射（單一朝向、禁止建於 substructure）
        Both        // 彈體可同時相容傾斜與垂直平台
    }

    /// <summary>導彈自定義（裝配）介面所在位置。</summary>
    public enum MissileCustomizeLocation
    {
        None,            // 不可自定義（巡飛彈、輕型導彈）
        Item,            // 在導彈物品上以 ITab 裝配（現有中型彈體的範本行為）
        StorageBuilding, // 在專屬儲存建築上消耗資源調整（設計文件之中型導彈目標行為）
        Launcher         // 直接在發射架上建造／自定義（彈道導彈，無物品型態）
    }

    /// <summary>
    /// 導彈彈體定義。提供基礎參數，並決定此彈體開放哪些裝配槽位、抵達時使用哪個 incoming skyfaller。
    /// </summary>
    public class MissileBodyDef : Def
    {
        // ===== 分級（四階導彈分類）=====
        /// <summary>導彈尺寸分級，決定可用的發射平台與儲存架。</summary>
        public MissileSizeClassDef sizeClass; // null = Medium（ResolveReferences）

        /// <summary>此彈體可被哪種發射平台使用（Tilt／Vertical／Both）。</summary>
        public MissileLaunchMode launchMode = MissileLaunchMode.Both;

        /// <summary>自定義介面所在位置；None 表示此彈體不可自定義。</summary>
        public MissileCustomizeLocation customizeLocation = MissileCustomizeLocation.Item;

        // 基礎參數
        public float baseExplosionRadius = 5f;
        public DamageDef baseDamageDef;          // 為 null 時於 MissileConfig 內回退為 Bomb
        public int baseDamageAmount = 100;
        public float baseScatter = 3f;           // 命中偏移半徑（格）
        public float baseWorldSpeedFactor = 1f;  // 世界地圖旅行速度倍率
        public int baseRange = 0;                // 額外固定射程加成（世界 tile）

        /// <summary>
        /// 具導引能力時，飛行中可更新終端位置（追蹤移動目標）的次數。
        /// 次數用完後沿最後位置飛行，目標若已離開即落空（逃逸區）。無導引能力時不生效。
        /// </summary>
        public int terminalUpdates = 0;

        // 燃料與推進效率（決定射程）
        public float baseFuel = 100f;            // 彈體基礎燃料量
        public float baseSpecificImpulse = 3f;   // 基礎比衝（推進效率）
        public float rangePerFuelImpulse = 0.1f; // 射程換算係數：射程 ≈ 燃料 × 比衝 × 此係數

        // 載荷容量係數（N）
        /// <summary>
        /// 載荷容量係數 N。所有戰鬥部（WarheadEffect）與載荷（PayloadEffect）
        /// 的效果強度、範圍均以此值縮放。預設 5。
        /// </summary>
        public float payloadCapacity = 5f;

        // 裝配相關
        public int assembleWorkAmount = 600;     // 套用一次裝配變更所需工作量
        public float refundFraction = 0.5f;      // 移除/更換部件時退還的資源比例

        /// <summary>此彈體開放的裝配槽位。</summary>
        public List<MissilePartCategoryDef> slots = new List<MissilePartCategoryDef>();

        /// <summary>
        /// 建造時自帶的預設零件。新造的導彈（物品或發射井）會直接套用這組零件，
        /// 建造價格已包含它們的材料；之後重新裝配才需再搬料。
        /// 只取 CompatibleWith(body) 成立者，同類別取第一個。
        /// </summary>
        public List<MissilePartDef> defaultParts;

        /// <summary>
        /// 彈體內建的選目標方式（XML Class 指定 <see cref="GuidanceType"/> 子類），沒有裝導引部件時使用，
        /// 例如巡飛彈以電視制導由操作員選點。預設只影響落點選擇，不提供導引能力（跨圖層、終端更新）；
        /// 見 <see cref="builtInTerminalGuidance"/>。
        /// </summary>
        public GuidanceType builtInGuidance;

        /// <summary>
        /// 內建導引是否也提供導引能力（可跨圖層、可依 <see cref="terminalUpdates"/> 追蹤移動目標），
        /// 例如反艦巡飛彈的內建主動雷達。只在沒有導引部件、且 <see cref="builtInGuidance"/> 本身具導引能力時生效。
        /// </summary>
        public bool builtInTerminalGuidance = false;

        /// <summary>
        /// 作為攔截彈時的命中率係數：乘在火控雷達算出的中過程命中率上（地圖層與世界層皆同）。
        /// 老式攔截彈 &lt; 1，先進半主動彈 &gt; 1。
        /// </summary>
        public float interceptHitFactor = 1f;

        /// <summary>
        /// 作為攔截彈時的最小／最大接戰距離（世界地表格）：陣地到預計會合點的距離要在範圍內才發射。
        /// 最大值 0 = 不限。只用在世界層陣地防空；地圖層、單兵發射與飛行器空射各有自己的射程。
        /// </summary>
        public float minEngageTiles = 0f;
        public float maxEngageTiles = 0f;

        /// <summary>
        /// 交戰領域（<see cref="CombatDomainDef"/>）：這個彈體的航跡屬於哪個領域、當攔截彈時打哪個領域。
        /// DMSE 的導彈全是空中；其他 mod 的魚雷可設成 Underwater，只會被打水下的火控與攔截彈接戰。
        /// </summary>
        public CombatDomainDef domain; // null = 空中（CombatDomainUtility.Resolve）

        /// <summary>
        /// 交戰判定（能不能從 A 打 B、射程怎麼算）；null = DMSE 預設（直線射程、跨圖層要有導引）。
        /// <c>&lt;engageWorker Class="..." /&gt;</c>
        /// </summary>
        public MissileEngageWorker engageWorker;

        /// <summary>
        /// 在發射架上選用此彈體所需的研究（只對 <see cref="MissileCustomizeLocation.Launcher"/> 型彈體有意義：
        /// 物品型彈體由配方的研究擋住）。
        /// </summary>
        public List<ResearchProjectDef> researchPrerequisites;

        public bool ResearchSatisfied
        {
            get
            {
                if (researchPrerequisites == null) { return true; }
                for (int i = 0; i < researchPrerequisites.Count; i++)
                {
                    if (!researchPrerequisites[i].IsFinished) { return false; }
                }
                return true;
            }
        }

        public override IEnumerable<StatDrawEntry> SpecialDisplayStats(StatRequest req)
        {
            foreach (StatDrawEntry e in base.SpecialDisplayStats(req)) { yield return e; }
            foreach (StatDrawEntry e in MissileInfoCardUtility.BodyStats(this)) { yield return e; }
        }

        /// <summary>抵達目標後生成的 incoming skyfaller（thingClass 應為 DMSE.MissileIncoming）。</summary>
        public ThingDef incomingSkyfaller;

        /// <summary>
        /// 此彈體的發射 Projectile（thingClass 應為 <see cref="Projectile_MissileLaunch"/>）：升空外觀與發射尾焰隨彈體而定，
        /// 對地發射與當作攔截彈發射都用它。沒有時退回平台的 skyfaller / interceptorSkyfaller。
        /// </summary>
        public ThingDef launchProjectile;

        /// <summary>
        /// 可以從跑道頭滑跑起飛（<see cref="CompMissileLauncher_Runway"/>）：起飛動畫的 ThingDef（thingClass 為
        /// <see cref="AerocraftTakeoffRun"/>）。null＝不能放在跑道頭發射。
        /// </summary>
        public ThingDef runwayTakeoff;

        /// <summary>設計名稱用的短詞（見 <see cref="MissileDesignNamer"/>）；null 時退回 label。</summary>
        [MustTranslate]
        public string designWord;

        /// <summary>
        /// 此彈體專屬的命名規則（型號代字、編號範圍與樣板包，見 <see cref="MissileNamerDef"/>）。
        /// null 時沿用通用樣板 <c>DMSE_NamerMissileDesign</c>：只有部件詞，沒有型號代字。
        /// </summary>
        public MissileNamerDef namer;

        /// <summary>彈體自帶的飛彈行為（見 <see cref="MissileBehaviorProps"/>）。</summary>
        public List<MissileBehaviorProps> behaviors;

        /// <summary>
        /// 只在飛行中由母彈釋放（分導重返載具、誘餌）：不從地面發射、不在任何地方裝配，所以不需要
        /// <see cref="launchProjectile"/>，<see cref="customizeLocation"/> 應為 None
        /// （docs/MIRV分導彈頭與誘餌載荷_實作計畫.md §5）。
        /// </summary>
        public bool releasedInFlight;

        /// <summary>
        /// 能不能掛在飛行器掛點上、從空中發射；不寫時沿用尺寸分級的 <see cref="MissileSizeClassDef.allowsAirLaunch"/>。
        /// 用來在單一彈體上開放或關閉空射，不必動整個分級。判定一律用 <see cref="AirLaunchable"/>。
        /// </summary>
        public bool? airLaunchable;

        /// <summary>實際的空射許可：彈體設定優先，否則看尺寸分級；飛行中釋放的子彈體一律不行。</summary>
        public bool AirLaunchable => !releasedInFlight && (airLaunchable ?? sizeClass?.allowsAirLaunch ?? false);

        /// <summary>誘餌設定；null = 不是誘餌（docs/MIRV分導彈頭與誘餌載荷_實作計畫.md §7.1）。</summary>
        public DecoyProps decoy;

        public override void ResolveReferences()
        {
            base.ResolveReferences();
            // 列舉時代的預設值是 Medium；Def 欄位不能在宣告時給預設（DefOf 還沒綁定）。
            sizeClass ??= DefDatabase<MissileSizeClassDef>.GetNamedSilentFail("Medium");
        }

        public override IEnumerable<string> ConfigErrors()
        {
            foreach (string error in base.ConfigErrors()) { yield return error; }
            if (slots != null && slots.Contains(null)) { yield return $"{defName}: slots has an entry that is not a MissilePartCategoryDef"; }
            if (releasedInFlight && customizeLocation != MissileCustomizeLocation.None)
            {
                yield return $"{defName}: releasedInFlight bodies must use customizeLocation None";
            }
            if (minEngageTiles < 0f || maxEngageTiles < 0f || (maxEngageTiles > 0f && maxEngageTiles <= minEngageTiles))
            {
                yield return $"{defName}: minEngageTiles ({minEngageTiles}) and maxEngageTiles ({maxEngageTiles}) must not be negative, and the maximum must be larger than the minimum (0 = unlimited)";
            }
            if (decoy != null && !releasedInFlight)
            {
                yield return $"{defName}: decoy bodies must be releasedInFlight";
            }
            if (airLaunchable == true && releasedInFlight)
            {
                yield return $"{defName}: releasedInFlight bodies cannot be airLaunchable";
            }
            if (behaviors == null) { yield break; }
            foreach (MissileBehaviorProps props in behaviors)
            {
                foreach (string error in props.ConfigErrors(this)) { yield return error; }
            }
        }

        public string uiIconPath;

        private Texture2D iconInt;
        public Texture2D Icon
        {
            get
            {
                if (iconInt == null && !uiIconPath.NullOrEmpty())
                {
                    iconInt = ContentFinder<Texture2D>.Get(uiIconPath, false);
                }
                return iconInt;
            }
        }

        /// <summary>世界地圖上的航跡圖示；null 時用 WorldObjectDef 的 expandingIconTexture。</summary>
        public string expandingIconPath;

        private Texture2D expandingIconInt;
        public Texture2D ExpandingIcon
        {
            get
            {
                if (expandingIconInt == null && !expandingIconPath.NullOrEmpty())
                {
                    expandingIconInt = ContentFinder<Texture2D>.Get(expandingIconPath, false);
                }
                return expandingIconInt;
            }
        }
    }

    /// <summary>
    /// 導彈部件定義。屬於某個裝配槽位類別，提供對彈體基礎參數的數值修正。
    /// </summary>
    public class MissilePartDef : Def
    {
        public MissilePartCategoryDef category;

        /// <summary>裝上此部件時加入的飛彈行為（見 <see cref="MissileBehaviorProps"/>）。</summary>
        public List<MissileBehaviorProps> behaviors;

        /// <summary>裝配此部件所需資源。</summary>
        public List<ThingDefCountClass> costList;

        /// <summary>
        /// 雷達截面倍率（P4 誘餌酬載）：乘在世界航跡的 <see cref="AirTargetExtension.distanceLevel"/> 上，
        /// 讓便宜的導彈看起來像大彈——更早被偵測，具威脅評估的防空會優先接戰它。
        /// 小於 1 者為突防誘餌（較晚被偵測）。
        /// </summary>
        public float signatureFactor = 1f;

        /// <summary>
        /// 電子干擾強度（0–1）：箔條／干擾絲每次觸發時的斷鎖機率係數。
        /// 與 <see cref="signatureFactor"/> 不同：這是主動、有限次、只影響鎖定的手段。
        /// </summary>
        public float jamStrength = 0f;

        /// <summary>箔條／干擾絲的攜帶次數（發射時裝填、飛行中不補充）。</summary>
        public int chaffCharges = 0;

        // 數值修正（加算；guidance 的 scatterOffset 可為負以收緊散布）
        public float explosionRadiusOffset = 0f;
        public DamageDef damageDefOverride;       // 彈頭：覆寫傷害型別
        public int damageAmountOffset = 0;
        public float scatterOffset = 0f;          // 導引：負值降低命中偏移
        public float worldSpeedFactorOffset = 0f; // 推進：飛行速度
        public float specificImpulseOffset = 0f;  // 推進：比衝加成（推進效率，影響射程）
        public float fuelOffset = 0f;             // 燃料量加成
        public int rangeOffset = 0;               // 額外固定射程加成

        // 特殊酬載：落點額外效果
        public float payloadExplosionRadius = 0f;
        public DamageDef payloadDamageDef;
        public int payloadDamageAmount = 0;
        public ThingDef payloadSpawnThing;        // 例如毒氣／煙霧的填充物
        public float payloadSpawnChance = 1f;
        public int payloadSpawnCount = 1;

        // ---- 行為類別（以 XML Class 屬性指定子類別；留空 = 無特殊效果）----

        /// <summary>
        /// 戰鬥部效果（Warhead slot 專用）。在主彈體爆炸後執行。
        /// 支援 8 種子類別：ContinuousRod、ExtendedFuel、Airburst、TungstenPenetrator、
        /// Incendiary、EMP、AnimalBerserk、BerserkPulse。
        /// </summary>
        public WarheadEffect warheadEffect;

        /// <summary>
        /// 導引頭行為（Guidance slot 專用）。決定導彈抵達後的落點（玩家與敵方發射皆適用，
        /// 電視制導在玩家發射時改為手動選點）。子類別：Inertial、AntiRadiation、HeatSource（舊名 Infrared）、
        /// ElectromagneticSignal（舊名 HighEnergy）、TV、Laser、FireControl。
        /// </summary>
        public GuidanceType guidanceType;

        /// <summary>
        /// 載荷效果（Payload slot 專用）。在戰鬥部效果後執行。
        /// 支援 8 種子類別：None、HighExplosive、Cluster、Defoliant、FireFoam、
        /// Antiparticle、ToxicGas、AirburstTungsten。
        /// </summary>
        public PayloadEffect payloadEffect;

        // ---- 盤旋飛控（Payload 槽專用；與戰鬥部／載荷效果無關，屬於飛行行為）----

        public int loiterTicks = 0;

        /// <summary>盤旋期間重新執行導引頭的間隔（ticks）。</summary>
        public int loiterRetryTicks = 250;

        /// <summary>只有分級允許盤旋（<see cref="MissileSizeClassDef.allowsLoiter"/>，出貨是巡飛彈）的彈體能裝配此部件。</summary>
        public bool requiresLoiteringBody = false;

        /// <summary>
        /// 沒有指定 <see cref="guidanceType"/> 的導引部件是否仍具導引能力（例：精確導引頭）。
        /// 有 guidanceType 時以 <see cref="GuidanceType.TerminalGuidance"/> 為準。
        /// </summary>
        public bool terminalGuidance = false;

        /// <summary>此部件是否提供導引能力：可跨圖層打擊、可依彈體次數更新終端位置。</summary>
        public bool ProvidesTerminalGuidance => guidanceType != null ? guidanceType.TerminalGuidance : terminalGuidance;

        /// <summary>相容彈體；null/空 = 相容所有具有此槽位的彈體。</summary>
        public List<MissileBodyDef> compatibleBodies;

        public List<ResearchProjectDef> researchPrerequisites;

        /// <summary>設計名稱用的短詞（見 <see cref="MissileDesignNamer"/>）；null 時退回 label。</summary>
        [MustTranslate]
        public string designWord;

        /// <summary>命名時略過此部件（例如「無酬載」「標準推進」這類預設空部件）。</summary>
        public bool omitFromDesignName = false;

        public string uiIconPath;

        /// <summary>
        /// 共用文字來源：自身沒寫的 label／description／designWord 從這個部件複製（數值不複製）。
        /// 給「同一種部件、不同彈體各一份數值」的情況用，文字與翻譯只需寫在來源部件上。
        /// 複製在 <see cref="ResolveReferences"/>，此時 DefInjected 早段注入已完成，拿到的是譯文；
        /// 自身若有 DefInjected 譯文則仍以自身為準。來源本身不可再指向別的部件（不支援鏈結）。
        /// </summary>
        public MissilePartDef sharedTextFrom;

        /// <summary>從飛行器空射打空中目標的高度包絡；null = 這個部件不提供空對空能力（docs/固定翼UAV_出擊回收_實作計畫.md §5.3.1）。</summary>
        public AirToAirEnvelope airToAirEnvelope;

        private Texture2D iconInt;
        public Texture2D Icon
        {
            get
            {
                if (iconInt == null && !uiIconPath.NullOrEmpty())
                {
                    iconInt = ContentFinder<Texture2D>.Get(uiIconPath, false);
                }
                return iconInt;
            }
        }

        public bool ResearchSatisfied
        {
            get
            {
                if (researchPrerequisites == null) { return true; }
                for (int i = 0; i < researchPrerequisites.Count; i++)
                {
                    if (!researchPrerequisites[i].IsFinished) { return false; }
                }
                return true;
            }
        }

        public override IEnumerable<StatDrawEntry> SpecialDisplayStats(StatRequest req)
        {
            foreach (StatDrawEntry e in base.SpecialDisplayStats(req)) { yield return e; }
            foreach (StatDrawEntry e in MissileInfoCardUtility.PartStats(this)) { yield return e; }
        }

        public override void ResolveReferences()
        {
            base.ResolveReferences();
            if (sharedTextFrom != null && sharedTextFrom != this)
            {
                if (label.NullOrEmpty()) { label = sharedTextFrom.label; }
                if (description.NullOrEmpty()) { description = sharedTextFrom.description; }
                if (designWord.NullOrEmpty()) { designWord = sharedTextFrom.designWord; }
            }
        }

        public override IEnumerable<string> ConfigErrors()
        {
            foreach (string error in base.ConfigErrors()) { yield return error; }
            if (sharedTextFrom != null)
            {
                if (sharedTextFrom == this) { yield return $"{defName}: sharedTextFrom points at itself"; }
                else if (sharedTextFrom.sharedTextFrom != null) { yield return $"{defName}: sharedTextFrom {sharedTextFrom.defName} itself uses sharedTextFrom; chains are not supported"; }
                if (sharedTextFrom.category != category) { yield return $"{defName}: sharedTextFrom {sharedTextFrom.defName} is in a different category"; }
            }
            // 列舉時代沒寫 category 會默默變成 Warhead（列舉的第一個值）；改成 Def 後要明確指定。
            if (category == null) { yield return $"{defName}: category is required (a MissilePartCategoryDef such as Warhead, Guidance, Propulsion, Payload)"; }
            if (warheadEffect != null) { foreach (string error in warheadEffect.ConfigErrors(this)) { yield return error; } }
            if (payloadEffect != null) { foreach (string error in payloadEffect.ConfigErrors(this)) { yield return error; } }
            if (behaviors == null) { yield break; }
            foreach (MissileBehaviorProps props in behaviors)
            {
                if (props == null) { yield return $"{defName}: null entry in behaviors"; continue; }
                foreach (string error in props.ConfigErrors(this)) { yield return error; }
            }
        }

        public bool CompatibleWith(MissileBodyDef body)
        {
            if (body == null) { return false; }
            if (!body.slots.Contains(category)) { return false; }
            if (requiresLoiteringBody && body.sizeClass?.allowsLoiter != true) { return false; }
            if (compatibleBodies != null && compatibleBodies.Count > 0 && !compatibleBodies.Contains(body)) { return false; }
            return true;
        }
    }

    /// <summary>
    /// 彈體的交戰判定（<see cref="MissileBodyDef.engageWorker"/>）：取代 <see cref="MissileWorldUtility.CanEngage"/> 的預設規則。
    /// <paramref name="maxRange"/> 是發射方的射程上限（0 = 不限），實作通常取它和 <see cref="MissileConfig.Range"/> 較小者。
    /// </summary>
    public abstract class MissileEngageWorker
    {
        public abstract bool CanEngage(MissileConfig config, RimWorld.Planet.PlanetTile from, RimWorld.Planet.PlanetTile to, float maxRange, out string reason);
    }
}
