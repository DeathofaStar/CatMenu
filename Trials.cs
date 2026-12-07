using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using TugOfWar.Map;

namespace ProcessionDevMenu
{
    /// <summary>
    /// Modded trials 11-13. They stack on top of the game's Trial 10: the game itself only ever sees a normal
    /// Trial 10 run, so saves stay 100% vanilla. Which runs are modded (and at what level) is kept in the mod's own
    /// file, never in the game's save.
    /// </summary>
    public static class Trials
    {
        public const int VanillaMax = 10;
        public static readonly int[] Levels = { 11, 12, 13 };

        public static string Name(int level) => level switch
        {
            11 => "11 - The Quickening",
            12 => "12 - Unreliable Workers",
            13 => "13 - Insanity",
            _ => level <= 0 ? "None" : level.ToString()
        };

        public static string Description(int level) => level switch
        {
            11 => "Time Attack is enabled. Time Attack forces you to finish the game within the allotted time limit (20 minutes). " +
                  "Time does not tick down outside combats. Failure to complete the run by the limit results in a loss! Bonus time can be earned.",
            12 => "Your building and card supply costs are randomized between 50% and 200% cost every 3 plays.",
            13 => "Your time always ticks down, regardless of if you are in a fight or not. Elites randomly replace normal fights, " +
                  "and all encounters have at least one battlefield condition, and can have multiple.",
            _ => ""
        };

        // ------------------------------------------------------------------ state

        /// <summary>The current run's modded trial (0 = not a modded run).</summary>
        public static int Level
        {
            get
            {
                var id = Game.CurrentRunId;
                if (string.IsNullOrEmpty(id) || Game.Run == null) return 0;
                return _runs.TryGetValue(id, out var l) ? l : 0;
            }
        }

        public static bool TimeAttack => Level >= 11;
        public static bool RandomCost => Level >= 12;

        /// <summary>The modded trial the run being started gets (set from the game's own trial picker).</summary>
        public static int Pending;

        static readonly Dictionary<string, int> _runs = new Dictionary<string, int>();
        static string FilePath => System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "CatMenu_trials.txt");
        static bool _newRunPending;

        public static void Load(ConfigFile cfg)
        {
            try
            {
                if (System.IO.File.Exists(FilePath))
                    foreach (var l in System.IO.File.ReadAllLines(FilePath))
                    {
                        var p = l.Split('\t');
                        if (p.Length == 2 && int.TryParse(p[1], out var lv)) _runs[p[0]] = lv;
                    }
                LockLevel = _runs.TryGetValue(LockKey, out var lk) ? lk : 0;
            }
            catch (Exception e) { Game.Warn("Load trials", e); }
        }

        static void Save()
        {
            try { System.IO.File.WriteAllLines(FilePath, _runs.Select(kv => kv.Key + "\t" + kv.Value)); }
            catch (Exception e) { Game.Warn("Save trials", e); }
        }

        /// <summary>Highest modded trial beaten with this race (10 if none).</summary>
        /// <summary>The trial last picked for this race on race select (0 = none yet).</summary>
        /// <summary>Key for the modded co-op progression (the host's).</summary>
        public const string CoopKey = "coop";

        static readonly HashSet<string> _seen = new HashSet<string>();

        /// <summary>
        /// Co-op: a fresh run that appears while the lobby says a modded trial was picked is tagged with it (host and
        /// guest alike; the guest reads the host's pick from the lobby).
        /// </summary>
        static void TagCoopRun()
        {
            string id = Game.CurrentRunId;
            if (string.IsNullOrEmpty(id) || !_seen.Add(id) || _runs.ContainsKey(id)) return;
            int want = Coop.StartingModTrial;
            if (want <= VanillaMax) return;
            var r = Game.Run;
            int act = 9, floor = 9;
            try { act = r.CurrentAct; floor = r.CurrentFloor; } catch { }
            if (act > 1 || floor > 1) return;   // an older run being continued, not one starting now
            _runs[id] = want;
            Save();
            Modes.Rerolled();
            Modes.PendingToast = $"Trial {Name(want)} - MODDED (co-op)";
            Plugin.Logger.LogInfo($"[Trials] Co-op run {id} is modded Trial {want}.");
        }

        public static int SavedPick(string raceId) => _runs.TryGetValue("pick|" + (raceId ?? ""), out var p) ? p : 0;

        public static void SetSavedPick(string raceId, int level)
        {
            if (string.IsNullOrEmpty(raceId) || SavedPick(raceId) == level) return;
            _runs["pick|" + raceId] = level;
            Save();
        }

        public static int BestBeaten(string raceId)
        {
            return _runs.TryGetValue("best|" + (raceId ?? ""), out var b) ? b : VanillaMax;
        }

