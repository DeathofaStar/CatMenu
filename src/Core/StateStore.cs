using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using BepInEx;

namespace CatMenu.Core
{
    public sealed class RuntimeStateDocument
    {
        public int SchemaVersion { get; set; } = 1;
        public Dictionary<string, double> RunTimers { get; set; } = new Dictionary<string, double>();
        public Dictionary<string, int> SteadyClockLevels { get; set; } = new Dictionary<string, int>();
        public Dictionary<string, int> OverhaulTiers { get; set; } = new Dictionary<string, int>();
        public Dictionary<string, Dictionary<int, AssignedNodeConditions>> MapConditions { get; set; }
            = new Dictionary<string, Dictionary<int, AssignedNodeConditions>>();
    }

    public sealed class AssignedNodeConditions
    {
        public List<string> Conditions { get; set; } = new List<string>();
        public string OriginalConditionId { get; set; }
    }

    public sealed class PresetsDocument
    {
        public int SchemaVersion { get; set; } = 1;
        public SortedDictionary<string, string> Presets { get; set; }
            = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class TrialsDocument
    {
        public int SchemaVersion { get; set; } = 1;
        public int MenuLockLevel { get; set; }
        public Dictionary<string, int> RunTrialLevels { get; set; } = new Dictionary<string, int>();
        public Dictionary<string, int> BestBeatenByRace { get; set; } = new Dictionary<string, int>();
        public Dictionary<string, int> SavedPickByRace { get; set; } = new Dictionary<string, int>();
    }

    /// <summary>
    /// Atomic write-temp-rename schema-versioned JSON store for CatMenu human config state,
    /// with automatic one-time migration from legacy ProcessionDevMenu_* and CatMenu_*.txt TSV files.
    /// </summary>
    public static class StateStore
    {
        private static readonly object Sync = new object();
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        public static string ConfigDir => Paths.ConfigPath;
        public static string StateJsonPath => Path.Combine(ConfigDir, "CatMenu_state.json");
        public static string PresetsJsonPath => Path.Combine(ConfigDir, "CatMenu_presets.json");
        public static string TrialsJsonPath => Path.Combine(ConfigDir, "CatMenu_trials.json");

        public static RuntimeStateDocument State { get; private set; } = new RuntimeStateDocument();
        public static PresetsDocument Presets { get; private set; } = new PresetsDocument();
        public static TrialsDocument Trials { get; private set; } = new TrialsDocument();

        public static void InitializeAndMigrate()
        {
            lock (Sync)
            {
                Directory.CreateDirectory(ConfigDir);
                RenameLegacyProcessionDevMenuFiles();

                State = LoadOrDefault<RuntimeStateDocument>(StateJsonPath);
                Presets = LoadOrDefault<PresetsDocument>(PresetsJsonPath);
                Trials = LoadOrDefault<TrialsDocument>(TrialsJsonPath);

                bool migratedState = MigrateLegacyStateTsvFiles();
                bool migratedPresets = MigrateLegacyPresetsTsv();
                bool migratedTrials = MigrateLegacyTrialsTsv();

                if (migratedState) SaveState();
                if (migratedPresets) SavePresets();
                if (migratedTrials) SaveTrials();
            }
        }

        public static void SaveState()
        {
            if (SaveRealmManager.IsAiIsolated) return; // Never pollute human state store during AI Vault runs
            lock (Sync)
            {
                try { AiVaultStore.AtomicWriteText(StateJsonPath, JsonSerializer.Serialize(State, JsonOpts)); }
                catch (Exception ex) { Plugin.LogWarn("StateStore.SaveState", ex); }
            }
        }

        public static void SavePresets()
        {
            lock (Sync)
            {
                try { AiVaultStore.AtomicWriteText(PresetsJsonPath, JsonSerializer.Serialize(Presets, JsonOpts)); }
                catch (Exception ex) { Plugin.LogWarn("StateStore.SavePresets", ex); }
            }
        }

        public static void SaveTrials()
        {
            if (SaveRealmManager.IsAiIsolated) return; // AI Vault runs never alter human modded Trial unlocks
            lock (Sync)
            {
                try { AiVaultStore.AtomicWriteText(TrialsJsonPath, JsonSerializer.Serialize(Trials, JsonOpts)); }
                catch (Exception ex) { Plugin.LogWarn("StateStore.SaveTrials", ex); }
            }
        }

