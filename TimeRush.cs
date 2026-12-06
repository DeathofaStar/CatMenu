using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using TugOfWar.Map;

namespace ProcessionDevMenu
{
    /// <summary>
    /// Time Rush: a countdown for the whole run. At 0 you lose. Every rule (bonus time for wins, conditions,
    /// resets per act / floor, "only if under X") is its own building block that can be switched on or off
    /// separately, and they all add up.
    /// </summary>
    public static class TimeRush
    {
        public enum Kind { ResetAct, ResetFloor, Skirmish, Elite, Boss, PerCondition, AnyFight }

        public static readonly string[] KindNames =
        {
            "Reset at Each New Act", "Reset at Each New Floor", "Bonus: Clear a Normal Encounter", "Bonus: Clear an Elite Encounter",
            "Bonus: Clear a Boss Encounter", "Bonus: Battlefield Conditions", "Bonus: Clear Any Encounter"
        };

        public class Rule
        {
            public Kind Type;
            public bool On = true;
            public double Seconds = 60;
            public bool Under;               // reset: only if the act/floor took less than this; bonus: only if the fight did
            public double UnderSeconds = 300;
            public bool OnlyRaise = true;    // reset rules: never lower the timer
            public bool IsReset => Type == Kind.ResetAct || Type == Kind.ResetFloor;
            public string Title => KindNames[(int)Type];
        }

        // ------------------------------------------------------------------ settings (saved by Settings.cs)
        public static bool Enabled, Hardcore, PauseWhenPaused = true, OnlyInFights;
        public static double StartSeconds = 900;
        public static double Remaining;
        static double _full = 900;          // what counts as 100% for the timer colour

        public static readonly List<Rule> Rules = new List<Rule>();

        public static List<Rule> DefaultRules() => new List<Rule>
        {
            new Rule { Type = Kind.ResetAct, On = false, Seconds = 900 },
            new Rule { Type = Kind.ResetFloor, On = false, Seconds = 300 },
            new Rule { Type = Kind.Skirmish, On = false, Seconds = 30 },
            new Rule { Type = Kind.Elite, On = false, Seconds = 90 },
            new Rule { Type = Kind.Boss, On = false, Seconds = 300 },
            new Rule { Type = Kind.PerCondition, On = false, Seconds = 45 },
        };

        public static string RulesToString()
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            return string.Join("|", Rules.Select(r => $"{(int)r.Type},{(r.On ? 1 : 0)},{r.Seconds.ToString(inv)},{(r.Under ? 1 : 0)},{r.UnderSeconds.ToString(inv)},{(r.OnlyRaise ? 1 : 0)}"));
        }

