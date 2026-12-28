using System;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CatMenu.UI.Theme
{
    /// <summary>
    /// Studio-grade "Pastel Noir" Cute Cat design tokens, hex color parser, TMP VertexGradients,
    /// and uGUI Selectable ColorBlocks.
    /// </summary>
    public static class PastelNoirTheme
    {
        // Frosted Obsidian-Plum Surfaces
        public static readonly Color PrimaryPanel = ParseHex("#101118F2");
        public static readonly Color ElevatedCard = ParseHex("#171924FA");
        public static readonly Color SubtleWell = ParseHex("#0B0C12EB");
        public static readonly Color HoverSurface = ParseHex("#222536FA");
        public static readonly Color ActiveTabFill = ParseHex("#1F2131FF");
        public static readonly Color InactiveTabFill = ParseHex("#131520D9");

        // 1px Pastel Hairline Borders
        public static readonly Color SakuraHairline = ParseHex("#FFB3D938");
        public static readonly Color IceHairline = ParseHex("#A8D8FF38");
        public static readonly Color MintHairline = ParseHex("#B8F2E645");

        // Signature Pastels
        public static readonly Color SakuraPink = ParseHex("#FFB3D9FF");
        public static readonly Color SakuraLight = ParseHex("#FFC8E4FF");
        public static readonly Color CelestialIce = ParseHex("#A8D8FFFF");
        public static readonly Color CelestialLight = ParseHex("#B8E2FFFF");
        public static readonly Color MintPurr = ParseHex("#B8F2E6FF");
        public static readonly Color PeachWarning = ParseHex("#FFD6A5FF");
        public static readonly Color CoralAlert = ParseHex("#FF9AA2FF");

        // Typography
        public static readonly Color SoftCreamText = ParseHex("#F7F4FAFF");
        public static readonly Color MutedLilacSubtext = ParseHex("#A9A4B8FF");
        public static readonly Color DeepPlumInk = ParseHex("#101118FF");

        // Smooth TMP VertexGradients
        public static VertexGradient BrandSakuraToIceGradient =>
            new VertexGradient(SakuraPink, CelestialIce, SakuraLight, CelestialLight);

        public static VertexGradient SakuraHeaderGradient =>
            new VertexGradient(SakuraPink, SakuraLight, SakuraLight, CelestialLight);

        public static VertexGradient IceHeaderGradient =>
            new VertexGradient(CelestialIce, CelestialLight, CelestialLight, MintPurr);

        public static VertexGradient AiVaultBadgeGradient =>
            new VertexGradient(SakuraPink, CelestialIce, PeachWarning, MintPurr);

        public static Color ParseHex(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return Color.white;
            string clean = hex.TrimStart('#');
            if (clean.Length == 6) clean += "FF";
            if (clean.Length != 8) return Color.white;

            byte r = byte.Parse(clean.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            byte g = byte.Parse(clean.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            byte b = byte.Parse(clean.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            byte a = byte.Parse(clean.Substring(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return new Color(r / 255f, g / 255f, b / 255f, a / 255f);
        }

        public static ColorBlock MakeButtonColors(Color normal, Color accentHover, Color pressed)
        {
            return new ColorBlock
            {
                normalColor = normal,
                highlightedColor = accentHover,
                pressedColor = pressed,
                selectedColor = accentHover,
                disabledColor = new Color(normal.r * 0.6f, normal.g * 0.6f, normal.b * 0.6f, 0.4f),
                colorMultiplier = 1f,
                fadeDuration = 0.08f
            };
        }

        public static ColorBlock PrimaryButtonColors =>
            MakeButtonColors(ElevatedCard, HoverSurface, ParseHex("#2B2F45FF"));

        public static ColorBlock SakuraAccentButtonColors =>
            MakeButtonColors(ParseHex("#2B1E2CFA"), ParseHex("#3D293FFA"), ParseHex("#4F3352FF"));

        public static ColorBlock IceAccentButtonColors =>
            MakeButtonColors(ParseHex("#192736FA"), ParseHex("#22364BFA"), ParseHex("#2B445FFF"));

        public static ColorBlock MintSafeButtonColors =>
            MakeButtonColors(ParseHex("#162B2AFA"), ParseHex("#1F3D3BFA"), ParseHex("#284E4BFF"));

        public static ColorBlock CoralDangerButtonColors =>
            MakeButtonColors(ParseHex("#2F1B22FA"), ParseHex("#452530FA"), ParseHex("#592E3DFF"));
    }
}
