using System;
using CatMenu.UI.Theme;
using UnityEngine;
using UnityEngine.UI;

namespace CatMenu.UI.Graphics
{
    /// <summary>
    /// Procedural uGUI Rounded Glass surface + 1px Pastel Hairline border drawn in a single VertexHelper pass.
    /// Uses IntPtr constructor + public override OnPopulateMesh for dual IL2CPP + ReferenceStubs compatibility.
    /// </summary>
    public sealed class RoundedGlassGraphic : MaskableGraphic
    {
        public RoundedGlassGraphic(IntPtr ptr) : base(ptr) { }

        public float CornerRadius { get; set; } = 8f;
        public float BorderThickness { get; set; } = 1.2f;
        public Color BorderColor { get; set; } = PastelNoirTheme.SakuraHairline;

        public void Configure(Color fill, Color border, float radius = 8f, float thickness = 1.2f)
        {
            color = fill;
            BorderColor = border;
            CornerRadius = radius;
            BorderThickness = thickness;
            SetVerticesDirty();
        }

        public override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = rectTransform != null ? rectTransform.rect : new Rect(-50f, -20f, 100f, 40f);
            if (r.width <= 1f || r.height <= 1f) return;

            float rad = Math.Clamp(CornerRadius, 0f, Math.Min(r.width, r.height) * 0.45f);
            AddRoundedRect(vh, r, rad, color);

            if (BorderThickness > 0.05f && BorderColor.a > 0.005f)
            {
                AddRoundedBorderRing(vh, r, rad, BorderThickness, BorderColor);
            }
        }

        internal static void AddRoundedRect(VertexHelper vh, Rect r, float radius, Color32 col, int arcSteps = 4)
        {
            int centerIdx = vh.currentVertCount;
            Vector2 center = r.center;
            vh.AddVert(new Vector3(center.x, center.y, 0f), col, new Vector2(0.5f, 0.5f));

            var perimeter = BuildRoundedPerimeter(r, radius, arcSteps);
            int firstPerim = vh.currentVertCount;
            for (int i = 0; i < perimeter.Length; i++)
            {
                Vector2 p = perimeter[i];
                vh.AddVert(new Vector3(p.x, p.y, 0f), col, Vector2.zero);
            }

            int n = perimeter.Length;
            for (int i = 0; i < n; i++)
            {
                int next = (i + 1) % n;
                vh.AddTriangle(centerIdx, firstPerim + i, firstPerim + next);
            }
        }

        internal static void AddRoundedBorderRing(VertexHelper vh, Rect outerRect, float radius, float thickness, Color32 col, int arcSteps = 4)
        {
            Rect innerRect = new Rect(
                outerRect.x + thickness,
                outerRect.y + thickness,
                Math.Max(1f, outerRect.width - thickness * 2f),
                Math.Max(1f, outerRect.height - thickness * 2f));
            float innerRad = Math.Max(0f, radius - thickness);

            var outer = BuildRoundedPerimeter(outerRect, radius, arcSteps);
            var inner = BuildRoundedPerimeter(innerRect, innerRad, arcSteps);
            int n = Math.Min(outer.Length, inner.Length);
            int start = vh.currentVertCount;

            for (int i = 0; i < n; i++)
            {
                vh.AddVert(new Vector3(outer[i].x, outer[i].y, 0f), col, Vector2.zero);
                vh.AddVert(new Vector3(inner[i].x, inner[i].y, 0f), col, Vector2.zero);
            }

            for (int i = 0; i < n; i++)
            {
                int next = (i + 1) % n;
                int o0 = start + i * 2;
                int i0 = o0 + 1;
                int o1 = start + next * 2;
                int i1 = o1 + 1;
                vh.AddTriangle(o0, o1, i1);
                vh.AddTriangle(o0, i1, i0);
            }
        }

        private static Vector2[] BuildRoundedPerimeter(Rect r, float rad, int steps)
        {
            steps = Math.Max(2, steps);
            var pts = new Vector2[steps * 4];
            int ptr = 0;

            // 4 corner centers & start angles (radians): TR (0..pi/2), TL (pi/2..pi), BL (pi..3pi/2), BR (3pi/2..2pi)
            (Vector2 c, float a0)[] corners =
            {
                (new Vector2(r.xMax - rad, r.yMax - rad), 0f),
                (new Vector2(r.xMin + rad, r.yMax - rad), (float)(Math.PI * 0.5)),
                (new Vector2(r.xMin + rad, r.yMin + rad), (float)Math.PI),
                (new Vector2(r.xMax - rad, r.yMin + rad), (float)(Math.PI * 1.5))
            };

            for (int c = 0; c < 4; c++)
            {
                for (int s = 0; s < steps; s++)
                {
                    float t = s / (float)(steps - 1);
                    float ang = corners[c].a0 + t * (float)(Math.PI * 0.5);
                    pts[ptr++] = new Vector2(
                        corners[c].c.x + (float)Math.Cos(ang) * rad,
                        corners[c].c.y + (float)Math.Sin(ang) * rad);
                }
            }
            return pts;
        }
    }
}
