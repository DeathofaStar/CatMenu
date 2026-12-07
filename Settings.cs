using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx.Configuration;

namespace ProcessionDevMenu
{
    /// <summary>
    /// Every setting that changes how a run plays, in one list. Used to save them, clear them when a run ends,
    /// and for presets.
    /// </summary>
    public static class Settings
    {
        class Entry { public string Key; public Func<string> Get; public Action<string> Set; public string Default; }

        static readonly List<Entry> _all = new List<Entry>();
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static void B(string k, Func<bool> g, Action<bool> s) => _all.Add(new Entry { Key = k, Get = () => g() ? "1" : "0", Set = v => s(v == "1"), Default = g() ? "1" : "0" });
        static void I(string k, Func<int> g, Action<int> s) => _all.Add(new Entry { Key = k, Get = () => g().ToString(Inv), Set = v => { if (int.TryParse(v, NumberStyles.Integer, Inv, out var x)) s(x); }, Default = g().ToString(Inv) });
        static void D(string k, Func<double> g, Action<double> s) => _all.Add(new Entry { Key = k, Get = () => g().ToString("R", Inv), Set = v => { if (double.TryParse(v, NumberStyles.Float, Inv, out var x)) s(x); }, Default = g().ToString("R", Inv) });
        static void S(string k, Func<string> g, Action<string> s) => _all.Add(new Entry { Key = k, Get = () => (g() ?? "").Replace(";", "").Replace("=", ""), Set = s, Default = g() ?? "" });

        // ------------------------------------------------------------------ the list (defaults = values at start-up, before loading)

        static void Register()
        {
            // Cheats
            B("god.buildings", () => Cheats.NoBuildingDamage, v => Cheats.NoBuildingDamage = v);
            B("god.units", () => Cheats.NoUnitDamage, v => Cheats.NoUnitDamage = v);
            B("god.build", () => Cheats.FreeBuild, v => Cheats.FreeBuild = v);
            B("god.shop", () => Cheats.FreeShopBuy, v => Cheats.FreeShopBuy = v);
            B("god.travel", () => Cheats.TravelAnywhere, v => Cheats.TravelAnywhere = v);
            B("free.everything", () => Cheats.FreeEverything, v => Cheats.FreeEverything = v);
            B("free.play", () => Cheats.FreePlay, v => Cheats.FreePlay = v);
            B("coop", () => Cheats.CoopSynergies, v => Cheats.CoopSynergies = v);
            B("coop.ui", () => Cheats.CoopUi, v => Cheats.CoopUi = v);
            B("relic.pickup", () => Cheats.RelicPickupEffect, v => Cheats.RelicPickupEffect = v);
            D("belt", () => Cheats.BeltSpeed, v => Cheats.BeltSpeed = (float)Math.Max(0.01, v));
            B("autoplay", () => Cheats.Autoplay, v => Cheats.Autoplay = v);
            I("autoplay.lane", () => Cheats.AutoplayLaneMode, v => Cheats.AutoplayLaneMode = Math.Clamp(v, 0, 2));
            B("nuke.spare", () => Cheats.NukeSparesYards, v => Cheats.NukeSparesYards = v);
            I("elite.count", () => Cheats.EliteCount, v => Cheats.EliteCount = Math.Clamp(v, 1, 50));
            // Events
            B("events.gambles", () => EventForce.Gambles, v => EventForce.Gambles = v);
            B("events.once", () => EventForce.Once, v => EventForce.Once = v);
            // Modes
            I("cond.mode", () => Modes.CondMode, v => Modes.CondMode = Math.Clamp(v, 0, 2));
            I("cond.min", () => Modes.RandMin, v => Modes.RandMin = Math.Max(0, v));
            I("cond.max", () => Modes.RandMax, v => Modes.RandMax = Math.Max(0, v));
            B("cond.dupes", () => Modes.AllowDupes, v => Modes.AllowDupes = v);
            B("cond.boss", () => Modes.IncludeBoss, v => Modes.IncludeBoss = v);
            S("cond.list", () => string.Join(",", Modes.Picked), v => { Modes.Picked.Clear(); Modes.Picked.AddRange((v ?? "").Split(',').Where(x => x.Length > 0)); });
            B("cost.on", () => Modes.RandomCost, v => Modes.RandomCost = v);
            D("cost.min", () => Modes.CostMin, v => Modes.CostMin = Math.Max(0, v));
            D("cost.max", () => Modes.CostMax, v => Modes.CostMax = Math.Max(0, v));
            I("cost.every", () => Modes.CostEvery, v => Modes.CostEvery = Math.Max(1, v));
            // Time Rush
            B("tr.on", () => TimeRush.Enabled, v => TimeRush.Enabled = v);
            B("tr.hardcore", () => TimeRush.Hardcore, v => TimeRush.Hardcore = v);
            B("tr.pause", () => TimeRush.PauseWhenPaused, v => TimeRush.PauseWhenPaused = v);
            B("tr.fights", () => TimeRush.OnlyInFights, v => TimeRush.OnlyInFights = v);
            D("tr.start", () => TimeRush.StartSeconds, v => TimeRush.StartSeconds = Math.Max(1, v));
            S("tr.rules", TimeRush.RulesToString, TimeRush.RulesFromString);
        }

