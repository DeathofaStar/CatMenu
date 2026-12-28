using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using CatMenu.Core;
using CatMenu.GameBridge;
using TugOfWar.Bootstrap;
using TugOfWar.Map;
using TugOfWar.Run;
using TugOfWar.UI;
using UnityEngine;

namespace CatMenu.Features
{
    /// <summary>
    /// Modded Trials 11-13 ("The Quickening", "Unreliable Workers", "Insanity") + RaceSelect &amp; Chronicle UI integration.
    /// Uses clean read-only effective-config properties instead of per-frame global setting mutation,
    /// hands vanilla Trial 10 to Procession Engine structures, and reconciles solo + co-op lobby rules.
    /// </summary>
    public static class TrialsService
    {
        public const int VanillaMax = 10;
        public const int ModTop = 13;
        public const string CoopProgressionKey = "coop";
        public const double TimeAttackStartSeconds = 20 * 60;
        public const int MinEliteGap = 2;
        public const double HiddenEliteChance = 0.35;

        public static int PendingModdedTrial;
        public static int PickerModPick;
        public static bool ChronicleModdedView;

        public static readonly List<TimeRushService.Rule> TrialTimeRules = new List<TimeRushService.Rule>
        {
            new TimeRushService.Rule { Type = TimeRushService.RuleKind.Elite, On = true, Seconds = 5 * 60 },
            new TimeRushService.Rule { Type = TimeRushService.RuleKind.PerCondition, On = true, Seconds = 3 * 60 },
            new TimeRushService.Rule { Type = TimeRushService.RuleKind.Skirmish, On = true, Seconds = 60 },
            new TimeRushService.Rule { Type = TimeRushService.RuleKind.ResetAct, On = true, Seconds = 10 * 60, OnlyRaise = true },
        };

        private static bool _newRunPending;
        private static readonly HashSet<string> TaggedCoopRunIds = new HashSet<string>();
        private static readonly HashSet<int> HiddenEliteNodeIds = new HashSet<int>();
        private static string _hiddenEliteMapKey = "";
        private static readonly Dictionary<string, int> IsolatedAiRunTrials = new Dictionary<string, int>();

        // Picker & Chronicle UI state
        private static int _handledFrame = -1;
        private static readonly HashSet<IntPtr> WiredControllers = new HashSet<IntPtr>();
        private static string _selectedRaceId;
        private static bool _selectingRace;
        private static readonly Dictionary<IntPtr, List<RunTelemetry.Record>> CachedChronicleRecords
            = new Dictionary<IntPtr, List<RunTelemetry.Record>>();
        private static UnityEngine.UI.Image _modPillImage;
        private static TMPro.TMP_Text _modPillText;

        public static int ActiveModdedLevel => LevelOfRun(RunContext.CurrentRunId);
        public static int MenuLockLevel => SaveRealmManager.IsAiIsolated ? ActiveModdedLevel : Math.Max(ActiveModdedLevel, StateStore.Trials.MenuLockLevel);
        public static bool EffectiveTimeAttack => ActiveModdedLevel >= 11;
        public static bool EffectiveRandomCost => ActiveModdedLevel >= 12;

        public static string ShortName(int level) => level switch
        {
            11 => "The Quickening",
            12 => "Unreliable Workers",
            13 => "Insanity",
            _ => null
        };

        public static string FullName(int level) => level switch
        {
            11 => "11 - The Quickening",
            12 => "12 - Unreliable Workers",
            13 => "13 - Insanity",
            _ => level <= 0 ? "None" : level.ToString()
        };

        public static string Description(int level) => level switch
        {
            11 => "Time Attack (20:00 combat countdown; +1:00 Skirmish, +5:00 Elite, +3:00 per Condition, 10:00 Act floor).",
            12 => "Building, card, and wall supply costs roll 0.5x-2.0x every 3 plays.",
            13 => "Countdown ticks outside combat too; hidden elites replace normal fights; every fight rolls stacked conditions.",
            _ => ""
        };

        public static string StackedExtraText(int level)
        {
            var lines = new List<string>();
            for (int l = 11; l <= level; l++) lines.Add($"Trial {l} - {ShortName(l)}: {Description(l)}");
            return string.Join("\n", lines);
        }

        public static string PastelTag(string text)
        {
            string[] palette = { "#FFB3D9", "#A8D8FF", "#FFC8E4", "#B8E2FF" };
            var sb = new StringBuilder();
            int k = 0;
            foreach (char ch in text ?? "")
            {
                if (ch == ' ') { sb.Append(' '); continue; }
                sb.Append("<color=").Append(palette[k++ % palette.Length]).Append('>').Append(ch).Append("</color>");
            }
            return sb.ToString();
        }

