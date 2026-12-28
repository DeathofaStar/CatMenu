using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx.Configuration;
using CatMenu.Core;
using CatMenu.GameBridge;
using UnityEngine;

namespace CatMenu.Features
{
    /// <summary>
    /// Run-settings serializer, automatic end-of-run reset policy, co-op cheat reset, and JSON-backed named presets.
    /// </summary>
    public static class PresetsService
    {
        private sealed class SettingBinding
        {
            public string Key;
            public Func<string> Get;
            public Action<string> Set;
            public string Default;
        }

        private static readonly List<SettingBinding> Bindings = new List<SettingBinding>();
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static bool KeepAfterRun { get; private set; }
        public static bool KeepBetweenLaunches { get; private set; }

        private static ConfigEntry<string> _currentCfg;
        private static ConfigEntry<bool> _keepAfterCfg;
        private static ConfigEntry<bool> _keepLaunchCfg;
        private static string _defaultsSnapshot = "";
        private static string _lastSavedSnapshot = "";
        private static bool _usedDuringRun;
        private static float _nextCheckAt;

        public static SortedDictionary<string, string> Presets => StateStore.Presets.Presets;
        public static bool IsAtDefaults => SerializeCurrent() == _defaultsSnapshot;

        private static void BindBool(string k, Func<bool> g, Action<bool> s) =>
            Bindings.Add(new SettingBinding { Key = k, Get = () => g() ? "1" : "0", Set = v => s(v == "1"), Default = g() ? "1" : "0" });

        private static void BindInt(string k, Func<int> g, Action<int> s) =>
            Bindings.Add(new SettingBinding { Key = k, Get = () => g().ToString(Inv), Set = v => { if (int.TryParse(v, NumberStyles.Integer, Inv, out int x)) s(x); }, Default = g().ToString(Inv) });

        private static void BindDouble(string k, Func<double> g, Action<double> s) =>
            Bindings.Add(new SettingBinding { Key = k, Get = () => g().ToString("R", Inv), Set = v => { if (double.TryParse(v, NumberStyles.Float, Inv, out double x)) s(x); }, Default = g().ToString("R", Inv) });

        private static void BindStr(string k, Func<string> g, Action<string> s) =>
            Bindings.Add(new SettingBinding { Key = k, Get = () => (g() ?? "").Replace(";", "").Replace("=", ""), Set = s, Default = g() ?? "" });

