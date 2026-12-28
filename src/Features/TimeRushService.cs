using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx.Configuration;
using CatMenu.Core;
using CatMenu.GameBridge;
using TugOfWar.Map;
using TugOfWar.UI.FightHud;

namespace CatMenu.Features
{
    public static class TimeRushService
    {
        public enum RuleKind { ResetAct, ResetFloor, Skirmish, Elite, Boss, PerCondition, AnyFight }

        public static readonly string[] RuleKindTitles =
        {
            "Reset at Each New Act", "Reset at Each New Floor", "Bonus: Clear a Normal Encounter",
            "Bonus: Clear an Elite Encounter", "Bonus: Clear a Boss Encounter",
            "Bonus: Battlefield Conditions", "Bonus: Clear Any Encounter"
        };

        public sealed class Rule
        {
            public RuleKind Type;
            public bool On = true;
            public double Seconds = 60;
            public bool Under;
            public double UnderSeconds = 300;
            public bool OnlyRaise = true;
            public bool IsReset => Type == RuleKind.ResetAct || Type == RuleKind.ResetFloor;
            public string Title => RuleKindTitles[(int)Type];
        }

        public const double DefaultStartSeconds = 900;
        public const double RecordGraceSeconds = 30;

        public static bool Enabled;
        public static bool Hardcore;
        public static bool PauseWhenPaused = true;
        public static bool OnlyInFights;
        public static double StartSeconds = DefaultStartSeconds;
        public static double Remaining;
        public static double Elapsed;
        public static double ActSeconds;
        public static double FloorSeconds;
        public static double FightSeconds;
        public static bool ShowRunClock;
        public static string LastNote { get; private set; } = "";

        public static readonly List<Rule> Rules = new List<Rule>();

        private static ConfigEntry<double> _fastestCfg;
        private static ConfigEntry<string> _fastestInfoCfg;
        private static ConfigEntry<bool> _showClockCfg;

        private static double _fullSpan = DefaultStartSeconds;
        private static string _trackedRunId = "";
        private static int _lastAct = int.MinValue;
        private static int _lastFloor = int.MinValue;
        private static float _lastClock;
        private static float _saveTimersAt;
        private static bool _wasInFight;
        private static bool _lost;
        private static bool _ended;
        private static bool _freshPending;
        private static readonly HashSet<string> PaidVictoryKeys = new HashSet<string>();

        public static bool EffectiveOn => Enabled || TrialsService.EffectiveTimeAttack;
        public static bool EffectiveHardcore => Hardcore || TrialsService.EffectiveTimeAttack;
        public static bool EffectiveOnlyInFights => TrialsService.EffectiveTimeAttack ? TrialsService.ActiveModdedLevel < 13 : OnlyInFights;
        public static double EffectiveStartSeconds => TrialsService.EffectiveTimeAttack ? TrialsService.TimeAttackStartSeconds : StartSeconds;
        public static IEnumerable<Rule> EffectiveRules => TrialsService.EffectiveTimeAttack ? TrialsService.TrialTimeRules : Rules;
        public static double FastestClearSeconds => _fastestCfg?.Value ?? 0;
        public static string FastestClearInfo => _fastestInfoCfg?.Value ?? "";
        public static double Fraction
        {
            get
            {
                if (Remaining > _fullSpan) _fullSpan = Remaining;
                return _fullSpan <= 0 ? 0 : Math.Clamp(Remaining / _fullSpan, 0.0, 1.0);
            }
        }

        public static List<Rule> CreateDefaultRules() => new List<Rule>
        {
            new Rule { Type = RuleKind.ResetAct, On = false, Seconds = 900 },
            new Rule { Type = RuleKind.ResetFloor, On = false, Seconds = 300 },
            new Rule { Type = RuleKind.Skirmish, On = false, Seconds = 30 },
            new Rule { Type = RuleKind.Elite, On = false, Seconds = 90 },
            new Rule { Type = RuleKind.Boss, On = false, Seconds = 300 },
            new Rule { Type = RuleKind.PerCondition, On = false, Seconds = 45 },
        };

        public static void Load(ConfigFile cfg)
        {
            if (Rules.Count == 0) Rules.AddRange(CreateDefaultRules());
            _fastestCfg = cfg.Bind("TimeRush", "FastestClear", 0.0, "Fastest cleared run in seconds.");
            _fastestInfoCfg = cfg.Bind("TimeRush", "FastestClearInfo", "", "Context of fastest cleared run.");
            _showClockCfg = cfg.Bind("TimeRush", "ShowRunClockWhenOff", false, "Show elapsed run clock when Time Rush is off.");
            ShowRunClock = _showClockCfg.Value;
        }