        public static int LevelOfRun(string runId)
        {
            if (string.IsNullOrEmpty(runId)) return 0;
            if (IsolatedAiRunTrials.TryGetValue(runId, out int aiLv)) return aiLv;
            return StateStore.Trials.RunTrialLevels.TryGetValue(runId, out int lv) ? lv : 0;
        }

        public static bool IsModdedRun(string runId) => LevelOfRun(runId) > VanillaMax;

        public static int BestBeaten(string raceKey) =>
            StateStore.Trials.BestBeatenByRace.TryGetValue(raceKey ?? "", out int b) ? b : VanillaMax;

        public static int SavedPick(string key) =>
            StateStore.Trials.SavedPickByRace.TryGetValue(key ?? "", out int p) ? p : 0;

        public static void SetSavedPick(string key, int level)
        {
            if (string.IsNullOrEmpty(key) || SaveRealmManager.IsAiIsolated || SavedPick(key) == level) return;
            StateStore.Trials.SavedPickByRace[key] = level;
            StateStore.SaveTrials();
        }

        public static void OnNewRunStarting() => _newRunPending = true;

        public static void OnRunEnded(bool victory)
        {
            int lv = ActiveModdedLevel;
            if (!victory || lv <= VanillaMax || SaveRealmManager.IsAiIsolated) return;
            string key = CoopSyncService.InCoop ? CoopProgressionKey : RunContext.OwnRaceId;
            if (BestBeaten(key) < lv)
            {
                StateStore.Trials.BestBeatenByRace[key] = lv;
                StateStore.SaveTrials();
                ToastBus.Push($"Trial {FullName(lv)} cleared!");
            }
        }

        public static void Tick()
        {
            var r = RunContext.Run;
            if (r != null && !_newRunPending && !SaveRealmManager.IsAiIsolated)
            {
                int lv = ActiveModdedLevel;
                if (lv != StateStore.Trials.MenuLockLevel)
                {
                    StateStore.Trials.MenuLockLevel = lv;
                    StateStore.SaveTrials();
                }
            }

            if (CoopSyncService.InCoop) TagCoopRunIfStarting();
            if (!_newRunPending || r == null || string.IsNullOrEmpty(RunContext.CurrentRunId)) return;

            _newRunPending = false;
            int want = PendingModdedTrial;
            PendingModdedTrial = 0;
            if (want <= VanillaMax) return;

            if (SaveRealmManager.IsAiIsolated)
            {
                IsolatedAiRunTrials[RunContext.CurrentRunId] = want;
            }
            else
            {
                StateStore.Trials.RunTrialLevels[RunContext.CurrentRunId] = want;
                StateStore.SaveTrials();
            }
            ModesService.NotifyTrialChanged();
            ToastBus.Push($"Trial {FullName(want)} - MODDED");
        }

        private static void TagCoopRunIfStarting()
        {
            string id = RunContext.CurrentRunId;
            if (string.IsNullOrEmpty(id) || !TaggedCoopRunIds.Add(id) || IsModdedRun(id)) return;
            int want = CoopSyncService.StartingModTrial;
            if (want <= VanillaMax || RunContext.CurrentAct > 1 || RunContext.CurrentFloor > 1) return;
            StateStore.Trials.RunTrialLevels[id] = want;
            StateStore.SaveTrials();
            ModesService.NotifyTrialChanged();
            ToastBus.Push($"Trial {FullName(want)} - MODDED (Co-op)");
        }

        // ------------------------------------------------------------------ Trial 13 hidden elites

        public static int RollTrial13ConditionCount(bool isElite, int act, System.Random rng)
        {
            act = Math.Max(1, act);
            if (isElite) return rng.Next(2, (act >= 3 ? 5 : act == 2 ? 4 : 3) + 1);
            return act >= 3 ? 2 : 1;
        }

        public static bool IsHiddenElite(MapNode node)
        {
            try { return node != null && HiddenEliteNodeIds.Contains(node.Id); }
            catch { return false; }
        }

