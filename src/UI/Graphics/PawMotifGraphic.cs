using System;
using CatMenu.UI.Theme;
using UnityEngine;
using UnityEngine.UI;

namespace CatMenu.UI.Graphics
{
    /// <summary>
    /// Procedural uGUI Cute Cat Paw vector motif (central soft pad + 4 toe beans) for brand headers &amp; HUD pills.
    /// </summary>
    public sealed class PawMotifGraphic : MaskableGraphic
    {
        public PawMotifGraphic(IntPtr ptr) : base(ptr) { }

        public Color ToeBeanColor { get; set; } = PastelNoirTheme.SakuraLight;

        public override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = rectTransform != null ? rectTransform.rect : new Rect(-10f, -10f, 20f, 20f);
            float scale = Math.Min(r.width, r.height) * 0.5f;
            if (scale <= 1f) return;
            Vector2 c = r.center;

            // Main palm cushion
            AddDisc(vh, new Vector2(c.x, c.y - scale * 0.20f), scale * 0.44f, scale * 0.36f, color, 12);

            // 4 symmetrical toe beans arcing above the palm
            Color32 bean = ToeBeanColor;
            AddDisc(vh, new Vector2(c.x - scale * 0.48f, c.y + scale * 0.16f), scale * 0.17f, scale * 0.21f, bean, 10);
            AddDisc(vh, new Vector2(c.x - scale * 0.17f, c.y + scale * 0.44f), scale * 0.17f, scale * 0.22f, bean, 10);
            AddDisc(vh, new Vector2(c.x + scale * 0.17f, c.y + scale * 0.44f), scale * 0.17f, scale * 0.22f, bean, 10);
            AddDisc(vh, new Vector2(c.x + scale * 0.48f, c.y + scale * 0.16f), scale * 0.17f, scale * 0.21f, bean, 10);
        }

        private static void AddDisc(VertexHelper vh, Vector2 center, float rx, float ry, Color32 col, int segments)
        {
            int cIdx = vh.currentVertCount;
            vh.AddVert(new Vector3(center.x, center.y, 0f), col, new Vector2(0.5f, 0.5f));
            int first = vh.currentVertCount;
            for (int i = 0; i < segments; i++)
            {
                double ang = (i / (double)segments) * Math.PI * 2.0;
                float px = center.x + (float)Math.Cos(ang) * rx;
                float py = center.y + (float)Math.Sin(ang) * ry;
                vh.AddVert(new Vector3(px, py, 0f), col, Vector2.zero);
            }
            for (int i = 0; i < segments; i++)
            {
                int next = (i + 1) % segments;
                vh.AddTriangle(cIdx, first + i, first + next);
            }
        }
    }
}
