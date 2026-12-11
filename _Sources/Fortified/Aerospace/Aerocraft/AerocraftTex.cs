using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>飛行器指令與介面的圖示（1.7/Missiles/Textures/UI/Fortified/Aerocraft）。</summary>
    [StaticConstructorOnStartup]
    public static class AerocraftTex
    {
        public static readonly Texture2D TakeOff = Icon("TakeOff");
        public static readonly Texture2D Landing = Icon("Landing");
        public static readonly Texture2D FlyTo = Icon("FlyTo");
        public static readonly Texture2D CircleFlight = Icon("CircleFlight");
        public static readonly Texture2D HeadBack = Icon("HeadBack");
        // 失聯行為：盤旋、自主返航、自主墜毀。
        public static readonly Texture2D BlockedCircle = Icon("Blocked_Circle");
        public static readonly Texture2D BlockedHeadBack = Icon("Blocked_HeadBack");
        public static readonly Texture2D BlockedSelfCrush = Icon("Blocked_SelfCrush");
        public static readonly Texture2D PlanRoute = Icon("PlanRoute");
        public static readonly Texture2D Bombard = Icon("Bombard");
        public static readonly Texture2D Strafe = Icon("Strafe");
        /// <summary>空對空攻擊。</summary>
        public static readonly Texture2D AntiAir = Icon("AntiAir");
        /// <summary>空射對地飛彈。</summary>
        public static readonly Texture2D Missile = Icon("Missile");
        /// <summary>卸下掛彈。</summary>
        public static readonly Texture2D UnloadAmmo = Icon("UnloadAmmo");
        public static readonly Texture2D SupplyAmmo = Icon("SupplyAmmo");
        public static readonly Texture2D SupplyFuel = Icon("SupplyFuel");
        public static readonly Texture2D SupplyRepair = Icon("SupplyRepair");

        // 量條底色與填色（同原版燃料條的暗色調，白字可讀）。
        public static readonly Texture2D BarBackground = SolidColorMaterials.NewSolidColorTexture(new Color(0.03f, 0.035f, 0.05f));
        public static readonly Texture2D FuelBar = SolidColorMaterials.NewSolidColorTexture(new Color(0.35f, 0.35f, 0.2f));
        public static readonly Texture2D WearBar = SolidColorMaterials.NewSolidColorTexture(new Color(0.34f, 0.42f, 0.43f));
        public static readonly Texture2D DangerBar = SolidColorMaterials.NewSolidColorTexture(new Color(0.5f, 0.2f, 0.18f));

        private static Texture2D Icon(string name) => ContentFinder<Texture2D>.Get("UI/Fortified/Aerocraft/Aerocraft_" + name);
    }
}
