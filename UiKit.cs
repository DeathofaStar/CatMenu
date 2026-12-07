using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace ProcessionDevMenu
{
    /// <summary>
    /// Small hand-made widget kit. This game's build strips IMGUI's Button/Toggle/TextField/ScrollView,
    /// so everything is drawn with GUI.Box / GUI.Label and driven by mouse/keyboard events.
    /// Optional IMGUI features (colour, scaling, text alignment) are reached by reflection so a stripped
    /// feature only makes the menu plainer instead of breaking the build.
    /// </summary>
    public static class Ui
    {
        // ------------------------------------------------------------ colours
        public static readonly Color White = new Color(1f, 1f, 1f, 1f);
        public static readonly Color Dim = new Color(0.68f, 0.70f, 0.74f, 1f);
        public static readonly Color Faint = new Color(0.45f, 0.47f, 0.50f, 1f);
        public static readonly Color Disabled = new Color(0.66f, 0.67f, 0.70f, 1f);   // inactive button text: readable, colourless
        public static readonly Color Green = new Color(0.45f, 0.90f, 0.50f, 1f);
        public static readonly Color Red = new Color(1f, 0.45f, 0.42f, 1f);
        public static readonly Color Yellow = new Color(1f, 0.85f, 0.35f, 1f);
        public static readonly Color Accent = new Color(0.45f, 0.75f, 1f, 1f);

        // Solid backgrounds / borders (v0.5: higher contrast)
        public static readonly Color BgPanel = new Color(0.06f, 0.07f, 0.09f, 0.97f);
        public static readonly Color BgList = new Color(0.10f, 0.11f, 0.14f, 1f);
        public static readonly Color BgButton = new Color(0.16f, 0.17f, 0.21f, 1f);
        public static readonly Color BgHover = new Color(0.25f, 0.27f, 0.33f, 1f);
        public static readonly Color BgField = new Color(0.02f, 0.02f, 0.03f, 1f);
        public static readonly Color Border = new Color(0.62f, 0.66f, 0.74f, 1f);

        static MethodInfo _drawTex;
        static object _white;

        static PropertyInfo _color, _matrix;
        static bool _init;

        public static float Scale { get; private set; } = 1f;
        public static float UserScale = 1f;
        public static Vector2 Mouse => Event.current.mousePosition;
        public static bool IsRepaint => Event.current.type == EventType.Repaint;

        static void Init()
        {
            _init = true;
            try { _color = typeof(GUI).GetProperty("color", BindingFlags.Public | BindingFlags.Static); } catch { }
            try { _matrix = typeof(GUI).GetProperty("matrix", BindingFlags.Public | BindingFlags.Static); } catch { }
            try
            {
                _drawTex = typeof(GUI).GetMethod("DrawTexture", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Rect), typeof(Texture) }, null);
                _white = typeof(Texture2D).GetProperty("whiteTexture", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                if (_white == null) _drawTex = null;
            }
            catch { _drawTex = null; }
            try
            {
                var skin = typeof(GUI).GetProperty("skin", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                if (skin != null)
                {
                    SetStyle(skin, "label", "alignment", TextAnchor.MiddleLeft);
                    SetStyle(skin, "label", "wordWrap", false);
                    SetStyle(skin, "label", "richText", true);
                    SetStyle(skin, "box", "alignment", TextAnchor.MiddleCenter);
                    SetStyle(skin, "box", "richText", true);
                }
            }
            catch (Exception e) { Plugin.Logger.LogInfo("[Ui] style setup skipped: " + e.Message); }
            if (_drawTex == null) SetupBoxFill();
            Plugin.Logger.LogInfo($"[Ui] colour support: {_color != null}, scaling support: {_matrix != null}, solid fills: {(_drawTex != null ? "DrawTexture" : _boxBg != null ? "box texture" : "none")}");
        }

        static void SetStyle(object skin, string styleName, string prop, object value)
        {
            try
            {
                var style = skin.GetType().GetProperty(styleName)?.GetValue(skin);
                style?.GetType().GetProperty(prop)?.SetValue(style, value);
            }
            catch { }
        }

        /// <summary>Call once at the top of OnGUI.</summary>
        public static void BeginFrame()
        {
            if (!_init) Init();
            float auto = Math.Clamp(Screen.height / 1080f, 0.75f, 3f);
            float s = auto * Math.Clamp(UserScale, 0.5f, 2.5f);
            if (_matrix == null) { Scale = 1f; return; }
            try
            {
                var m = new Matrix4x4();
                m.m00 = s; m.m11 = s; m.m22 = 1f; m.m33 = 1f;
                _matrix.SetValue(null, m);
                Scale = s;
            }
            catch { _matrix = null; Scale = 1f; }
        }

        public static float ScreenW => Screen.width / Scale;
        public static float ScreenH => Screen.height / Scale;

        public static void Tint(Color c) { try { _color?.SetValue(null, c); } catch { } }
        public static void NoTint() => Tint(White);

        // ------------------------------------------------------------ drawing

        // Second way to get solid colour when GUI.DrawTexture is stripped: give the "box" style a plain white
        // background, so a tinted GUI.Box is a solid block. Text-only boxes switch the background off briefly.
        static object _boxNormal, _boxOrigBg, _boxWhite;
        static PropertyInfo _boxBg;

        static void SetupBoxFill()
        {
            try
            {
                var skin = typeof(GUI).GetProperty("skin", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                var box = skin?.GetType().GetProperty("box")?.GetValue(skin);
                var normal = box?.GetType().GetProperty("normal")?.GetValue(box);
                var bg = normal?.GetType().GetProperty("background");
                if (bg == null) return;
                var tex = MakeTexture(4);
                if (tex == null) return;
                for (int x = 0; x < 4; x++) for (int y = 0; y < 4; y++) tex.SetPixel(x, y, new Color(1f, 1f, 1f, 1f));
                tex.Apply();
                try { tex.hideFlags = HideFlags.HideAndDontSave; } catch { }
                _boxWhite = tex;
                _boxNormal = normal;
                _boxOrigBg = bg.GetValue(normal);
                bg.SetValue(normal, tex);
                _boxBg = bg;
            }
            catch (Exception e) { _boxBg = null; Plugin.Logger.LogInfo("[Ui] box fills unavailable: " + e.Message); }
        }

        /// <summary>This game's Texture2D has no (width, height) constructor, so pick whichever one exists.</summary>
        static Texture2D MakeTexture(int size)
        {
            foreach (var ctor in typeof(Texture2D).GetConstructors().OrderBy(c => c.GetParameters().Length))
            {
                var ps = ctor.GetParameters();
                if (ps.Length < 2 || ps[0].ParameterType != typeof(int) || ps[1].ParameterType != typeof(int)) continue;
                var args = new object[ps.Length];
                args[0] = size; args[1] = size;
                bool ok = true;
                for (int i = 2; i < ps.Length; i++)
                {
                    var t = ps[i].ParameterType;
                    if (t == typeof(bool)) args[i] = false;
                    else if (t == typeof(int)) args[i] = 1;
                    else if (t.IsEnum) args[i] = Enum.GetNames(t).Contains("RGBA32") ? Enum.Parse(t, "RGBA32") : Enum.GetValues(t).GetValue(0);
                    else if (ps[i].HasDefaultValue) args[i] = ps[i].DefaultValue;
                    else { ok = false; break; }
                }
                if (!ok) continue;
                try { return (Texture2D)ctor.Invoke(args); }
                catch (Exception e) { Plugin.Logger.LogInfo($"[Ui] Texture2D({string.Join(", ", ps.Select(p => p.ParameterType.Name))}) failed: {(e.InnerException ?? e).Message}"); }
            }
            Plugin.Logger.LogInfo("[Ui] no usable Texture2D constructor; menu backgrounds stay see-through.");
            return null;
        }

        static bool SolidFills => _drawTex != null || _boxBg != null;

        /// <summary>Solid rectangle (falls back to stacked boxes if the game stripped DrawTexture).</summary>
        public static void Fill(Rect r, Color c)
        {
            if (!IsRepaint) return;
            if (_drawTex != null)
            {
                try { Tint(c); _drawTex.Invoke(null, new object[] { r, _white }); NoTint(); return; }
                catch (Exception e) { _drawTex = null; Plugin.Logger.LogInfo("[Ui] solid fills off: " + e.Message); }
            }
            if (_boxBg != null) { Tint(c); GUI.Box(r, ""); NoTint(); return; }
            Tint(c); GUI.Box(r, ""); GUI.Box(r, ""); NoTint();
        }

        /// <summary>A bright frame around a rectangle.</summary>
        public static void Outline(Rect r, Color c, float t = 1.5f)
        {
            if (!IsRepaint) return;
            Fill(new Rect(r.x, r.y, r.width, t), c);
            Fill(new Rect(r.x, r.yMax - t, r.width, t), c);
            Fill(new Rect(r.x, r.y, t, r.height), c);
            Fill(new Rect(r.xMax - t, r.y, t, r.height), c);
        }

        public static void Panel(Rect r, int layers = 3)
        {
            if (!IsRepaint) return;
            if (SolidFills) { Fill(r, BgPanel); Outline(r, new Color(0.45f, 0.75f, 1f, 0.8f), 2f); return; }
            for (int i = 0; i < layers; i++) GUI.Box(r, "");
        }

        /// <summary>Text centred in a rectangle, in colour (drawn as a box with no background of its own over our fill).</summary>
        public static void BoxText(Rect r, string text, Color c)
        {
            if (!IsRepaint) return;
            bool swap = _boxBg != null;
            if (swap) try { _boxBg.SetValue(_boxNormal, null); } catch { swap = false; }
            Tint(c);
            GUI.Box(r, text);
            NoTint();
            if (swap) try { _boxBg.SetValue(_boxNormal, _boxWhite); } catch { }
        }

        public static void Label(Rect r, string text, Color? c = null)
        {
            if (!IsRepaint) return;
            if (c.HasValue) Tint(c.Value);
            GUI.Label(r, text);
            if (c.HasValue) NoTint();
        }

        public static void Header(Rect r, string text)
        {
            Label(r, text.ToUpperInvariant(), Accent);
            if (IsRepaint)
            {
                Tint(new Color(0.45f, 0.75f, 1f, 0.35f));
                GUI.Box(new Rect(r.x, r.yMax - 2, r.width, 1), "");
                NoTint();
            }
        }

        /// <summary>Button. Returns true on click.</summary>
        /// <summary>While true, every control draws greyed out and ignores clicks (settings locked by a modded trial).</summary>
        public static bool Locked;
        /// <summary>Like Locked, but the tabs can't switch it off (co-op).</summary>
        public static bool ForceLocked;

        public static bool Button(Rect r, string text, bool enabled = true, Color? c = null)
        {
            enabled &= !Locked && !ForceLocked;
            var e = Event.current;
            bool hover = enabled && r.Contains(e.mousePosition);
            if (e.type == EventType.Repaint)
            {
                // Disabled: dark flat background, grey dashed-looking frame, readable grey text (no colour).
                Color col = !enabled ? Disabled : c ?? White;
                Fill(r, !enabled ? new Color(0.09f, 0.09f, 0.11f, 1f) : hover ? BgHover : BgButton);
                if (enabled) Outline(r, col, hover ? 2f : 1.5f);
                else
                {
                    var frame = new Color(0.40f, 0.41f, 0.45f, 1f);
                    for (float x = r.x; x < r.xMax; x += 8) { float w = Math.Min(4, r.xMax - x); Fill(new Rect(x, r.y, w, 1), frame); Fill(new Rect(x, r.yMax - 1, w, 1), frame); }
                    for (float y = r.y; y < r.yMax; y += 8) { float h = Math.Min(4, r.yMax - y); Fill(new Rect(r.x, y, 1, h), frame); Fill(new Rect(r.xMax - 1, y, 1, h), frame); }
                }
                BoxText(r, text, col);
            }
            if (enabled && e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
            {
                e.Use();
                return true;
            }
            return false;
        }

        /// <summary>A tab / segmented button that shows whether it is selected.</summary>
        public static bool Tab(Rect r, string text, bool selected)
        {
            var e = Event.current;
            if (e.type == EventType.Repaint)
            {
                bool hover = !Locked && r.Contains(e.mousePosition);
                Fill(r, selected ? new Color(0.12f, 0.26f, 0.40f, 1f) : hover ? BgHover : BgButton);
                Outline(r, selected ? Accent : Border, selected ? 2f : 1f);
                BoxText(r, text, selected ? White : Dim);
            }
            if (!Locked && e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition)) { e.Use(); return true; }
            return false;
        }

        /// <summary>Small check box with a label. Returns the new value.</summary>
        public static bool Check(Rect r, string text, bool value, bool enabled = true)
        {
            enabled &= !Locked && !ForceLocked;
            var box = new Rect(r.x, r.y + (r.height - 18) / 2, 18, 18);
            if (IsRepaint)
            {
                Fill(box, BgField);
                Outline(box, !enabled ? Faint : value ? Green : Border, 1.5f);
                if (value) Fill(new Rect(box.x + 4, box.y + 4, box.width - 8, box.height - 8), enabled ? Green : Faint);
                Label(new Rect(r.x + 24, r.y, r.width - 24, r.height), text, enabled ? White : Faint);
            }
            var e = Event.current;
            if (enabled && e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition)) { e.Use(); return !value; }
            return value;
        }

        /// <summary>A switch row with a title, a one-line description and an optional hotkey hint.</summary>
        public static bool SwitchRow(Rect r, string title, string desc, bool value, string hotkey = null, bool enabled = true)
        {
            enabled &= !Locked && !ForceLocked;
            var e = Event.current;
            bool hover = enabled && r.Contains(e.mousePosition);
            if (IsRepaint)
            {
                if (hover) Fill(r, new Color(1, 1, 1, 0.07f));
                var pill = new Rect(r.x + 6, r.y + 8, 46, 22);
                Color pc = !enabled ? Faint : value ? Green : Dim;
                Fill(pill, value && enabled ? new Color(0.10f, 0.32f, 0.14f, 1f) : BgField);
                Outline(pill, pc, 1.5f);
                BoxText(pill, value ? "ON" : "OFF", pc);
                Label(new Rect(r.x + 62, r.y + 2, r.width - 150, 20), title, enabled ? White : Faint);
                Label(new Rect(r.x + 62, r.y + 20, r.width - 70, 18), desc, Faint);
                if (!string.IsNullOrEmpty(hotkey) && hotkey != "(none)")
                    Label(new Rect(r.xMax - 92, r.y + 2, 88, 20), hotkey, Dim);
            }
            if (enabled && e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition)) { e.Use(); return !value; }
            return value;
        }

        // ------------------------------------------------------------ text field

        public static int Focus = -1;
        static readonly Dictionary<int, string> _text = new Dictionary<int, string>();

        public static string Text(int id) => _text.TryGetValue(id, out var s) ? s : "";
        public static void SetText(int id, string s) => _text[id] = s ?? "";

        /// <summary>Search box. Click to type, Enter/Esc to finish, x to clear.</summary>
        public static string SearchBox(int id, Rect r, string placeholder = "Type to search...")
        {
            var e = Event.current;
            string s = Text(id);
            var clear = new Rect(r.xMax - 24, r.y + 2, 22, r.height - 4);
            if (s.Length > 0 && Button(clear, "x")) { SetText(id, ""); return ""; }
            if (IsRepaint)
            {
                Fill(r, BgField);
                Outline(r, Focus == id ? Accent : Border, Focus == id ? 2f : 1.5f);
                var tr = new Rect(r.x + 8, r.y, r.width - 36, r.height);
                if (s.Length == 0 && Focus != id) Label(tr, placeholder, Faint);
                else Label(tr, s + (Focus == id && ((int)(Time.unscaledTime * 2) % 2 == 0) ? "|" : ""));
            }
            if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition)) { Focus = id; e.Use(); }
            return s;
        }

        // Number fields: ids >= NumberIdBase. Enter commits, Esc cancels.
        public const int NumberIdBase = 1000;
        static int _commitId = -1;
        static string _commitText;

        /// <summary>Feed key presses to the focused text box. Returns true if the key was used.</summary>
        public static bool TypeKey(Event e)
        {
            if (Focus < 0) return false;
            bool numeric = Focus >= NumberIdBase;
            if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
            {
                if (numeric) { _commitId = Focus; _commitText = Text(Focus); }
                Focus = -1;
                return true;
            }
            if (e.keyCode == KeyCode.Escape) { Focus = -1; return true; }
            if (numeric)
            {
                string t = Text(Focus);
                if (e.keyCode == KeyCode.Backspace) { if (t.Length > 0) SetText(Focus, t.Substring(0, t.Length - 1)); return true; }
                char c = e.character;
                if ((char.IsDigit(c) || c == '.' || c == ',' || (c == '-' && t.Length == 0)) && t.Length < 16) SetText(Focus, t + (c == ',' ? '.' : c));
                return true;
            }
            string s = Text(Focus);
            if (e.keyCode == KeyCode.Backspace)
            {
                if (e.control) s = "";
                else if (s.Length > 0) s = s.Substring(0, s.Length - 1);
                SetText(Focus, s);
                return true;
            }
            char ch = e.character;
            if (ch != '\0' && !char.IsControl(ch) && s.Length < 40) SetText(Focus, s + ch);
            return true; // swallow every key while typing so hotkeys don't fire
        }

        // ------------------------------------------------------------ number field

        /// <summary>
        /// Click, type a number, press Enter. Returns true (with the number) on the frame Enter is pressed.
        /// Shows the current value while not being edited.
        /// </summary>
        public static bool NumberField(int id, Rect r, string current, out double result, bool enabled = true)
        {
            enabled &= !Locked && !ForceLocked;
            result = 0;
            var e = Event.current;
            bool editing = Focus == id;
            if (IsRepaint)
            {
                Fill(r, BgField);
                Outline(r, !enabled ? Faint : editing ? Yellow : Border, editing ? 2f : 1.5f);
                string shown = editing ? Text(id) + (((int)(Time.unscaledTime * 2) % 2 == 0) ? "|" : "") : current;
                Label(new Rect(r.x + 6, r.y, r.width - 8, r.height), shown, enabled ? White : Faint);
            }
            if (enabled && e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
            {
                Focus = id;
                SetText(id, "");
                e.Use();
            }
            if (_commitId == id)
            {
                _commitId = -1;
                if (double.TryParse(_commitText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out result)) return true;
            }
            return false;
        }

        // ------------------------------------------------------------ slider

        static int _dragSlider = -1;

        static double ToT(double v, double min, double max, bool log)
        {
            if (log) { v = Math.Max(v, min); return (Math.Log(v) - Math.Log(min)) / (Math.Log(max) - Math.Log(min)); }
            return (v - min) / (max - min);
        }

        static double FromT(double t, double min, double max, bool log)
        {
            t = Math.Clamp(t, 0, 1);
            return log ? Math.Exp(Math.Log(min) + t * (Math.Log(max) - Math.Log(min))) : min + t * (max - min);
        }

        public static string Short(double v) =>
            Math.Abs(v) >= 1000 ? (v / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "k"
                                : v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// Draggable slider with dashed tick marks (labelled). The slider only covers min..max; values outside
        /// that range are still allowed elsewhere (the thumb just sits at the end).
        /// Returns true while the user changes it, with the new value (snapped to ticks when close).
        /// </summary>
        public static bool Slider(int id, Rect r, double value, double min, double max, double[] ticks, bool log, out double result, bool enabled = true)
        {
            enabled &= !Locked && !ForceLocked;
            result = value;
            var e = Event.current;
            var track = new Rect(r.x + 8, r.y + 6, r.width - 16, 6);

            if (IsRepaint)
            {
                Fill(track, BgField);
                Outline(track, !enabled ? Faint : Border, 1f);
                if (ticks != null)
                    foreach (var tk in ticks)
                    {
                        float tx = track.x + (float)ToT(tk, min, max, log) * track.width;
                        Fill(new Rect(tx - 1, track.y - 4, 2, 3), !enabled ? Faint : Dim);   // dashed tick: two short marks
                        Fill(new Rect(tx - 1, track.yMax + 1, 2, 3), !enabled ? Faint : Dim);
                    }
                if (ticks != null)
                    foreach (var tk in ticks)
                    {
                        float tx = track.x + (float)ToT(tk, min, max, log) * track.width;
                        Label(new Rect(tx - 18, track.yMax + 4, 40, 14), Short(tk), Faint);
                    }
                float t = (float)Math.Clamp(ToT(value, min, max, log), 0, 1);
                var thumb = new Rect(track.x + t * track.width - 6, track.y - 6, 12, 18);
                Fill(thumb, !enabled ? Faint : _dragSlider == id ? Yellow : Accent);
                Outline(thumb, White, 1f);
            }

            if (!enabled) return false;
            var hit = new Rect(r.x, r.y - 4, r.width, 22);
            bool start = e.type == EventType.MouseDown && e.button == 0 && hit.Contains(e.mousePosition);
            bool drag = _dragSlider == id && e.type == EventType.MouseDrag;
            if (_dragSlider == id && e.type == EventType.MouseUp) { _dragSlider = -1; e.Use(); return false; }
            if (!start && !drag) return false;
            if (start) _dragSlider = id;
            e.Use();

            double tt = (e.mousePosition.x - track.x) / track.width;
            double v = FromT(tt, min, max, log);
            if (ticks != null)
                foreach (var tk in ticks)
                    if (Math.Abs(ToT(tk, min, max, log) - tt) < 0.015) { v = tk; break; }
            result = v;
            return true;
        }

        // ------------------------------------------------------------ scrolling list

        static readonly Dictionary<int, float> _scroll = new Dictionary<int, float>();

        public static void ResetScroll(int id) => _scroll[id] = 0f;

        /// <summary>
        /// Scrollable list. drawRow(index, rowRect) is called for each visible row.
        /// Mouse wheel scrolls when the pointer is over the list.
        /// </summary>
        public static void List(int id, Rect r, int count, float rowH, Action<int, Rect> drawRow, string emptyText = null, bool rowLines = true)
        {
            var e = Event.current;
            if (IsRepaint) { Fill(r, BgList); Outline(r, new Color(0.35f, 0.38f, 0.45f, 1f), 1f); }

            float content = count * rowH;
            float max = Math.Max(0f, content - r.height);
            _scroll.TryGetValue(id, out float off);
            if (e.type == EventType.ScrollWheel && r.Contains(e.mousePosition))
            {
                off += e.delta.y * rowH;
                e.Use();
            }
            off = Math.Clamp(off, 0f, max);
            _scroll[id] = off;

            if (count == 0 && !string.IsNullOrEmpty(emptyText))
            {
                Label(new Rect(r.x + 10, r.y + 6, r.width - 20, 22), emptyText, Faint);
                return;
            }

            int first = Math.Max(0, (int)(off / rowH));
            for (int i = first; i < count; i++)
            {
                float y = r.y + i * rowH - off;
                if (y + rowH > r.yMax + 0.5f) break;
                var row = new Rect(r.x + 4, y, r.width - (max > 0 ? 16 : 8), rowH - 2);
                if (IsRepaint && rowLines)
                {
                    if (row.Contains(e.mousePosition)) Fill(row, new Color(1, 1, 1, 0.06f));
                    Fill(new Rect(row.x + 4, row.yMax, row.width - 8, 1), new Color(1, 1, 1, 0.08f));   // row divider
                }
                drawRow(i, row);
            }

            if (max > 0 && IsRepaint)
            {
                float th = Math.Max(24f, r.height * r.height / content);
                float ty = r.y + (r.height - th) * (off / max);
                Fill(new Rect(r.xMax - 9, ty, 6, th), Dim);
            }
        }

        // ------------------------------------------------------------ wrapped, scrollable text

        public struct TextItem
        {
            public string Text; public Color Color; public float Indent;
            public TextItem(string t, Color c, float indent = 0) { Text = t; Color = c; Indent = indent; }
        }

        /// <summary>Splits text into lines that fit the width (about 8 px per character at the menu's font).</summary>
        public static List<string> Wrap(string text, float width)
        {
            var lines = new List<string>();
            int max = Math.Max(12, (int)(width / 8f));
            foreach (var para in (text ?? "").Split('\n'))
            {
                string line = "";
                foreach (var word0 in para.Split(' '))
                {
                    string word = word0;
                    while (word.Length > max) { if (line.Length > 0) { lines.Add(line); line = ""; } lines.Add(word.Substring(0, max)); word = word.Substring(max); }
                    if (line.Length == 0) line = word;
                    else if (line.Length + 1 + word.Length <= max) line += " " + word;
                    else { lines.Add(line); line = word; }
                }
                lines.Add(line);
            }
            return lines;
        }

        /// <summary>A scrollable box of wrapped text (mouse wheel scrolls). Long text is never cut off.</summary>
        public static void TextBox(int id, Rect r, List<TextItem> items, string emptyText = null)
        {
            var lines = new List<TextItem>();
            float inner = r.width - 24;
            foreach (var it in items)
            {
                if (string.IsNullOrEmpty(it.Text)) { lines.Add(new TextItem("", it.Color)); continue; }
                bool first = true;
                foreach (var l in Wrap(it.Text, inner - it.Indent - (first ? 0 : 12)))
                {
                    lines.Add(new TextItem(l, it.Color, it.Indent + (first ? 0 : 12)));
                    first = false;
                }
            }
            List(id, r, lines.Count, 20, (i, row) =>
            {
                var l = lines[i];
                if (l.Text.Length > 0) Label(new Rect(row.x + 4 + l.Indent, row.y, row.width - 6 - l.Indent, row.height), l.Text, l.Color);
            }, emptyText, false);
        }

        /// <summary>Two-line row text: name and a dim detail line.</summary>
        public static void RowText(Rect r, string name, string detail, Color? nameColor = null)
        {
            if (string.IsNullOrEmpty(detail)) { Label(new Rect(r.x + 6, r.y, r.width - 6, r.height), name, nameColor); return; }
            Label(new Rect(r.x + 6, r.y + 1, r.width - 6, r.height / 2), name, nameColor);
            Label(new Rect(r.x + 6, r.y + r.height / 2 - 1, r.width - 6, r.height / 2), detail, Faint);
        }
    }

    /// <summary>
    /// An invisible uGUI panel placed under the menu window so clicks on the menu don't also reach the game.
    /// If anything about it fails, the menu still works (clicks may just pass through).
    /// </summary>
    public static class ClickBlocker
    {
        static GameObject _root;
        static RectTransform _rt;
        static bool _failed;

        public static void Update(bool show, Rect screenRect)
        {
            if (_failed) return;
            try
            {
                if (_root == null)
                {
                    if (!show) return;
                    Create();
                }
                if (_root.activeSelf != show) _root.SetActive(show);
                if (!show) return;
                _rt.anchoredPosition = new Vector2(screenRect.x, -screenRect.y);
                _rt.sizeDelta = new Vector2(screenRect.width, screenRect.height);
            }
            catch (Exception e)
            {
                _failed = true;
                Plugin.Logger.LogWarning("[Ui] click blocker disabled: " + e.Message);
            }
        }

        static void SetProp(object target, string name, int value)
        {
            var p = target.GetType().GetProperty(name);
            if (p == null) return;
            object v = p.PropertyType.IsEnum ? Enum.ToObject(p.PropertyType, value) : (object)value;
            p.SetValue(target, v);
        }

        static void Create()
        {
            _root = new GameObject("ProcessionDevMenu_ClickBlocker");
            UnityEngine.Object.DontDestroyOnLoad(_root);
            var canvas = _root.AddComponent<Canvas>();
            SetProp(canvas, "renderMode", 0);      // ScreenSpaceOverlay
            SetProp(canvas, "sortingOrder", 32000);
            _root.AddComponent<UnityEngine.UI.GraphicRaycaster>();

            var child = new GameObject("Blocker");
            child.transform.SetParent(_root.transform, false);
            var img = child.AddComponent<UnityEngine.UI.Image>();
            img.color = new Color(0.06f, 0.07f, 0.09f, 0.95f);   // solid dark window background (IMGUI draws on top)
            _rt = child.GetComponent<RectTransform>();
            _rt.anchorMin = new Vector2(0f, 1f);
            _rt.anchorMax = new Vector2(0f, 1f);
            _rt.pivot = new Vector2(0f, 1f);
        }
    }
}
