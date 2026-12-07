using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using TugOfWar.Buildings;
using UnityEngine;

namespace ProcessionDevMenu
{
    /// <summary>The in-game menu window: "Cat Menu by Tiamavri".</summary>
    public class DevMenu : MonoBehaviour
    {
        public DevMenu(IntPtr ptr) : base(ptr) { }

        public static bool Open;

        // ---------------------------------------------------------------- notifications

        struct ToastMsg { public string Text; public float Time; }
        static readonly List<ToastMsg> _toasts = new List<ToastMsg>();

        public static void Toast(string msg) => Toast(msg, true);

        public static void Toast(string msg, bool log)
        {
            if (string.IsNullOrEmpty(msg)) return;
            // While dragging a slider, replace the last message instead of stacking up dozens.
            if (!log && _toasts.Count > 0 && Time.unscaledTime - _toasts[_toasts.Count - 1].Time < 0.5f) _toasts.RemoveAt(_toasts.Count - 1);
            _toasts.Add(new ToastMsg { Text = msg, Time = Time.unscaledTime });
            if (_toasts.Count > 4) _toasts.RemoveAt(0);
            if (log) Plugin.Logger.LogInfo("[Menu] " + msg);
        }

        // ---------------------------------------------------------------- layout / state

        static float W = 1120, H = 720;
        const float TitleH = 30, Pad = 10, MinW = 1100, MinH = 640;
        bool _resizing;
        ConfigEntry<float> _cfgW, _cfgH;
        static readonly string[] Tabs = { "Cheats", "Fight", "Modes", "Time", "Options", "Cards", "Relics", "Buildings", "Etches", "Map", "Events", "Hotkeys", "Tools", "Co-op" };
        const int TabCheats = 0, TabFight = 1, TabModes = 2, TabTime = 3, TabPresets = 4, TabCards = 5, TabRelics = 6, TabBuildings = 7, TabEtches = 8, TabMap = 9, TabEvents = 10, TabHotkeys = 11, TabTools = 12, TabCoop = 13;
        const int SearchCards = 1, SearchRelics = 2, SearchBuildings = 3, SearchBlueprints = 4, SearchEtchBp = 5;

        int _tab;
        float _wx = -1, _wy = -1;
        bool _dragging;
        Vector2 _dragOffset;
        ActionDef _listening;
        ConfigEntry<float> _cfgX, _cfgY, _cfgScale;

        // cached data (refreshed on a timer or after a change)
        float _nextRefresh;
        bool _dirty = true;
        List<MenuEntry> _deck = new List<MenuEntry>(), _relics = new List<MenuEntry>(), _buildings = new List<MenuEntry>();
        List<MenuEntry> _bpOn = new List<MenuEntry>(), _bpAll = new List<MenuEntry>();
        List<Game.EtchInfo> _etches = new List<Game.EtchInfo>();
        List<MenuEntry> _etchBpOn = new List<MenuEntry>(), _etchBpAll = new List<MenuEntry>();
        List<List<NodeInfo>> _floors = new List<List<NodeInfo>>();
        bool _addUpgraded, _refundEtch = true;
        bool _etchPlacing;
        BuildingDefinition _etchDef;
        string _etchDefName = "";
        Game.YardInfo _yard;
        int _mapMode;                // 0 = travel, 1 = set battlefield condition
        string _selCond = "";        // "" = remove condition
        bool _nukeEnemies = true, _nukePlayers;
        BuildingDefinition _selBuilding;
        string _selBuildingName = "";
        int _selEtch = -1;

        void Start()
        {
            _cfgX = Plugin.Cfg.Bind("Menu", "WindowX", -1f, "Menu position (set automatically when you drag it).");
            _cfgY = Plugin.Cfg.Bind("Menu", "WindowY", -1f, "Menu position (set automatically when you drag it).");
            _cfgScale = Plugin.Cfg.Bind("Menu", "UiScale", 1f, "Menu size multiplier (0.5 - 2.5). Also adjustable in the Tools tab.");
            _cfgW = Plugin.Cfg.Bind("Menu", "WindowWidth", 1120f, "Menu width (drag the bottom-right corner to change).");
            _cfgH = Plugin.Cfg.Bind("Menu", "WindowHeight", 720f, "Menu height (drag the bottom-right corner to change).");
            W = Math.Max(MinW, _cfgW.Value); H = Math.Max(MinH, _cfgH.Value);
            _wx = _cfgX.Value; _wy = _cfgY.Value;
            Ui.UserScale = _cfgScale.Value;
        }

        void Update()
        {
            try { Game.Tick(); } catch (Exception e) { Game.Warn("Tick", e); }

            if (Open && (_dirty || Time.unscaledTime > _nextRefresh)) RefreshData();

            var win = new Rect(_wx * Ui.Scale, _wy * Ui.Scale, W * Ui.Scale, H * Ui.Scale);
            ClickBlocker.Update(Open, win);
        }

        void RefreshData()
        {
            _dirty = false;
            _nextRefresh = Time.unscaledTime + 1.5f;
            _deck = Game.DeckList();
            _relics = Game.RelicsOwned();
            _buildings = Game.BuildingsOwned();
            if (_selBuilding != null)
            {
                _bpOn = Game.BlueprintsApplied(_selBuilding);
                if (_bpAll.Count == 0) _bpAll = Game.BlueprintCatalog(_selBuilding);
            }
            _etches = Game.Etches();
            if (_selEtch >= _etches.Count) _selEtch = -1;
            if (_selEtch >= 0)
            {
                var ei = _etches[_selEtch];
                _etchBpOn = Game.EtchBlueprints(ei);
                if (_etchBpAll.Count == 0 && ei.Def != null) _etchBpAll = Game.BlueprintCatalog(ei.Def);
            }
            if (_tab == TabMap) _floors = Game.MapFloors();
            if (_tab == TabEtches && _etchPlacing) _yard = Game.Yard();
        }

        void Changed(string msg)
        {
            Toast(msg);
            _dirty = true;
        }

        // ---------------------------------------------------------------- input

        bool HandleKey(Event e)
        {
            if (Open && Ui.TypeKey(e)) return true;
            if (e.keyCode == KeyCode.None) return false;

            if (_listening != null)
            {
                if (e.keyCode == KeyCode.Escape) { _listening = null; return true; }
                if (e.keyCode == KeyCode.Backspace || e.keyCode == KeyCode.Delete) { _listening.SetBinding(KeyCode.None, false, false, false); _listening = null; return true; }
                if (IsModifier(e.keyCode)) return true;
                _listening.SetBinding(e.keyCode, e.control, e.alt, e.shift);
                Toast($"{_listening.Label}: {_listening.BindingText}");
                _listening = null;
                return true;
            }

            foreach (var a in Actions.All)
            {
                if (!a.Matches(e)) continue;
                if (Coop.InCoop && a != Actions.ToggleMenu) { Toast("Co-op: hotkeys are off (cheats aren't allowed in co-op)."); return true; }
                try { a.Run(Actions.StepFrom(e)); _dirty = true; } catch (Exception ex) { Plugin.Logger.LogError(ex); }
                return true;
            }
            return false;
        }

        static bool IsModifier(KeyCode k) =>
            k == KeyCode.LeftShift || k == KeyCode.RightShift || k == KeyCode.LeftAlt || k == KeyCode.RightAlt ||
            k == KeyCode.LeftControl || k == KeyCode.RightControl || k == KeyCode.LeftCommand || k == KeyCode.RightCommand ||
            k == KeyCode.AltGr;

        static string Hotkey(string id) => Actions.All.FirstOrDefault(a => a.Id == id)?.BindingText;

        // ---------------------------------------------------------------- frame

        void OnGUI()
        {
            var e = Event.current;
            Ui.BeginFrame();
            if (e.type == EventType.KeyDown && HandleKey(e)) e.Use();
            DrawTimerHud();
            DrawMultHud();

            if (!Open) { DrawToastsHud(); Ui.Focus = -1; _dragging = false; return; }

            if (_wx < 0 || _wy < 0 || _wx > Ui.ScreenW - 60 || _wy > Ui.ScreenH - 40)
            {
                _wx = Math.Max(0, (Ui.ScreenW - W) / 2f);
                _wy = Math.Max(0, (Ui.ScreenH - H) / 2f);
            }
            var win = new Rect(_wx, _wy, W, H);

            if (e.type == EventType.MouseDown && e.button == 0 && win.Contains(e.mousePosition) && Ui.Focus >= 0)
                Ui.Focus = -1; // clicking elsewhere ends typing (boxes re-grab focus if clicked)

            Ui.Panel(win, 4);
            DrawTitleBar(win);
            if (!Open) return;

            var status = new Rect(win.x + Pad, win.y + TitleH + 2, W - Pad * 2, 22);
            Ui.Label(status, Game.StatusLine(), Game.InRun ? Ui.Green : Ui.Yellow);

            float tabY = win.y + TitleH + 28;
            float tw = (W - Pad * 2) / Tabs.Length;
            for (int i = 0; i < Tabs.Length; i++)
                if (Ui.Tab(new Rect(win.x + Pad + i * tw + 1, tabY, tw - 2, 28), Tabs[i], _tab == i) && _tab != i)
                {
                    _tab = i; _listening = null; Ui.Focus = -1; _dirty = true;
                    if (i == TabMap) _floors = Game.MapFloors();
                }

            var body = new Rect(win.x + Pad, tabY + 36, W - Pad * 2, H - (tabY + 36 - win.y) - 34);
            Ui.Locked = false;
            bool coopLock = Coop.InCoop && _tab != TabCoop && _tab != TabTools;
            if (coopLock)
            {
                Ui.Label(new Rect(body.x, body.y, body.width, 22), "Co-op: only modded trials and modes are allowed. Set them up on the race screen and in the Co-op tab.", Ui.Yellow);
                body = new Rect(body.x, body.y + 26, body.width, body.height - 26);
            }
            try
            {
                Ui.ForceLocked = coopLock;
                switch (_tab)
                {
                    case TabCheats: DrawCheats(body); break;
                    case TabFight: DrawFight(body); break;
                    case TabModes: DrawModes(body); break;
                    case TabTime: DrawTimeRush(body); break;
                    case TabPresets: DrawPresets(body); break;
                    case TabCards: DrawCards(body); break;
                    case TabRelics: DrawRelics(body); break;
                    case TabBuildings: DrawBuildings(body); break;
                    case TabEtches: DrawEtches(body); break;
                    case TabMap: DrawMap(body); break;
                    case TabEvents: DrawEvents(body); break;
                    case TabHotkeys: DrawHotkeys(body); break;
                    case TabTools: DrawTools(body); break;
                    case TabCoop: DrawCoop(body); break;
                }
                Ui.Locked = false;
                Ui.ForceLocked = false;
            }
            catch (Exception ex) { Ui.Locked = false; Game.Warn("Menu tab " + Tabs[_tab], ex); }

            DrawFooter(new Rect(win.x + Pad, win.yMax - 30, W - Pad * 2 - 30, 24));
            DrawResizeGrip(win);

            if ((e.type == EventType.MouseDown || e.type == EventType.ScrollWheel) && win.Contains(e.mousePosition)) e.Use();
        }

        // Title letters alternate pastel pink and pastel blue (rich text colour tags).
        static string _pastel;
        static string PastelTitle
        {
            get
            {
                if (_pastel != null) return _pastel;
                const string title = "Cat Menu by Tiamavri =^･^=";
                string[] cols = { "#FFB3D9", "#A8D8FF", "#FFC8E4", "#B8E2FF" };
                var sb = new System.Text.StringBuilder();
                int k = 0;
                foreach (char c in title)
                {
                    if (c == ' ') { sb.Append(' '); continue; }
                    sb.Append("<color=").Append(cols[k++ % cols.Length]).Append('>').Append(c).Append("</color>");
                }
                return _pastel = sb.ToString();
            }
        }

        void DrawTitleBar(Rect win)
        {
            var e = Event.current;
            var bar = new Rect(win.x, win.y, W, TitleH);
            Ui.Fill(bar, new Color(0.12f, 0.30f, 0.48f, 1f));
            Ui.Label(new Rect(bar.x + 12, bar.y + 4, 400, 22), PastelTitle, Ui.White);
            Ui.Label(new Rect(bar.xMax - 400, bar.y + 4, 290, 22), $"{Hotkey("ToggleMenu")} open/close - drag to move - corner resizes", Ui.Dim);
            if (Ui.Button(new Rect(bar.xMax - 34, bar.y + 3, 28, 24), "X", true, Ui.Red)) { Open = false; return; }
            if (Ui.Button(new Rect(bar.xMax - 104, bar.y + 3, 32, 24), "A-")) SetScale(Ui.UserScale - 0.1f);
            if (Ui.Button(new Rect(bar.xMax - 68, bar.y + 3, 32, 24), "A+")) SetScale(Ui.UserScale + 0.1f);

            if (e.type == EventType.MouseDown && e.button == 0 && bar.Contains(e.mousePosition))
            {
                _dragging = true;
                _dragOffset = e.mousePosition - new Vector2(_wx, _wy);
                e.Use();
            }
            else if (_dragging && e.type == EventType.MouseDrag)
            {
                _wx = Math.Clamp(e.mousePosition.x - _dragOffset.x, -W + 120, Ui.ScreenW - 120);
                _wy = Math.Clamp(e.mousePosition.y - _dragOffset.y, 0, Ui.ScreenH - 40);
                e.Use();
            }
            else if (_dragging && e.type == EventType.MouseUp)
            {
                _dragging = false;
                if (_cfgX != null) { _cfgX.Value = _wx; _cfgY.Value = _wy; }
            }
        }