        /// <summary>Run over: a won modded trial unlocks the next one for that race.</summary>
        public static void OnRunEnded(bool victory)
        {
            int lv = Level;
            if (!victory || lv <= VanillaMax) return;
            string race = "";
            try { race = Coop.InCoop ? CoopKey : TrialsUi_RaceOf(); } catch { }
            string k = "best|" + race;
            if (BestBeaten(race) < lv) { _runs[k] = lv; Save(); Modes.PendingToast = $"Trial {Name(lv)} beaten!"; }
        }

        static string TrialsUi_RaceOf() { var r = Game.Run; return r == null ? "" : r.Race.RaceId; }

        public static bool IsModdedRun(string runId) => !string.IsNullOrEmpty(runId) && _runs.TryGetValue(runId, out var l) && l > VanillaMax;
        public static int LevelOf(string runId) => runId != null && _runs.TryGetValue(runId, out var l) ? l : 0;

        /// <summary>GameDirector.StartNewRun / StartCustomRun prefix.</summary>
        public static void OnNewRunStarting() { _newRunPending = true; }

        /// <summary>Main loop: tag the brand-new run with the pending modded trial (only on Trial 10).</summary>
        // ------------------------------------------------------------ menu lock

        const string LockKey = "#menu-lock";

        /// <summary>
        /// The modded trial whose rules the menu is locked to. Set by the run being played; it stays after the run ends
        /// and only drops when a run below that trial is started or continued.
        /// </summary>
        public static int LockLevel { get; private set; }

        static void UpdateLock()
        {
            if (Game.Run != null && !_newRunPending)
            {
                int l = Level;
                if (l != LockLevel)
                {
                    int old = LockLevel;
                    LockLevel = l;
                    _runs[LockKey] = l;
                    Save();
                    Release(old, l);
                    Plugin.Logger.LogInfo($"[Trials] Menu lock {old} -> {l}");
                }
            }
            Enforce();
        }

        /// <summary>Makes the menu's own Random cost / Time Rush settings match the trial, every frame while locked.</summary>
        static void Enforce()
        {
            int l = LockLevel;
            if (l >= 12)
            {
                Modes.RandomCost = true;
                Modes.CostMin = 0.5;
                Modes.CostMax = 2.0;
                if (Modes.CostEvery != 3) { Modes.CostEvery = 3; Modes.PlaysLeft = Math.Min(Modes.PlaysLeft, 3); }
            }
            if (l >= 11)
            {
                TimeRush.Enabled = true;
                TimeRush.Hardcore = true;
                TimeRush.PauseWhenPaused = true;
                TimeRush.StartSeconds = TimeAttackStart;
                TimeRush.OnlyInFights = l < 13;
                if (!SameRules())
                {
                    TimeRush.Rules.Clear();
                    foreach (var r in TimeRules)
                        TimeRush.Rules.Add(new TimeRush.Rule { Type = r.Type, On = r.On, Seconds = r.Seconds, Under = r.Under, UnderSeconds = r.UnderSeconds, OnlyRaise = r.OnlyRaise });
                }
            }
        }

        static bool SameRules()
        {
            var a = TimeRush.Rules;
            if (a.Count != TimeRules.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                var x = a[i]; var y = TimeRules[i];
                if (x.Type != y.Type || x.On != y.On || x.Seconds != y.Seconds || x.Under != y.Under || x.OnlyRaise != y.OnlyRaise) return false;
            }
            return true;
        }

        /// <summary>The lock dropped: switch off what the trial had switched on.</summary>
        static void Release(int oldLevel, int newLevel)
        {
            try
            {
                if (oldLevel >= 12 && newLevel < 12) Modes.RandomCost = false;
                if (oldLevel >= 11 && newLevel < 11) { TimeRush.ResetOptions(); TimeRush.Enabled = false; TimeRush.Hardcore = false; }
            }
            catch (Exception e) { Game.Warn("Trial unlock", e); }
        }

        public static void Tick()
        {
            try { UpdateLock(); } catch (Exception e) { Game.Warn("Trial lock", e); }
            if (Coop.InCoop) { try { TagCoopRun(); } catch (Exception e) { Game.Warn("Co-op trial tag", e); } }
            if (!_newRunPending) return;
            var r = Game.Run;
            if (r == null || string.IsNullOrEmpty(Game.CurrentRunId)) return;
            _newRunPending = false;
            int want = Pending;
            Pending = 0;
            if (want <= VanillaMax) return;
            int trial = 0;
            try { trial = r.TrialLevel; } catch { }
            if (trial < VanillaMax) { Plugin.Logger.LogWarning($"[Trials] Wanted modded Trial {want} but the run is Trial {trial}."); return; }
            _runs[Game.CurrentRunId] = want;
            Save();
            Modes.Rerolled();
            Modes.PendingToast = $"Trial {Name(want)} - MODDED";
            Plugin.Logger.LogInfo($"[Trials] Run {Game.CurrentRunId} is modded Trial {want}.");
        }

        // ------------------------------------------------------------------ Trial 11: Time Attack

        public const double TimeAttackStart = 20 * 60;