        public static void SetShowRunClock(bool on)
        {
            ShowRunClock = on;
            if (_showClockCfg != null) _showClockCfg.Value = on;
        }

        public static string SerializeRules()
        {
            var inv = CultureInfo.InvariantCulture;
            return string.Join("|", Rules.Select(r =>
                $"{(int)r.Type},{(r.On ? 1 : 0)},{r.Seconds.ToString(inv)},{(r.Under ? 1 : 0)},{r.UnderSeconds.ToString(inv)},{(r.OnlyRaise ? 1 : 0)}"));
        }

        public static void DeserializeRules(string data)
        {
            var inv = CultureInfo.InvariantCulture;
            var parsed = new List<Rule>();
            foreach (string part in (data ?? "").Split('|'))
            {
                var f = part.Split(',');
                if (f.Length < 6 || !int.TryParse(f[0], out int k) || k < 0 || k >= RuleKindTitles.Length) continue;
                var r = new Rule { Type = (RuleKind)k, On = f[1] == "1", Under = f[3] == "1", OnlyRaise = f[5] == "1" };
                double.TryParse(f[2], NumberStyles.Float, inv, out r.Seconds);
                double.TryParse(f[4], NumberStyles.Float, inv, out r.UnderSeconds);
                parsed.Add(r);
            }
            Rules.Clear();
            Rules.AddRange(parsed.Count > 0 || !string.IsNullOrEmpty(data) ? parsed : CreateDefaultRules());
        }

        public static bool IsCountingNow()
        {
            if (!RunContext.InRun) return false;
            if (RunContext.InFight)
            {
                if (PauseWhenPaused || TrialsService.EffectiveTimeAttack)
                {
                    try { if (UnityEngine.Time.timeScale == 0f) return false; } catch { }
                    try { if (RunContext.Fight?.IsPaused == true) return false; } catch { }
                }
                return true;
            }
            if (TrialsService.ActiveModdedLevel >= 13) return true;
            if (PauseWhenPaused)
            {
                try { if (UnityEngine.Time.timeScale == 0f) return false; } catch { }
            }
            return !EffectiveOnlyInFights && CampaignBridge.DetectCurrentPhase() == CampaignPhase.Map;
        }

