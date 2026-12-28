using System;
using CatMenu.UI.Theme;
using UnityEngine;
using UnityEngine.UI;

namespace CatMenu.UI.Graphics
{
    /// <summary>
    /// Procedural uGUI Cat-Ear Navigation Tab silhouette: rounded pill body + twin Pastel Noir cat ears
    /// and inner Sakura ear triangles when active.
    /// </summary>
    public sealed class CatEarTabGraphic : MaskableGraphic
    {
        public CatEarTabGraphic(IntPtr ptr) : base(ptr) { }

        public bool IsSelectedTab { get; set; }
        public Color AccentColor { get; set; } = PastelNoirTheme.SakuraPink;

        public void SetSelected(bool selected, Color accent)
        {
            IsSelectedTab = selected;
            AccentColor = accent;
            color = selected ? PastelNoirTheme.ActiveTabFill : PastelNoirTheme.InactiveTabFill;
            SetVerticesDirty();
        }

        public override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = rectTransform != null ? rectTransform.rect : new Rect(-45f, -15f, 90f, 30f);
            if (r.width <= 2f || r.height <= 2f) return;

            float earHeight = IsSelectedTab ? Math.Min(7f, r.height * 0.24f) : Math.Min(3.5f, r.height * 0.12f);
            Rect body = new Rect(r.x, r.y, r.width, Math.Max(4f, r.height - earHeight));

            RoundedGlassGraphic.AddRoundedRect(vh, body, 6f, color);
            Color border = IsSelectedTab
                ? new Color(AccentColor.r, AccentColor.g, AccentColor.b, 0.65f)
                : PastelNoirTheme.IceHairline;
            RoundedGlassGraphic.AddRoundedBorderRing(vh, body, 6f, IsSelectedTab ? 1.5f : 1.0f, border);

            // Twin cat-ear silhouettes perched on top-left and top-right shoulders
            float earBaseW = Math.Clamp(r.width * 0.16f, 7f, 15f);
            float leftX = body.xMin + 7f;
            float rightX = body.xMax - 7f - earBaseW;
            float topY = body.yMax - 0.5f;

            AddEarTriangle(vh, leftX, topY, earBaseW, earHeight, color, AccentColor, IsSelectedTab);
            AddEarTriangle(vh, rightX, topY, earBaseW, earHeight, color, AccentColor, IsSelectedTab);
        }

        private static void AddEarTriangle(
            VertexHelper vh,
            float x0,
            float baseY,
            float width,
            float height,
            Color32 outerCol,
            Color innerAccent,
            bool drawInnerPink)
        {
            int idx = vh.currentVertCount;
            Vector3 bl = new Vector3(x0, baseY, 0f);
            Vector3 br = new Vector3(x0 + width, baseY, 0f);
            Vector3 tip = new Vector3(x0 + width * 0.5f, baseY + height, 0f);
            vh.AddVert(bl, outerCol, Vector2.zero);
            vh.AddVert(br, outerCol, Vector2.zero);
            vh.AddVert(tip, outerCol, Vector2.zero);
            vh.AddTriangle(idx, idx + 2, idx + 1);

            if (drawInnerPink && height >= 4f)
            {
                Color32 pink = new Color(innerAccent.r, innerAccent.g, innerAccent.b, 0.72f);
                int pIdx = vh.currentVertCount;
                vh.AddVert(new Vector3(x0 + width * 0.24f, baseY + 0.6f, 0f), pink, Vector2.zero);
                vh.AddVert(new Vector3(x0 + width * 0.76f, baseY + 0.6f, 0f), pink, Vector2.zero);
                vh.AddVert(new Vector3(x0 + width * 0.5f, baseY + height * 0.74f, 0f), pink, Vector2.zero);
                vh.AddTriangle(pIdx, pIdx + 2, pIdx + 1);
            }
        }
    }
}
