using System.Collections.Generic;
using Verse;
using RimWorld;
using UnityEngine;
using Verse.AI;
using System.Linq;
using Multiplayer.API;

namespace Fortified
{
    // 可涂装组件
    public class CompPaintable : ThingComp
    {
        // 四向涂装配置
        public Dictionary<int, FFF_PaintDef> facePaints = new();

        // 全局剪贴板
        public static bool hasClipboard = false;
        public static Color clipColor1;
        public static Color clipColor2;
        public static Color clipColor3;
        public static FFF_CamoDef clipCamoDef;
        public static float clipBrightness;
        public static FFF_OverlayDef clipOverlayDef;

        public CompProperties_Paintable Props => (CompProperties_Paintable)props;

        static ThingDef[] ownerThingDefs = null;

        public static ThingDef[] GetOwnerThingDefs()
        {
            ownerThingDefs ??= DefDatabase<ThingDef>.AllDefs.Where(thingDef => thingDef.comps is { } comps && comps.Any(comp => typeof(CompPaintable).IsAssignableFrom(comp.compClass))).ToArray();

            return ownerThingDefs;
        }


        public override void PostPostMake()
        {
            base.PostPostMake();
            // 初始化字段
            color1 = Props.defaultColor;
        }

        public override void PostSpawnSetup(bool respawningAfterLoad)
        {
            base.PostSpawnSetup(respawningAfterLoad);

            // 应用预设
            if (!respawningAfterLoad && !initialized)
            {
                ApplyFactionPreset();
                initialized = true;
                Notify_ColorChanged();
            }
        }

        private void ApplyFactionPreset()
        {
            var df = parent.Faction?.def;
            if (df == null) return;

            var allPresets = DefDatabase<FFF_FactionPaintDef>.AllDefsListForReading;
            FFF_FactionPaintDef matched = null;

            if (parent is Pawn pawn)
            {
                matched = allPresets.Find(x => x.faction == df && x.pawnKind == pawn.kindDef);
            }

            matched ??= allPresets.Find(x => x.faction == df && x.pawnKind == null);

            if (matched != null)
            {
                if (matched.options != null && matched.options.Count > 0)
                {
                    var opt = matched.options.RandomElementByWeight(x => x.weight);
                    color1 = opt.color1.ToColor;
                    color2 = opt.color2.ToColor;
                    color3 = opt.color3.ToColor;
                    camoDef = opt.camoDef;
                    brightness = opt.brightness;
                    overlayDef = opt.overlayDef;
                }
                else
                {
                    color1 = matched.color1.ToColor;
                    color2 = matched.color2.ToColor;
                    color3 = matched.color3.ToColor;
                    camoDef = matched.camoDef;
                    brightness = matched.brightness;
                    overlayDef = matched.overlayDef;
                }
            }
            else if (Props.useFactionColor && parent.Faction != Faction.OfPlayer)
            {
                color1 = parent.Faction.Color;
            }
        }

        // 初始化标记
        public bool initialized;

        // 颜色1
        public Color color1 = Color.white;

        // 颜色2
        public Color color2 = Color.white;

        // 颜色3
        public Color color3 = Color.white;

        // 迷彩定义
        public FFF_CamoDef camoDef;

        // 亮度乘数
        public float brightness;

        // 叠加层
        public FFF_OverlayDef overlayDef;

        // 全白且沒有任何效果：機體沿用原本的圖形（與 PawnKindDef 的底色）
        public bool IsBlank => color1 == Color.white && color2 == Color.white && color3 == Color.white
            && brightness <= 0f && camoDef == null && overlayDef == null;

        // 沒有另外上過色。以 Color32 比較，因為存檔只保留三位小數
        public bool IsDefaultPaint => IsDefault(color1, camoDef, brightness);

        internal bool IsDefault(Color color, FFF_CamoDef camo, float brightness) =>
            camo == null && brightness <= 0f && SameColor(color, Props.defaultColor);