        public static void InitRegistry()
        {
            Bindings.Clear();
            TimeRushService.DeserializeRules("");
            BindBool("god.buildings", () => CheatsService.NoBuildingDamage, v => CheatsService.NoBuildingDamage = v);
            BindBool("god.units", () => CheatsService.NoUnitDamage, v => CheatsService.NoUnitDamage = v);
            BindBool("god.build", () => CheatsService.FreeBuild, v => CheatsService.FreeBuild = v);
            BindBool("god.shop", () => CheatsService.FreeShopBuy, v => CheatsService.FreeShopBuy = v);
            BindBool("god.travel", () => CheatsService.TravelAnywhere, v => CheatsService.TravelAnywhere = v);
            BindBool("free.everything", () => CheatsService.FreeEverything, v => CheatsService.FreeEverything = v);
            BindBool("free.play", () => CheatsService.FreePlay, v => CheatsService.FreePlay = v);
            BindBool("coop", () => CheatsService.CoopSynergies, v => CheatsService.CoopSynergies = v);
            BindBool("coop.ui", () => CheatsService.CoopUi, v => CheatsService.CoopUi = v);
            BindBool("relic.pickup", () => CheatsService.RelicPickupEffect, v => CheatsService.RelicPickupEffect = v);
            BindDouble("belt", () => CheatsService.BeltSpeed, v => CheatsService.BeltSpeed = (float)Math.Max(0.01, v));
            BindBool("autoplay", () => CheatsService.Autoplay, v => CheatsService.Autoplay = v);
            BindInt("autoplay.lane", () => CheatsService.AutoplayLaneMode, CheatsService.SetAutoplayLaneMode);
            BindBool("nuke.spare", () => CheatsService.NukeSparesYards, v => CheatsService.NukeSparesYards = v);
            BindInt("elite.count", () => CheatsService.EliteCount, v => CheatsService.EliteCount = Math.Clamp(v, 1, 50));

            BindBool("events.gambles", () => EventsHistoryService.GamblesAlwaysSucceed, v => EventsHistoryService.GamblesAlwaysSucceed = v);
            BindBool("events.once", () => EventsHistoryService.UseForcedPickOnce, v => EventsHistoryService.UseForcedPickOnce = v);

            BindInt("cond.mode", () => ModesService.CondMode, v => ModesService.CondMode = Math.Clamp(v, 0, 2));
            BindInt("cond.min", () => ModesService.RandMin, v => ModesService.RandMin = Math.Max(0, v));
            BindInt("cond.max", () => ModesService.RandMax, v => ModesService.RandMax = Math.Max(0, v));
            BindBool("cond.dupes", () => ModesService.AllowDupes, v => ModesService.AllowDupes = v);
            BindBool("cond.boss", () => ModesService.IncludeBoss, v => ModesService.IncludeBoss = v);
            BindStr("cond.list", () => string.Join(",", ModesService.Picked), v =>
            {
                ModesService.Picked.Clear();
                ModesService.Picked.AddRange((v ?? "").Split(',').Where(x => x.Length > 0));
            });
            BindBool("cost.on", () => ModesService.RandomCost, v => ModesService.RandomCost = v);
            BindDouble("cost.min", () => ModesService.CostMin, v => ModesService.CostMin = Math.Max(0, v));
            BindDouble("cost.max", () => ModesService.CostMax, v => ModesService.CostMax = Math.Max(0, v));
            BindInt("cost.every", () => ModesService.CostEvery, v => ModesService.CostEvery = Math.Max(1, v));

            BindBool("tr.on", () => TimeRushService.Enabled, v => TimeRushService.Enabled = v);
            BindBool("tr.hardcore", () => TimeRushService.Hardcore, v => TimeRushService.Hardcore = v);
            BindBool("tr.pause", () => TimeRushService.PauseWhenPaused, v => TimeRushService.PauseWhenPaused = v);
            BindBool("tr.fights", () => TimeRushService.OnlyInFights, v => TimeRushService.OnlyInFights = v);
            BindDouble("tr.start", () => TimeRushService.StartSeconds, v => TimeRushService.StartSeconds = Math.Max(1, v));
            BindStr("tr.rules", TimeRushService.SerializeRules, TimeRushService.DeserializeRules);

            _defaultsSnapshot = SerializeCurrent();
        }

        public static void Load(ConfigFile cfg)
        {
            _currentCfg = cfg.Bind("RunSettings", "Current", "", "Serialized run settings.");
            _keepAfterCfg = cfg.Bind("RunSettings", "DoNotClearAfterRun", false, "Keep run settings when a run ends or starts.");
            _keepLaunchCfg = cfg.Bind("RunSettings", "KeepBetweenGameLaunches", false, "Keep run settings across game launches.");
            KeepAfterRun = _keepAfterCfg.Value;
            KeepBetweenLaunches = _keepLaunchCfg.Value;

            if (KeepBetweenLaunches) ApplySerialized(_currentCfg.Value);
            else ApplyDefaults();
            _lastSavedSnapshot = SerializeCurrent();
        }

        public static void SetKeepAfterRun(bool v) { KeepAfterRun = v; if (_keepAfterCfg != null) _keepAfterCfg.Value = v; }
        public static void SetKeepBetweenLaunches(bool v)
        {
            KeepBetweenLaunches = v;
            if (_keepLaunchCfg != null) _keepLaunchCfg.Value = v;
            if (v && _currentCfg != null) _currentCfg.Value = _lastSavedSnapshot = SerializeCurrent();
        }