        // ------------------------------------------------------------------ saving

        /// <summary>Off (default): run settings go back to default when a run ends or a new run starts.</summary>
        public static bool KeepAfterRun;
        /// <summary>Off (default): every game launch starts with run settings at default.</summary>
        public static bool KeepBetweenLaunches;
        static ConfigEntry<string> _saved;
        static ConfigEntry<bool> _keep, _keepLaunch;
        static bool _usedInRun;
        static string _defaults;
        static string _lastSaved;
        static float _checkAt;

        public static string Serialize() => string.Join(";", _all.Select(e => e.Key + "=" + e.Get()));

        public static void Apply(string data)
        {
            if (string.IsNullOrEmpty(data)) return;
            var map = data.Split(';').Select(p => p.Split(new[] { '=' }, 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
            foreach (var e in _all)
                if (map.TryGetValue(e.Key, out var v)) { try { e.Set(v); } catch { } }
        }

        /// <summary>Co-op: every setting except the modes (battlefield conditions, random cost, Time Rush) back to default.</summary>
        public static void ResetCheats()
        {
            foreach (var e in _all)
            {
                if (e.Key.StartsWith("cond.") || e.Key.StartsWith("cost.") || e.Key.StartsWith("tr.")) continue;
                try { e.Set(e.Default); } catch { }
            }
            EventForce.Relic = null; EventForce.Card = null; EventForce.DeckCard = null;
        }

        public static void ApplyDefaults()
        {
            foreach (var e in _all) { try { e.Set(e.Default); } catch { } }
            EventForce.Relic = null; EventForce.Card = null; EventForce.DeckCard = null;
        }

        /// <summary>Call first, before anything loads saved values: the defaults are taken from the untouched settings.</summary>
        public static void Init()
        {
            TimeRush.RulesFromString("");   // the default rule list
            Register();
            _defaults = Serialize();
        }

        /// <summary>Call after Cheats / Modes / TimeRush have loaded their own values.</summary>
        public static void Load(ConfigFile cfg)
        {
            _saved = cfg.Bind("RunSettings", "Current", "", "All run settings (written by the menu).");
            _keep = cfg.Bind("RunSettings", "DoNotClearAfterRun", false, "Keep run settings when a run ends or a new run starts.");
            _keepLaunch = cfg.Bind("RunSettings", "KeepBetweenGameLaunches", false, "Keep run settings when the game is closed and opened again.");
            KeepAfterRun = _keep.Value; KeepBetweenLaunches = _keepLaunch.Value;
            if (KeepBetweenLaunches) Apply(_saved.Value);
            else ApplyDefaults();
            _lastSaved = Serialize();
            LoadPresets();
        }

        public static void SetKeepAfterRun(bool v) { KeepAfterRun = v; _keep.Value = v; }
        public static void SetKeepBetweenLaunches(bool v) { KeepBetweenLaunches = v; _keepLaunch.Value = v; if (v) { _lastSaved = Serialize(); _saved.Value = _lastSaved; } }

        public static bool AtDefaults => Serialize() == _defaults;

        /// <summary>Every couple of seconds: save if anything changed.</summary>
        public static void Tick()
        {
            if (Game.Clock < _checkAt) return;
            _checkAt = Game.Clock + 2f;
            string now = Serialize();
            if (Game.InRun && now != _defaults) _usedInRun = true;
            if (now == _lastSaved) return;
            _lastSaved = now;
            try { _saved.Value = now; } catch { }
        }

        /// <summary>GameDirector.EndRun: record the time, then put every run setting back to default (unless kept).</summary>
        public static void OnRunEnded(bool victory)
        {
            TimeRush.OnRunEnded(victory);
            Trials.OnRunEnded(victory);
            if (KeepAfterRun) return;
            _usedInRun = false;
            if (AtDefaults) return;
            ApplyDefaults();
            Modes.PendingToast = "Run over: all run settings were reset (Options tab: \"Keep run settings after a run\" to keep them).";
            Plugin.Logger.LogInfo("[Settings] Run ended; run settings reset to defaults.");
        }

        /// <summary>
        /// A new run is starting. If settings were in use during an earlier run (for example that run was abandoned by
        /// starting a new one, so it never "ended"), they go back to default. Settings changed since then, on the menus
        /// before this run, are kept.
        /// </summary>
        public static void OnNewRunStarting()
        {
            bool used = _usedInRun || (Game.InRun && !AtDefaults);
            _usedInRun = false;
            if (KeepAfterRun || !used || AtDefaults) return;
            ApplyDefaults();
            Modes.PendingToast = "New run: all run settings were reset (Options tab: \"Keep run settings after a run\" to keep them).";
            Plugin.Logger.LogInfo("[Settings] New run; settings from the last run reset to defaults.");
        }

        // ------------------------------------------------------------------ presets

        public static readonly SortedDictionary<string, string> Presets = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static string PresetPath => System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "CatMenu_presets.txt");

        static void LoadPresets()
        {
            try
            {
                if (!System.IO.File.Exists(PresetPath)) return;
                foreach (var l in System.IO.File.ReadAllLines(PresetPath))
                {
                    int t = l.IndexOf('\t');
                    if (t > 0) Presets[l.Substring(0, t)] = l.Substring(t + 1);
                }
            }
            catch (Exception e) { Game.Warn("Load presets", e); }
        }

        static void SavePresets()
        {
            try { System.IO.File.WriteAllLines(PresetPath, Presets.Select(kv => kv.Key + "\t" + kv.Value)); }
            catch (Exception e) { Game.Warn("Save presets", e); }
        }

        public static string SavePreset(string name)
        {
            name = (name ?? "").Replace("\t", " ").Trim();
            if (name.Length == 0) return "Type a name for the preset first.";
            bool existed = Presets.ContainsKey(name);
            Presets[name] = Serialize();
            SavePresets();
            return existed ? $"Preset \"{name}\" updated." : $"Preset \"{name}\" saved.";
        }

        public static string LoadPreset(string name)
        {
            if (!Presets.TryGetValue(name, out var data)) return "That preset is gone.";
            bool hardcoreOn = TimeRush.Enabled && TimeRush.Hardcore && Game.InRun;
            ApplyDefaults();
            Apply(data);
            if (hardcoreOn && !TimeRush.Enabled) { TimeRush.Enabled = true; return $"Loaded \"{name}\" (Hardcore Time Rush stays on for this run)."; }
            return $"Loaded preset \"{name}\".";
        }

        public static string DeletePreset(string name)
        {
            if (!Presets.Remove(name)) return "That preset is gone.";
            SavePresets();
            return $"Deleted preset \"{name}\".";
        }

        /// <summary>Short summary of what a preset turns on.</summary>
        public static string Summary(string data)
        {
            var map = (data ?? "").Split(';').Select(p => p.Split(new[] { '=' }, 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
            var on = new List<string>();
            void F(string k, string label) { if (map.TryGetValue(k, out var v) && v == "1") on.Add(label); }
            F("god.buildings", "god"); F("free.everything", "everything free"); F("free.play", "free play"); F("coop", "co-op");
            F("autoplay", "autoplay"); F("cost.on", "random cost"); F("tr.on", "Time Rush"); F("tr.hardcore", "hardcore");
            if (map.TryGetValue("cond.mode", out var cm) && cm != "0") on.Add(cm == "1" ? "random conditions" : "condition list");
            if (map.TryGetValue("belt", out var b) && b != "1") on.Add("belt x" + b);
            return on.Count == 0 ? "everything normal" : string.Join(", ", on);
        }
    }
}
