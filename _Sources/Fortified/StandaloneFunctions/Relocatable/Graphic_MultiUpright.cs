using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// 不旋轉的 <see cref="Graphic_Multi"/>：要求額外旋轉時（例如 <see cref="TowCartRenderer"/> 畫車上的建築），
    /// 改用最接近該角度的方向貼圖，畫面保持直立。給貼圖有立面的建築用（雕像、貨箱）；純俯視的貼圖用 Graphic_Multi 即可。
    /// </summary>
    public class Graphic_MultiUpright : Graphic_Multi
    {
        public override Graphic GetColoredVersion(Shader newShader, Color newColor, Color newColorTwo)
            => GraphicDatabase.Get<Graphic_MultiUpright>(path, newShader, drawSize, newColor, newColorTwo, data, maskPath);

        public override void DrawWorker(Vector3 loc, Rot4 rot, ThingDef thingDef, Thing thing, float extraRotation)
        {
            if (extraRotation != 0f) { rot = Rot4.FromAngleFlat(rot.AsAngle + extraRotation); }
            base.DrawWorker(loc, rot, thingDef, thing, 0f);
        }
    }
}
