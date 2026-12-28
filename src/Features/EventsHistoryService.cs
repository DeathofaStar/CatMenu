using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using CatMenu.Core;
using CatMenu.Diagnostics;
using CatMenu.GameBridge;
using TugOfWar.Bootstrap;
using TugOfWar.Cards;
using TugOfWar.Map;
using TugOfWar.Relics;
using TugOfWar.Run;

namespace CatMenu.Features
{
    /// <summary>
    /// Anomaly event choice reward preview (dual-roll on throwaway RunSave clone), greyed-choice unblocker,
    /// non-fight arrival snapshot UNDO, forced Relic/Card/DeckCard/Gamble rolls, and all-events rule browser.
    /// </summary>
    public static class EventsHistoryService
    {
        public static CatalogEntry ForcedRelic;
        public static CatalogEntry ForcedCard;
        public static CatalogEntry ForcedDeckCard;
        public static bool GamblesAlwaysSucceed;
        public static bool UseForcedPickOnce = true;
        public static string LastForcedNote { get; private set; } = "";
        public static string LastGambleOutcome { get; internal set; } = "";

        public static bool IsPreviewActive { get; private set; }
        internal static readonly List<string> PreviewNotes = new List<string>();

        private static double _originalHeistChance = double.NaN;
        private static readonly Dictionary<int, (string text, string delta, bool exact)> CachedPreviews
            = new Dictionary<int, (string, string, bool)>();
        private static string _previewScopeKey = "";
        private static List<object> _allEventRuleRows;

        private static string _undoJsonSnapshot;
        private static int _undoNodeId = int.MinValue;
        private static string _undoTileLabel = "";
        private static float _undoCheckNextAt;

        public static bool CanUndoCurrentTile
        {
            get
            {
                var r = RunContext.Run;
                try { return _undoJsonSnapshot != null && r != null && r.CurrentNodeId == _undoNodeId && !RunContext.InFight; }
                catch { return false; }
            }
        }

        public static string UndoTileLabel => _undoTileLabel;

        public static void ClearForcedPicks()
        {
            ForcedRelic = null;
            ForcedCard = null;
            ForcedDeckCard = null;
        }

        public static void Tick()
        {
            TickHeistOverride();
            TickArrivalSnapshot();
        }

        private static void TickHeistOverride()
        {
            try
            {
                if (GamblesAlwaysSucceed && !CoopSyncService.InCoop)
                {
                    if (double.IsNaN(_originalHeistChance)) _originalHeistChance = AnomalyScreen.HeistCleanChance;
                    AnomalyScreen.HeistCleanChance = 1.0;
                }
                else if (!double.IsNaN(_originalHeistChance))
                {
                    AnomalyScreen.HeistCleanChance = _originalHeistChance;
                    _originalHeistChance = double.NaN;
                }
            }
            catch { }
        }

        private static void TickArrivalSnapshot()
        {
            if (IsPreviewActive || InstanceRegistry.Clock < _undoCheckNextAt) return;
            _undoCheckNextAt = InstanceRegistry.Clock + 0.25f;
            var r = RunContext.Run;
            if (r == null || RunContext.InFight) return;

            int nodeId;
            try { nodeId = r.CurrentNodeId; } catch { return; }
            if (nodeId == _undoNodeId && _undoJsonSnapshot != null) return;

            MapNode mn = null;
            try { mn = r.Map?.Get(nodeId); } catch { }
            if (mn == null) return;

            NodeType t = mn.Type;
            if (t == NodeType.Skirmish || t == NodeType.Elite || t == NodeType.Boss)
            {
                _undoJsonSnapshot = null;
                _undoNodeId = nodeId;
                return;
            }

            try
            {
                _undoJsonSnapshot = RunSave.ToJson(r);
                _undoNodeId = nodeId;
                _undoTileLabel = t switch
                {
                    NodeType.Bazaar => "the Bazaar",
                    NodeType.Anomaly => "the Anomaly event",
                    NodeType.Workshop => "the Workshop",
                    NodeType.Hearth => "the Hearth",
                    NodeType.RelicShrine => "the Relic Shrine",
                    NodeType.BuildingReward => "the Building Reward",
                    _ => t.ToString()
                };
            }
            catch { }
        }

        public static BridgeResult<bool> UndoCurrentTile()
        {
            var d = RunContext.Director;
            if (d == null || !RunContext.InRun) return BridgeResult<bool>.Fail(RunContext.NoRunMsg, "ERR_NO_RUN");
            if (!CanUndoCurrentTile) return BridgeResult<bool>.Fail("Nothing to undo on this tile.", "ERR_NO_UNDO");
            try
            {
                var restored = RunSave.FromJson(_undoJsonSnapshot, false);
                if (restored == null) return BridgeResult<bool>.Fail("Could not deserialize arrival snapshot.", "ERR_JSON");
                d.Run = restored;
                CatalogIndex.InvalidateRunCaches();
                _previewScopeKey = "";
                try { d.ShowCurrentNodeScreen(); }
                catch { try { d.EnterNodeScreenOnly(restored.Map.Get(restored.CurrentNodeId)); } catch { } }
                return BridgeResult<bool>.Success(true, $"Undone: restored state at arrival to {_undoTileLabel}.");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("EventsHistoryService.UndoCurrentTile", e);
                return BridgeResult<bool>.Fail("Undo failed.", "ERR_UNDO");
            }
        }