        /// <summary>Bottom-right corner: drag to resize the window. (Tools tab or the A-/A+ buttons change text size.)</summary>
        void DrawResizeGrip(Rect win)
        {
            var e = Event.current;
            var grip = new Rect(win.xMax - 26, win.yMax - 26, 24, 24);
            if (Ui.IsRepaint)
                for (int i = 0; i < 3; i++)
                    Ui.Fill(new Rect(grip.xMax - 6 - i * 6, grip.yMax - 6 - (2 - i) * 0, 4, 4 + i * 6), _resizing || grip.Contains(e.mousePosition) ? Ui.Accent : Ui.Dim);
            if (e.type == EventType.MouseDown && e.button == 0 && grip.Contains(e.mousePosition)) { _resizing = true; e.Use(); }
            else if (_resizing && e.type == EventType.MouseDrag)
            {
                W = Math.Clamp(e.mousePosition.x - win.x + 4, MinW, Math.Max(MinW, Ui.ScreenW - win.x));
                H = Math.Clamp(e.mousePosition.y - win.y + 4, MinH, Math.Max(MinH, Ui.ScreenH - win.y));
                e.Use();
            }
            else if (_resizing && e.type == EventType.MouseUp)
            {
                _resizing = false;
                if (_cfgW != null) { _cfgW.Value = W; _cfgH.Value = H; }
                e.Use();
            }
        }

        void DrawFooter(Rect r)
        {
            if (_toasts.Count == 0 || Time.unscaledTime - _toasts[_toasts.Count - 1].Time > 8f)
            {
                string tip = _tab >= TabCards && _tab <= TabBuildings
                    ? (Cheats.OtherRaces ? "Other races are on: adding their things switches on Mixed Blood for this run so they aren't deleted."
                                         : "Showing your race (and neutral things) only. Tick \"Enable other races\" to see the rest.")
                    : "Sliders: drag. Number boxes: click, type a number, press Enter. Buttons and boxes have no limits.";
                Ui.Label(r, tip, Ui.Faint);
                return;
            }
            var t = _toasts[_toasts.Count - 1];
            bool fresh = Time.unscaledTime - t.Time < 4f;
            Ui.Label(r, (fresh ? "> " : "") + t.Text, fresh ? Ui.Yellow : Ui.Dim);
        }

        void DrawToastsHud()
        {
            float now = Time.unscaledTime;
            float y = 12;
            foreach (var t in _toasts)
            {
                if (now - t.Time > 3f) continue;
                var r = new Rect((Ui.ScreenW - 560) / 2f, y, 560, 26);
                Ui.Panel(r, 3);
                Ui.BoxText(r, t.Text, Ui.Yellow);
                y += 30;
            }
        }

        // ---------------------------------------------------------------- shared bits

        static Rect Col(Rect body, float from, float width, float gap = 10)
        {
            float x = body.x + body.width * from + (from > 0 ? gap / 2 : 0);
            float w = body.width * width - (from > 0 ? gap / 2 : 0) - (from + width < 0.999f ? gap / 2 : 0);
            return new Rect(x, body.y, w, body.height);
        }

        bool NeedRun(Rect body)
        {
            if (Game.InRun) return true;
            Ui.Label(new Rect(body.x + 20, body.y + 20, body.width - 40, 24), "You're not in a run yet.", Ui.Yellow);
            Ui.Label(new Rect(body.x + 20, body.y + 46, body.width - 40, 24), "Start a new run or continue one, then come back to this tab.", Ui.Dim);
            return false;
        }