        public static readonly List<TimeRush.Rule> TimeRules = new List<TimeRush.Rule>
        {
            new TimeRush.Rule { Type = TimeRush.Kind.Elite, On = true, Seconds = 5 * 60 },
            new TimeRush.Rule { Type = TimeRush.Kind.PerCondition, On = true, Seconds = 3 * 60 },
            new TimeRush.Rule { Type = TimeRush.Kind.Skirmish, On = true, Seconds = 60 },
            new TimeRush.Rule { Type = TimeRush.Kind.ResetAct, On = true, Seconds = 10 * 60, OnlyRaise = true },
        };

        // ------------------------------------------------------------------ Trial 13: conditions and hidden elites

        /// <summary>How many battlefield conditions a Trial 13 encounter gets.</summary>
        public static int ConditionCount(bool elite, int act, Random rng)
        {
            act = Math.Max(1, act);
            if (elite) return rng.Next(2, (act >= 3 ? 5 : act == 2 ? 4 : 3) + 1);
            return act >= 3 ? 2 : 1;
        }

        /// <summary>Path distance (in map steps) under which two elites are not allowed. 2 = never next to each other.</summary>
        public const int MinEliteGap = 2;
        public const double HiddenEliteChance = 0.35;

        static readonly HashSet<int> _hidden = new HashSet<int>();
        static string _hiddenKey = "";

        public static bool IsHiddenElite(MapNode n)
        {
            try { return n != null && _hidden.Contains(n.Id); } catch { return false; }
        }

        /// <summary>
        /// Picks which normal fights are secretly elites. Uses the map's own seed, so it's the same every time you
        /// load the run (nothing is written to the save until the fight actually starts).
        /// </summary>
        public static void PlaceHiddenElites(TugOfWar.Run.RunState r)
        {
            string key;
            try { key = Game.CurrentRunId + "|" + r.MapSeed + "|" + r.CurrentAct; } catch { return; }
            if (key == _hiddenKey) return;
            _hiddenKey = key;
            _hidden.Clear();
            if (Level < 13) return;
            try
            {
                var map = r.Map;
                var nodes = new Dictionary<int, MapNode>();
                foreach (var n in map.Nodes) if (n != null) nodes[n.Id] = n;
                var adj = nodes.Keys.ToDictionary(k => k, k => new List<int>());
                foreach (var n in nodes.Values)
                    if (n.NextNodeIds != null)
                        foreach (var nx in n.NextNodeIds)
                            if (adj.ContainsKey(nx)) { adj[n.Id].Add(nx); adj[nx].Add(n.Id); }

                var elites = new HashSet<int>(nodes.Values.Where(n => n.Type == NodeType.Elite).Select(n => n.Id));
                bool TooClose(int id)
                {
                    var seen = new HashSet<int> { id };
                    var frontier = new List<int> { id };
                    for (int d = 1; d < MinEliteGap + 1 && frontier.Count > 0; d++)
                    {
                        var next = new List<int>();
                        foreach (var f in frontier)
                            foreach (var nb in adj[f])
                                if (seen.Add(nb)) { if (elites.Contains(nb)) return true; next.Add(nb); }
                        frontier = next;
                    }
                    return false;
                }

                int seed;
                unchecked { seed = r.MapSeed * 31 + r.CurrentAct * 7919 + 13; }
                var rng = new Random(seed);
                var visited = new HashSet<int>();
                try { foreach (var v in r.VisitedNodeIds) visited.Add(v); } catch { }
                var candidates = nodes.Values.Where(n => n.Type == NodeType.Skirmish && n.Floor > 0 && !visited.Contains(n.Id) && n.Id != r.CurrentNodeId)
                                             .OrderBy(n => n.Floor).ThenBy(n => n.Column).ToList();
                foreach (var n in candidates)
                {
                    double roll = rng.NextDouble();
                    if (roll >= HiddenEliteChance || TooClose(n.Id)) continue;
                    _hidden.Add(n.Id);
                    elites.Add(n.Id);
                }
                Plugin.Logger.LogInfo($"[Trials] {_hidden.Count} normal fights are secretly elites this act.");
            }
            catch (Exception e) { Game.Warn("Hidden elites", e); }
        }

        /// <summary>StartBattle prefix: a hidden elite becomes a real elite the moment the fight starts.</summary>
        public static void RevealIfHidden(MapNode node)
        {
            if (!IsHiddenElite(node)) return;
            try
            {
                node.Type = NodeType.Elite;
                int pool = 1;
                try { pool = Math.Max(1, MapGenerator.ElitePoolSize); } catch { }
                node.EliteVariant = new Random().Next(pool);
                _hidden.Remove(node.Id);
                Modes.PendingToast = "It's an ELITE fight!";
                Plugin.Logger.LogInfo($"[Trials] Hidden elite revealed at tile {node.Id}.");
            }
            catch (Exception e) { Game.Warn("Reveal elite", e); }
        }
    }
}