        public static EventSnapshot CaptureLiveEvent()
        {
            var sc = InstanceRegistry.ActiveAnomalyScreen;
            if (sc?._activeEvent == null) return null;
            var ev = sc._activeEvent;
            var r = RunContext.Run;
            var snap = new EventSnapshot
            {
                Id = RunContext.Safe(() => ev.Id),
                Title = StripTags(RunContext.Safe(() => ev.Title, RunContext.Safe(() => ev.Id))),
                Body = StripTags(RunContext.Safe(() => ev.Body))
            };

            var arr = ev.Choices;
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    var ch = arr[i];
                    if (ch == null) continue;
                    string label = StripTags(RunContext.Safe(() => ch.Label, RunContext.Safe(() => ch.LabelText?.Invoke(), $"Choice {i + 1}")));
                    string blocked = "";
                    try { if (ch.Blocked != null && r != null) blocked = StripTags(ch.Blocked.Invoke(r)); } catch { }
                    string last = "";
                    try { if (ch.LastResult != null) last = StripTags(ch.LastResult.Invoke()); } catch { }

                    var csnap = new EventChoiceSnapshot
                    {
                        Index = i,
                        Label = label,
                        BlockedReason = blocked,
                        LastOutcome = last,
                        NativeChoice = ch
                    };
                    if (_previewScopeKey == snap.Id + "|" + RunContext.CurrentRunId && CachedPreviews.TryGetValue(i, out var pv))
                    {
                        csnap.PreviewText = pv.text;
                        csnap.PreviewDelta = pv.delta;
                        csnap.PreviewDeterministic = pv.exact;
                    }
                    snap.Choices.Add(csnap);
                }
            }
            return snap;
        }

        public static BridgeResult<int> PreviewLiveEventChoices()
        {
            var sc = InstanceRegistry.ActiveAnomalyScreen;
            var r = RunContext.Run;
            var d = RunContext.Director;
            if (sc?._activeEvent == null || r == null || d == null)
                return BridgeResult<int>.Fail("No Anomaly event is currently open.", "ERR_NO_EVENT");

            string baseJson;
            try { baseJson = RunSave.ToJson(r); }
            catch { return BridgeResult<int>.Fail("Could not snapshot run for preview.", "ERR_SNAPSHOT"); }

            CachedPreviews.Clear();
            int count = 0;
            string evId = RunContext.Safe(() => sc._activeEvent.Id);
            try
            {
                IsPreviewActive = true;
                var arr = sc._activeEvent.Choices;
                for (int i = 0; arr != null && i < arr.Length; i++)
                {
                    if (arr[i] == null) continue;
                    var rollA = SimulateSingleChoice(sc, d, r, baseJson, arr[i]);
                    var rollB = SimulateSingleChoice(sc, d, r, baseJson, arr[i]);
                    bool exact = rollA.text == rollB.text && rollA.delta == rollB.delta;
                    CachedPreviews[i] = (rollA.text, rollA.delta, exact);
                    count++;
                }
            }
            finally
            {
                IsPreviewActive = false;
                try { if (d.Run == null || d.Run.Pointer != r.Pointer) d.Run = r; } catch { }
            }
            _previewScopeKey = evId + "|" + RunContext.CurrentRunId;
            return BridgeResult<int>.Success(count, $"Previewed {count} event choice(s) safely.");
        }

        private static (string text, string delta) SimulateSingleChoice(AnomalyScreen sc, GameDirector d, RunState real, string json, AnomalyScreen.EventChoice ch)
        {
            RunState copy = null;
            try { copy = RunSave.FromJson(json, false); } catch { }
            if (copy == null) return ("(snapshot failed)", "");
            PreviewNotes.Clear();
            try
            {
                d.Run = copy;
                ch.Resolve?.Invoke(sc, null, null);
            }
            catch { }
            finally { d.Run = real; }

            string delta = ComputeRunDiff(real, copy);
            if (PreviewNotes.Count > 0)
                delta = string.Join("; ", PreviewNotes) + (delta.Length > 0 ? "; " + delta : "");
            return ("", delta);
        }

        private static string ComputeRunDiff(RunState before, RunState after)
        {
            var parts = new List<string>();
            void CheckScalar(string label, double a, double b)
            {
                double diff = b - a;
                if (Math.Abs(diff) > 0.001) parts.Add($"{(diff > 0 ? "+" : "")}{diff:0} {label}");
            }
            try { CheckScalar("gold", before.Gold, after.Gold); } catch { }
            try { CheckScalar("keep HP", before.StrongholdHP, after.StrongholdHP); } catch { }
            try { CheckScalar("max HP", before.StrongholdMaxHP, after.StrongholdMaxHP); } catch { }
            try { CheckScalar("escalation", before.PendingEscalationStacks, after.PendingEscalationStacks); } catch { }
            try { CheckScalar("deck cards", before.Deck.Count, after.Deck.Count); } catch { }
            try { CheckScalar("relics", before.Relics.Count, after.Relics.Count); } catch { }
            return string.Join("; ", parts);
        }

        public static BridgeResult<int> UnblockGreyedEventChoices()
        {
            var sc = InstanceRegistry.ActiveAnomalyScreen;
            if (sc?._activeEvent?.Choices == null)
                return BridgeResult<int>.Fail("No Anomaly event is open.", "ERR_NO_EVENT");
            int unblocked = 0;
            try
            {
                var r = RunContext.Run;
                var arr = sc._activeEvent.Choices;
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i]?.Blocked == null) continue;
                    string reason = r != null ? arr[i].Blocked.Invoke(r) : null;
                    if (!string.IsNullOrEmpty(reason))
                    {
                        arr[i].Blocked = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Func<RunState, string>>(
                            new Func<RunState, string>(_ => null));
                        unblocked++;
                    }
                }
                try { sc.RebuildChoicesInPlace(); } catch { }
                return BridgeResult<int>.Success(unblocked, unblocked == 0 ? "No choices were blocked." : $"Unblocked {unblocked} choice(s).");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("UnblockGreyedEventChoices", e);
                return BridgeResult<int>.Fail("Could not unblock choices.", "ERR_UNBLOCK");
            }
        }

        public static List<CatalogEntry> GetAllEventRulesCatalog()
        {
            if (_allEventRuleRows == null)
            {
                _allEventRuleRows = new List<object>();
                try
                {
                    var m = typeof(AnomalyScreen).GetMethod("DescribeAllChoiceRules", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    foreach (var row in Il2Reflect.IndexSafe(m?.Invoke(null, null)))
                        if (row != null) _allEventRuleRows.Add(row);
                }
                catch { }
            }

            var outList = new List<CatalogEntry>();
            foreach (var row in _allEventRuleRows)
            {
                string id = Il2Reflect.Get(row, "Item1")?.ToString() ?? "";
                string title = StripTags(Il2Reflect.Get(row, "Item2")?.ToString() ?? id);
                var choiceLines = new List<string>();
                foreach (var c in Il2Reflect.IndexSafe(Il2Reflect.Get(row, "Item6")))
                {
                    string lbl = StripTags(Il2Reflect.Get(c, "Item1")?.ToString() ?? "");
                    if (lbl.Length > 0) choiceLines.Add(lbl);
                }
                outList.Add(new CatalogEntry
                {
                    Id = id,
                    Name = title,
                    Detail = string.Join(" | ", choiceLines),
                    NativeObject = choiceLines
                });
            }
            return outList;
        }

        public static RelicDefinition ConsumeForcedRelic()
        {
            if (ForcedRelic == null || CoopSyncService.InCoop) return null;
            var def = CatalogIndex.InstantiateRelic(ForcedRelic);
            if (def == null) return null;
            if (!IsPreviewActive)
            {
                LastForcedNote = "Forced relic: " + ForcedRelic.Name;
                if (UseForcedPickOnce) ForcedRelic = null;
            }
            return def;
        }

        public static Il2CppSystem.Collections.Generic.List<CardDefinition> ConsumeForcedCards(int count)
        {
            if (ForcedCard == null || CoopSyncService.InCoop) return null;
            var list = new Il2CppSystem.Collections.Generic.List<CardDefinition>();
            for (int i = 0; i < Math.Max(1, count); i++)
            {
                var c = CatalogIndex.BuildCard(ForcedCard.Id);
                if (c != null) list.Add(c);
            }
            if (list.Count == 0) return null;
            if (!IsPreviewActive)
            {
                LastForcedNote = "Forced card: " + ForcedCard.Name;
                if (UseForcedPickOnce) ForcedCard = null;
            }
            return list;
        }

        public static CardDefinition ConsumeForcedDeckCard()
        {
            if (ForcedDeckCard == null || CoopSyncService.InCoop) return null;
            var c = ForcedDeckCard.NativeObject as CardDefinition;
            var r = RunContext.Run;
            if (c == null || r?.Deck == null || !r.Deck.Contains(c)) { ForcedDeckCard = null; return null; }
            if (!IsPreviewActive)
            {
                LastForcedNote = "Forced deck card: " + ForcedDeckCard.Name;
                if (UseForcedPickOnce) ForcedDeckCard = null;
            }
            return c;
        }

        private static string StripTags(string s) =>
            string.IsNullOrEmpty(s) ? "" : Regex.Replace(s, "<[^>]+>", "").Replace("\n", " ").Replace("\r", "").Trim();
    }
}