        static List<MenuEntry> Filter(List<MenuEntry> src, string q)
        {
            if (string.IsNullOrWhiteSpace(q)) return src;
            return src.Where(x => (x.Name ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                               || (x.Detail ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                               || (x.Id ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }

        static string Num(double v) => v.ToString(Math.Abs(v - Math.Round(v)) < 1e-6 ? "0" : "0.##", System.Globalization.CultureInfo.InvariantCulture);

        static string StepLabel(double s) => (s > 0 ? "+" : "") + Ui.Short(s);

        /// <summary>
        /// A number control: title, a line describing the value, a slider (with dashed marks at sensible values),
        /// a number box (type + Enter) and step buttons. setAbs receives the new absolute value; only the slider
        /// is limited to its range, the buttons and the number box are not. Returns the y below the control.
        /// </summary>
        float ValueControl(Rect col, float y, int id, string title, string valueText, double cur,
                           double sMin, double sMax, double[] ticks, bool log, double[] steps,
                           Func<double, string> setAbs, bool enabled = true, string hint = null,
                           Func<string> reset = null, bool canReset = false)
        {
            Ui.Header(new Rect(col.x, y, col.width, 22), title); y += 24;
            Ui.Label(new Rect(col.x, y, col.width, 20), valueText, enabled ? Ui.Dim : Ui.Faint); y += 22;

            float right = reset != null ? 168 : 100;
            if (Ui.Slider(id, new Rect(col.x, y, col.width - right, 30), cur, sMin, sMax, ticks, log, out var sv, enabled))
            {
                Toast(setAbs(sv), false);
                _dirty = true;
            }
            float nx = col.xMax - (reset != null ? 160 : 92);
            if (Ui.NumberField(Ui.NumberIdBase + id, new Rect(nx, y - 2, 92, 24), Num(cur), out var nv, enabled))
                Changed(setAbs(nv));
            if (reset != null && Ui.Button(new Rect(col.xMax - 62, y - 2, 62, 24), "Reset", enabled && canReset, Ui.Yellow))
                Changed(reset());
            y += 34;

            float bw = col.width / steps.Length;
            for (int i = 0; i < steps.Length; i++)
            {
                var br = new Rect(col.x + i * bw, y, bw - 3, 26);
                if (Ui.Button(br, StepLabel(steps[i]), enabled, steps[i] > 0 ? Ui.Green : Ui.Red)) Changed(setAbs(cur + steps[i]));
            }
            y += 30;
            if (!string.IsNullOrEmpty(hint)) { Ui.Label(new Rect(col.x, y, col.width, 20), hint, Ui.Faint); y += 22; }
            return y + 8;
        }

        static readonly double[] Steps1510 = { -10, -5, -1, 1, 5, 10 };
        static readonly double[] StepsSupply = { -1000, -500, -100, -50, -25, 25, 50, 100, 500, 1000 };
        static readonly double[] StepsBelt = { -1, -0.5, -0.1, 0.1, 0.5, 1 };
        static readonly double[] StepsGold = { -10000, -1000, -100, 100, 1000, 10000 };

        // ---------------------------------------------------------------- tab: cheats

        void DrawCheats(Rect body)
        {
            var left = Col(body, 0f, 0.56f);
            var right = Col(body, 0.56f, 0.44f);
            float y = left.y;
            const float RowH = 42, SubH = 40;

            Ui.Header(new Rect(left.x, y, left.width, 22), "God Mode"); y += 26;
            bool god = Ui.SwitchRow(new Rect(left.x, y, left.width, RowH), "God Mode (all five parts below)", "One switch for everything in this group.", Cheats.God, Hotkey("GodMode"));
            if (god != Cheats.God) { Cheats.God = god; Toast("God Mode " + (god ? "ON" : "OFF")); }
            y += RowH + 2;
            float ix = left.x + 22, iw = left.width - 22;
            Cheats.NoBuildingDamage = Ui.SwitchRow(new Rect(ix, y, iw, SubH), "Your buildings take no damage", "Includes your keep and stronghold.", Cheats.NoBuildingDamage); y += SubH;
            Cheats.NoUnitDamage = Ui.SwitchRow(new Rect(ix, y, iw, SubH), "Your units take no damage", "Your spawned units can't be hurt.", Cheats.NoUnitDamage); y += SubH;
            Cheats.FreeBuild = Ui.SwitchRow(new Rect(ix, y, iw, SubH), "Free build", "Placing buildings costs nothing in fights.", Cheats.FreeBuild); y += SubH;
            Cheats.FreeShopBuy = Ui.SwitchRow(new Rect(ix, y, iw, SubH), "Free shopping on the campaign map", "Nothing at the bazaar charges gold.", Cheats.FreeShopBuy); y += SubH;
            Cheats.TravelAnywhere = Ui.SwitchRow(new Rect(ix, y, iw, SubH), "Go to any encounter", "Unlocks the Go buttons in the Map tab.", Cheats.TravelAnywhere); y += SubH + 8;

            Ui.Header(new Rect(left.x, y, left.width, 22), "Costs"); y += 26;
            bool fe = Ui.SwitchRow(new Rect(left.x, y, left.width, RowH), "Everything Free", "Shop, lattice, etching, workshop: nothing is charged. Real gold kept safe.", Cheats.FreeEverything, Hotkey("FreeEverything"));
            if (fe != Cheats.FreeEverything) { Cheats.FreeEverything = fe; Toast("Everything Free " + (fe ? "ON" : "OFF")); }
            y += RowH + 2;
            bool fp = Ui.SwitchRow(new Rect(left.x, y, left.width, RowH), "Free Play", "Cards and buildings cost nothing in fights. Spent supply comes back.", Cheats.FreePlay, Hotkey("FreePlay"));
            if (fp != Cheats.FreePlay) { Cheats.FreePlay = fp; Toast("Free Play " + (fp ? "ON" : "OFF")); }
            y += RowH + 8;

            Ui.Header(new Rect(left.x, y, left.width, 22), "Single player"); y += 26;
            bool coop = Ui.SwitchRow(new Rect(left.x, y, left.width, RowH), "Co-Op race synergies", "Different races' buildings form partner accords. Turns on Mixed Blood.", Cheats.CoopSynergies, Hotkey("Coop"));
            if (coop != Cheats.CoopSynergies) Cheats.SetCoop(coop);
            y += RowH + 2;
            bool cui = Ui.SwitchRow(new Rect(ix, y, iw, SubH), "Show them in the game's menus (experimental)", "Partner accord marks like real co-op. Turn off if menus misbehave.", Cheats.CoopUi, null, Cheats.CoopSynergies);
            if (cui != Cheats.CoopUi) { Cheats.CoopUi = cui; Toast("Co-Op synergy display " + (cui ? "ON" : "OFF")); }
            y += SubH + 4;
            bool cx = Ui.SwitchRow(new Rect(left.x, y, left.width, RowH), "Show all in Codex", "See every card, relic, building and unit. View only: unlocks nothing.", Modes.ShowAllCodex);
            if (cx != Modes.ShowAllCodex) Toast(Modes.SetShowAllCodex(cx));

            // ---- right column: run values
            y = right.y;
            bool run = Game.InRun;
            string gtxt = !run ? "Start a run first" : Game.WalletOn ? $"Real gold: {Game.RealGold}  (Everything Free wallet on)" : $"You have {Game.RealGold} gold";
            y = ValueControl(right, y, 101, "Gold", gtxt, Game.RealGold, 0, 10000, new double[] { 0, 2500, 5000, 7500, 10000 }, false, StepsGold,
                v => Game.SetGold((int)Math.Clamp(Math.Round(v), 0, int.MaxValue)), run, null, Game.ResetGold, Game.HasOrig(Game.GoldKey));

            string stxt = !run ? "Start a run first" : $"Fights start with {Game.StartSupplyTotal:0} supply  (bonus {Game.StartBonus:0})";
            y = ValueControl(right, y, 102, "Starting supply (every fight)", stxt, Game.StartBonus, 0, 1000, new double[] { 0, 250, 500, 750, 1000 }, false, StepsSupply,
                v => Game.SetStartBonus(v), run, "The bonus added at the start of every fight. Saved with the run.", Game.ResetStartBonus, Game.HasOrig(Game.StartKey));

            int bad = Patches.Status.Count(st => st.Ok == 0);
            if (bad > 0)
            {
                Ui.Label(new Rect(right.x, y, right.width - 110, 22), $"{bad} feature hook(s) failed", Ui.Red);
                if (Ui.Button(new Rect(right.xMax - 104, y, 104, 24), "Details")) _tab = TabTools;
            }
            else Ui.Label(new Rect(right.x, y, right.width, 22), "All feature hooks installed", Ui.Green);
            y += 30;
            if (Game.CanUndoEvent && Ui.Button(new Rect(right.x, y, right.width, 28), $"UNDO {Game.UndoTitle} (back to when you arrived)", true, Ui.Yellow)) Changed(Game.UndoEvent());
        }

        // ---------------------------------------------------------------- tab: fight

        void DrawFight(Rect body)
        {
            var left = Col(body, 0f, 0.52f);
            var right = Col(body, 0.52f, 0.48f);
            bool fight = Game.InFight;
            float y = left.y;

            string where = fight ? "this fight (live)" : Game.InRun ? "stacks added when the next fight starts" : "start a run first";
            y = ValueControl(left, y, 111, "Escalation", $"{Game.Escalation} stacks  -  {where}", Game.Escalation, 0, 100,
                new double[] { 0, 10, 25, 50, 75, 100 }, false, Steps1510, v => Game.SetEscalation((long)Math.Round(v)), Game.InRun,
                $"Keys: {Hotkey("EscUp")} / {Hotkey("EscDown")} (Shift = 5, Alt = 10)", Game.ResetEscalation, Game.InRun && Game.HasOrig(Game.EscKey));

            y = ValueControl(left, y, 112, Game.SupplyName + " (this fight only)",
                fight ? $"{Game.Supply:0} / {Game.SupplyCap:0}" : "Only during a fight. For every fight use Starting supply (Cheats tab).",
                Game.Supply, 0, 2000, new double[] { 0, 500, 1000, 1500, 2000 }, false, StepsSupply, v => Game.SetSupply(v), fight,
                null, Game.ResetSupply, fight && Game.HasOrig(Game.SupplyKey));

            y = ValueControl(left, y, 113, "Card belt & draw speed", $"{Num(Cheats.BeltSpeed)}x  (1 = normal; new cards arrive faster too)", Cheats.BeltSpeed, 0.1, 100,
                new double[] { 0.25, 1, 5, 25, 100 }, true, StepsBelt, v => Game.SetBeltSpeed(v), true,
                null, Game.ResetBelt, Game.BeltChanged);

            // ---- right column: actions
            y = right.y;
            Ui.Header(new Rect(right.x, y, right.width, 22), "Fight actions"); y += 28;
            if (Ui.Button(new Rect(right.x, y, right.width, 34), "INSTANT WIN", fight, Ui.Green)) Changed(Game.InstantWin());
            y += 40;
            if (Ui.Button(new Rect(right.x, y, right.width, 28), "Send the game's reinforcement wave", fight, Ui.Yellow)) Changed(Game.SpawnEnemyWave());
            y += 34;
            float half = right.width / 2f;
            if (Ui.Button(new Rect(right.x, y, half - 4, 28), $"ELITE WAVE ({Cheats.EliteCount}/lane)", fight, Ui.Red)) Changed(Game.SpawnEliteWave(Cheats.EliteCount, -1));
            Ui.Label(new Rect(right.x + half + 4, y, 70, 28), "per lane", Ui.Dim);
            if (Ui.Button(new Rect(right.xMax - 104, y, 30, 28), "-")) Cheats.EliteCount = Math.Max(1, Cheats.EliteCount - 1);
            if (Ui.NumberField(Ui.NumberIdBase + 115, new Rect(right.xMax - 70, y, 36, 28), Cheats.EliteCount.ToString(), out var ec))
                Cheats.EliteCount = (int)Math.Clamp(Math.Round(ec), 1, 50);
            if (Ui.Button(new Rect(right.xMax - 30, y, 30, 28), "+")) Cheats.EliteCount = Math.Min(50, Cheats.EliteCount + 1);
            y += 32;
            Ui.Label(new Rect(right.x, y, right.width, 20), "Elites from the faction you're fighting, at the enemy door.", Ui.Faint);
            y += 28;

            Ui.Header(new Rect(right.x, y, right.width, 22), "Nuke (units only, never buildings)"); y += 26;
            _nukeEnemies = Ui.Check(new Rect(right.x, y, 140, 24), "Enemy units", _nukeEnemies);
            _nukePlayers = Ui.Check(new Rect(right.x + 145, y, 140, 24), "Your units", _nukePlayers);
            y += 26;
            Cheats.NukeSparesYards = Ui.Check(new Rect(right.x, y, right.width, 24), "Spare units inside the yards (only the lanes get cleared)", Cheats.NukeSparesYards);
            y += 28;
            float bw = right.width / 3f;
            if (Ui.Button(new Rect(right.x, y, bw - 4, 30), "Lane A (top)", fight, Ui.Red)) Changed(Game.Nuke(0, _nukeEnemies, _nukePlayers));
            if (Ui.Button(new Rect(right.x + bw, y, bw - 4, 30), "Lane B (bottom)", fight, Ui.Red)) Changed(Game.Nuke(1, _nukeEnemies, _nukePlayers));
            if (Ui.Button(new Rect(right.x + bw * 2, y, bw - 4, 30), "Both lanes", fight, Ui.Red)) Changed(Game.Nuke(-1, _nukeEnemies, _nukePlayers));
            y += 40;

            Ui.Header(new Rect(right.x, y, right.width, 22), "Autoplay"); y += 26;
            bool ap = Ui.SwitchRow(new Rect(right.x, y, right.width, 42), "Play cards automatically",
                "Only cards with no target or a lane target. Obeys Free Play.", Cheats.Autoplay, Hotkey("Autoplay"));
            if (ap != Cheats.Autoplay) { Cheats.Autoplay = ap; Toast("Autoplay " + (ap ? "ON" : "OFF")); }
            y += 46;
            Ui.Label(new Rect(right.x, y, 90, 24), "Lane cards:", Ui.Dim);
            string[] modes = { "Random", "Toward you", "Toward enemy" };
            float mw = (right.width - 90) / 3f;
            for (int i = 0; i < 3; i++)
                if (Ui.Tab(new Rect(right.x + 90 + i * mw, y, mw - 3, 24), modes[i], Cheats.AutoplayLaneMode == i) && Cheats.AutoplayLaneMode != i)
                {
                    Cheats.AutoplayLaneMode = i; Cheats.SaveLaneMode();
                    Toast("Autoplay lane: " + Game.LaneModes[i]);
                }
            y += 28;
            string apInfo = !Cheats.Autoplay ? "\"Toward you\" = the lane where the enemy has pushed closest to your base."
                          : string.IsNullOrEmpty(Game.AutoplayLast) ? "Waiting for playable cards..." : "Last: " + Game.AutoplayLast;
            Ui.Label(new Rect(right.x, y, right.width, 20), apInfo, Ui.Faint);

            if (!fight) Ui.Label(new Rect(right.x, right.yMax - 22, right.width, 20), "Fight actions unlock while you're in a fight.", Ui.Yellow);
        }

        // ---------------------------------------------------------------- other races toggle (cards / relics / buildings)

        void OtherRacesCheck(Rect r)
        {
            bool v = Ui.Check(r, "Enable other races", Cheats.OtherRaces);
            if (v != Cheats.OtherRaces) { Changed(Game.SetOtherRaces(v)); Ui.ResetScroll(11); Ui.ResetScroll(21); Ui.ResetScroll(33); }
        }

        static List<MenuEntry> RaceFilter(List<MenuEntry> src) => Cheats.OtherRaces ? src : src.Where(x => Game.ShowRace(x.Race)).ToList();

        // ---------------------------------------------------------------- tab: modes

        static readonly double[] Steps135 = { -5, -3, -1, 1, 3, 5 };
        static readonly double[] StepsMult = { -1, -0.5, 0.5, 1 };
        static readonly double[] StepsEvery = { -10, -5, -1, 1, 5, 10 };

        void DrawModes(Rect body)
        {
            var left = Col(body, 0f, 0.55f);
            var right = Col(body, 0.55f, 0.45f);
            float y = left.y;
            var ids = Modes.AllIds();

            bool condLock = Trials.LockLevel >= 13;
            Ui.Header(new Rect(left.x, y, left.width, 22), condLock ? "Battlefield conditions - LOCKED by Trial 13" : "Battlefield conditions on every fight"); y += 26;
            if (condLock)
            {
                Ui.Label(new Rect(left.x, y, left.width, 22), "Trial 13 - Insanity sets the conditions for this run:", Ui.Yellow); y += 24;
                Ui.Label(new Rect(left.x, y, left.width, 22), "Elites: 2-3 conditions in act 1, 2-4 in act 2, 2-5 in act 3.", Ui.Dim); y += 22;
                Ui.Label(new Rect(left.x, y, left.width, 22), "Normal fights and bosses: 1 condition (2 in act 3).", Ui.Dim); y += 22;
                Ui.Label(new Rect(left.x, y, left.width, 22), "Unlocks when you start a run below Trial 13.", Ui.Faint); y += 30;
                Ui.Locked = true;
            }
            string[] names = { "Off", "Random", "My list" };
            float mw = left.width / 3f;
            for (int i = 0; i < 3; i++)
                if (Ui.Tab(new Rect(left.x + i * mw, y, mw - 3, 26), names[i], Modes.CondMode == i) && Modes.CondMode != i)
                { Modes.CondMode = i; Modes.Changed(); Toast(i == 0 ? "Fight conditions: normal (the game decides)" : i == 1 ? "Every fight gets random conditions" : "Every fight gets your list of conditions"); }
            y += 32;
            bool d = Ui.Check(new Rect(left.x, y, left.width, 22), "Allow the same condition more than once (its numbers stack)", Modes.AllowDupes);
            if (d != Modes.AllowDupes) { Modes.AllowDupes = d; Modes.Changed(); }
            y += 24;
            bool b = Ui.Check(new Rect(left.x, y, left.width, 22), "Boss fights too (experimental - crashed once, send me the log if it does)", Modes.IncludeBoss);
            if (b != Modes.IncludeBoss) { Modes.IncludeBoss = b; Modes.Changed(); }
            y += 28;

            if (Modes.CondMode == 0)
            {
                Ui.Label(new Rect(left.x, y, left.width, 22), "Off: fights get conditions the normal way (and from the Map tab).", Ui.Dim); y += 22;
                Ui.Label(new Rect(left.x, y, left.width, 22), "Random: every Skirmish / Elite fight rolls a number of conditions in your range.", Ui.Faint); y += 22;
                Ui.Label(new Rect(left.x, y, left.width, 22), "My list: every fight gets exactly the conditions you pick.", Ui.Faint); y += 22;
            }
            else if (Modes.CondMode == 1)
            {
                int cap = Math.Min(Modes.MaxConditions, Modes.AllowDupes ? int.MaxValue : Math.Max(1, ids.Count));
                y = ValueControl(left, y, 601, "Fewest conditions per fight", $"{Modes.RandMin}", Modes.RandMin, 0, 10, new double[] { 0, 2, 4, 6, 8, 10 }, false, Steps135, v =>
                {
                    Modes.RandMin = (int)Math.Clamp(Math.Round(v), 0, cap);
                    if (Modes.RandMax < Modes.RandMin) Modes.RandMax = Modes.RandMin;
                    Modes.Changed();
                    return $"Fights get {Modes.RandMin} to {Modes.RandMax} conditions.";
                });
                y = ValueControl(left, y, 602, "Most conditions per fight", $"{Modes.RandMax}", Modes.RandMax, 0, 10, new double[] { 0, 2, 4, 6, 8, 10 }, false, Steps135, v =>
                {
                    Modes.RandMax = (int)Math.Clamp(Math.Round(v), 0, cap);
                    if (Modes.RandMin > Modes.RandMax) Modes.RandMin = Modes.RandMax;
                    Modes.Changed();
                    return $"Fights get {Modes.RandMin} to {Modes.RandMax} conditions.";
                }, true, $"Capped at {Modes.MaxConditions} for now: 7 or more crashed the game (send me the crash log).");
            }
            else
            {
                float lh = (left.yMax - y - 60) / 2f;
                Ui.Label(new Rect(left.x, y, left.width, 22), $"Your list ({Modes.Picked.Count}, the first {Modes.MaxConditions} are used)", Ui.White); y += 24;
                var picked = Modes.Picked;
                int remove = -1;
                Ui.List(603, new Rect(left.x, y, left.width, lh), picked.Count, 32, (i, r) =>
                {
                    Ui.Label(new Rect(r.x + 6, r.y, r.width - 50, r.height), $"{i + 1}. {Modes.NameOf(picked[i])}");
                    if (Ui.Button(new Rect(r.xMax - 36, r.y + 4, 32, 24), "X", true, Ui.Red)) remove = i;
                }, "Empty: add conditions below.");
                if (remove >= 0 && remove < picked.Count) { picked.RemoveAt(remove); Modes.Changed(); }
                y += lh + 6;
                Ui.Label(new Rect(left.x, y, left.width, 22), "All conditions", Ui.White); y += 24;
                Ui.List(604, new Rect(left.x, y, left.width, left.yMax - y - 26), ids.Count, 40, (i, r) =>
                {
                    string id = ids[i];
                    string desc = "";
                    desc = Modes.DescOf(id, true);
                    bool has = picked.Contains(id);
                    Ui.RowText(new Rect(r.x, r.y, r.width - 70, r.height), Modes.NameOf(id), desc);
                    if (Ui.Button(new Rect(r.xMax - 64, r.y + 7, 60, 26), "Add", Modes.AllowDupes || !has, Ui.Green)) { picked.Add(id); Modes.Changed(); }
                }, "The game's condition list isn't loaded yet (start a run).");
            }
            Ui.Locked = false;
            Ui.Label(new Rect(left.x, left.yMax - 22, left.width, 20), "This / last fight: " + Modes.Describe(Modes.Current), Ui.Accent);

            // ---- random cost
            y = right.y;
            bool costLock = Trials.LockLevel >= 12;
            Ui.Header(new Rect(right.x, y, right.width, 22), costLock ? "Random cost mode - LOCKED by Trial 12" : "Random cost mode"); y += 26;
            Ui.Locked = costLock;
            bool rc = Ui.SwitchRow(new Rect(right.x, y, right.width, 42), "Random cost mode", "Cards, buildings and walls cost a random multiple.", Modes.RandomCost);
            if (rc != Modes.RandomCost) { Modes.RandomCost = rc; Modes.Changed(); Toast("Random cost mode " + (rc ? "ON" : "OFF")); }
            y += 48;
            y = ValueControl(right, y, 611, "Lowest multiplier", $"x{Modes.CostMin:0.00}", Modes.CostMin, 0, 5, new double[] { 0, 0.5, 1, 2, 3, 5 }, false, StepsMult, v =>
            {
                Modes.CostMin = Math.Max(0, Math.Round(v, 2));
                if (Modes.CostMax < Modes.CostMin) Modes.CostMax = Modes.CostMin;
                Modes.Changed();
                return $"Costs range x{Modes.CostMin:0.00} to x{Modes.CostMax:0.00}.";
            });
            y = ValueControl(right, y, 612, "Highest multiplier", $"x{Modes.CostMax:0.00}", Modes.CostMax, 0, 5, new double[] { 0, 0.5, 1, 2, 3, 5 }, false, StepsMult, v =>
            {
                Modes.CostMax = Math.Max(0, Math.Round(v, 2));
                if (Modes.CostMin > Modes.CostMax) Modes.CostMin = Modes.CostMax;
                Modes.Changed();
                return $"Costs range x{Modes.CostMin:0.00} to x{Modes.CostMax:0.00}.";
            });
            y = ValueControl(right, y, 613, "New multiplier every ... plays", $"{Modes.CostEvery} play{(Modes.CostEvery == 1 ? "" : "s")} (a card, building or wall)", Modes.CostEvery, 1, 50,
                new double[] { 1, 10, 20, 30, 40, 50 }, false, StepsEvery, v =>
                {
                    Modes.CostEvery = (int)Math.Max(1, Math.Round(v));
                    Modes.PlaysLeft = Math.Min(Modes.PlaysLeft, Modes.CostEvery);
                    Modes.Changed();
                    return $"New multiplier every {Modes.CostEvery} plays.";
                });
            Ui.Locked = false;
            bool smb = Ui.Check(new Rect(right.x, y, right.width, 22), "Show the multiplier in fights (above the FIELD box)", Modes.ShowMultBox);
            if (smb != Modes.ShowMultBox) Modes.SetShowMultBox(smb);
            y += 26;
            Ui.Label(new Rect(right.x, y, right.width - 90, 24), $"Now x{Modes.Mult:0.00}  -  changes in {Modes.PlaysLeft} play{(Modes.PlaysLeft == 1 ? "" : "s")}", Modes.RandomCost ? Ui.Yellow : Ui.Faint);
            if (Ui.Button(new Rect(right.xMax - 84, y, 84, 24), "Reroll", !costLock)) { Modes.Reroll(true); }
            y += 28;
            if (costLock) { Ui.Label(new Rect(right.x, y, right.width, 20), "Set by Trial 12. Unlocks when you start a run below Trial 12.", Ui.Yellow); y += 20; }
            Ui.Label(new Rect(right.x, y, right.width, 20), "Cards and buildings show the new price and the game charges it.", Ui.Faint); y += 18;
            Ui.Label(new Rect(right.x, y, right.width, 20), "Free Play / Free Build still make things free.", Ui.Faint);
        }

        // ---------------------------------------------------------------- Time Rush

        /// <summary>Green at 100%, pure yellow at 66%, pure red at 33% and below.</summary>
        static Color TimerColor(double f)
        {
            var green = new Color(0.30f, 0.95f, 0.35f, 1f);
            var yellow = new Color(1f, 0.92f, 0.20f, 1f);
            var red = new Color(1f, 0.22f, 0.20f, 1f);
            if (f >= 1) return green;
            if (f >= 0.66) return Color.Lerp(yellow, green, (float)((f - 0.66) / 0.34));
            if (f >= 0.33) return Color.Lerp(red, yellow, (float)((f - 0.33) / 0.33));
            return red;
        }

        void DrawTimerHud()
        {
            if (!Game.InRun) return;
            if (!TimeRush.On)
            {
                if (!TimeRush.ShowRunClock) return;
                var rc = new Rect((Ui.ScreenW - 200) / 2f, 70, 200, 30);
                Color cc = TimeRush.Counting() ? Ui.Accent : Ui.Dim;
                Ui.Fill(rc, new Color(0.05f, 0.05f, 0.07f, 0.8f));
                Ui.Outline(rc, cc, 1.5f);
                Ui.BoxText(rc, "RUN  " + TimeRush.Fmt(TimeRush.Elapsed), cc);
                return;
            }
            double s = TimeRush.Remaining;
            Color col = TimerColor(TimeRush.Fraction);
            float w = 240, h = 36, grow = 0;
            if (s < 15 && s > 0)   // gentle pulse in the last 15 seconds
            {
                float p = (float)(0.5 + 0.5 * Math.Sin(Time.unscaledTime * Math.PI * 2 * 1.6));
                grow = 6f * p;
                col = Color.Lerp(col, Color.white, 0.35f * p);
            }
            var r = new Rect((Ui.ScreenW - w) / 2f - grow, 70 - grow / 2f, w + grow * 2, h + grow);
            Ui.Fill(r, new Color(0.05f, 0.05f, 0.07f, 0.85f));
            Ui.Outline(r, col, 2f + grow / 3f);
            string label = Trials.TimeAttack ? "TIME ATTACK  " : TimeRush.Hardcore ? "HARDCORE  " : "TIME RUSH  ";
            Ui.BoxText(r, label + TimeRush.Fmt(s), col);
        }

        /// <summary>Current cost multiplier, just above the game's FIELD box (right of the BUILD panel).</summary>
        void DrawMultHud()
        {
            if (!Modes.CostOn || !Modes.ShowMultBox || !Game.InFight) return;
            float sw = Ui.ScreenW, sh = Ui.ScreenH;
            var r = new Rect(sw * 0.200f, sh * 0.660f - 40, sw * 0.154f, 34);
            double m = Modes.Mult;
            Color col = m <= 0.9 ? Ui.Green : m >= 1.1 ? Ui.Red : Ui.Yellow;
            Ui.Fill(r, new Color(0.05f, 0.05f, 0.07f, 0.85f));
            Ui.Outline(r, col, 2f);
            Ui.BoxText(r, $"COST x{m:0.00}   ({Modes.PlaysLeft} left)", col);
        }

        static readonly double[] StepsMinutes = { -600, -300, -60, 60, 300, 600 };
        static readonly double[] StepsBonus = { -60, -30, -10, 10, 30, 60 };

        void DrawTimeRush(Rect body)
        {
            var left = Col(body, 0f, 0.42f);
            var right = Col(body, 0.42f, 0.58f);
            float y = left.y;
            bool timeLock = Trials.LockLevel >= 11;
            Ui.Header(new Rect(left.x, y, left.width, 22), timeLock ? $"Time Rush - LOCKED by Trial {Trials.LockLevel}" : "Time Rush"); y += 26;
            Ui.Locked = timeLock;
            bool on = Ui.SwitchRow(new Rect(left.x, y, left.width, 42), "Time Rush", "A countdown for the run. At 0:00 you lose.", TimeRush.Enabled, Hotkey("TimeRush"));
            if (on != TimeRush.Enabled) Toast(TimeRush.SetEnabled(on));
            y += 46;
            bool hc = Ui.Check(new Rect(left.x, y, left.width, 22), "Hardcore: switching it off mid-run loses the run", TimeRush.Hardcore);
            if (hc != TimeRush.Hardcore) TimeRush.Hardcore = hc;
            y += 24;
            bool pz = Ui.Check(new Rect(left.x, y, left.width, 22), "Pause the timer while the game is paused", TimeRush.PauseWhenPaused);
            if (pz != TimeRush.PauseWhenPaused) TimeRush.PauseWhenPaused = pz;
            y += 26;
            Ui.Label(new Rect(left.x, y, 100, 24), "Timer runs:", Ui.Dim);
            float tw = (left.width - 100) / 2f;
            if (Ui.Tab(new Rect(left.x + 100, y, tw - 3, 24), "Map + fights", !TimeRush.OnlyInFights)) TimeRush.OnlyInFights = false;
            if (Ui.Tab(new Rect(left.x + 100 + tw, y, tw - 3, 24), "Only in fights", TimeRush.OnlyInFights)) TimeRush.OnlyInFights = true;
            y += 30;

            y = ValueControl(left, y, 701, "Time left (this run)", Game.InRun ? TimeRush.Fmt(TimeRush.Remaining) + "  (seconds in the box)" : "Start a run first",
                TimeRush.Remaining, 0, 3600, new double[] { 0, 900, 1800, 2700, 3600 }, false, StepsMinutes, v => TimeRush.SetRemaining(v), Game.InRun,
                null, TimeRush.ResetTimeLeft, Game.InRun && Math.Abs(TimeRush.Remaining - TimeRush.StartSeconds) > 0.5);
            y = ValueControl(left, y, 702, "Starting time (new runs)", TimeRush.Fmt(TimeRush.StartSeconds), TimeRush.StartSeconds, 60, 3600,
                new double[] { 60, 900, 1800, 2700, 3600 }, false, StepsMinutes, v => { TimeRush.StartSeconds = Math.Max(1, Math.Round(v)); return "New runs start with " + TimeRush.Fmt(TimeRush.StartSeconds); },
                true, "Every new run starts with this (the timer resets automatically).",
                () => { TimeRush.StartSeconds = TimeRush.DefaultStart; return "Starting time back to " + TimeRush.Fmt(TimeRush.DefaultStart) + "."; },
                Math.Abs(TimeRush.StartSeconds - TimeRush.DefaultStart) > 0.5);
            float hw = (left.width - 6) / 2f;
            if (Ui.Button(new Rect(left.x, y, hw, 26), "Reset Time Rush settings", true, Ui.Yellow)) Toast(TimeRush.ResetOptions());
            Ui.Locked = false;
            if (Ui.Button(new Rect(left.x + hw + 6, y, hw, 26), "Clear fastest record", TimeRush.Fastest > 0, Ui.Red)) Toast(TimeRush.ClearFastest());
            y += 34;

            Ui.Header(new Rect(left.x, y, left.width, 22), "Records"); y += 26;
            bool sc = Ui.Check(new Rect(left.x, y, left.width, 22), "Show a run clock at the top when Time Rush is off", TimeRush.ShowRunClock);
            if (sc != TimeRush.ShowRunClock) TimeRush.SetShowRunClock(sc);
            y += 24;
            Ui.Label(new Rect(left.x, y, left.width, 22), TimeRush.Fastest > 0 ? $"Fastest cleared run: {TimeRush.Fmt(TimeRush.Fastest)}" : "Fastest cleared run: none yet", Ui.Yellow); y += 20;
            if (TimeRush.Fastest > 0) { Ui.Label(new Rect(left.x, y, left.width, 20), "  " + TimeRush.FastestInfo, Ui.Faint); y += 20; }
            if (Game.InRun)
            {
                Ui.Label(new Rect(left.x, y, left.width, 22), $"This run: {TimeRush.Fmt(TimeRush.Elapsed)}   (act {TimeRush.Fmt(TimeRush.ActSeconds)}, floor {TimeRush.Fmt(TimeRush.FloorSeconds)})" + (TimeRush.Counting() ? "" : "  - paused here"), Ui.Dim); y += 20;
                Ui.Label(new Rect(left.x, y, left.width, 20), TimeRush.RecordEligible ? "This run can set a record (Time Rush on the whole time)." : $"This run can't set a record: over {TimeRush.RecordGrace:0}s passed with Time Rush off.", TimeRush.RecordEligible ? Ui.Green : Ui.Faint); y += 22;
            }
            if (!string.IsNullOrEmpty(TimeRush.LastNote) && left.yMax - y > 30)
                Ui.TextBox(709, new Rect(left.x, y + 4, left.width, left.yMax - y - 4), new List<Ui.TextItem> { new Ui.TextItem("Last: " + TimeRush.LastNote, Ui.Faint) });

            Ui.Locked = timeLock;
            // ---- rules: any number of them, each its own block; everything that's on stacks
            var rules = TimeRush.Rules;
            Ui.Header(new Rect(right.x, right.y, right.width - 130, 22), $"Rules ({rules.Count}) - scroll for more");
            if (Ui.Button(new Rect(right.xMax - 124, right.y - 2, 124, 24), "+ Add rule", true, Ui.Green))
            { rules.Add(new TimeRush.Rule { Type = TimeRush.Kind.Elite, Seconds = 60 }); Ui.ResetScroll(710); }
            int remove = -1;
            Ui.List(710, new Rect(right.x, right.y + 28, right.width, right.height - 28), rules.Count, 190, (i, r) =>
            {
                var rule = rules[i];
                var inner = new Rect(r.x + 8, r.y, r.width - 16, r.height);
                float yy = r.y + 6;
                if (Ui.IsRepaint) Ui.Outline(new Rect(r.x + 2, r.y + 2, r.width - 4, r.height - 6), rule.On ? new Color(0.45f, 0.75f, 1f, 0.6f) : new Color(0.4f, 0.4f, 0.45f, 0.5f), 1f);
                bool ro = Ui.Check(new Rect(inner.x, yy, 60, 24), "On", rule.On);
                if (ro != rule.On) rule.On = ro;
                if (Ui.Button(new Rect(inner.x + 64, yy, 28, 24), "<")) rule.Type = (TimeRush.Kind)(((int)rule.Type + TimeRush.KindNames.Length - 1) % TimeRush.KindNames.Length);
                Ui.BoxText(new Rect(inner.x + 94, yy, inner.width - 94 - 66, 24), rule.Title, rule.On ? Ui.White : Ui.Dim);
                if (Ui.Button(new Rect(inner.xMax - 64, yy, 28, 24), ">")) rule.Type = (TimeRush.Kind)(((int)rule.Type + 1) % TimeRush.KindNames.Length);
                if (Ui.Button(new Rect(inner.xMax - 32, yy, 32, 24), "X", true, Ui.Red)) remove = i;
                yy += 28;
                string val = rule.IsReset ? "Set the timer to " + TimeRush.Fmt(rule.Seconds)
                    : (rule.Seconds >= 0 ? "+" : "-") + TimeRush.Fmt(Math.Abs(rule.Seconds)) + (rule.Type == TimeRush.Kind.PerCondition ? " per Battlefield Condition" : "");
                yy = ValueControl(inner, yy - 24, 720 + i * 4, "", val, rule.Seconds,
                    rule.IsReset ? 0 : -600, rule.IsReset ? 3600 : 600, rule.IsReset ? new double[] { 0, 900, 1800, 2700, 3600 } : new double[] { -600, -300, 0, 300, 600 }, false,
                    rule.IsReset ? StepsMinutes : StepsBonus, v => { rule.Seconds = rule.IsReset ? Math.Max(0, Math.Round(v)) : Math.Round(v); return rule.Title + ": " + val; }, rule.On) - 12;
                bool en = rule.On && rule.Under;
                bool un = Ui.Check(new Rect(inner.x, yy, 150, 24), "...only if under", rule.Under, rule.On);
                if (un != rule.Under) rule.Under = un;
                float bx = inner.x + 152;
                if (Ui.Button(new Rect(bx, yy, 36, 24), "-1m", en, Ui.Red)) rule.UnderSeconds = Math.Max(10, rule.UnderSeconds - 60);
                if (Ui.Button(new Rect(bx + 38, yy, 34, 24), "-10", en, Ui.Red)) rule.UnderSeconds = Math.Max(10, rule.UnderSeconds - 10);
                if (Ui.NumberField(Ui.NumberIdBase + 723 + i * 4, new Rect(bx + 74, yy, 56, 24), Num(rule.UnderSeconds), out var us, en)) rule.UnderSeconds = Math.Max(1, Math.Round(us));
                if (Ui.Button(new Rect(bx + 132, yy, 34, 24), "+10", en, Ui.Green)) rule.UnderSeconds += 10;
                if (Ui.Button(new Rect(bx + 168, yy, 36, 24), "+1m", en, Ui.Green)) rule.UnderSeconds += 60;
                string what = rule.Type == TimeRush.Kind.ResetAct ? "for the act" : rule.Type == TimeRush.Kind.ResetFloor ? "for the floor" : "for the fight";
                Ui.Label(new Rect(bx + 208, yy, inner.xMax - bx - 208, 24), $"s ({TimeRush.Fmt(rule.UnderSeconds)}) {what}", en ? Ui.Dim : Ui.Faint);
                yy += 26;
                if (rule.IsReset)
                {
                    bool raise = Ui.Check(new Rect(inner.x, yy, inner.width, 22), "Only raise the timer (never lower it)", rule.OnlyRaise, rule.On);
                    if (raise != rule.OnlyRaise) rule.OnlyRaise = raise;
                }
            }, "No rules. Press \"+ Add rule\".");
            if (remove >= 0 && remove < rules.Count) rules.RemoveAt(remove);
        }

        // ---------------------------------------------------------------- tab: co-op

        void DrawCoop(Rect body)
        {
            float y = body.y;
            var col = new Rect(body.x, body.y, Math.Min(body.width, 700), body.height);
            Ui.Header(new Rect(col.x, y, col.width, 22), "Co-op"); y += 26;
            if (!Coop.InCoop)
            {
                Ui.Label(new Rect(col.x, y, col.width, 22), "Not in a co-op lobby. Host or join a game from Co-op on the main menu.", Ui.Dim); y += 30;
            }
            else
            {
                Ui.Label(new Rect(col.x, y, col.width, 22), Coop.IsHost ? "You are the host: your choices apply to everyone." : "You are a guest: the host's choices apply.", Ui.Accent); y += 24;
                Ui.Label(new Rect(col.x, y, col.width, 22), Coop.EveryoneHasCatMenu ? $"Everyone runs Cat Menu {Coop.Version}: modded trials and modes are on." : Coop.Problem, Coop.EveryoneHasCatMenu ? Ui.Green : Ui.Red); y += 24;
                if (Coop.LobbyModTrial > Trials.VanillaMax) { Ui.Label(new Rect(col.x, y, col.width, 22), $"Modded trial picked: Trial {Trials.Name(Coop.LobbyModTrial)}", Ui.Yellow); y += 24; }
                y += 8;
            }

            Ui.Header(new Rect(col.x, y, col.width, 22), "Random cost in co-op"); y += 26;
            bool canEdit = !Coop.InCoop || Coop.IsHost;
            bool sc = canEdit ? Coop.SharedCost : Coop.LobbySharedCost;
            bool sb = canEdit ? Coop.SharedCountsBoth : Coop.LobbySharedBoth;
            bool nsc = Ui.Check(new Rect(col.x, y, col.width, 22), "Everyone shares one cost multiplier", sc, canEdit);
            if (canEdit && nsc != Coop.SharedCost) Coop.SetSharedCost(nsc);
            y += 22;
            Ui.Label(new Rect(col.x + 24, y, col.width - 24, 20), "Off: every player has their own multiplier, rerolled by their own plays.", Ui.Faint); y += 24;
            bool nsb = Ui.Check(new Rect(col.x + 24, y, col.width - 24, 22), "Every player's card and building plays count toward the reroll", sb, canEdit && nsc);
            if (canEdit && nsb != Coop.SharedCountsBoth) Coop.SetSharedBoth(nsb);
            y += 22;
            Ui.Label(new Rect(col.x + 48, y, col.width - 48, 20), "Off: only the host's plays count.", Ui.Faint); y += 28;
            if (!canEdit) { Ui.Label(new Rect(col.x, y, col.width, 20), "Only the host can change these.", Ui.Faint); y += 22; }
            Ui.Label(new Rect(col.x, y, col.width, 20), "(These take effect once random cost is made co-op safe, in the next co-op step.)", Ui.Faint);
        }

        // ---------------------------------------------------------------- tab: presets

        const int PresetNameBox = 8;

        void DrawPresets(Rect body)
        {
            var left = Col(body, 0f, 0.5f);
            var right = Col(body, 0.5f, 0.5f);
            float y = left.y;
            Ui.Header(new Rect(left.x, y, left.width, 22), "Run settings"); y += 26;
            Ui.Label(new Rect(left.x, y, left.width, 20), "Run settings = everything that changes how the game plays: God Mode parts, Free Build,", Ui.Dim); y += 18;
            Ui.Label(new Rect(left.x, y, left.width, 20), "Everything Free, Free Play, co-op, belt speed, autoplay, event options, battlefield", Ui.Dim); y += 18;
            Ui.Label(new Rect(left.x, y, left.width, 20), "conditions, random cost and Time Rush. Normally they all go back to default.", Ui.Dim); y += 26;

            bool keep = Ui.Check(new Rect(left.x, y, left.width, 22), "Keep run settings after a run", Settings.KeepAfterRun);
            if (keep != Settings.KeepAfterRun) { Settings.SetKeepAfterRun(keep); Toast(keep ? "Run settings now carry over into the next run." : "Run settings reset when a run ends or a new run starts."); }
            y += 22;
            Ui.Label(new Rect(left.x + 24, y, left.width - 24, 20), "Off: they reset when a run ends, or when you start a new run over an old one.", Ui.Faint); y += 26;

            bool launch = Ui.Check(new Rect(left.x, y, left.width, 22), "Keep run settings between game launches", Settings.KeepBetweenLaunches);
            if (launch != Settings.KeepBetweenLaunches) { Settings.SetKeepBetweenLaunches(launch); Toast(launch ? "Run settings are now remembered when you close the game." : "Every game launch now starts with run settings at default."); }
            y += 22;
            Ui.Label(new Rect(left.x + 24, y, left.width - 24, 20), "Off: every time you open the game, they start at default.", Ui.Faint); y += 28;

            if (Ui.Button(new Rect(left.x, y, left.width, 28), "Reset all run settings to default now", true, Ui.Yellow))
            {
                bool hc = TimeRush.Enabled && TimeRush.Hardcore && Game.InRun;
                Settings.ApplyDefaults();
                if (hc) { TimeRush.Enabled = true; Toast("All run settings reset (Hardcore Time Rush stays on for this run)."); }
                else Toast("All run settings reset to default.");
            }
            y += 40;

            Ui.Header(new Rect(left.x, y, left.width, 22), "Presets: save current run settings"); y += 26;
            string name = Ui.SearchBox(PresetNameBox, new Rect(left.x, y, left.width - 90, 26), "Preset name...");
            if (Ui.Button(new Rect(left.xMax - 84, y, 84, 26), "Save", name.Trim().Length > 0, Ui.Green)) { Toast(Settings.SavePreset(name)); Ui.SetText(PresetNameBox, ""); }
            y += 34;
            Ui.TextBox(811, new Rect(left.x, y, left.width, left.yMax - y), new List<Ui.TextItem>
            {
                new Ui.TextItem("Right now: " + Settings.Summary(Settings.Serialize()), Ui.Accent),
                new Ui.TextItem("", Ui.Faint),
                new Ui.TextItem("A preset stores every run setting: God Mode parts, Everything Free, Free Play, co-op, belt speed, autoplay, event options, battlefield condition mode and list, random cost, and all Time Rush settings and rules.", Ui.Faint),
            });

            Ui.Header(new Rect(right.x, right.y, right.width, 22), $"Presets ({Settings.Presets.Count})");
            var names = Settings.Presets.Keys.ToList();
            Ui.List(812, new Rect(right.x, right.y + 28, right.width, right.height - 28), names.Count, 52, (i, r) =>
            {
                string n = names[i];
                Ui.RowText(new Rect(r.x, r.y, r.width - 170, r.height), n, Settings.Summary(Settings.Presets[n]));
                if (Ui.Button(new Rect(r.xMax - 166, r.y + 12, 60, 26), "Load", true, Ui.Green)) Toast(Settings.LoadPreset(n));
                if (Ui.Button(new Rect(r.xMax - 102, r.y + 12, 64, 26), "Update", true, Ui.Accent)) Toast(Settings.SavePreset(n));
                if (Ui.Button(new Rect(r.xMax - 34, r.y + 12, 30, 26), "X", true, Ui.Red)) Toast(Settings.DeletePreset(n));
            }, "No presets yet. Set things up, type a name on the left and press Save.");
        }

        // ---------------------------------------------------------------- tab: cards

        void DrawCards(Rect body)
        {
            if (!NeedRun(body)) return;
            var left = Col(body, 0f, 0.5f);
            var right = Col(body, 0.5f, 0.5f);

            Ui.Header(new Rect(left.x, left.y, left.width - 90, 22), $"Your deck ({_deck.Count} cards)");
            if (Ui.Button(new Rect(left.xMax - 84, left.y - 2, 84, 24), "Refresh")) _dirty = true;
            var deck = _deck;
            Ui.List(10, new Rect(left.x, left.y + 30, left.width, left.height - 30), deck.Count, 44, (i, r) =>
            {
                var c = deck[i];
                Ui.RowText(new Rect(r.x, r.y, r.width - 170, r.height), c.Name + (c.Upgraded ? "  +" : ""), c.Detail, c.Upgraded ? Ui.Green : (Color?)null);
                var b1 = new Rect(r.xMax - 166, r.y + 8, 84, 26);
                if (c.Upgraded) { if (Ui.Button(b1, "Un-upgrade")) Changed(Game.DowngradeCard(c)); }
                else if (Ui.Button(b1, "Upgrade", c.CanUpgrade, Ui.Green)) Changed(Game.UpgradeCard(c));
                if (Ui.Button(new Rect(r.xMax - 78, r.y + 8, 74, 26), "Remove", true, Ui.Red)) Changed(Game.RemoveCard(c));
            }, "Your deck is empty.");

            Ui.Header(new Rect(right.x, right.y, right.width, 22), "Add cards");
            string q = Ui.SearchBox(SearchCards, new Rect(right.x, right.y + 30, right.width, 26), "Search cards by name, type, rarity...");
            _addUpgraded = Ui.Check(new Rect(right.x, right.y + 60, 160, 24), "Add as upgraded", _addUpgraded);
            OtherRacesCheck(new Rect(right.x + 165, right.y + 60, 175, 24));
            var all = RaceFilter(Game.CardCatalogList(false));
            var cat = Filter(all, q);
            Ui.Label(new Rect(right.x + 345, right.y + 60, right.width - 345, 24), $"{cat.Count} shown", Ui.Faint);
            Ui.List(11, new Rect(right.x, right.y + 88, right.width, right.height - 88), cat.Count, 44, (i, r) =>
            {
                var c = cat[i];
                Ui.RowText(new Rect(r.x, r.y, r.width - 90, r.height), c.Name, c.Detail + (c.CanUpgrade ? "  - has upgrade" : ""));
                if (Ui.Button(new Rect(r.xMax - 82, r.y + 8, 78, 26), _addUpgraded && c.CanUpgrade ? "Add +" : "Add", true, Ui.Green))
                    Changed(Game.AddCard(c.Id, _addUpgraded && c.CanUpgrade));
            }, all.Count == 0 ? "Couldn't read the card list. Check the BepInEx log for [Game] lines." : "No cards match your search.");
        }

        // ---------------------------------------------------------------- tab: relics

        void DrawRelics(Rect body)
        {
            if (!NeedRun(body)) return;
            var left = Col(body, 0f, 0.5f);
            var right = Col(body, 0.5f, 0.5f);

            Ui.Header(new Rect(left.x, left.y, left.width - 90, 22), $"Your relics ({_relics.Count})");
            if (Ui.Button(new Rect(left.xMax - 84, left.y - 2, 84, 24), "Refresh")) _dirty = true;
            var owned = _relics;
            Ui.List(20, new Rect(left.x, left.y + 30, left.width, left.height - 30), owned.Count, 44, (i, r) =>
            {
                var x = owned[i];
                Ui.RowText(new Rect(r.x, r.y, r.width - 90, r.height), x.Name, x.Detail);
                if (Ui.Button(new Rect(r.xMax - 82, r.y + 8, 78, 26), "Remove", true, Ui.Red)) Changed(Game.RemoveRelic(x));
            }, "You have no relics yet.");

            Ui.Header(new Rect(right.x, right.y, right.width, 22), "Add relics");
            string q = Ui.SearchBox(SearchRelics, new Rect(right.x, right.y + 30, right.width, 26), "Search relics...");
            OtherRacesCheck(new Rect(right.x, right.y + 60, 180, 24));
            Cheats.RelicPickupEffect = Ui.Check(new Rect(right.x + 185, right.y + 60, right.width - 185, 24), "Also give pickup bonus", Cheats.RelicPickupEffect);
            var all = RaceFilter(Game.RelicCatalogList(Cheats.OtherRaces, false));
            var cat = Filter(all, q);
            Ui.List(21, new Rect(right.x, right.y + 88, right.width, right.height - 88), cat.Count, 44, (i, r) =>
            {
                var x = cat[i];
                Ui.RowText(new Rect(r.x, r.y, r.width - 90, r.height), x.Name, x.Detail);
                if (Ui.Button(new Rect(r.xMax - 82, r.y + 8, 78, 26), "Add", true, Ui.Green)) Changed(Game.AddRelic(x));
            }, all.Count == 0 ? "Couldn't read the relic list. Check the BepInEx log for [Game] lines." : "No relics match your search.");
        }

        // ---------------------------------------------------------------- blueprint & overhaul editor (shared)

        /// <summary>
        /// Overhaul tier + blueprints for one building (or one etch). Every blueprint row has its own buttons:
        /// "Add" / "Add upgraded" for new ones; "Upgrade" / "Un-upgrade" / "Remove" for ones already on it.
        /// </summary>
        void DrawBlueprintEditor(Rect c, int idBase, string title, BuildingDefinition def, int tier, Func<long, string> setTier,
                                 List<MenuEntry> on, List<MenuEntry> all, Func<string, bool, string> add, Func<MenuEntry, string> remove, int searchId)
        {
            float y = c.y;
            Ui.Header(new Rect(c.x, y, c.width, 22), title); y += 26;

            bool hasOverhaul = def != null && Overhauls.Exists(def);
            if (hasOverhaul)
            {
                string otxt = tier == 0 ? "No overhaul. 1 = the game's overhaul, higher = stronger (mod)." : $"Tier {tier}" + (tier > 1 ? $"  (overhaul bonus x{tier})" : "  (the game's overhaul)");
                y = ValueControl(c, y, idBase, "Overhaul tier", otxt, tier, 0, 20, new double[] { 0, 1, 5, 10, 15, 20 }, false, Steps1510,
                    v => setTier((long)Math.Round(v)));
            }
            else
            {
                Ui.Label(new Rect(c.x, y, c.width, 22), "This building has no overhaul.", Ui.Faint);
                y += 28;
            }

            float listH = Math.Max(80, (c.yMax - y - 84) * 0.42f);
            Ui.Label(new Rect(c.x, y, c.width, 22), $"Blueprints on it ({on.Count})", Ui.White); y += 24;
            Ui.List(idBase + 1, new Rect(c.x, y, c.width, listH), on.Count, 40, (i, r) =>
            {
                var b = on[i];
                string baseId = b.Obj as string ?? b.Id;
                Ui.RowText(new Rect(r.x, r.y, r.width - 186, r.height), b.Name, b.Detail, b.Upgraded ? Ui.Green : (Color?)null);
                var b1 = new Rect(r.xMax - 182, r.y + 6, 102, 26);
                if (b.Upgraded) { if (Ui.Button(b1, "Un-upgrade")) Changed(add(baseId, false)); }
                else if (Ui.Button(b1, "Upgrade", b.CanUpgrade, Ui.Green)) Changed(add(baseId, true));
                if (Ui.Button(new Rect(r.xMax - 76, r.y + 6, 72, 26), "Remove", true, Ui.Red)) Changed(remove(b));
            }, "None yet. Add some below.");
            y += listH + 8;

            Ui.Label(new Rect(c.x, y, c.width, 22), $"All blueprints for this building ({all.Count})", Ui.White); y += 24;
            string q = Ui.SearchBox(searchId, new Rect(c.x, y, c.width, 24), "Search blueprints...");
            y += 28;
            var cat = Filter(all, q);
            var onIds = new HashSet<string>(on.Select(b => b.Obj as string ?? b.Id));
            Ui.List(idBase + 2, new Rect(c.x, y, c.width, c.yMax - y), cat.Count, 40, (i, r) =>
            {
                var b = cat[i];
                bool has = onIds.Contains(b.Id);
                Ui.RowText(new Rect(r.x, r.y, r.width - 186, r.height), b.Name, b.Detail, has ? Ui.Faint : (Color?)null);
                if (has) { Ui.Label(new Rect(r.xMax - 180, r.y, 176, r.height), "already on it", Ui.Faint); return; }
                if (Ui.Button(new Rect(r.xMax - 182, r.y + 6, 60, 26), "Add", true, Ui.Green)) Changed(add(b.Id, false));
                if (Ui.Button(new Rect(r.xMax - 118, r.y + 6, 114, 26), "Add upgraded", b.CanUpgrade, Ui.Green)) Changed(add(b.Id, true));
            }, def == null ? "Pick a building first." : "The game has no blueprints for this building.");
        }

        // ---------------------------------------------------------------- tab: buildings

        void SelectBuilding(MenuEntry e)
        {
            _selBuilding = e?.Obj as BuildingDefinition;
            _selBuildingName = e?.Name ?? "";
            _bpAll = _selBuilding != null ? Game.BlueprintCatalog(_selBuilding) : new List<MenuEntry>();
            _bpOn = _selBuilding != null ? Game.BlueprintsApplied(_selBuilding) : new List<MenuEntry>();
            Ui.ResetScroll(301); Ui.ResetScroll(302);
        }

        void DrawBuildings(Rect body)
        {
            if (!NeedRun(body)) return;
            var c1 = Col(body, 0f, 0.27f);
            var c2 = Col(body, 0.27f, 0.46f);
            var c3 = Col(body, 0.73f, 0.27f);

            Ui.Header(new Rect(c1.x, c1.y, c1.width, 22), $"Your buildings ({_buildings.Count})");
            Ui.Label(new Rect(c1.x, c1.y + 24, c1.width, 20), "Click one to edit it", Ui.Faint);
            var owned = _buildings;
            Ui.List(30, new Rect(c1.x, c1.y + 46, c1.width, c1.height - 46), owned.Count, 44, (i, r) =>
            {
                var b = owned[i];
                bool sel = _selBuilding != null && b.Id == SafeId(_selBuilding);
                if (sel) Ui.Fill(r, new Color(0.12f, 0.26f, 0.40f, 1f));
                Ui.RowText(new Rect(r.x, r.y, r.width - 40, r.height), b.Name, b.Detail, sel ? Ui.Accent : (Color?)null);
                if (Ui.Button(new Rect(r.xMax - 34, r.y + 8, 30, 26), "X", true, Ui.Red))
                {
                    if (sel) SelectBuilding(null);
                    Changed(Game.RemoveBuilding(b));
                    return;
                }
                var e = Event.current;
                if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition)) { SelectBuilding(b); e.Use(); }
            }, "No buildings.");

            if (_selBuilding == null)
            {
                Ui.Header(new Rect(c2.x, c2.y, c2.width, 22), "Overhaul & blueprints");
                Ui.Label(new Rect(c2.x, c2.y + 34, c2.width, 22), "Pick one of your buildings on the left.", Ui.Dim);
                Ui.Label(new Rect(c2.x, c2.y + 58, c2.width, 22), "Changes take effect from the next fight.", Ui.Faint);
            }
            else
            {
                var sel = _selBuilding;
                DrawBlueprintEditor(c2, 300, _selBuildingName, sel, Overhauls.Get(sel), t => Overhauls.Set(sel, t),
                    _bpOn, _bpAll, (id, up) => Game.AddBlueprint(sel, id, up), b => Game.RemoveBlueprint(sel, b), SearchBlueprints);
            }

            Ui.Header(new Rect(c3.x, c3.y, c3.width, 22), "Add buildings");
            string q = Ui.SearchBox(SearchBuildings, new Rect(c3.x, c3.y + 30, c3.width, 26), "Search buildings...");
            OtherRacesCheck(new Rect(c3.x, c3.y + 60, c3.width, 24));
            var all = RaceFilter(Game.BuildingCatalogList(false));
            var cat = Filter(all, q);
            Ui.List(33, new Rect(c3.x, c3.y + 90, c3.width, c3.height - 90), cat.Count, 44, (i, r) =>
            {
                var b = cat[i];
                Ui.RowText(new Rect(r.x, r.y, r.width - 70, r.height), b.Name, b.Detail, b.Owned ? Ui.Faint : (Color?)null);
                if (b.Owned) Ui.Label(new Rect(r.xMax - 64, r.y, 60, r.height), "owned", Ui.Faint);
                else if (Ui.Button(new Rect(r.xMax - 62, r.y + 8, 58, 26), "Add", true, Ui.Green)) Changed(Game.AddBuilding(b));
            }, all.Count == 0 ? "Couldn't read the building list (see log)." : "No buildings match.");
        }

        static string SafeId(BuildingDefinition d) { try { return d.CatalogId; } catch { return ""; } }

        // ---------------------------------------------------------------- tab: etches

        void SelectEtch(int i)
        {
            _selEtch = i;
            _etchBpAll = new List<MenuEntry>();
            _etchBpOn = new List<MenuEntry>();
            if (i >= 0 && i < _etches.Count)
            {
                var ei = _etches[i];
                if (ei.Def != null) _etchBpAll = Game.BlueprintCatalog(ei.Def);
                _etchBpOn = Game.EtchBlueprints(ei);
            }
            Ui.ResetScroll(311); Ui.ResetScroll(312);
        }

        void DrawEtches(Rect body)
        {
            if (!NeedRun(body)) return;
            var left = Col(body, 0f, 0.38f);
            var right = Col(body, 0.38f, 0.62f);

            Ui.Header(new Rect(left.x, left.y, left.width, 22), $"Your etches ({_etches.Count})");
            Ui.Label(new Rect(left.x, left.y + 24, left.width, 20), "Pre-built in your yard every fight. Click one to edit.", Ui.Faint);
            _refundEtch = Ui.Check(new Rect(left.x, left.y + 46, left.width, 22), "Refund the gold paid when removing", _refundEtch);
            var etches = _etches;
            Ui.List(40, new Rect(left.x, left.y + 74, left.width, left.height - 74 - 46), etches.Count, 44, (i, r) =>
            {
                var et = etches[i];
                bool sel = i == _selEtch && !_etchPlacing;
                if (sel) Ui.Fill(r, new Color(0.12f, 0.26f, 0.40f, 1f));
                Ui.RowText(new Rect(r.x, r.y, r.width - 84, r.height), et.Name, et.Detail, sel ? Ui.Accent : (Color?)null);
                if (Ui.Button(new Rect(r.xMax - 80, r.y + 8, 76, 26), "Remove", true, Ui.Red))
                {
                    if (sel) SelectEtch(-1);
                    Changed(Game.RemoveEtch(et, _refundEtch));
                    _yard = null;
                    return;
                }
                var e = Event.current;
                if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition)) { _etchPlacing = false; SelectEtch(i); e.Use(); }
            }, "No etches yet.");
            bool onMap = !Game.InFight;
            if (Ui.Button(new Rect(left.x, left.yMax - 38, left.width, 34), _etchPlacing ? "Placing a new etch..." : "+  New etch", onMap && !_etchPlacing, Ui.Green))
            {
                _etchPlacing = true; _yard = Game.Yard(); SelectEtch(-1);
                if (_etchDef == null && _buildings.Count > 0) { _etchDef = _buildings[0].Obj as BuildingDefinition; _etchDefName = _buildings[0].Name; }
            }

            if (_etchPlacing) { DrawEtchPlacer(right); return; }

            if (_selEtch < 0 || _selEtch >= _etches.Count)
            {
                Ui.Header(new Rect(right.x, right.y, right.width, 22), "Etch overhaul & blueprints");
                Ui.Label(new Rect(right.x, right.y + 34, right.width, 22), "Pick an etch on the left, or press \"+ New etch\".", Ui.Dim);
                Ui.Label(new Rect(right.x, right.y + 58, right.width, 22), "Blueprints and overhauls belong to the building: changing them here", Ui.Faint);
                Ui.Label(new Rect(right.x, right.y + 78, right.width, 22), "changes the building itself and every etch of it. Next fight onward.", Ui.Faint);
                return;
            }
            var ei = _etches[_selEtch];
            if (Ui.Button(new Rect(right.x, right.y, right.width, 26), "Copy this etch's blueprints to the building and all its etches", ei.Def != null, Ui.Accent))
                Changed(Game.SyncFromEtch(ei));
            right = new Rect(right.x, right.y + 34, right.width, right.height - 34);
            DrawBlueprintEditor(right, 310, ei.Name + "  (building + all its etches)", ei.Def, Game.EtchOverhaulTier(ei), t => Game.EtchSetOverhaul(ei, t),
                _etchBpOn, _etchBpAll, (id, up) => Game.EtchSetBlueprint(ei, id, true, up),
                b => Game.EtchSetBlueprint(ei, b.Obj as string ?? b.Id, false, false), SearchEtchBp);
        }

