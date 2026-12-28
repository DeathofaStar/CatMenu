using System;
using System.Collections.Generic;
using System.Globalization;
using CatMenu.Features;
using CatMenu.UI.Graphics;
using CatMenu.UI.Theme;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CatMenu.UI.Widgets
{
    /// <summary>
    /// Reusable DPI-scaled native Unity uGUI + TextMeshPro widget builders styled in Pastel Noir.
    /// Tracks all created TMP_InputFields so HotkeyManager suppresses hotkeys whenever text entry has focus.
    /// </summary>
    public static class PastelWidgets
    {
        private static readonly List<TMP_InputField> TrackedInputFields = new List<TMP_InputField>();

        public static void WireHotkeyFocusGuard()
        {
            HotkeyManager.IsTextInputFocused = AnyInputFocused;
        }

        public static bool AnyInputFocused()
        {
            for (int i = TrackedInputFields.Count - 1; i >= 0; i--)
            {
                var fld = TrackedInputFields[i];
                if (fld == null) { TrackedInputFields.RemoveAt(i); continue; }
                try
                {
                    if (fld.gameObject != null && fld.gameObject.activeInHierarchy && fld.isFocused)
                        return true;
                }
                catch { }
            }
            return false;
        }

        public static RectTransform CreateRect(string name, Transform parent)
        {
            var go = new GameObject(name);
            var rt = go.GetComponent<RectTransform>() ?? go.AddComponent<RectTransform>();
            rt.SetParent(parent, worldPositionStays: false);
            rt.localScale = Vector3.one;
            return rt;
        }

        public static RectTransform CreateCard(string name, Transform parent, float spacing = 6f, int pad = 10, bool sakuraBorder = true)
        {
            var rt = CreateRect(name, parent);
            var glass = rt.gameObject.AddComponent<RoundedGlassGraphic>();
            glass.Configure(
                PastelNoirTheme.ElevatedCard,
                sakuraBorder ? PastelNoirTheme.SakuraHairline : PastelNoirTheme.IceHairline,
                radius: 8f,
                thickness: 1.2f);

            var vlg = rt.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(pad, pad, pad, pad);
            vlg.spacing = spacing;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var csf = rt.gameObject.AddComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            return rt;
        }

        public static RectTransform CreateHorizontalRow(string name, Transform parent, float spacing = 8f, float minHeight = 28f)
        {
            var rt = CreateRect(name, parent);
            var hlg = rt.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = spacing;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;

            var le = rt.gameObject.AddComponent<LayoutElement>();
            le.minHeight = minHeight;
            le.flexibleWidth = 1f;
            return rt;
        }

        public static TextMeshProUGUI CreateLabel(
            Transform parent,
            string text,
            float fontSize = 14f,
            Color? color = null,
            FontStyles style = FontStyles.Normal,
            TextAlignmentOptions align = TextAlignmentOptions.MidlineLeft,
            float preferredWidth = -1f)
        {
            var rt = CreateRect("Label", parent);
            var tmp = rt.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.text = text ?? "";
            tmp.fontSize = fontSize;
            tmp.color = color ?? PastelNoirTheme.SoftCreamText;
            tmp.fontStyle = style;
            tmp.alignment = align;
            tmp.richText = true;
            tmp.enableWordWrapping = true;

            var le = rt.gameObject.AddComponent<LayoutElement>();
            le.minHeight = fontSize + 6f;
            if (preferredWidth > 0f)
                le.preferredWidth = preferredWidth;
            else
                le.flexibleWidth = 1f;
            return tmp;
        }

        public static TextMeshProUGUI CreateSectionHeader(Transform parent, string title, bool iceGradient = false)
        {
            var tmp = CreateLabel(parent, title, fontSize: 15.5f, color: Color.white, style: FontStyles.Bold);
            tmp.enableVertexGradient = true;
            tmp.colorGradient = iceGradient ? PastelNoirTheme.IceHeaderGradient : PastelNoirTheme.SakuraHeaderGradient;
            return tmp;
        }

        public static (Button button, TextMeshProUGUI label, RoundedGlassGraphic bg) CreateButton(
            Transform parent,
            string text,
            Action onClick,
            ColorBlock? palette = null,
            Color? borderColor = null,
            float minWidth = 90f,
            float height = 28f,
            float fontSize = 13f)
        {
            var rt = CreateRect("Btn_" + text, parent);
            var bg = rt.gameObject.AddComponent<RoundedGlassGraphic>();
            bg.Configure(
                PastelNoirTheme.ElevatedCard,
                borderColor ?? PastelNoirTheme.IceHairline,
                radius: 6f,
                thickness: 1.1f);

            var btn = rt.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.colors = palette ?? PastelNoirTheme.PrimaryButtonColors;
            if (onClick != null)
                btn.onClick.AddListener((Action)(() => onClick()));

            var le = rt.gameObject.AddComponent<LayoutElement>();
            le.minWidth = minWidth;
            le.preferredWidth = minWidth;
            le.minHeight = height;
            le.preferredHeight = height;

            var lblRt = CreateRect("Text", rt);
            lblRt.anchorMin = Vector2.zero;
            lblRt.anchorMax = Vector2.one;
            lblRt.offsetMin = new Vector2(6f, 2f);
            lblRt.offsetMax = new Vector2(-6f, -2f);

            var tmp = lblRt.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.text = text ?? "";
            tmp.fontSize = fontSize;
            tmp.color = PastelNoirTheme.SoftCreamText;
            tmp.alignment = TextAlignmentOptions.Midline;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;

            return (btn, tmp, bg);
        }

        public static (RoundedGlassGraphic bg, TextMeshProUGUI label) CreatePillBadge(
            Transform parent,
            string text,
            Color fill,
            Color border,
            Color textColor,
            float minWidth = 110f,
            float height = 24f)
        {
            var rt = CreateRect("Pill", parent);
            var bg = rt.gameObject.AddComponent<RoundedGlassGraphic>();
            bg.Configure(fill, border, radius: height * 0.45f, thickness: 1.2f);
            bg.raycastTarget = false;

            var le = rt.gameObject.AddComponent<LayoutElement>();
            le.minWidth = minWidth;
            le.minHeight = height;
            le.preferredHeight = height;

            var lblRt = CreateRect("PillText", rt);
            lblRt.anchorMin = Vector2.zero;
            lblRt.anchorMax = Vector2.one;
            lblRt.offsetMin = new Vector2(8f, 1f);
            lblRt.offsetMax = new Vector2(-8f, -1f);

            var tmp = lblRt.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.text = text ?? "";
            tmp.fontSize = 12f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.color = textColor;
            tmp.alignment = TextAlignmentOptions.Midline;
            tmp.enableWordWrapping = false;
            tmp.raycastTarget = false;
            return (bg, tmp);
        }

        public static Func<bool> CreateToggleRow(
            Transform parent,
            string title,
            string subtitle,
            Func<bool> getter,
            Action<bool> setter)
        {
            var row = CreateHorizontalRow("Toggle_" + title, parent, spacing: 10f, minHeight: 30f);

            var textCol = CreateRect("Labels", row);
            var vlg = textCol.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 1f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandHeight = false;
            var textLe = textCol.gameObject.AddComponent<LayoutElement>();
            textLe.flexibleWidth = 1f;

            CreateLabel(textCol, title, fontSize: 13.5f, color: PastelNoirTheme.SoftCreamText, style: FontStyles.Bold);
            if (!string.IsNullOrEmpty(subtitle))
                CreateLabel(textCol, subtitle, fontSize: 11.5f, color: PastelNoirTheme.MutedLilacSubtext);

            var (btn, btnLbl, btnBg) = CreateButton(row, "OFF", null, minWidth: 74f, height: 26f, fontSize: 12f);

            void SyncVisual()
            {
                bool on = getter();
                btnLbl.text = on ? "ON" : "OFF";
                btnLbl.color = on ? PastelNoirTheme.MintPurr : PastelNoirTheme.MutedLilacSubtext;
                btnBg.Configure(
                    on ? PastelNoirTheme.ParseHex("#182D2CFA") : PastelNoirTheme.SubtleWell,
                    on ? PastelNoirTheme.MintHairline : PastelNoirTheme.IceHairline,
                    radius: 12f,
                    thickness: 1.2f);
            }

            btn.onClick.AddListener((Action)(() =>
            {
                bool next = !getter();
                setter(next);
                SyncVisual();
            }));
            SyncVisual();
            return () => { SyncVisual(); return getter(); };
        }

        public static TMP_InputField CreateInputField(
            Transform parent,
            string placeholderText,
            Action<string> onChanged = null,
            Action<string> onSubmitted = null,
            float minWidth = 160f,
            float height = 28f,
            TMP_InputField.ContentType contentType = TMP_InputField.ContentType.Standard)
        {
            var rt = CreateRect("InputField", parent);
            var bg = rt.gameObject.AddComponent<RoundedGlassGraphic>();
            bg.Configure(PastelNoirTheme.SubtleWell, PastelNoirTheme.SakuraHairline, radius: 6f, thickness: 1.1f);

            var le = rt.gameObject.AddComponent<LayoutElement>();
            le.minWidth = minWidth;
            le.preferredHeight = height;
            le.minHeight = height;
            le.flexibleWidth = 1f;

            var viewport = CreateRect("Viewport", rt);
            viewport.anchorMin = Vector2.zero;
            viewport.anchorMax = Vector2.one;
            viewport.offsetMin = new Vector2(8f, 3f);
            viewport.offsetMax = new Vector2(-8f, -3f);
            viewport.gameObject.AddComponent<RectMask2D>();

            var phRt = CreateRect("Placeholder", viewport);
            phRt.anchorMin = Vector2.zero;
            phRt.anchorMax = Vector2.one;
            var phTmp = phRt.gameObject.AddComponent<TextMeshProUGUI>();
            phTmp.text = placeholderText ?? "";
            phTmp.fontSize = 12.5f;
            phTmp.fontStyle = FontStyles.Italic;
            phTmp.color = PastelNoirTheme.MutedLilacSubtext;
            phTmp.alignment = TextAlignmentOptions.MidlineLeft;
            phTmp.raycastTarget = false;

            var txtRt = CreateRect("Text", viewport);
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            var txtTmp = txtRt.gameObject.AddComponent<TextMeshProUGUI>();
            txtTmp.fontSize = 13f;
            txtTmp.color = PastelNoirTheme.SoftCreamText;
            txtTmp.alignment = TextAlignmentOptions.MidlineLeft;
            txtTmp.enableWordWrapping = false;

            var input = rt.gameObject.AddComponent<TMP_InputField>();
            input.targetGraphic = bg;
            input.textViewport = viewport;
            input.textComponent = txtTmp;
            input.placeholder = phTmp;
            input.contentType = contentType;
            input.customCaretColor = true;
            input.caretColor = PastelNoirTheme.SakuraPink;
            input.selectionColor = PastelNoirTheme.ParseHex("#FFB3D945");

            if (onChanged != null) input.onValueChanged.AddListener((Action<string>)(val => onChanged(val)));
            if (onSubmitted != null) input.onSubmit.AddListener((Action<string>)(val => onSubmitted(val)));

            TrackedInputFields.Add(input);
            return input;
        }

        /// <summary>
        /// Studio-grade numeric ValueControl combining title, live slider, exact numeric TMP_InputField,
        /// minus/plus step buttons, and optional Reset button.
        /// </summary>
        public static Action CreateValueControl(
            Transform parent,
            string label,
            double min,
            double max,
            double step,
            bool integerMode,
            Func<double> getter,
            Action<double> setter,
            Action onReset = null)
        {
            var box = CreateCard("Value_" + label, parent, spacing: 5f, pad: 8, sakuraBorder: false);
            var topRow = CreateHorizontalRow("Top", box, spacing: 6f, minHeight: 26f);
            var titleLbl = CreateLabel(topRow, label, fontSize: 13f, style: FontStyles.Bold);
            titleLbl.GetComponent<LayoutElement>().flexibleWidth = 1f;

            bool suppressCallbacks = false;

            var numInput = CreateInputField(
                topRow,
                "0",
                onSubmitted: raw =>
                {
                    if (suppressCallbacks) return;
                    if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                        setter(integerMode ? Math.Round(parsed) : parsed);
                },
                minWidth: 78f,
                height: 25f,
                contentType: integerMode ? TMP_InputField.ContentType.IntegerNumber : TMP_InputField.ContentType.DecimalNumber);
            numInput.GetComponent<LayoutElement>().flexibleWidth = 0f;

            CreateButton(topRow, "-" + FormatNum(step, integerMode), () => setter(getter() - step), minWidth: 52f, height: 25f, fontSize: 12f);
            CreateButton(topRow, "+" + FormatNum(step, integerMode), () => setter(getter() + step), minWidth: 52f, height: 25f, fontSize: 12f);
            if (onReset != null)
                CreateButton(topRow, "Reset", onReset, palette: PastelNoirTheme.SakuraAccentButtonColors, minWidth: 58f, height: 25f, fontSize: 12f);

            var sliderRow = CreateHorizontalRow("SliderRow", box, spacing: 6f, minHeight: 18f);
            var sliderRt = CreateRect("Slider", sliderRow);
            var sliderLe = sliderRt.gameObject.AddComponent<LayoutElement>();
            sliderLe.flexibleWidth = 1f;
            sliderLe.minHeight = 14f;

            var trackBg = sliderRt.gameObject.AddComponent<RoundedGlassGraphic>();
            trackBg.Configure(PastelNoirTheme.SubtleWell, PastelNoirTheme.IceHairline, radius: 5f, thickness: 1f);

            var fillArea = CreateRect("Fill", sliderRt);
            fillArea.anchorMin = Vector2.zero;
            fillArea.anchorMax = new Vector2(0.5f, 1f);
            var fillGraphic = fillArea.gameObject.AddComponent<RoundedGlassGraphic>();
            fillGraphic.Configure(PastelNoirTheme.SakuraPink, Color.clear, radius: 5f, thickness: 0f);

            var slider = sliderRt.gameObject.AddComponent<Slider>();
            slider.minValue = (float)min;
            slider.maxValue = (float)max;
            slider.wholeNumbers = integerMode;
            slider.fillRect = fillArea;
            slider.targetGraphic = trackBg;
            slider.onValueChanged.AddListener((Action<float>)(v =>
            {
                if (suppressCallbacks) return;
                setter(integerMode ? Math.Round(v) : Math.Round(v, 2));
            }));

            void Sync()
            {
                suppressCallbacks = true;
                double cur = getter();
                if (!numInput.isFocused)
                    numInput.text = FormatNum(cur, integerMode);
                slider.value = (float)Math.Clamp(cur, min, max);
                suppressCallbacks = false;
            }

            Sync();
            return Sync;
        }

        public static ScrollRect CreateVerticalScrollView(Transform parent, out RectTransform contentRoot)
        {
            var scrollRt = CreateRect("ScrollView", parent);
            var le = scrollRt.gameObject.AddComponent<LayoutElement>();
            le.flexibleWidth = 1f;
            le.flexibleHeight = 1f;
            le.minHeight = 180f;

            var viewport = CreateRect("Viewport", scrollRt);
            viewport.anchorMin = Vector2.zero;
            viewport.anchorMax = Vector2.one;
            viewport.offsetMin = Vector2.zero;
            viewport.offsetMax = Vector2.zero;
            viewport.gameObject.AddComponent<RectMask2D>();

            contentRoot = CreateRect("Content", viewport);
            contentRoot.anchorMin = new Vector2(0f, 1f);
            contentRoot.anchorMax = new Vector2(1f, 1f);
            contentRoot.pivot = new Vector2(0.5f, 1f);

            var vlg = contentRoot.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(4, 8, 4, 12);
            vlg.spacing = 8f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var csf = contentRoot.gameObject.AddComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var sr = scrollRt.gameObject.AddComponent<ScrollRect>();
            sr.viewport = viewport;
            sr.content = contentRoot;
            sr.horizontal = false;
            sr.vertical = true;
            sr.movementType = ScrollRect.MovementType.Clamped;
            sr.scrollSensitivity = 28f;
            return sr;
        }

        private static string FormatNum(double v, bool integerMode) =>
            integerMode
                ? ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture)
                : v.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
