using UnityEngine;
using UnityEngine.UI;

namespace DVRAT
{
    /// <summary>A rectangle cut from its bottom-left to its top-right corner, each half in its own color.</summary>
    public class DiagonalSplit : Graphic
    {
        private Color _upper = Color.white;
        private Color _lower = Color.white;

        /// <param name="upper">The half above the cut, at the top-left corner.</param>
        /// <param name="lower">The half below the cut, at the bottom-right corner.</param>
        public void SetColors(Color upper, Color lower)
        {
            _upper = upper;
            _lower = lower;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            var r = GetPixelAdjustedRect();
            var bottomLeft = new Vector2(r.xMin, r.yMin);
            var topRight = new Vector2(r.xMax, r.yMax);
            Triangle(vh, bottomLeft, new Vector2(r.xMin, r.yMax), topRight, _upper * color);
            Triangle(vh, bottomLeft, topRight, new Vector2(r.xMax, r.yMin), _lower * color);
        }

        private static void Triangle(VertexHelper vh, Vector2 a, Vector2 b, Vector2 c, Color color)
        {
            int start = vh.currentVertCount;
            vh.AddVert(a, color, Vector2.zero);
            vh.AddVert(b, color, Vector2.zero);
            vh.AddVert(c, color, Vector2.zero);
            vh.AddTriangle(start, start + 1, start + 2);
        }
    }
}