        private static bool SameColor(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b;

        internal bool IsItem => parent.def.category == ThingCategory.Item;

        // 調色視窗的預覽副本，改走 PaintPreview
        internal bool isPreview;

        private PaintKey CurrentKey => new PaintKey(color1, color2, color3, brightness, camoDef, overlayDef);

        private PaintScheme cachedScheme;

        // 每次以實際欄位核對：外部程式會直接寫入欄位而不發出通知
        public PaintScheme Scheme
        {
            get
            {
                PaintKey key = CurrentKey;
                if (cachedScheme == null || !cachedScheme.key.Equals(key)) cachedScheme = PaintScheme.Get(key);
                return cachedScheme;
            }
        }

        // 機體與建築的塗裝圖形，四向材質各自帶有疊加層與迷彩旋轉
        public Graphic PaintGraphic(Graphic baseGraphic)
        {
            if (isPreview) return PaintPreview.GraphicFor(baseGraphic, CurrentKey);

            PaintScheme scheme = Scheme;
            Shader paintShader = FFF_AssetLoader.PaintShader;
            Color colorTwo = color2;
            if (paintShader != null) colorTwo = scheme.key.colorTwo;

            Graphic graphic = GraphicDatabase.Get(baseGraphic.GetType(), baseGraphic.path, paintShader ?? baseGraphic.Shader,
                baseGraphic.drawSize, Color.white, colorTwo, baseGraphic.data, scheme.shaderParams, baseGraphic.maskPath);
            Harmony_Painting.ApplyPerDirectionProps(graphic, camoDef, overlayDef);
            return graphic;
        }

        private Graphic cachedPaintedGraphic;

        // 获取建筑涂装后的Graphic
        public Graphic GetPaintedGraphic(Graphic baseGraphic) => cachedPaintedGraphic ??= PaintGraphic(baseGraphic);

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Collections.Look(ref facePaints, "facePaints", LookMode.Value, LookMode.Def);
            // 舊存檔的武器第一次得到這個元件時沒有 color1；武器貼圖是提亮過的，預設成白色會變得刺眼
            Scribe_Values.Look(ref color1, "color1", IsItem ? Props.defaultColor : Color.white);
            Scribe_Values.Look(ref color2, "color2", Color.white);
            Scribe_Values.Look(ref color3, "color3", Color.white);
            Scribe_Defs.Look(ref camoDef, "camoDef");
            Scribe_Values.Look(ref brightness, "brightness");
            Scribe_Values.Look(ref activePaintRequest, "activePaintRequest");
            Scribe_Values.Look(ref requestColor, "requestColor", Color.white);
            Scribe_Values.Look(ref requestColor2, "requestColor2", Color.white);
            Scribe_Values.Look(ref requestColor3, "requestColor3", Color.white);
            Scribe_Defs.Look(ref requestCamo, "requestCamo");
            Scribe_Values.Look(ref requestBrightness, "requestBrightness");
            Scribe_Values.Look(ref initialized, "initialized", false);
            Scribe_Defs.Look(ref overlayDef, "overlayDef");
            Scribe_Defs.Look(ref requestOverlay, "requestOverlay");
            if (facePaints == null) facePaints = new();
        }

        // 下達塗裝請求，等殖民者帶染料來施工
        [SyncMethod]
        public void RequestPaint(Color colorOne, Color colorTwo, Color colorThree, FFF_CamoDef camo, float brightness, FFF_OverlayDef overlay)
        {
            activePaintRequest = true;
            requestColor = colorOne;
            requestColor2 = colorTwo;
            requestColor3 = colorThree;
            requestCamo = camo;
            requestBrightness = brightness;
            requestOverlay = IsItem ? null : overlay;
            Notify_ColorChanged();
        }