        void DrawEtchPlacer(Rect c)
        {
            float y = c.y;
            Ui.Header(new Rect(c.x, y, c.width - 90, 22), "New etch");
            if (Ui.Button(new Rect(c.xMax - 84, y - 2, 84, 24), "Done", true, Ui.Yellow)) { _etchPlacing = false; return; }
            y += 28;

            // building picker
            float pickH = 132;
            var owned = _buildings;
            Ui.List(320, new Rect(c.x, y, c.width, pickH), owned.Count, 32, (i, r) =>
            {
                var b = owned[i];
                var d = b.Obj as BuildingDefinition;
                bool sel = d != null && _etchDef != null && Game.SameBuilding(d, _etchDef);
                if (sel) Ui.Fill(r, new Color(0.12f, 0.26f, 0.40f, 1f));
                var sz = d != null ? Game.SizeOf(d) : new Vector2Int(1, 1);
                Ui.Label(new Rect(r.x + 6, r.y, r.width * 0.6f, r.height), b.Name, sel ? Ui.Accent : Ui.White);
                Ui.Label(new Rect(r.x + r.width * 0.6f, r.y, r.width * 0.4f - 6, r.height), $"{sz.x}x{sz.y} tiles   {Game.EtchPrice(d)}g", Ui.Faint);
                var e = Event.current;
                if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition)) { _etchDef = d; _etchDefName = b.Name; e.Use(); }
            }, "You own no buildings. Add some in the Buildings tab.");
            y += pickH + 6;