        public static void Tick()
        {
            float now = InstanceRegistry.Clock;
            float dt = Math.Clamp(now - _lastClock, 0f, 1f);
            _lastClock = now;

            var r = RunContext.Run;
            if (r == null) { _trackedRunId = ""; _wasInFight = false; return; }
            var timers = StateStore.State.RunTimers;

            if (RunContext.CurrentRunId != _trackedRunId || _freshPending)
            {
                if (_freshPending)
                {
                    _freshPending = false;
                    timers.Remove(RunContext.CurrentRunId);
                    timers.Remove(RunContext.CurrentRunId + "#elapsed");
                    timers.Remove(RunContext.CurrentRunId + "#off");
                }
                _trackedRunId = RunContext.CurrentRunId;
                _lost = false;
                _ended = false;
                _lastAct = int.MinValue;
                _lastFloor = int.MinValue;
                Remaining = timers.TryGetValue(_trackedRunId, out double saved) ? saved : EffectiveStartSeconds;
                Elapsed = timers.TryGetValue(_trackedRunId + "#elapsed", out double el) ? el : 0;
                ActSeconds = timers.TryGetValue(_trackedRunId + "#act", out double ac) ? ac : 0;
                FloorSeconds = timers.TryGetValue(_trackedRunId + "#floor", out double fl) ? fl : 0;

                if (timers.TryGetValue(_trackedRunId + "#fs", out double fs))
                {
                    Remaining = fs;
                    if (timers.TryGetValue(_trackedRunId + "#fse", out double fse)) Elapsed = fse;
                    if (timers.TryGetValue(_trackedRunId + "#fsa", out double fsa)) ActSeconds = fsa;
                    if (timers.TryGetValue(_trackedRunId + "#fsf", out double fsf)) FloorSeconds = fsf;
                    ClearFightSnapshot();
                }
                _fullSpan = Math.Max(EffectiveStartSeconds, Remaining);
                _wasInFight = false;
            }

            bool fightNow = RunContext.InFight;
            if (fightNow && !_wasInFight)
            {
                FightSeconds = 0;
                timers[_trackedRunId + "#fs"] = Remaining;
                timers[_trackedRunId + "#fse"] = Elapsed;
                timers[_trackedRunId + "#fsa"] = ActSeconds;
                timers[_trackedRunId + "#fsf"] = FloorSeconds;
                StateStore.SaveState();
            }
            else if (!fightNow && _wasInFight)
            {
                StateStore.SaveState();
            }
            _wasInFight = fightNow;

            bool counts = IsCountingNow() && !_ended;
            if (counts)
            {
                Elapsed += dt;
                ActSeconds += dt;
                FloorSeconds += dt;
                if (!EffectiveOn)
                    timers[_trackedRunId + "#off"] = (timers.TryGetValue(_trackedRunId + "#off", out double off) ? off : 0) + dt;
            }

            timers[_trackedRunId + "#elapsed"] = Elapsed;
            timers[_trackedRunId + "#act"] = ActSeconds;
            timers[_trackedRunId + "#floor"] = FloorSeconds;
            if (EventsHistoryService.IsPreviewActive) return;

            int act = RunContext.CurrentAct, floor = RunContext.CurrentFloor;
            bool newAct = _lastAct != int.MinValue && act != _lastAct;
            bool newFloor = !newAct && _lastFloor != int.MinValue && floor > _lastFloor;
            _lastAct = act;
            _lastFloor = floor;
            if (newAct || newFloor)
            {
                if (EffectiveOn)
                {
                    foreach (var rule in EffectiveRules)
                    {
                        if (rule.On && ((newAct && rule.Type == RuleKind.ResetAct) || (newFloor && rule.Type == RuleKind.ResetFloor)))
                            ApplyResetRule(rule, newAct ? ActSeconds : FloorSeconds);
                    }
                }
                if (newAct) ActSeconds = 0;
                FloorSeconds = 0;
            }

            if (!EffectiveOn)
            {
                if (now > _saveTimersAt) { _saveTimersAt = now + 5f; StateStore.SaveState(); }
                return;
            }

            if (counts && !_lost)
            {
                double rate = 1.0;
                if (fightNow)
                {
                    double speed = 1.0;
                    try { if (RunContext.Fight != null) speed = RunContext.Fight.BattleSpeed; } catch { }
                    rate = SteadyClockService.ComputeTimerRate(speed);
                }
                Remaining -= dt * rate;
                if (fightNow) FightSeconds += dt;
                if (Remaining <= 0)
                {
                    Remaining = 0;
                    TriggerLoss("Time's up!");
                }
            }

            timers[_trackedRunId] = Remaining;
            if (now > _saveTimersAt) { _saveTimersAt = now + 5f; StateStore.SaveState(); }
        }

        private static void ApplyResetRule(Rule rule, double segmentSeconds)
        {
            if (rule.Under && segmentSeconds >= rule.UnderSeconds) return;
            double before = Remaining;
            Remaining = rule.OnlyRaise ? Math.Max(Remaining, rule.Seconds) : rule.Seconds;
            _fullSpan = Math.Max(rule.Seconds, Remaining);
            if (Math.Abs(Remaining - before) > 0.5)
                RecordNote($"{rule.Title}: {FormatTime(before)} -> {FormatTime(Remaining)}");
        }

        public static void OnNewRunStarting()
        {
            _freshPending = true;
            PaidVictoryKeys.Clear();
            FightSeconds = 0;
        }

        public static void ForgetLiveSession()
        {
            if (!string.IsNullOrEmpty(_trackedRunId)) StateStore.SaveState();
            _trackedRunId = "";
            _wasInFight = false;
        }

        public static void OnBattleVictory(MapNode node)
        {
            if (!string.IsNullOrEmpty(_trackedRunId))
            {
                ClearFightSnapshot();
                StateStore.SaveState();
            }
            if (!EffectiveOn || node == null || _lost) return;
            string key = $"{RunContext.CurrentRunId}|{RunContext.CurrentAct}|{node.Id}";
            if (!PaidVictoryKeys.Add(key)) return;

            NodeType nt;
            try { nt = node.Type; } catch { return; }

            int condCount = 0;
            var condList = ModesService.ConditionsForNode(node);
            if (condList != null && condList.Count > 0) condCount = condList.Count;
            else if (!string.IsNullOrEmpty(node.BattleConditionId)) condCount = 1;

            double bonusTotal = 0;
            var reasons = new List<string>();
            void ApplyBonus(Rule rule, int count, string label)
            {
                if (!rule.On || count <= 0) return;
                if (rule.Under && FightSeconds >= rule.UnderSeconds) return;
                double delta = rule.Seconds * count;
                bonusTotal += delta;
                reasons.Add($"{label} {(delta >= 0 ? "+" : "-")}{FormatTime(Math.Abs(delta))}");
            }

            foreach (var rule in EffectiveRules)
            {
                if (!rule.On) continue;
                switch (rule.Type)
                {
                    case RuleKind.Skirmish: if (nt == NodeType.Skirmish) ApplyBonus(rule, 1, "Skirmish"); break;
                    case RuleKind.Elite: if (nt == NodeType.Elite) ApplyBonus(rule, 1, "Elite"); break;
                    case RuleKind.Boss: if (nt == NodeType.Boss) ApplyBonus(rule, 1, "Boss"); break;
                    case RuleKind.AnyFight: ApplyBonus(rule, 1, "Encounter"); break;
                    case RuleKind.PerCondition: ApplyBonus(rule, condCount, $"{condCount} Condition(s)"); break;
                }
            }
            if (reasons.Count == 0) return;
            Remaining = Math.Max(0, Remaining + bonusTotal);
            RecordNote($"Time Rush: {string.Join(", ", reasons)}");
        }