        public static string SerializeCurrent() => string.Join(";", Bindings.Select(b => b.Key + "=" + b.Get()));

        public static void ApplySerialized(string data)
        {
            if (string.IsNullOrEmpty(data)) return;
            var map = data.Split(';').Select(p => p.Split(new[] { '=' }, 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
            foreach (var b in Bindings)
                if (map.TryGetValue(b.Key, out string val))
                {
                    try { b.Set(val); } catch { }
                }
        }

        public static void ApplyDefaults()
        {
            foreach (var b in Bindings)
            {
                try { b.Set(b.Default); } catch { }
            }
            EventsHistoryService.ClearForcedPicks();
        }

        public static void ResetCheatsOnly()
        {
            foreach (var b in Bindings)
            {
                if (b.Key.StartsWith("cond.") || b.Key.StartsWith("cost.") || b.Key.StartsWith("tr.")) continue;
                try { b.Set(b.Default); } catch { }
            }
            EventsHistoryService.ClearForcedPicks();
        }

        public static void Tick()
        {
            if (InstanceRegistry.Clock < _nextCheckAt) return;
            _nextCheckAt = InstanceRegistry.Clock + 2f;
            string now = SerializeCurrent();
            if (RunContext.InRun && now != _defaultsSnapshot) _usedDuringRun = true;
            if (now == _lastSavedSnapshot) return;
            _lastSavedSnapshot = now;
            try { if (_currentCfg != null) _currentCfg.Value = now; } catch { }
        }

        public static void OnNewRunStarting()
        {
            bool wasUsed = _usedDuringRun || (RunContext.InRun && !IsAtDefaults);
            _usedDuringRun = false;
            if (KeepAfterRun || !wasUsed || IsAtDefaults || SaveRealmManager.IsAiIsolated) return;
            ApplyDefaults();
            ToastBus.Push("New run: run settings reset to defaults.");
        }

        public static void OnRunEnded(bool victory)
        {
            TimeRushService.OnRunEnded(victory);
            TrialsService.OnRunEnded(victory);
            if (KeepAfterRun || SaveRealmManager.IsAiIsolated) return;
            _usedDuringRun = false;
            if (!IsAtDefaults)
            {
                ApplyDefaults();
                ToastBus.Push("Run ended: run settings reset to defaults.");
            }
        }

        public static string SavePreset(string rawName)
        {
            string name = (rawName ?? "").Replace("\t", " ").Trim();
            if (name.Length == 0) return "Enter a preset name first.";
            bool existed = Presets.ContainsKey(name);
            Presets[name] = SerializeCurrent();
            StateStore.SavePresets();
            return existed ? $"Updated preset '{name}'." : $"Saved preset '{name}'.";
        }

        public static string LoadPreset(string name)
        {
            if (!Presets.TryGetValue(name ?? "", out string data)) return "Preset not found.";
            bool keepHc = TimeRushService.Enabled && TimeRushService.Hardcore && RunContext.InRun;
            ApplyDefaults();
            ApplySerialized(data);
            if (keepHc && !TimeRushService.Enabled) TimeRushService.Enabled = true;
            return $"Loaded preset '{name}'.";
        }

        public static string DeletePreset(string name)
        {
            if (!Presets.Remove(name ?? "")) return "Preset not found.";
            StateStore.SavePresets();
            return $"Deleted preset '{name}'.";
        }

        public static string DescribeSnapshot(string data)
        {
            var map = (data ?? "").Split(';').Select(p => p.Split(new[] { '=' }, 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
            var active = new List<string>();
            void Flag(string k, string lbl) { if (map.TryGetValue(k, out string v) && v == "1") active.Add(lbl); }
            Flag("god.buildings", "God"); Flag("free.everything", "Everything Free"); Flag("free.play", "Free Play");
            Flag("coop", "Co-Op"); Flag("autoplay", "Autoplay"); Flag("cost.on", "Random Cost"); Flag("tr.on", "Time Rush");
            if (map.TryGetValue("cond.mode", out string cm) && cm != "0") active.Add(cm == "1" ? "Random Conditions" : "Picked Conditions");
            if (map.TryGetValue("belt", out string b) && b != "1") active.Add("Belt x" + b);
            return active.Count == 0 ? "all defaults" : string.Join(", ", active);
        }
    }

    public sealed class HotkeyBinding
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public string DefaultSpec { get; set; } = "None";
        public bool IgnoreModifiers { get; set; }
        public bool AllowedInCoop { get; set; }
        public Action<int> Action { get; set; }
        public ConfigEntry<string> ConfigEntry { get; set; }
        public UnityEngine.InputSystem.Key Key { get; private set; }
        public bool Ctrl { get; private set; }
        public bool Alt { get; private set; }
        public bool Shift { get; private set; }

        public string DisplayText
        {
            get
            {
                if (Key == UnityEngine.InputSystem.Key.None) return "(none)";
                return (Ctrl ? "Ctrl+" : "") + (Alt ? "Alt+" : "") + (Shift ? "Shift+" : "") + Key;
            }
        }

        public void Parse(string spec)
        {
            Key = UnityEngine.InputSystem.Key.None; Ctrl = Alt = Shift = false;
            if (string.IsNullOrWhiteSpace(spec) || spec.Equals("None", StringComparison.OrdinalIgnoreCase)) return;
            foreach (string part in spec.Split('+'))
            {
                string p = part.Trim();
                if (p.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) Ctrl = true;
                else if (p.Equals("Alt", StringComparison.OrdinalIgnoreCase)) Alt = true;
                else if (p.Equals("Shift", StringComparison.OrdinalIgnoreCase)) Shift = true;
                else if (TryParseKey(p, out var parsed)) Key = parsed;
            }
        }

        private static bool TryParseKey(string token, out UnityEngine.InputSystem.Key key)
        {
            if (string.IsNullOrWhiteSpace(token)) { key = UnityEngine.InputSystem.Key.None; return false; }
            string normalized = token switch
            {
                "Return" => "Enter",
                "KeypadEnter" => "NumpadEnter",
                "LeftControl" => "LeftCtrl",
                "RightControl" => "RightCtrl",
                "LeftCommand" => "LeftMeta",
                "RightCommand" => "RightMeta",
                "AltGr" => "RightAlt",
                _ => token.StartsWith("Alpha", StringComparison.OrdinalIgnoreCase) && token.Length == 6
                    ? "Digit" + token[5]
                    : token
            };
            return Enum.TryParse(normalized, true, out key);
        }

        public void Assign(UnityEngine.InputSystem.Key key, bool ctrl, bool alt, bool shift)
        {
            Key = key; Ctrl = ctrl; Alt = alt; Shift = shift;
            if (ConfigEntry != null) ConfigEntry.Value = key == UnityEngine.InputSystem.Key.None ? "None" : DisplayText;
        }

        public void ResetToDefault()
        {
            Parse(DefaultSpec);
            if (ConfigEntry != null) ConfigEntry.Value = DefaultSpec;
        }
    }

    public static class HotkeyManager
    {
        private static readonly UnityEngine.InputSystem.Key[] RebindableKeys =
        {
            UnityEngine.InputSystem.Key.F1, UnityEngine.InputSystem.Key.F2, UnityEngine.InputSystem.Key.F3, UnityEngine.InputSystem.Key.F4,
            UnityEngine.InputSystem.Key.F5, UnityEngine.InputSystem.Key.F6, UnityEngine.InputSystem.Key.F7, UnityEngine.InputSystem.Key.F8,
            UnityEngine.InputSystem.Key.F9, UnityEngine.InputSystem.Key.F10, UnityEngine.InputSystem.Key.F11, UnityEngine.InputSystem.Key.F12,
            UnityEngine.InputSystem.Key.A, UnityEngine.InputSystem.Key.B, UnityEngine.InputSystem.Key.C, UnityEngine.InputSystem.Key.D,
            UnityEngine.InputSystem.Key.E, UnityEngine.InputSystem.Key.F, UnityEngine.InputSystem.Key.G, UnityEngine.InputSystem.Key.H,
            UnityEngine.InputSystem.Key.I, UnityEngine.InputSystem.Key.J, UnityEngine.InputSystem.Key.K, UnityEngine.InputSystem.Key.L,
            UnityEngine.InputSystem.Key.M, UnityEngine.InputSystem.Key.N, UnityEngine.InputSystem.Key.O, UnityEngine.InputSystem.Key.P,
            UnityEngine.InputSystem.Key.Q, UnityEngine.InputSystem.Key.R, UnityEngine.InputSystem.Key.S, UnityEngine.InputSystem.Key.T,
            UnityEngine.InputSystem.Key.U, UnityEngine.InputSystem.Key.V, UnityEngine.InputSystem.Key.W, UnityEngine.InputSystem.Key.X,
            UnityEngine.InputSystem.Key.Y, UnityEngine.InputSystem.Key.Z,
            UnityEngine.InputSystem.Key.Digit0, UnityEngine.InputSystem.Key.Digit1, UnityEngine.InputSystem.Key.Digit2, UnityEngine.InputSystem.Key.Digit3,
            UnityEngine.InputSystem.Key.Digit4, UnityEngine.InputSystem.Key.Digit5, UnityEngine.InputSystem.Key.Digit6, UnityEngine.InputSystem.Key.Digit7,
            UnityEngine.InputSystem.Key.Digit8, UnityEngine.InputSystem.Key.Digit9,
            UnityEngine.InputSystem.Key.PageUp, UnityEngine.InputSystem.Key.PageDown, UnityEngine.InputSystem.Key.Home, UnityEngine.InputSystem.Key.End,
            UnityEngine.InputSystem.Key.Insert, UnityEngine.InputSystem.Key.Tab, UnityEngine.InputSystem.Key.Space, UnityEngine.InputSystem.Key.Enter,
            UnityEngine.InputSystem.Key.NumpadEnter, UnityEngine.InputSystem.Key.UpArrow, UnityEngine.InputSystem.Key.DownArrow,
            UnityEngine.InputSystem.Key.LeftArrow, UnityEngine.InputSystem.Key.RightArrow,
            UnityEngine.InputSystem.Key.Backquote, UnityEngine.InputSystem.Key.Minus, UnityEngine.InputSystem.Key.Equals,
            UnityEngine.InputSystem.Key.LeftBracket, UnityEngine.InputSystem.Key.RightBracket, UnityEngine.InputSystem.Key.Backslash,
            UnityEngine.InputSystem.Key.Semicolon, UnityEngine.InputSystem.Key.Quote, UnityEngine.InputSystem.Key.Comma,
            UnityEngine.InputSystem.Key.Period, UnityEngine.InputSystem.Key.Slash
        };

        public static readonly List<HotkeyBinding> Bindings = new List<HotkeyBinding>();
        public static HotkeyBinding ToggleMenuBinding { get; private set; }
        public static HotkeyBinding ToggleCoachOverlayBinding { get; private set; }
        public static HotkeyBinding RebindingTarget { get; set; }
        public static Func<bool> IsTextInputFocused { get; set; }
        public static Action OnToggleMenuRequested { get; set; }
        public static Action OnToggleCoachRequested { get; set; }

        public static void Init(ConfigFile cfg)
        {
            Bindings.Clear();
            ToggleMenuBinding = Register(cfg, "ToggleMenu", "Open / close CatMenu", "F1", _ => OnToggleMenuRequested?.Invoke(), allowedInCoop: true);
            ToggleCoachOverlayBinding = Register(cfg, "ToggleCoachHud", "Show / hide AI Coach HUD", "F6", _ => OnToggleCoachRequested?.Invoke(), allowedInCoop: true);
            Register(cfg, "GodMode", "God Mode on/off", "F2", _ => { CheatsService.GodMode = !CheatsService.GodMode; ToastBus.Push("God Mode " + (CheatsService.GodMode ? "ON" : "OFF")); });
            Register(cfg, "FreeEverything", "Everything Free (gold) on/off", "F3", _ => { CheatsService.FreeEverything = !CheatsService.FreeEverything; ToastBus.Push("Everything Free " + (CheatsService.FreeEverything ? "ON" : "OFF")); });
            Register(cfg, "FreePlay", "Free Play (cards & buildings) on/off", "F4", _ => { CheatsService.FreePlay = !CheatsService.FreePlay; ToastBus.Push("Free Play " + (CheatsService.FreePlay ? "ON" : "OFF")); });
            Register(cfg, "Coop", "Co-Op synergies on/off", "F5", _ => ToastBus.Push(CheatsService.SetCoopSynergies(!CheatsService.CoopSynergies)));
            Register(cfg, "EscUp", "Escalation up (+1 / Shift +5 / Alt +10)", "PageUp", s => ToastBus.Push(RunContext.AddEscalation(s).Message), ignoreMods: true);
            Register(cfg, "EscDown", "Escalation down (-1 / Shift -5 / Alt -10)", "PageDown", s => ToastBus.Push(RunContext.AddEscalation(-s).Message), ignoreMods: true);
            Register(cfg, "Gold", "Add 1,000 gold", "None", _ => ToastBus.Push(RunContext.AddGold(1000).Message));
            Register(cfg, "SupplyUp", "Supply +100 (Shift +500, Alt +1000)", "None", s => ToastBus.Push(RunContext.AddFightSupply(s == 10 ? 1000 : s == 5 ? 500 : 100).Message), ignoreMods: true);
            Register(cfg, "SupplyDown", "Supply -100 (Shift -500, Alt -1000)", "None", s => ToastBus.Push(RunContext.AddFightSupply(s == 10 ? -1000 : s == 5 ? -500 : -100).Message), ignoreMods: true);
            Register(cfg, "BeltUp", "Belt speed +0.1x (Shift +0.5x, Alt +1.0x)", "None", s => ToastBus.Push(CheatsService.AddBeltSpeedSteps(s)), ignoreMods: true);
            Register(cfg, "BeltDown", "Belt speed -0.1x (Shift -0.5x, Alt -1.0x)", "None", s => ToastBus.Push(CheatsService.AddBeltSpeedSteps(-s)), ignoreMods: true);
            Register(cfg, "InstantWin", "Instant Win (fight)", "None", _ => ToastBus.Push(BattleBridge.ForceInstantVictory().Message));
            Register(cfg, "NukeEnemies", "Nuke enemy units (all lanes)", "None", _ => ToastBus.Push(BattleBridge.NukeUnits(-1, true, false, CheatsService.NukeSparesYards).Message));
            Register(cfg, "EnemyWave", "Send enemy reinforcement wave", "None", _ => ToastBus.Push(BattleBridge.SendReinforcementWave().Message));
            Register(cfg, "EliteWave", "Send elite wave (all lanes)", "None", _ => ToastBus.Push(BattleBridge.SpawnEliteWave(CheatsService.EliteCount, -1).Message));
            Register(cfg, "UndoEvent", "Undo current shop / event tile", "None", _ => ToastBus.Push(EventsHistoryService.UndoCurrentTile().Message));
            Register(cfg, "TimeRush", "Time Rush on/off", "None", _ => ToastBus.Push(TimeRushService.SetEnabled(!TimeRushService.Enabled)));
            Register(cfg, "Autoplay", "Quick card Autoplay on/off", "None", _ => { CheatsService.Autoplay = !CheatsService.Autoplay; ToastBus.Push("Autoplay " + (CheatsService.Autoplay ? "ON" : "OFF")); });
        }

        private static HotkeyBinding Register(ConfigFile cfg, string id, string label, string def, Action<int> run, bool ignoreMods = false, bool allowedInCoop = false)
        {
            var entry = cfg.Bind("Hotkeys", id, def, label);
            var hb = new HotkeyBinding
            {
                Id = id,
                Label = label,
                DefaultSpec = def,
                IgnoreModifiers = ignoreMods,
                AllowedInCoop = allowedInCoop,
                Action = run,
                ConfigEntry = entry
            };
            hb.Parse(entry.Value);
            Bindings.Add(hb);
            return hb;
        }

        public static string BindingLabelFor(string id) =>
            Bindings.FirstOrDefault(b => b.Id == id)?.DisplayText ?? "(none)";

        private static bool IsKeyPressed(UnityEngine.InputSystem.Keyboard kb, UnityEngine.InputSystem.Key key)
        {
            if (kb == null || key == UnityEngine.InputSystem.Key.None) return false;
            try { var ctrl = kb[key]; return ctrl != null && ctrl.isPressed; }
            catch { return false; }
        }

        private static bool WasKeyPressedThisFrame(UnityEngine.InputSystem.Keyboard kb, UnityEngine.InputSystem.Key key)
        {
            if (kb == null || key == UnityEngine.InputSystem.Key.None) return false;
            try { var ctrl = kb[key]; return ctrl != null && ctrl.wasPressedThisFrame; }
            catch { return false; }
        }

        public static void PollInput()
        {
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb == null) return;

            bool ctrl = IsKeyPressed(kb, UnityEngine.InputSystem.Key.LeftCtrl) || IsKeyPressed(kb, UnityEngine.InputSystem.Key.RightCtrl);
            bool alt = IsKeyPressed(kb, UnityEngine.InputSystem.Key.LeftAlt) || IsKeyPressed(kb, UnityEngine.InputSystem.Key.RightAlt);
            bool shift = IsKeyPressed(kb, UnityEngine.InputSystem.Key.LeftShift) || IsKeyPressed(kb, UnityEngine.InputSystem.Key.RightShift);

            if (RebindingTarget != null)
            {
                if (WasKeyPressedThisFrame(kb, UnityEngine.InputSystem.Key.Escape)) { RebindingTarget = null; return; }
                if (WasKeyPressedThisFrame(kb, UnityEngine.InputSystem.Key.Backspace) || WasKeyPressedThisFrame(kb, UnityEngine.InputSystem.Key.Delete))
                {
                    RebindingTarget.Assign(UnityEngine.InputSystem.Key.None, false, false, false);
                    RebindingTarget = null;
                    return;
                }
                for (int i = 0; i < RebindableKeys.Length; i++)
                {
                    var k = RebindableKeys[i];
                    if (!WasKeyPressedThisFrame(kb, k)) continue;
                    RebindingTarget.Assign(k, ctrl, alt, shift);
                    ToastBus.Push($"{RebindingTarget.Label} -> {RebindingTarget.DisplayText}");
                    RebindingTarget = null;
                    return;
                }
                return;
            }

            if (IsTextInputFocused != null && IsTextInputFocused())
            {
                // Still allow F1 ToggleMenu to close menu while TMP_InputField has focus
                if (ToggleMenuBinding != null && ToggleMenuBinding.Key != UnityEngine.InputSystem.Key.None && WasKeyPressedThisFrame(kb, ToggleMenuBinding.Key))
                    ToggleMenuBinding.Action?.Invoke(1);
                return;
            }

            int step = alt ? 10 : shift ? 5 : 1;
            for (int i = 0; i < Bindings.Count; i++)
            {
                var b = Bindings[i];
                if (b.Key == UnityEngine.InputSystem.Key.None || !WasKeyPressedThisFrame(kb, b.Key)) continue;
                if (!b.IgnoreModifiers && (b.Ctrl != ctrl || b.Alt != alt || b.Shift != shift)) continue;
                if (CoopSyncService.InCoop && !b.AllowedInCoop)
                {
                    ToastBus.Push("Co-op lobby: cheat hotkeys are disabled.");
                    return;
                }
                try { b.Action?.Invoke(step); }
                catch (Exception e) { Plugin.LogWarn("Hotkey." + b.Id, e); }
                return;
            }
        }
    }
}