        public void RequestPaintFromClipboard()
        {
            RequestPaint(clipColor1, clipColor2, clipColor3, clipCamoDef, clipBrightness, clipOverlayDef);
            Messages.Message("FFF_PaintRequestSent".Translate(), parent, MessageTypeDefOf.NeutralEvent, false);
        }

        // 這個對象能用的疊加層；疊加層照特定機體的 UV 繪製，其他機體、建築與裝備都不適用
        internal FFF_OverlayDef SupportedOverlay(FFF_OverlayDef overlay) =>
            overlay != null && !IsItem && Props.availableOverlays != null && Props.availableOverlays.Contains(overlay) ? overlay : null;

        [SyncMethod]
        public void CancelPaintRequest()
        {
            activePaintRequest = false;
            // 结束等待
            PaintWork.EndWait(parent as Pawn);
        }

        // 施工完成
        public void ApplyPaintRequest()
        {
            if (activePaintRequest)
            {
                color1 = requestColor;
                color2 = requestColor2;
                color3 = requestColor3;
                camoDef = requestCamo;
                brightness = requestBrightness;
                overlayDef = requestOverlay;
                activePaintRequest = false;
            }
            Notify_ColorChanged();
        }

        public void ClearPaint()
        {
            color1 = Props.defaultColor;
            color2 = color3 = Color.white;
            camoDef = null;
            brightness = 0f;
            overlayDef = null;
            Notify_ColorChanged();
        }

        private bool notifyingParent;

        // 通知颜色变更
        public override void Notify_ColorChanged()
        {
            cachedPaintedGraphic = null;
            if (parent is Pawn pawn)
            {
                pawn.Drawer.renderer.SetAllGraphicsDirty();
            }
            else if (IsItem)
            {
                // 物品的塗裝圖形存在 Thing 的快取內，要由 parent 清除；它會再通知一次元件，以旗標擋下
                if (notifyingParent) return;
                notifyingParent = true;
                try { parent.Notify_ColorChanged(); }
                finally { notifyingParent = false; }
            }
            else if (parent.Spawned && parent.Map != null)
            {
                parent.Map.mapDrawer.MapMeshDirty(parent.Position, MapMeshFlagDefOf.Things);
            }
        }

        public override IEnumerable<Gizmo> CompGetGizmosExtra()
        {
            // 物品沒有派系；穿戴中的裝備由 Patch_Pawn_GetGizmos_EquipmentPaint 提供按鈕
            if (IsItem ? !parent.Spawned : parent.Faction != Faction.OfPlayer) yield break;
            if (parent is Building && !Props.allowGizmoForBuilding) yield break;

            yield return new Command_Action
            {
                defaultLabel = "FFF_ChangePaint".Translate(),
                defaultDesc = "FFF_ChangePaintDesc".Translate(),
                icon = ContentFinder<Texture2D>.Get("UI/Paintjob"),
                action = () => Find.WindowStack.Add(new Dialog_PaintConfig(this))
            };

            if (activePaintRequest)
            {
                yield return new Command_Action
                {
                    defaultLabel = "FFF_CancelPaint".Translate(),
                    defaultDesc = "FFF_CancelPaintDesc".Translate(),
                    icon = ContentFinder<Texture2D>.Get("UI/Designators/Cancel"),
                    action = CancelPaintRequest
                };
            }

            if (hasClipboard)
            {
                yield return new Command_Action
                {
                    defaultLabel = "FFF_PastePaintConfig".Translate(),
                    defaultDesc = "FFF_PastePaintConfigDesc".Translate(),
                    icon = ContentFinder<Texture2D>.Get("UI/Commands/PasteSettings"),
                    action = RequestPaintFromClipboard
                };
            }
        }

        // 涂装请求
        public bool activePaintRequest;
        public Color requestColor = Color.white;
        public Color requestColor2 = Color.white;
        public Color requestColor3 = Color.white;
        public FFF_CamoDef requestCamo;
        public float requestBrightness;
        public FFF_OverlayDef requestOverlay;
    }
}