        public static void PlaceHiddenElites(RunState r)
        {
            if (r?.Map?.Nodes == null) return;
            string key = $"{RunContext.CurrentRunId}|{r.MapSeed}|{r.CurrentAct}";
            if (key == _hiddenEliteMapKey) return;
            _hiddenEliteMapKey = key;
            HiddenEliteNodeIds.Clear();
            if (ActiveModdedLevel < 13) return;

            try
            {
                var nodes = new Dictionary<int, MapNode>();
                for (int i = 0; i < r.Map.Nodes.Count; i++)
                {
                    var n = r.Map.Nodes[i];
                    if (n != null) nodes[n.Id] = n;
                }
                var adj = nodes.Keys.ToDictionary(k => k, _ => new List<int>());
                foreach (var n in nodes.Values)
                {
                    if (n.NextNodeIds == null) continue;
                    for (int i = 0; i < n.NextNodeIds.Count; i++)
                    {
                        int nx = n.NextNodeIds[i];
                        if (adj.ContainsKey(nx)) { adj[n.Id].Add(nx); adj[nx].Add(n.Id); }
                    }
                }

                var elites = new HashSet<int>(nodes.Values.Where(n => n.Type == NodeType.Elite).Select(n => n.Id));
                bool TooClose(int id)
                {
                    var seen = new HashSet<int> { id };
                    var frontier = new List<int> { id };
                    for (int d = 1; d <= MinEliteGap && frontier.Count > 0; d++)
                    {
                        var next = new List<int>();
                        foreach (int f in frontier)
                            foreach (int nb in adj[f])
                                if (seen.Add(nb)) { if (elites.Contains(nb)) return true; next.Add(nb); }
                        frontier = next;
                    }
                    return false;
                }

                int seed = unchecked(r.MapSeed * 31 + r.CurrentAct * 7919 + 13);
                var rng = new System.Random(seed);
                var candidates = nodes.Values
                    .Where(n => n.Type == NodeType.Skirmish && n.Floor > 0 && n.Id != r.CurrentNodeId && !(r.VisitedNodeIds?.Contains(n.Id) ?? false))
                    .OrderBy(n => n.Floor).ThenBy(n => n.Column).ToList();

                foreach (var n in candidates)
                {
                    if (rng.NextDouble() < HiddenEliteChance && !TooClose(n.Id))
                    {
                        HiddenEliteNodeIds.Add(n.Id);
                        elites.Add(n.Id);
                    }
                }
            }
            catch (Exception e) { Plugin.LogWarn("TrialsService.PlaceHiddenElites", e); }
        }

        public static void RevealHiddenEliteIfNeeded(MapNode node)
        {
            if (!IsHiddenElite(node)) return;
            try
            {
                node.Type = NodeType.Elite;
                node.EliteVariant = new System.Random().Next(Math.Max(1, MapGenerator.ElitePoolSize));
                HiddenEliteNodeIds.Remove(node.Id);
                ToastBus.Push("Ambush! Hidden ELITE encounter revealed!");
            }
            catch { }
        }

        // ------------------------------------------------------------------ RaceSelectController hooks (solo + co-op reconciled)

        private static int ComputeReach(string raceId)
        {
            int beaten = CoopSyncService.InCoop
                ? (CoopSyncService.ModdedAllowed ? CoopSyncService.HostCoopBest : 0)
                : Math.Max(SafeHighestBeaten(raceId), SafeControllerBest(raceId));
            int best = BestBeaten(CoopSyncService.InCoop ? CoopProgressionKey : raceId);
            return beaten >= VanillaMax ? Math.Min(ModTop, Math.Max(VanillaMax + 1, best + 1)) : Math.Min(CoopSyncService.NativeTrialTop, VanillaMax);
        }

        private static int SafeHighestBeaten(string raceId) { try { return MetaProgress.HighestTrialBeaten(raceId); } catch { return 0; } }
        private static int SafeControllerBest(string raceId) { try { return RaceSelectController.TrialBest(raceId); } catch { return 0; } }
        public static int DisplayModPick => CoopSyncService.IsGuest ? CoopSyncService.LobbyModTrial : (CoopSyncService.ModdedAllowed ? PickerModPick : 0);

        public static void BeginRaceSelect(RaceChoice choice)
        {
            _selectingRace = true;
            try { _selectedRaceId = RaceSelectController.RaceIdFor(choice); } catch { _selectedRaceId = ""; }
        }

        public static void EndRaceSelect(RaceSelectController c)
        {
            _selectingRace = false;
            InstanceRegistry.ActiveRaceSelect = c;
            if (CoopSyncService.InCoop && !CoopSyncService.ModdedAllowed) { PickerModPick = 0; return; }
            if (CoopSyncService.IsGuest) { try { c.RefreshTrialUI(); } catch { } return; }
            try
            {
                int reach = ComputeReach(_selectedRaceId ?? "");
                string pickKey = (CoopSyncService.InCoop ? "coop:" : "") + (_selectedRaceId ?? "");
                int want = SavedPick(pickKey);
                if (want <= 0) want = reach;
                if (want > VanillaMax)
                {
                    PickerModPick = reach > VanillaMax ? Math.Min(want, reach) : 0;
                    if (PickerModPick == 0) want = CoopSyncService.NativeTrialTop;
                }
                else PickerModPick = 0;
                if (PickerModPick == 0 && want != c._selectedTrial) c.SetTrial(want);
                else c.RefreshTrialUI();
            }
            catch { }
        }