            if (_etchDef == null) { Ui.Label(new Rect(c.x, y, c.width, 22), "Pick a building above.", Ui.Dim); return; }
            int price = Game.EtchPrice(_etchDef);
            bool free = Cheats.GoldFree;
            Ui.Label(new Rect(c.x, y, c.width, 22), $"{_etchDefName}:  " + (free ? $"FREE (normally {price} gold)" : $"{price} gold  (you have {Game.RealGold})")
                + "   - click a tile for its corner", free || Game.RealGold >= price ? Ui.Green : Ui.Red);
            y += 24;

            if (_yard == null) _yard = Game.Yard();
            var yard = _yard;
            if (yard.Kind == null) { Ui.Label(new Rect(c.x, y, c.width, 22), yard.Error ?? "No yard.", Ui.Red); return; }

            float legendH = 22;
            float cs = Math.Min(30f, Math.Min(c.width / yard.W, (c.yMax - y - legendH - 4) / yard.H));
            cs = Math.Max(6f, cs);
            float gx = c.x + (c.width - cs * yard.W) / 2f, gy = y;
            var sz2 = Game.SizeOf(_etchDef);
            var ev = Event.current;
            int hx = -1, hy = -1;
            var gridRect = new Rect(gx, gy, cs * yard.W, cs * yard.H);
            if (gridRect.Contains(ev.mousePosition))
            {
                hx = (int)((ev.mousePosition.x - gx) / cs);
                hy = yard.H - 1 - (int)((ev.mousePosition.y - gy) / cs);   // row 0 is drawn at the bottom
                if (hx < 0 || hx >= yard.W || hy < 0 || hy >= yard.H) { hx = -1; hy = -1; }
            }
            bool hoverFits = hx >= 0 && Game.FitsAt(yard, _etchDef, hx, hy, out _);