        public static void OnRunEnded(bool victory)
        {
            if (_ended) return;
            _ended = true;
            if (!victory || Elapsed <= 0 || SaveRealmManager.IsAiIsolated) return;
            bool eligible = !StateStore.State.RunTimers.TryGetValue(RunContext.CurrentRunId + "#off", out double off) || off <= RecordGraceSeconds;
            if (!eligible) return;
            if (FastestClearSeconds <= 0 || Elapsed < FastestClearSeconds)
            {
                try
                {
                    _fastestCfg.Value = Math.Round(Elapsed, 1);
                    _fastestInfoCfg.Value = $"{DateTime.Now:yyyy-MM-dd HH:mm}";
                }
                catch { }
                RecordNote($"New fastest clear: {FormatTime(Elapsed)}!");
            }
        }

        public static string SetEnabled(bool on)
        {
            if (!on && TrialsService.EffectiveTimeAttack)
                return "Time Attack is locked by this run's modded trial.";
            if (!on && Enabled && Hardcore && RunContext.InRun && !_lost)
            {
                Enabled = false;
                TriggerLoss("Hardcore Time Rush was switched off mid-run.");
                return "Hardcore: disabling Time Rush forfeited the run.";
            }
            Enabled = on;
            if (on && RunContext.InRun && !StateStore.State.RunTimers.ContainsKey(RunContext.CurrentRunId))
            {
                Remaining = StartSeconds;
                _fullSpan = StartSeconds;
            }
            return on ? $"Time Rush ON ({FormatTime(Remaining)} remaining)." : "Time Rush OFF.";
        }

        public static string SetRemaining(double seconds)
        {
            if (TrialsService.EffectiveTimeAttack) return "Cannot alter timer during a modded Time Attack trial.";
            Remaining = Math.Max(0, seconds);
            _fullSpan = Math.Max(1, Remaining);
            _lost = false;
            return "Time left: " + FormatTime(Remaining);
        }

        public static string ResetTimeLeft() => SetRemaining(EffectiveStartSeconds);

        public static string ResetOptions()
        {
            bool keepHardcore = Enabled && Hardcore && RunContext.InRun;
            if (!keepHardcore) { Enabled = false; Hardcore = false; }
            PauseWhenPaused = true;
            OnlyInFights = false;
            StartSeconds = DefaultStartSeconds;
            Rules.Clear();
            Rules.AddRange(CreateDefaultRules());
            return "Time Rush settings reset to defaults.";
        }

        public static string ClearFastestRecord()
        {
            try { _fastestCfg.Value = 0; _fastestInfoCfg.Value = ""; } catch { }
            return "Fastest cleared run record cleared.";
        }

        private static void TriggerLoss(string reason)
        {
            if (_lost) return;
            _lost = true;
            RecordNote(reason + " Run lost.");
            try
            {
                if (RunContext.InFight)
                {
                    int seat = RunContext.Fight?.LocalRunSeat ?? 0;
                    FightActions.Sink?.RequestSurrender(seat);
                }
                else RunContext.Director?.AbandonRun();
            }
            catch (Exception e) { Plugin.LogWarn("TimeRushService.TriggerLoss", e); }
        }

        private static void ClearFightSnapshot()
        {
            foreach (string suffix in new[] { "#fs", "#fse", "#fsa", "#fsf" })
                StateStore.State.RunTimers.Remove(_trackedRunId + suffix);
        }

        private static void RecordNote(string msg)
        {
            LastNote = msg;
            ToastBus.Push(msg);
        }

        public static string FormatTime(double seconds)
        {
            int total = (int)Math.Ceiling(Math.Max(0, seconds));
            return total >= 3600
                ? $"{total / 3600}:{total / 60 % 60:00}:{total % 60:00}"
                : $"{total / 60}:{total % 60:00}";
        }
    }
}