        public static void RenameLegacyProcessionDevMenuFiles()
        {
            try
            {
                string cfg = ConfigDir;
                if (!Directory.Exists(cfg)) return;

                void SafeMove(string from, string to)
                {
                    try
                    {
                        if (File.Exists(from) && !File.Exists(to)) File.Move(from, to);
                        else if (Directory.Exists(from) && !Directory.Exists(to)) Directory.Move(from, to);
                    }
                    catch { }
                }

                SafeMove(Path.Combine(cfg, "dev.local.procession.devmenu.cfg"), Path.Combine(cfg, "CatMenu.cfg"));
                foreach (string f in Directory.GetFiles(cfg, "ProcessionDevMenu_*"))
                {
                    string suffix = Path.GetFileName(f).Substring("ProcessionDevMenu_".Length);
                    SafeMove(f, Path.Combine(cfg, "CatMenu_" + suffix));
                }
                SafeMove(Path.Combine(Paths.BepInExRootPath, "ProcessionDevMenu_dump"), Path.Combine(Paths.BepInExRootPath, "CatMenu_dump"));
            }
            catch { }
        }

        private static T LoadOrDefault<T>(string path) where T : new()
        {
            try
            {
                if (File.Exists(path))
                {
                    var doc = JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOpts);
                    if (doc != null) return doc;
                }
            }
            catch (Exception ex) { Plugin.LogWarn("StateStore.Load " + Path.GetFileName(path), ex); }
            return new T();
        }

        private static bool MigrateLegacyStateTsvFiles()
        {
            bool changed = false;
            string timerTxt = Path.Combine(ConfigDir, "CatMenu_timer.txt");
            if (File.Exists(timerTxt) && State.RunTimers.Count == 0)
            {
                foreach (string line in SafeLines(timerTxt))
                {
                    var p = line.Split('\t');
                    if (p.Length == 2 && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                    {
                        State.RunTimers[p[0]] = v;
                        changed = true;
                    }
                }
            }

            string latticeTxt = Path.Combine(ConfigDir, "CatMenu_lattice.txt");
            if (File.Exists(latticeTxt) && State.SteadyClockLevels.Count == 0)
            {
                foreach (string line in SafeLines(latticeTxt))
                {
                    var p = line.Split('\t');
                    if (p.Length == 2 && int.TryParse(p[1], out int lv))
                    {
                        State.SteadyClockLevels[p[0]] = lv;
                        changed = true;
                    }
                }
            }

            string overhaulsTxt = Path.Combine(ConfigDir, "CatMenu_overhauls.txt");
            if (File.Exists(overhaulsTxt) && State.OverhaulTiers.Count == 0)
            {
                foreach (string line in SafeLines(overhaulsTxt))
                {
                    var p = line.Split('\t');
                    if (p.Length == 2 && int.TryParse(p[1], out int tier))
                    {
                        State.OverhaulTiers[p[0]] = tier;
                        changed = true;
                    }
                }
            }

            string condTxt = Path.Combine(ConfigDir, "CatMenu_conditions.txt");
            if (File.Exists(condTxt) && State.MapConditions.Count == 0)
            {
                foreach (string line in SafeLines(condTxt))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 3 && int.TryParse(p[1], out int nodeId))
                    {
                        if (!State.MapConditions.TryGetValue(p[0], out var map))
                            State.MapConditions[p[0]] = map = new Dictionary<int, AssignedNodeConditions>();
                        map[nodeId] = new AssignedNodeConditions
                        {
                            Conditions = p[2].Split(',').Where(x => x.Length > 0).ToList(),
                            OriginalConditionId = p.Length >= 4 && p[3].Length > 0 ? p[3] : null
                        };
                        changed = true;
                    }
                }
            }
            return changed;
        }

        private static bool MigrateLegacyPresetsTsv()
        {
            string presetsTxt = Path.Combine(ConfigDir, "CatMenu_presets.txt");
            if (!File.Exists(presetsTxt) || Presets.Presets.Count > 0) return false;
            bool changed = false;
            foreach (string line in SafeLines(presetsTxt))
            {
                int t = line.IndexOf('\t');
                if (t > 0)
                {
                    Presets.Presets[line.Substring(0, t)] = line.Substring(t + 1);
                    changed = true;
                }
            }
            return changed;
        }

        private static bool MigrateLegacyTrialsTsv()
        {
            string trialsTxt = Path.Combine(ConfigDir, "CatMenu_trials.txt");
            if (!File.Exists(trialsTxt) || (Trials.RunTrialLevels.Count > 0 || Trials.BestBeatenByRace.Count > 0))
                return false;
            bool changed = false;
            foreach (string line in SafeLines(trialsTxt))
            {
                var p = line.Split('\t');
                if (p.Length != 2 || !int.TryParse(p[1], out int lv)) continue;
                string k = p[0];
                if (k == "#menu-lock") Trials.MenuLockLevel = lv;
                else if (k.StartsWith("best|", StringComparison.Ordinal)) Trials.BestBeatenByRace[k.Substring(5)] = lv;
                else if (k.StartsWith("pick|", StringComparison.Ordinal)) Trials.SavedPickByRace[k.Substring(5)] = lv;
                else Trials.RunTrialLevels[k] = lv;
                changed = true;
            }
            return changed;
        }

        private static IEnumerable<string> SafeLines(string path)
        {
            try { return File.ReadAllLines(path); }
            catch { return Array.Empty<string>(); }
        }
    }
}