            if (Ui.IsRepaint)
            {
                for (int x = 0; x < yard.W; x++)
                    for (int yy = 0; yy < yard.H; yy++)
                    {
                        var cell = new Rect(gx + x * cs + 1, gy + (yard.H - 1 - yy) * cs + 1, cs - 2, cs - 2);
                        Color col;
                        switch (yard.Kind[x, yy])
                        {
                            case 1: col = new Color(0.20f, 0.30f, 0.22f, 1f); break;   // open yard
                            case 2: col = new Color(0.45f, 0.38f, 0.15f, 1f); break;   // stronghold
                            case 3: col = new Color(0.20f, 0.33f, 0.55f, 1f); break;   // etched
                            default: col = new Color(0.08f, 0.08f, 0.10f, 1f); break;  // lane / not yard
                        }
                        bool inHover = hx >= 0 && x >= hx && x < hx + sz2.x && yy >= hy && yy < hy + sz2.y;
                        if (inHover) col = hoverFits ? new Color(0.30f, 0.80f, 0.35f, 1f) : new Color(0.85f, 0.30f, 0.28f, 1f);
                        Ui.Fill(cell, col);
                    }
                Ui.Outline(new Rect(gx - 1, gy - 1, cs * yard.W + 2, cs * yard.H + 2), Ui.Border, 1f);
            }

