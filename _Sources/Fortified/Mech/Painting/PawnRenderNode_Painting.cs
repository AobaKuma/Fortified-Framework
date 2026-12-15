using Verse;
using UnityEngine;

namespace Fortified
{
    // 染色渲染节点
    public class PawnRenderNode_Painting : PawnRenderNode
    {
        public PawnRenderNode_Painting(Pawn pawn, PawnRenderNodeProperties props, PawnRenderTree tree)
            : base(pawn, props, tree)
        {
        }

        public override Color ColorFor(Pawn pawn)
        {
            var comp = pawn.TryGetComp<CompPaintable>();
            if (comp == null) return base.ColorFor(pawn);
            return comp.color1;
        }

        public override Graphic GraphicFor(Pawn pawn)
        {
            var comp = pawn.TryGetComp<CompPaintable>();
            Graphic baseGraphic = base.GraphicFor(pawn);
            if (comp == null || baseGraphic == null) return baseGraphic;
            return comp.PaintGraphic(baseGraphic);
        }
    }
}