        public static bool SetTrialPrefix(RaceSelectController c, int level)
        {
            if (CoopSyncService.InCoop && !CoopSyncService.ModdedAllowed) { PickerModPick = 0; return true; }
            _handledFrame = Time.frameCount;
            if (CoopSyncService.IsGuest) return true;
            try
            {
                int top = CoopSyncService.NativeTrialTop;
                int cur = c._selectedTrial;
                int reach = ComputeReach(_selectedRaceId ?? "");
                if (PickerModPick > VanillaMax)
                {
                    if (level == cur + 1) PickerModPick = Math.Min(PickerModPick + 1, reach);
                    else if (level == cur - 1) { PickerModPick--; if (PickerModPick <= VanillaMax) PickerModPick = 0; }
                    else if (level != cur) { PickerModPick = 0; return true; }
                    c.RefreshTrialUI();
                    RememberPick(c);
                    return false;
                }
                if (level > top && cur >= top)
                {
                    if (reach > VanillaMax) { PickerModPick = VanillaMax + 1; c.RefreshTrialUI(); RememberPick(c); }
                    return false;
                }
            }
            catch { }
            return true;
        }

        public static void SetTrialPostfix(RaceSelectController c) => RememberPick(c);

        private static void RememberPick(RaceSelectController c)
        {
            if (_selectingRace || CoopSyncService.IsGuest || (CoopSyncService.InCoop && !CoopSyncService.ModdedAllowed)) return;
            string pickKey = (CoopSyncService.InCoop ? "coop:" : "") + (_selectedRaceId ?? "");
            SetSavedPick(pickKey, PickerModPick > VanillaMax ? PickerModPick : c._selectedTrial);
        }

        public static void RefreshTrialUiPostfix(RaceSelectController c)
        {
            InstanceRegistry.ActiveRaceSelect = c;
            // v0.10.7 + coop reconciliation: when in a co-op lobby without unanimous CatMenu version, leave picker 100% vanilla
            if (CoopSyncService.InCoop && !CoopSyncService.ModdedAllowed)
            {
                PickerModPick = 0;
                return;
            }
            try
            {
                WireUpArrow(c);
                int n = DisplayModPick;
                int drawn = c._selectedTrial;
                int top = CoopSyncService.NativeTrialTop;
                int reach = CoopSyncService.IsGuest ? 0 : ComputeReach(_selectedRaceId ?? "");

                if (n > VanillaMax && c._trialLabel != null)
                {
                    string modBadge = PastelTag("MODDED");
                    c._trialLabel.text = $"{n}/{ModTop}  {modBadge}";
                    if (c._trialChallenge != null)
                        c._trialChallenge.text = $"Trial {n} - {ShortName(n)}: {Description(n)}";
                }
                else if (c._trialLabel != null)
                {
                    string clean = (c._trialLabel.text ?? "").Replace("  " + PastelTag("MODDED"), "");
                    c._trialLabel.text = Regex.Replace(clean, @"(\d+)\s*/\s*10\b", m => m.Groups[1].Value + "/" + ModTop);
                }

                if (!CoopSyncService.IsGuest)
                {
                    if (PickerModPick > VanillaMax)
                    {
                        if (c._trialDownBtn != null) c._trialDownBtn.interactable = true;
                        if (c._trialUpBtn != null) c._trialUpBtn.interactable = PickerModPick < reach;
                    }
                    else if (drawn >= top && reach > VanillaMax && c._trialUpBtn != null)
                    {
                        c._trialUpBtn.interactable = true;
                    }
                }
            }
            catch { }
        }

        private static void WireUpArrow(RaceSelectController c)
        {
            if (c?._trialUpBtn == null || !WiredControllers.Add(c.Pointer)) return;
            var ctrl = c;
            c._trialUpBtn.onClick.AddListener(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(new Action(() =>
            {
                if (_handledFrame == Time.frameCount || CoopSyncService.IsGuest || (CoopSyncService.InCoop && !CoopSyncService.ModdedAllowed))
                    return;
                try
                {
                    if (ctrl._selectedTrial < CoopSyncService.NativeTrialTop) return;
                    int reach = ComputeReach(_selectedRaceId ?? "");
                    int prev = PickerModPick;
                    PickerModPick = PickerModPick > VanillaMax ? Math.Min(PickerModPick + 1, reach) : (reach > VanillaMax ? VanillaMax + 1 : 0);
                    if (PickerModPick != prev) { ctrl.RefreshTrialUI(); RememberPick(ctrl); }
                }
                catch { }
            })));
        }