        public static void RulesFromString(string s)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var list = new List<Rule>();
            foreach (var part in (s ?? "").Split('|'))
            {
                var f = part.Split(',');
                if (f.Length < 6 || !int.TryParse(f[0], out int k) || k < 0 || k >= KindNames.Length) continue;
                var r = new Rule { Type = (Kind)k, On = f[1] == "1", Under = f[3] == "1", OnlyRaise = f[5] == "1" };
                double.TryParse(f[2], System.Globalization.NumberStyles.Float, inv, out r.Seconds);
                double.TryParse(f[4], System.Globalization.NumberStyles.Float, inv, out r.UnderSeconds);
                list.Add(r);
            }
            Rules.Clear();
            Rules.AddRange(list.Count > 0 || !string.IsNullOrEmpty(s) ? list : DefaultRules());
        }

        public static void Load(ConfigFile cfg)
        {
            if (Rules.Count == 0) Rules.AddRange(DefaultRules());
            _fastest = cfg.Bind("TimeRush", "FastestClear", 0.0, "Fastest cleared run in seconds (0 = none yet).");
            _fastestWhen = cfg.Bind("TimeRush", "FastestClearInfo", "", "When / how the fastest run was cleared.");
            _showClockCfg = cfg.Bind("TimeRush", "ShowRunClockWhenOff", false, "Show a run clock at the top when Time Rush is off.");
            ShowRunClock = _showClockCfg.Value;
            LoadTimes();
        }

        public static void Changed() { }   // Settings.cs notices every change on its own

        // ------------------------------------------------------------------ the timer for each run (survives reloads)

        static readonly Dictionary<string, double> _times = new Dictionary<string, double>();
        static string TimesPath => System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "ProcessionDevMenu_timer.txt");
        static float _timesSaveAt;

        static void LoadTimes()
        {
            try
            {
                if (!System.IO.File.Exists(TimesPath)) return;
                foreach (var l in System.IO.File.ReadAllLines(TimesPath))
                {
                    var p = l.Split('\t');
                    if (p.Length == 2 && double.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) _times[p[0]] = v;
                }
            }
            catch { }
        }

        static void SaveTimes()
        {
            try { System.IO.File.WriteAllLines(TimesPath, _times.Select(kv => kv.Key + "\t" + kv.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))); } catch { }
        }

        // ------------------------------------------------------------------ ticking

        static string _run = "";
        static int _lastAct = int.MinValue, _lastFloor = int.MinValue;
        static float _lastClock;
        static bool _wasFight, _lost;
        public static double FightSeconds;      // how long the current / last fight has taken (counted time)
        public static string LastNote = "";

        public static void Tick()
        {
            float now = Game.Clock;
            float dt = Math.Clamp(now - _lastClock, 0f, 1f);
            _lastClock = now;

            var r = Game.Run;
            if (r == null) { _run = ""; _wasFight = false; return; }
            if (Game.CurrentRunId != _run || _freshPending)
            {
                if (_freshPending)
                {
                    // A brand-new run: start the timer and the run clock from scratch, whatever was saved before.
                    _freshPending = false;
                    _times.Remove(Game.CurrentRunId);
                    _times.Remove(Game.CurrentRunId + "#elapsed");
                    _times.Remove(Game.CurrentRunId + "#off");
                }
                _run = Game.CurrentRunId;
                _lost = false; _ended = false;
                _lastAct = int.MinValue; _lastFloor = int.MinValue;
                Remaining = _times.TryGetValue(_run, out var saved) ? saved : StartEff;
                Elapsed = _times.TryGetValue(_run + "#elapsed", out var el) ? el : 0;
                ActSeconds = _times.TryGetValue(_run + "#act", out var ac) ? ac : 0;
                FloorSeconds = _times.TryGetValue(_run + "#floor", out var fl) ? fl : 0;
                // Reloaded in the middle of a fight: put the clock back to how it was when that fight started.
                if (_times.TryGetValue(_run + "#fs", out var fs))
                {
                    Remaining = fs;
                    if (_times.TryGetValue(_run + "#fse", out var fse)) Elapsed = fse;
                    if (_times.TryGetValue(_run + "#fsa", out var fsa)) ActSeconds = fsa;
                    if (_times.TryGetValue(_run + "#fsf", out var fsf)) FloorSeconds = fsf;
                    ClearFightSnapshot();
                    Note($"Reloaded during a fight: timer put back to {Fmt(Remaining)} (where it was when that fight started).");
                }
                _full = Math.Max(StartEff, Remaining);
                _wasFight = false;
            }

            // fight start / end: keep a snapshot so a reload mid-fight restores the timer
            bool fightNow = Game.InFight;
            if (fightNow && !_wasFight)
            {
                FightSeconds = 0;
                _times[_run + "#fs"] = Remaining; _times[_run + "#fse"] = Elapsed;
                _times[_run + "#fsa"] = ActSeconds; _times[_run + "#fsf"] = FloorSeconds;
                SaveTimes();
            }
            // Leaving a fight does NOT drop the snapshot: Save & Quit also leaves the fight, and continuing must put the
            // timer back to the fight's start. The snapshot is only dropped once the fight is won (OnVictory).
            else if (!fightNow && _wasFight) SaveTimes();
            _wasFight = fightNow;

            // Time only passes on the campaign map or in a fight (or only in fights, if that's the setting), and not
            // while the game is paused (if that's the setting). The run clock, act / floor clocks and the countdown
            // all use the same rule. Shops, events, menus etc. don't count.
            bool counts = Counting() && !_ended;
            if (counts)
            {
                Elapsed += dt; ActSeconds += dt; FloorSeconds += dt;
                if (!On) _times[_run + "#off"] = (_times.TryGetValue(_run + "#off", out var off) ? off : 0) + dt;   // time with Time Rush off
            }
            _times[_run + "#elapsed"] = Elapsed;
            _times[_run + "#act"] = ActSeconds;
            _times[_run + "#floor"] = FloorSeconds;
            if (EventPreview.Active) return;

            // act / floor resets (tracked even while off, applied only while on)
            int act = 0, floor = 0;
            try { act = r.CurrentAct; floor = r.CurrentFloor; } catch { }
            bool newAct = _lastAct != int.MinValue && act != _lastAct;
            bool newFloor = !newAct && _lastFloor != int.MinValue && floor > _lastFloor;
            _lastAct = act; _lastFloor = floor;
            if (newAct || newFloor)
            {
                if (On)
                    foreach (var rule in RulesEff)
                        if (rule.On && ((newAct && rule.Type == Kind.ResetAct) || (newFloor && rule.Type == Kind.ResetFloor)))
                            ApplyReset(rule, newAct ? ActSeconds : FloorSeconds);
                if (newAct) ActSeconds = 0;
                FloorSeconds = 0;
            }
            if (!On) { if (now > _timesSaveAt) { _timesSaveAt = now + 5f; SaveTimes(); } return; }
            bool fight = fightNow;

            // counting down (same rule as the run clock)
            if (counts && !_lost)
            {
                // In fights the countdown follows the battle speed (1x / 2x / 3x), slowed by the Steady Clock lattice node.
                double rate = 1;
                if (fight)
                {
                    double speed = 1;
                    try { var b = Game.Fight; if (b != null) speed = b.BattleSpeed; } catch { }
                    rate = LatticeMod.TimerRate(speed);
                }
                Remaining -= dt * rate;
                if (fight) FightSeconds += dt;
                if (Remaining <= 0) { Remaining = 0; Lose("Time's up!"); }
            }

            _times[_run] = Remaining;
            if (now > _timesSaveAt) { _timesSaveAt = now + 5f; SaveTimes(); }
        }

        static void ApplyReset(Rule rule, double took)
        {
            if (rule.Under && took >= rule.UnderSeconds) { Note($"{rule.Title}: not applied, that took {Fmt(took)} (limit {Fmt(rule.UnderSeconds)})"); return; }
            double before = Remaining;
            Remaining = rule.OnlyRaise ? Math.Max(Remaining, rule.Seconds) : rule.Seconds;
            _full = Math.Max(rule.Seconds, Remaining);
            if (Math.Abs(Remaining - before) > 0.5) Note($"{rule.Title}: timer {Fmt(before)} -> {Fmt(Remaining)}");
        }

        public static double Elapsed, ActSeconds, FloorSeconds;
        static bool _freshPending;
        public static bool ShowRunClock;
        static ConfigEntry<bool> _showClockCfg;
        static float _screenCheck;
        static bool _onMap;
        static string _lastScreen = "";

        public static void SetShowRunClock(bool v) { ShowRunClock = v; try { _showClockCfg.Value = v; } catch { } }

        /// <summary>Is the campaign map the screen on show? (checked twice a second)</summary>
        public static bool OnMapScreen()
        {
            if (Game.Clock < _screenCheck) return _onMap;
            _screenCheck = Game.Clock + 0.5f;
            string name = "";
            try { name = Game.Director?.ActiveScreen?.name ?? ""; } catch { }
            if (name != _lastScreen) { _lastScreen = name; Plugin.Logger.LogInfo($"[TimeRush] Screen now: '{name}'"); }
            _onMap = name.IndexOf("Map", StringComparison.OrdinalIgnoreCase) >= 0;
            return _onMap;
        }

        /// <summary>
        /// Does time pass right now? Fights always (unless paused); the map too unless "only in fights".
        /// Trial 13: everywhere in the run, and only the pause menu in a fight stops it.
        /// </summary>
        public static bool Counting()
        {
            if (!Game.InRun) return false;
            bool fight = Game.InFight;
            if (fight)
            {
                if (PauseWhenPaused || Trials.TimeAttack)
                {
                    try { if (UnityEngine.Time.timeScale == 0f) return false; } catch { }
                    try { if (Game.Fight.IsPaused) return false; } catch { }
                }
                return true;
            }
            if (Trials.Level >= 13) return true;
            if (PauseWhenPaused) { try { if (UnityEngine.Time.timeScale == 0f) return false; } catch { } }
            return !OnlyFightsEff && OnMapScreen();
        }

        // ---- effective settings: a modded trial's Time Attack takes over while it's active
        public static bool On => Enabled || Trials.TimeAttack;
        public static bool HardcoreEff => Hardcore || Trials.TimeAttack;
        static bool OnlyFightsEff => Trials.TimeAttack ? Trials.Level < 13 : OnlyInFights;
        public static double StartEff => Trials.TimeAttack ? Trials.TimeAttackStart : StartSeconds;
        public static IEnumerable<Rule> RulesEff => Trials.TimeAttack ? Trials.TimeRules : (IEnumerable<Rule>)Rules;

        static void ClearFightSnapshot()
        {
            foreach (var k in new[] { "#fs", "#fse", "#fsa", "#fsf" }) _times.Remove(_run + k);
        }

        /// <summary>A run can set a record if Time Rush was on the whole time (a few seconds of grace at the start to switch it on).</summary>
        public const double RecordGrace = 30;
        public static bool RecordEligible => !_times.TryGetValue(Game.CurrentRunId + "#off", out var off) || off <= RecordGrace;

        /// <summary>GameDirector.StartNewRun / StartCustomRun: the next run seen is new, so the timer starts over.</summary>
        public static void OnNewRunStarting() { _freshPending = true; _paid.Clear(); FightSeconds = 0; }

        public const double DefaultStart = 900;

        public static string ResetTimeLeft()
        {
            if (Trials.TimeAttack) return "Can't change the timer during a modded trial run.";
            Remaining = StartEff; _full = StartEff; _lost = false;
            return "Time left reset to " + Fmt(StartEff) + ".";
        }

        public static string ResetOptions()
        {
            bool keepOn = Enabled && Hardcore && Game.InRun;   // never let a reset switch hardcore off mid-run
            if (!keepOn) Enabled = false;
            if (!keepOn) Hardcore = false;
            PauseWhenPaused = true; OnlyInFights = false; StartSeconds = DefaultStart;
            Rules.Clear(); Rules.AddRange(DefaultRules());
            return keepOn ? "Time Rush settings reset (Hardcore stays on for this run)." : "Time Rush settings reset to default.";
        }

        public static string ClearFastest()
        {
            try { _fastest.Value = 0; _fastestWhen.Value = ""; } catch { }
            return "Fastest cleared run record cleared.";
        }
        static bool _ended;
        static ConfigEntry<double> _fastest;
        static ConfigEntry<string> _fastestWhen;
        public static double Fastest => _fastest?.Value ?? 0;
        public static string FastestInfo => _fastestWhen?.Value ?? "";

        /// <summary>Colour fraction: 1 = full (start / last reset / highest reached).</summary>
        public static double Fraction { get { if (Remaining > _full) _full = Remaining; return _full <= 0 ? 0 : Remaining / _full; } }

        /// <summary>Called when the run ends (GameDirector.EndRun). Records the fastest clear.</summary>
        public static void OnRunEnded(bool victory)
        {
            if (_ended) return;
            _ended = true;
            if (!victory || Elapsed <= 0) return;
            if (!RecordEligible) { Note($"Run cleared in {Fmt(Elapsed)} (not a record: Time Rush wasn't on for the whole run)."); return; }
            if (Fastest <= 0 || Elapsed < Fastest)
            {
                try
                {
                    _fastest.Value = Math.Round(Elapsed, 1);
                    _fastestWhen.Value = $"{DateTime.Now:yyyy-MM-dd HH:mm}, " + (OnlyInFights ? "fight time only" : "map + fight time") + (Cheats.God || Cheats.FreeEverything || Cheats.FreePlay ? ", with cheats" : "");
                }
                catch { }
                Note($"New fastest clear: {Fmt(Elapsed)}!");
            }
        }

        static readonly HashSet<string> _paid = new HashSet<string>();

        /// <summary>GameDirector.CommitBattleVictory prefix: add every bonus that applies, all stacked together.</summary>
        /// <summary>
        /// Back to the main menu (Save &amp; Quit) or Continue: forget the live timer so the next frame reloads it from what
        /// was saved, which puts it back to the start of the fight if the run was left mid-fight.
        /// </summary>
        public static void ForgetLive()
        {
            try { if (!string.IsNullOrEmpty(_run)) SaveTimes(); } catch { }
            _run = "";
            _wasFight = false;
        }

        public static void OnVictory(MapNode node)
        {
            try { if (!string.IsNullOrEmpty(_run)) { ClearFightSnapshot(); SaveTimes(); } } catch { }
            if (!On || node == null || _lost) return;
            string key;
            try { key = Game.CurrentRunId + "|" + Game.CurrentAct + "|" + node.Id; } catch { return; }
            if (!_paid.Add(key)) return;
            NodeType t;
            try { t = node.Type; } catch { return; }
            double total = 0;
            var why = new List<string>();
            void Add(Rule rule, int times, string label)
            {
                if (!rule.On || times <= 0) return;
                if (rule.Under && FightSeconds >= rule.UnderSeconds) { why.Add($"{label}: too slow (over {Fmt(rule.UnderSeconds)})"); return; }
                double s = rule.Seconds * times;
                total += s;
                why.Add($"{label} {(s >= 0 ? "+" : "-")}{Fmt(Math.Abs(s))}");
            }
            int conds = 0;
            var list = Modes.ConditionsForNode(node);
            if (list != null && list.Count > 0) conds = list.Count;
            else { try { if (!string.IsNullOrEmpty(node.BattleConditionId)) conds = 1; } catch { } }
            foreach (var rule in RulesEff)
            {
                if (!rule.On) continue;
                switch (rule.Type)
                {
                    case Kind.Skirmish: if (t == NodeType.Skirmish) Add(rule, 1, "Normal Encounter"); break;
                    case Kind.Elite: if (t == NodeType.Elite) Add(rule, 1, "Elite Encounter"); break;
                    case Kind.Boss: if (t == NodeType.Boss) Add(rule, 1, "Boss Encounter"); break;
                    case Kind.AnyFight: Add(rule, 1, "Encounter Cleared"); break;
                    case Kind.PerCondition: Add(rule, conds, conds == 1 ? "1 Battlefield Condition" : $"{conds} Battlefield Conditions"); break;
                }
            }
            if (why.Count == 0) return;
            Remaining = Math.Max(0, Remaining + total);
            Note($"Time Rush: {string.Join(", ", why)}  (fight took {Fmt(FightSeconds)})");
        }

        static void Note(string msg)
        {
            LastNote = msg;
            Modes.PendingToast = msg;    // shown from the main loop
            Plugin.Logger.LogInfo("[TimeRush] " + msg);
        }

        /// <summary>Ends the run: surrenders the fight if you're in one, otherwise abandons the run.</summary>
        public static void Lose(string why)
        {
            if (_lost) return;
            _lost = true;
            Note(why + " The run is lost.");
            try
            {
                if (Game.InFight)
                {
                    int seat = 0;
                    try { seat = Game.Fight.LocalRunSeat; } catch { }
                    TugOfWar.UI.FightHud.FightActions.Sink.RequestSurrender(seat);
                }
                else Game.Director?.AbandonRun();
            }
            catch (Exception e) { Game.Warn("Time Rush lose", e); }
        }

        /// <summary>Switching the mode on or off from the menu (hardcore: switching off mid-run loses the run).</summary>
        public static string SetEnabled(bool on)
        {
            if (!on && Trials.TimeAttack) return "Time Attack is part of this run's modded trial; it can't be switched off.";
            if (!on && Enabled && Hardcore && Game.InRun && !_lost)
            {
                Enabled = false; Changed();
                Lose("Hardcore Time Rush was switched off.");
                return "Hardcore: switching Time Rush off lost the run.";
            }
            Enabled = on; Changed();
            if (on && Game.InRun && !_times.ContainsKey(Game.CurrentRunId)) { Remaining = StartSeconds; _full = StartSeconds; }
            return on ? $"Time Rush ON: {Fmt(Remaining)} left." : "Time Rush OFF (the timer is kept for later).";
        }

        public static string SetRemaining(double s) { if (Trials.TimeAttack) return "Can't change the timer during a modded trial run."; Remaining = Math.Max(0, s); _full = Math.Max(1, Remaining); _lost = false; return $"Time left: {Fmt(Remaining)}"; }

        public static string Fmt(double s)
        {
            s = Math.Max(0, s);
            int t = (int)Math.Ceiling(s);
            return t >= 3600 ? $"{t / 3600}:{t / 60 % 60:00}:{t % 60:00}" : $"{t / 60}:{t % 60:00}";
        }
    }
}