            if (hx >= 0)
            {
                string tip = hx >= 0 && yard.EtchName[hx, hy] != null ? "etch: " + yard.EtchName[hx, hy] : $"tile {hx},{hy}";
                Ui.Label(new Rect(c.x, gy + cs * yard.H + 2, c.width, 20), tip + (hoverFits ? "  - click to etch here" : "  - doesn't fit here"), hoverFits ? Ui.Green : Ui.Red);
                if (ev.type == EventType.MouseDown && ev.button == 0)
                {
                    ev.Use();
                    // Ask the game where it would anchor the building; fall back to the clicked corner.
                    var o = Game.EtchOrigin(_etchDef, hx, hy, out bool gameOk);
                    if (!gameOk || !Game.FitsAt(yard, _etchDef, o.x, o.y, out _)) o = new Vector2Int(hx, hy);
                    Changed(Game.AddEtch(_etchDef, o.x, o.y));
                    _yard = Game.Yard();
                }
            }
            else
                Ui.Label(new Rect(c.x, gy + cs * yard.H + 2, c.width, 20), "green = open yard   gold = stronghold   blue = etched   dark = lane", Ui.Faint);
        }

        // ---------------------------------------------------------------- tab: map

        void DrawMap(Rect body)
        {
            if (!NeedRun(body)) return;
            float y = body.y;
            Ui.Header(new Rect(body.x, y, body.width - 110, 22), "Campaign map");
            if (Ui.Button(new Rect(body.xMax - 100, y - 2, 100, 24), "Refresh")) { _floors = Game.MapFloors(); Game.ConditionList(true); }
            y += 28;

            if (Game.CanUndoEvent && Ui.Button(new Rect(body.xMax - 330, y - 30, 224, 24), $"UNDO {Game.UndoTitle}", true, Ui.Yellow)) Changed(Game.UndoEvent());

            // ---- act switcher
            bool onMap = !Game.InFight;
            Ui.Label(new Rect(body.x, y, 260, 26), $"Act {Game.CurrentAct}   (the game has {Game.ActCount} acts)", Ui.White);
            if (Ui.Button(new Rect(body.x + 265, y, 90, 26), "< Prev act", onMap, Ui.Yellow)) { Changed(Game.SetAct(Game.CurrentAct - 1)); _floors = Game.MapFloors(); }
            if (Ui.Button(new Rect(body.x + 360, y, 90, 26), "Next act >", onMap, Ui.Yellow)) { Changed(Game.SetAct(Game.CurrentAct + 1)); _floors = Game.MapFloors(); }
            Ui.Label(new Rect(body.x + 462, y, 60, 26), "Go to:", Ui.Dim);
            if (Ui.NumberField(Ui.NumberIdBase + 501, new Rect(body.x + 512, y, 60, 26), Game.CurrentAct.ToString(), out var av, onMap))
            { Changed(Game.SetAct((long)Math.Round(av))); _floors = Game.MapFloors(); }
            Ui.Label(new Rect(body.x + 582, y, body.xMax - body.x - 582, 26), "New map for that act; you start at its bottom.", Ui.Faint);
            y += 34;

            // ---- click mode
            Ui.Label(new Rect(body.x, y, 150, 26), "Clicking a tile will:", Ui.Dim);
            if (Ui.Tab(new Rect(body.x + 150, y, 150, 26), "Travel there", _mapMode == 0)) _mapMode = 0;
            if (Ui.Tab(new Rect(body.x + 304, y, 230, 26), "Set battlefield condition", _mapMode == 1)) { _mapMode = 1; Game.ConditionList(false); }
            y += 32;

            if (_mapMode == 0)
            {
                if (!Cheats.TravelAnywhere)
                {
                    Ui.Label(new Rect(body.x, y, body.width - 230, 24), "Travel is locked. Turn on \"Go to any encounter\" (part of God Mode).", Ui.Yellow);
                    if (Ui.Button(new Rect(body.xMax - 220, y, 220, 26), "Turn it on now", true, Ui.Green)) { Cheats.TravelAnywhere = true; Toast("Go to any encounter ON"); }
                }
                else Ui.Label(new Rect(body.x, y, body.width, 24), "Use this on the map screen. Green = where you are, dim = visited, * = has a battlefield condition.", Ui.Dim);
            }
            else Ui.Label(new Rect(body.x, y, body.width, 24), "Pick a condition on the right, then click Skirmish or Elite tiles. * = already has one.", Ui.Dim);
            y += 30;

            var listArea = new Rect(body.x, y, body.width, body.yMax - y - 24);
            Rect mapR = listArea;
            if (_mapMode == 1)
            {
                mapR = new Rect(listArea.x, listArea.y, listArea.width * 0.62f - 5, listArea.height);
                var condR = new Rect(listArea.x + listArea.width * 0.62f + 5, listArea.y, listArea.width * 0.38f - 5, listArea.height);
                var conds = Game.ConditionList(false);
                Ui.List(51, condR, conds.Count + 1, 36, (i, r) =>
                {
                    string id = i == 0 ? "" : conds[i - 1].Id;
                    bool sel = id == _selCond;
                    if (sel) Ui.Fill(r, new Color(0.12f, 0.26f, 0.40f, 1f));
                    if (i == 0) Ui.RowText(r, "(no condition)", "removes a tile's condition", sel ? Ui.Accent : Ui.Yellow);
                    else Ui.RowText(r, conds[i - 1].Name, conds[i - 1].Detail, sel ? Ui.Accent : (Color?)null);
                    var e = Event.current;
                    if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition)) { _selCond = id; e.Use(); }
                });
                if (conds.Count == 0)
                    Ui.Label(new Rect(condR.x + 8, condR.y + 40, condR.width - 16, 40), "No conditions found yet. Visit the map once, then Refresh.", Ui.Faint);
            }

            var floors = _floors;
            int mode = _mapMode;
            Ui.List(50, mapR, floors.Count, 38, (i, r) =>
            {
                var f = floors[i];
                Ui.Label(new Rect(r.x + 6, r.y, 70, r.height), "Floor " + (f[0].Floor + 1), Ui.Dim);
                float bw = Math.Min(130, (r.width - 76) / Math.Max(1, f.Count));
                for (int k = 0; k < f.Count; k++)
                {
                    var n = f[k];
                    var br = new Rect(r.x + 76 + k * bw, r.y + 4, bw - 6, r.height - 8);
                    string cond = Game.NodeCondition(n);
                    string label = n.Label + (cond.Length > 0 ? " *" : "");
                    if (mode == 0)
                    {
                        Color col = n.Current ? Ui.Green : n.Visited ? Ui.Faint : Ui.White;
                        if (Ui.Button(br, label, Cheats.TravelAnywhere && !n.Current, col)) { Changed(Game.GoTo(n)); _floors = Game.MapFloors(); }
                    }
                    else
                    {
                        bool ok = Game.CanHaveCondition(n);
                        Color col = cond.Length > 0 ? Ui.Yellow : Ui.White;
                        if (Ui.Button(br, label, ok, col)) Changed(Game.SetNodeCondition(n, _selCond));
                    }
                }
            }, "No map yet. Open the campaign map first, then press Refresh.");

            Ui.Label(new Rect(body.x, body.yMax - 20, body.width, 20),
                "Acts past the last one work too: type any number in Go to.", Ui.Faint);
        }

        // ---------------------------------------------------------------- tab: events

        Game.EventInfo _event;
        float _eventNext;
        List<MenuEntry> _allEvents;
        const int SearchEvents = 6;

        void DrawEvents(Rect body)
        {
            if (!NeedRun(body)) return;
            if (Time.unscaledTime > _eventNext) { _event = Game.CurrentEvent(); _eventNext = Time.unscaledTime + 1f; }
            var left = Col(body, 0f, 0.55f);
            var right = Col(body, 0.55f, 0.45f);

            // ---- the event on screen
            float y = left.y;
            Ui.Header(new Rect(left.x, y, left.width, 22), "Event on screen now"); y += 26;
            var ev = _event;
            if (ev == null)
            {
                if (Game.CanUndoEvent && Ui.Button(new Rect(left.x, y + 50, left.width, 28), $"UNDO {Game.UndoTitle}: reopen it as if you'd just arrived", true, Ui.Yellow))
                { Changed(Game.UndoEvent()); _eventNext = 0; }
                Ui.Label(new Rect(left.x, y, left.width, 22), "No event is open. Walk onto an Anomaly (?) tile on the map.", Ui.Dim);
                Ui.Label(new Rect(left.x, y + 22, left.width, 22), "Every choice and what it gives will show here.", Ui.Faint);
            }
            else
            {
                Ui.Label(new Rect(left.x, y, left.width, 22), ev.Title, Ui.Yellow); y += 24;
                float hb = (left.width - 6) / 2f;
                if (Ui.Button(new Rect(left.x, y, hb, 26), Game.PreviewReady(ev) ? "Preview rewards again" : "Preview rewards", true, Ui.Green)) { Changed(Game.PreviewEvent()); _eventNext = 0; }
                if (Ui.Button(new Rect(left.x + hb + 6, y, hb, 26), "Unblock greyed-out choices", ev.Choices.Any(c => !string.IsNullOrEmpty(c.Blocked)), Ui.Accent))
                { Changed(Game.UnblockEventChoices()); _eventNext = 0; }
                y += 30;
                if (Ui.Button(new Rect(left.x, y, left.width, 26), "UNDO: put the run back to when you arrived at this event", Game.CanUndoEvent, Ui.Yellow))
                { Changed(Game.UndoEvent()); _eventNext = 0; }
                y += 32;
                // Everything below is one scrollable, wrapped text box, so long results are never cut off.
                var items = new List<Ui.TextItem>();
                if (!string.IsNullOrEmpty(ev.Body)) { items.Add(new Ui.TextItem(ev.Body, Ui.Faint)); items.Add(new Ui.TextItem("", Ui.Faint)); }
                for (int i = 0; i < ev.Choices.Count; i++)
                {
                    var c = ev.Choices[i];
                    bool blocked = !string.IsNullOrEmpty(c.Blocked);
                    items.Add(new Ui.TextItem($"{i + 1}. {c.Label}", blocked ? Ui.Dim : Ui.White));
                    if (c.Preview == null && c.Changes == null)
                        items.Add(new Ui.TextItem("Press \"Preview rewards\" to see what this gives.", Ui.Faint, 14));
                    else
                    {
                        if (!string.IsNullOrEmpty(c.Changes)) items.Add(new Ui.TextItem("Result: " + c.Changes, Ui.Green, 14));
                        if (!string.IsNullOrEmpty(c.Preview)) items.Add(new Ui.TextItem("\"" + c.Preview + "\"", Ui.Dim, 14));
                        if (string.IsNullOrEmpty(c.Changes) && string.IsNullOrEmpty(c.Preview)) items.Add(new Ui.TextItem("Nothing changes.", Ui.Faint, 14));
                        items.Add(new Ui.TextItem(c.Exact ? "This is exactly what you'll get." : "Random: this is one possible result (rolls again when you pick).", c.Exact ? Ui.Accent : Ui.Yellow, 14));
                    }
                    if (blocked) items.Add(new Ui.TextItem("Blocked: " + c.Blocked, Ui.Red, 14));
                    else if (!string.IsNullOrEmpty(c.Last)) items.Add(new Ui.TextItem("Last time: " + c.Last, Ui.Dim, 14));
                    items.Add(new Ui.TextItem("", Ui.Faint));
                }
                Ui.TextBox(80, new Rect(left.x, y, left.width, left.yMax - y), items, "This event has no choices.");
            }

            // ---- force random rewards
            y = right.y;
            Ui.Header(new Rect(right.x, y, right.width, 22), "Force random event rewards"); y += 26;
            ForceRow(right, ref y, "Random relic", EventForce.Relic, 1, () => EventForce.Relic = null);
            ForceRow(right, ref y, "Random cards", EventForce.Card, 2, () => EventForce.Card = null);
            ForceRow(right, ref y, "Random deck card", EventForce.DeckCard, 3, () => EventForce.DeckCard = null);
            EventForce.Gambles = Ui.Check(new Rect(right.x, y, right.width, 22), "Gambles always succeed (Heist, Pressure Test)", EventForce.Gambles); y += 24;
            EventForce.Once = Ui.Check(new Rect(right.x, y, right.width, 22), "Use each forced pick once, then back to random", EventForce.Once); y += 24;
            string note = !string.IsNullOrEmpty(EventForce.LastNote) ? EventForce.LastNote : EventForce.LastGamble;
            Ui.Label(new Rect(right.x, y, right.width, 20), string.IsNullOrEmpty(note) ? "Set these before you click a choice." : "Last: " + note, Ui.Faint);
            y += 26;
            if (_forcePick != 0) { DrawForcePicker(new Rect(right.x, y, right.width, right.yMax - y)); return; }

            // ---- every event in the game
            Ui.Header(new Rect(right.x, y, right.width - 90, 22), "All events");
            if (Ui.Button(new Rect(right.xMax - 84, y - 2, 84, 24), "Load")) _allEvents = Game.AllEventRules();
            y += 28;
            if (_allEvents == null)
            {
                Ui.Label(new Rect(right.x, y, right.width, 22), "Press Load to list every event and its choices.", Ui.Dim);
                return;
            }
            string q = Ui.SearchBox(SearchEvents, new Rect(right.x, y, right.width, 26), "Search events or rewards...");
            y += 32;
            var all = string.IsNullOrWhiteSpace(q) ? _allEvents
                : _allEvents.Where(e => (e.Name ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || ((e.Obj as List<string>) ?? new List<string>()).Any(l => l.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            var evItems = new List<Ui.TextItem>();
            foreach (var e in all)
            {
                evItems.Add(new Ui.TextItem(e.Name, Ui.Yellow));
                foreach (var l in (e.Obj as List<string>) ?? new List<string>()) evItems.Add(new Ui.TextItem("- " + l, Ui.Dim, 10));
                evItems.Add(new Ui.TextItem("", Ui.Faint));
            }
            Ui.TextBox(81, new Rect(right.x, y, right.width, right.yMax - y), evItems, "No events found.");
        }

        int _forcePick;   // 0 none, 1 relic, 2 card, 3 deck card
        const int SearchForce = 7;

        void ForceRow(Rect col, ref float y, string what, MenuEntry cur, int mode, Action clear)
        {
            Ui.Label(new Rect(col.x, y, 120, 26), what + ":", Ui.Dim);
            Ui.Label(new Rect(col.x + 120, y, col.width - 120 - 100, 26), cur == null ? "normal (random)" : cur.Name, cur == null ? Ui.Faint : Ui.Green);
            if (Ui.Button(new Rect(col.xMax - 96, y + 1, 58, 24), "Pick", true, Ui.Accent)) { _forcePick = mode; Ui.SetText(SearchForce, ""); Ui.ResetScroll(82); }
            if (Ui.Button(new Rect(col.xMax - 34, y + 1, 34, 24), "X", cur != null, Ui.Red)) clear();
            y += 30;
        }

        void DrawForcePicker(Rect c)
        {
            string[] titles = { "", "Pick the relic random rolls give", "Pick the card random rolls give", "Pick which of your cards random picks land on" };
            Ui.Label(new Rect(c.x, c.y, c.width - 90, 22), titles[_forcePick], Ui.Yellow);
            if (Ui.Button(new Rect(c.xMax - 84, c.y - 1, 84, 24), "Cancel")) { _forcePick = 0; return; }
            string q = Ui.SearchBox(SearchForce, new Rect(c.x, c.y + 28, c.width, 26), "Search...");
            List<MenuEntry> src = _forcePick == 1 ? RaceFilter(Game.RelicCatalogList(Cheats.OtherRaces, false))
                                : _forcePick == 2 ? RaceFilter(Game.CardCatalogList(false)) : _deck;
            var list = Filter(src, q);
            int mode = _forcePick;
            Ui.List(82, new Rect(c.x, c.y + 60, c.width, c.height - 60), list.Count, 40, (i, r) =>
            {
                var x = list[i];
                Ui.RowText(new Rect(r.x, r.y, r.width - 80, r.height), x.Name, x.Detail);
                if (Ui.Button(new Rect(r.xMax - 74, r.y + 7, 70, 26), "Choose", true, Ui.Green))
                {
                    if (mode == 1) EventForce.Relic = x; else if (mode == 2) EventForce.Card = x; else EventForce.DeckCard = x;
                    EventForce.LastNote = "";
                    Toast($"Next random {(mode == 1 ? "relic" : mode == 2 ? "card roll" : "deck card")} from an event: {x.Name}");
                    _forcePick = 0;
                }
            }, "Nothing matches.");
        }

        // ---------------------------------------------------------------- tab: hotkeys

        void DrawHotkeys(Rect body)
        {
            Ui.Header(new Rect(body.x, body.y, body.width, 22), "Hotkeys");
            Ui.Label(new Rect(body.x, body.y + 26, body.width, 22), "Click a key, then press the new key or combination. Esc = cancel, Backspace = no key.", Ui.Dim);
            Ui.Label(new Rect(body.x, body.y + 48, body.width, 22), "Keys marked with Shift/Alt: hold Shift for the medium step, Alt for the big step.", Ui.Faint);
            var list = Actions.All;
            Ui.List(60, new Rect(body.x, body.y + 78, body.width, body.height - 118), list.Count, 40, (i, r) =>
            {
                var a = list[i];
                Ui.Label(new Rect(r.x + 8, r.y, r.width * 0.5f, r.height), a.Label);
                bool listening = _listening == a;
                var kb = new Rect(r.x + r.width * 0.52f, r.y + 6, r.width * 0.28f, 26);
                if (Ui.Button(kb, listening ? "press a key..." : a.BindingText, true, listening ? Ui.Yellow : Ui.Accent)) _listening = listening ? null : a;
                if (Ui.Button(new Rect(r.xMax - 150, r.y + 6, 70, 26), "Default")) { a.ResetToDefault(); Toast($"{a.Label}: {a.BindingText}"); }
                if (Ui.Button(new Rect(r.xMax - 74, r.y + 6, 70, 26), "Clear", true, Ui.Red)) { a.SetBinding(KeyCode.None, false, false, false); }
            });
            if (Ui.Button(new Rect(body.x, body.yMax - 32, 200, 28), "Reset all to defaults"))
            {
                foreach (var a in Actions.All) a.ResetToDefault();
                Toast("All hotkeys reset.");
            }
        }

        // ---------------------------------------------------------------- tab: tools

        void DrawTools(Rect body)
        {
            var left = Col(body, 0f, 0.58f);
            var right = Col(body, 0.58f, 0.42f);

            Ui.Header(new Rect(left.x, left.y, left.width, 22), "What's hooked into the game");
            var st = Patches.Status;
            Ui.List(70, new Rect(left.x, left.y + 30, left.width, left.height - 30), st.Count, 40, (i, r) =>
            {
                var s = st[i];
                string state = s.Ok > 0 && s.Failed == 0 ? "OK" : s.Ok > 0 ? "PARTLY" : "NOT HOOKED";
                Color col = s.Ok > 0 && s.Failed == 0 ? Ui.Green : s.Ok > 0 ? Ui.Yellow : Ui.Red;
                Ui.RowText(new Rect(r.x, r.y, r.width - 110, r.height), $"{s.Group}: {s.Name}", string.IsNullOrEmpty(s.Note) ? "" : s.Note.Trim());
                Ui.Label(new Rect(r.xMax - 104, r.y, 100, r.height), state, col);
            });

            float y = right.y;
            Ui.Header(new Rect(right.x, y, right.width, 22), "Menu size"); y += 28;
            if (Ui.Button(new Rect(right.x, y, 40, 26), "-")) SetScale(Ui.UserScale - 0.1f);
            Ui.Label(new Rect(right.x + 50, y, 80, 26), $"{(int)Math.Round(Ui.UserScale * 100)}%");
            if (Ui.Button(new Rect(right.x + 120, y, 40, 26), "+")) SetScale(Ui.UserScale + 0.1f);
            if (Ui.Button(new Rect(right.x + 170, y, 80, 26), "Reset")) SetScale(1f);
            y += 40;

            Ui.Header(new Rect(right.x, y, right.width, 22), "Which side is you"); y += 28;
            Ui.Label(new Rect(right.x, y, right.width, 22), $"God Mode protects team: {Game.PlayerTeamName}", Ui.Dim); y += 24;
            if (Ui.Button(new Rect(right.x, y, 100, 26), "Change")) Game.CyclePlayerTeam();
            y += 40;

            Ui.Header(new Rect(right.x, y, right.width, 22), "Class dumps (for wiring)"); y += 28;
            Ui.Label(new Rect(right.x, y, right.width, 22), "Saved in BepInEx/CatMenu_dump/", Ui.Faint); y += 26;
            if (Ui.Button(new Rect(right.x, y, right.width, 26), "Write key_classes.txt")) { Dumper.DumpKeyClasses(); Toast("Wrote key_classes.txt"); }
            y += 30;
            if (Ui.Button(new Rect(right.x, y, right.width, 26), "Write key_classes_2.txt")) { Dumper.DumpKeyClasses2(); Toast("Wrote key_classes_2.txt"); }
            y += 30;
            if (Ui.Button(new Rect(right.x, y, right.width, 26), "Write key_classes_3.txt + all_types.txt")) { Dumper.DumpKeyClasses3(); Toast("Wrote key_classes_3.txt and all_types.txt"); }
            y += 30;
            if (Ui.Button(new Rect(right.x, y, right.width, 26), "Write key_classes_4.txt (events, conditions)")) { Dumper.DumpKeyClasses4(); Toast("Wrote key_classes_4.txt"); }
            y += 30;
            if (Ui.Button(new Rect(right.x, y, right.width, 26), "Write key_classes_5.txt (trials, chronicle, walls)", true, Ui.Yellow)) { Dumper.DumpKeyClasses5(); Toast("Wrote key_classes_5.txt"); }
            y += 30;
            if (Ui.Button(new Rect(right.x, y, right.width, 26), "Write key_classes_6.txt (co-op, networking)", true, Ui.Yellow)) { Dumper.DumpKeyClasses6(); Toast("Wrote key_classes_6.txt"); }
            y += 40;

            Ui.Header(new Rect(right.x, y, right.width, 22), "Lists"); y += 28;
            if (Ui.Button(new Rect(right.x, y, right.width, 26), "Reload card / relic / building lists"))
            {
                Game.CardCatalogList(true); Game.RelicCatalogList(Cheats.OtherRaces, true); Game.BuildingCatalogList(true); Game.ConditionList(true);
                _bpAll = new List<MenuEntry>(); _etchBpAll = new List<MenuEntry>();
                _dirty = true; Toast("Lists reloaded.");
            }
        }

        void SetScale(float s)
        {
            Ui.UserScale = Math.Clamp((float)Math.Round(s, 1), 0.5f, 2.5f);
            if (_cfgScale != null) _cfgScale.Value = Ui.UserScale;
        }
    }
}