        // ------------------------------------------------------------------ Vanilla ChronicleScreen (Human runs ONLY; 0 AI runs!)

        public static void ForgetChronicleScreen(RunHistoryScreen s)
        {
            InstanceRegistry.ActiveChronicleScreen = s;
            if (s != null) CachedChronicleRecords.Remove(s.Pointer);
        }

        public static void FilterChronicleRecords(RunHistoryScreen s)
        {
            if (s?._records == null) return;
            try
            {
                IntPtr key = s.Pointer;
                if (!CachedChronicleRecords.TryGetValue(key, out var all))
                {
                    all = new List<RunTelemetry.Record>();
                    var seen = new HashSet<string>();
                    for (int i = 0; i < s._records.Count; i++)
                    {
                        var r = s._records[i];
                        if (r == null) continue;
                        all.Add(r);
                        if (!string.IsNullOrEmpty(r.RunId)) seen.Add(r.RunId);
                    }
                    foreach (var mr in ChronicleIsolationService.LoadHumanModdedRecords())
                    {
                        if (mr != null && !string.IsNullOrEmpty(mr.RunId) && seen.Add(mr.RunId))
                            all.Add(mr);
                    }
                    CachedChronicleRecords[key] = all;
                }

                s._records.Clear();
                foreach (var rec in all)
                {
                    bool isModded = rec != null && IsModdedRun(rec.RunId);
                    if (isModded != ChronicleModdedView) continue;
                    s._records.Add(rec);
                }
            }
            catch (Exception e) { Plugin.LogWarn("TrialsService.FilterChronicleRecords", e); }
        }

        public static void AddChronicleModPill(RunHistoryScreen s)
        {
            try
            {
                var labels = s?._filterLabels;
                if (labels == null || labels.Count < 2 || labels[0]?.Item2 == null) return;
                var bar = labels[0].Item2.rectTransform?.parent?.TryCast<RectTransform>();
                if (bar == null) return;

                int before = labels.Count;
                var isActive = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Func<bool>>(new Func<bool>(() => ChronicleModdedView));
                var screen = s;
                var onClick = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(() =>
                {
                    ChronicleModdedView = !ChronicleModdedView;
                    try { screen.RebuildList(); screen.RefreshStatsBand(); screen.RefreshFilterLabels(); } catch { }
                    SyncChronicleModPill(screen);
                }));
                s.FilterPill(bar, "CatMenuModdedPill", "MOD", 0f, isActive, onClick);
                if (labels.Count > before)
                {
                    _modPillText = labels[labels.Count - 1].Item1;
                    _modPillImage = labels[labels.Count - 1].Item2;
                }
                SyncChronicleModPill(s);
            }
            catch { }
        }

        public static void SyncChronicleModPill(RunHistoryScreen s)
        {
            try
            {
                if (_modPillImage == null || s?._filterLabels == null) return;
                for (int i = 0; i < s._filterLabels.Count; i++)
                {
                    var item = s._filterLabels[i];
                    if (item?.Item2 == null || item.Item2.Pointer == _modPillImage.Pointer || item.Item3 == null) continue;
                    if (item.Item3.Invoke() != ChronicleModdedView) continue;
                    _modPillImage.sprite = item.Item2.sprite;
                    _modPillImage.color = item.Item2.color;
                    if (_modPillText != null && item.Item1 != null) _modPillText.color = item.Item1.color;
                    return;
                }
            }
            catch { }
        }

        public static void RelabelModdedChronicleRow(GameObject root, string runId)
        {
            int lv = LevelOfRun(runId);
            if (root == null || lv <= VanillaMax) return;
            try
            {
                var rx = new Regex(@"Trial\s+10\b", RegexOptions.IgnoreCase);
                foreach (var t in root.GetComponentsInChildren<TMPro.TMP_Text>(true))
                {
                    string txt = t.text;
                    if (string.IsNullOrEmpty(txt) || txt.Contains("MODDED")) continue;
                    if (rx.IsMatch(txt))
                        t.text = rx.Replace(txt, $"Trial {lv} - {PastelTag("MODDED")}", 1);
                }
            }
            catch { }
        }
    }
}
