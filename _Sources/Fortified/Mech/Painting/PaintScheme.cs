using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using Verse;

namespace Fortified
{
    // 塗裝方案的鍵值。顏色量化成 Color32，與 GraphicDatabase 的做法一致；colorTwo.a 存亮度
    public readonly struct PaintKey : IEquatable<PaintKey>
    {
        public readonly Color32 colorOne, colorTwo, colorThree;
        public readonly FFF_CamoDef camo;
        public readonly FFF_OverlayDef overlay;

        public PaintKey(Color colorOne, Color colorTwo, Color colorThree, float brightness, FFF_CamoDef camo, FFF_OverlayDef overlay)
        {
            // 沒有迷彩時著色器不使用第二、三色，統一成同一個值才不會多出重複的方案
            if (camo == null) colorTwo = colorThree = Color.white;
            colorTwo.a = brightness;
            this.colorOne = colorOne;
            this.colorTwo = colorTwo;
            this.colorThree = colorThree;
            this.camo = camo;
            this.overlay = overlay;
        }

        public PaintKey WithoutOverlay() => new PaintKey(colorOne, colorTwo, colorThree, colorTwo.a / 255f, camo, null);

        // 屍體穿過的衣物：沿用原版的腐色公式，同樣不帶疊加層
        public PaintKey Rotted() => new PaintKey(PawnRenderUtility.GetRottenColor(colorOne), PawnRenderUtility.GetRottenColor(colorTwo),
            PawnRenderUtility.GetRottenColor(colorThree), colorTwo.a / 255f, camo, null);

        private static int Pack(Color32 c) => c.r | (c.g << 8) | (c.b << 16) | (c.a << 24);

        public bool Equals(PaintKey other) =>
            Pack(colorOne) == Pack(other.colorOne)
            && Pack(colorTwo) == Pack(other.colorTwo)
            && Pack(colorThree) == Pack(other.colorThree)
            && ReferenceEquals(camo, other.camo)
            && ReferenceEquals(overlay, other.overlay);

        public override bool Equals(object obj) => obj is PaintKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Pack(colorOne);
                hash = (hash * 397) ^ Pack(colorTwo);
                hash = (hash * 397) ^ Pack(colorThree);
                hash = (hash * 397) ^ (camo == null ? 0 : RuntimeHelpers.GetHashCode(camo));
                return (hash * 397) ^ (overlay == null ? 0 : RuntimeHelpers.GetHashCode(overlay));
            }
        }
    }

    /// <summary>
    /// GraphicDatabase 與 MaterialPool 以「參考」比較 shaderParameters，所以相同塗裝必須拿到同一個 List 才會共用圖形與材質。
    /// 內容建立後不可再修改。
    /// </summary>
    public sealed class PaintScheme
    {
        private static readonly Dictionary<PaintKey, PaintScheme> pool = new Dictionary<PaintKey, PaintScheme>();

        public readonly PaintKey key;
        public readonly List<ShaderParameter> shaderParams;

        private PaintScheme withoutOverlay;
        private PaintScheme rotted;

        private PaintScheme(PaintKey key)
        {
            this.key = key;
            shaderParams = ShaderParamBuilder.Build(key.colorOne, key.colorThree, key.camo);
        }

        public static PaintScheme Get(PaintKey key)
        {
            if (!pool.TryGetValue(key, out PaintScheme scheme))
            {
                pool.Add(key, scheme = new PaintScheme(key));
            }
            return scheme;
        }

        // 疊加層照機體的 UV 繪製，裝備只取顏色、迷彩與亮度
        public PaintScheme WithoutOverlay => withoutOverlay ??= key.overlay == null ? this : Get(key.WithoutOverlay());

        public PaintScheme Rotted => rotted ??= Get(key.Rotted());
    }

    /// <summary>
    /// 調色視窗專用。每張貼圖只建立一份預覽材質，改色時直接改寫它；
    /// 若走 PaintScheme，拖動滑桿的每個中間色都會在 GraphicDatabase 與 MaterialPool 永久留下一組。
    /// </summary>
    public static class PaintPreview
    {
        // 專用的 List 參考，讓預覽材質不會與遊戲內的材質是同一個
        private static readonly List<ShaderParameter> previewParams = new List<ShaderParameter>();

        /// <param name="rotateCamo">機體與建築的迷彩隨方向旋轉；武器與服裝不旋轉。</param>
        public static Graphic GraphicFor(Graphic baseGraphic, PaintKey key, bool rotateCamo = true)
        {
            Graphic graphic = GraphicDatabase.Get(baseGraphic.GetType(), baseGraphic.path, FFF_AssetLoader.PaintShader ?? baseGraphic.Shader,
                baseGraphic.drawSize, Color.white, Color.white, baseGraphic.data, previewParams, baseGraphic.maskPath);
            Harmony_Painting.ApplyPerDirectionProps(graphic, key.camo, key.overlay, key, rotateCamo);
            return graphic;
        }

        // 烘焙成一般貼圖，UI 才能正常裁切與縮放
        public static Texture2D Bake(Material mat, int maxSize = 512, bool mipChain = false)
        {
            if (mat == null || mat.mainTexture == null) return null;
            int w = Mathf.Min(mat.mainTexture.width, maxSize);
            int h = Mathf.Min(mat.mainTexture.height, maxSize);
            RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            GL.Clear(false, true, Color.clear);
            Graphics.Blit(mat.mainTexture, rt, mat);
            Texture2D tex = new Texture2D(w, h, TextureFormat.ARGB32, mipChain);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            return tex;
        }
    }
}
