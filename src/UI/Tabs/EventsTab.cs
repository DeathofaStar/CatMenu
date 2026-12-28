using System.Collections.Generic;
using CatMenu.Core;
using CatMenu.Features;
using CatMenu.GameBridge;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using TMPro;
using UnityEngine;

namespace CatMenu.UI.Tabs
{
    public sealed class EventsTab : ICatMenuTab
    {
        public string Id => "events";
        public string Title => "Events";
        public bool IsAiAccent => false;

        private sealed class RuleRowState
        {
            public TextMeshProUGUI Label;
        }

        private TextMeshProUGUI _undoStatus;
        private TextMeshProUGUI _liveEventText;
        private TextMeshProUGUI _forcedStatus;
        private readonly List<System.Func<bool>> _toggles = new List<System.Func<bool>>();
        private VirtualScrollList<CatalogEntry> _rulesList;

        public void Build(RectTransform parent)
        {
            PastelWidgets.CreateVerticalScrollView(parent, out var content);

            var undoCard = PastelWidgets.CreateCard("UndoCard", content);
            PastelWidgets.CreateSectionHeader(undoCard, "Arrival Snapshot Undo & Gamble Guarantees");
            _undoStatus = PastelWidgets.CreateLabel(undoCard, "", fontSize: 12.5f);
            var uRow = PastelWidgets.CreateHorizontalRow("UndoBtns", undoCard, spacing: 8f);
            PastelWidgets.CreateButton(
                uRow,
                "Undo Current Shop / Event Tile",
                () => { ToastBus.Push(EventsHistoryService.UndoCurrentTile().Message); Refresh(); },
                palette: PastelNoirTheme.SakuraAccentButtonColors,
                minWidth: 210f);

            _toggles.Add(PastelWidgets.CreateToggleRow(
                undoCard, "Gambles Always Succeed", "Sets Anomaly Heist and gamble checks to 100% clean success.",
                () => EventsHistoryService.GamblesAlwaysSucceed, v => EventsHistoryService.GamblesAlwaysSucceed = v));
            _toggles.Add(PastelWidgets.CreateToggleRow(
                undoCard, "Consume Forced Reward Once", "Clears forced card/relic override automatically after one roll.",
                () => EventsHistoryService.UseForcedPickOnce, v => EventsHistoryService.UseForcedPickOnce = v));

            var liveCard = PastelWidgets.CreateCard("LiveAnomalyCard", content, sakuraBorder: false);
            PastelWidgets.CreateSectionHeader(liveCard, "Live Anomaly Choice Preview & Unblocker", iceGradient: true);
            var lRow = PastelWidgets.CreateHorizontalRow("LiveBtns", liveCard, spacing: 8f);
            PastelWidgets.CreateButton(lRow, "Preview Outcomes (Throwaway Clone)", () => { ToastBus.Push(EventsHistoryService.PreviewLiveEventChoices().Message); Refresh(); }, palette: PastelNoirTheme.IceAccentButtonColors, minWidth: 224f);
            PastelWidgets.CreateButton(lRow, "Unblock Greyed Choices", () => { ToastBus.Push(EventsHistoryService.UnblockGreyedEventChoices().Message); Refresh(); }, palette: PastelNoirTheme.MintSafeButtonColors, minWidth: 168f);
            _liveEventText = PastelWidgets.CreateLabel(liveCard, "", fontSize: 12f, color: PastelNoirTheme.SoftCreamText);

            var forceCard = PastelWidgets.CreateCard("ForceCard", content);
            PastelWidgets.CreateSectionHeader(forceCard, "Forced Event Reward Overrides");
            _forcedStatus = PastelWidgets.CreateLabel(forceCard, "", fontSize: 12f, color: PastelNoirTheme.MutedLilacSubtext);
            var fRow = PastelWidgets.CreateHorizontalRow("ForceBtns", forceCard, spacing: 8f);
            PastelWidgets.CreateButton(fRow, "Force Top Catalog Relic", () =>
            {
                var rels = CatalogIndex.GetRelicCatalog(CheatsService.OtherRaces);
                if (rels.Count > 0) EventsHistoryService.ForcedRelic = rels[0];
                Refresh();
            }, minWidth: 158f);
            PastelWidgets.CreateButton(fRow, "Force Top Catalog Card", () =>
            {
                var cards = CatalogIndex.GetCardCatalog();
                if (cards.Count > 0) EventsHistoryService.ForcedCard = cards[0];
                Refresh();
            }, minWidth: 158f);
            PastelWidgets.CreateButton(fRow, "Clear Forced Picks", () => { EventsHistoryService.ClearForcedPicks(); Refresh(); }, palette: PastelNoirTheme.CoralDangerButtonColors, minWidth: 136f);

            var catCard = PastelWidgets.CreateCard("AllEventsCatalog", content, sakuraBorder: false);
            PastelWidgets.CreateSectionHeader(catCard, "All Anomaly Events Rule Browser", iceGradient: true);
            _rulesList = new VirtualScrollList<CatalogEntry>(catCard, CreateRuleRow, BindRuleRow, minHeight: 170f);

            Refresh();
        }

        public void Refresh()
        {
            for (int i = 0; i < _toggles.Count; i++) _toggles[i]();

            if (_undoStatus != null)
            {
                _undoStatus.text = EventsHistoryService.CanUndoCurrentTile
                    ? $"<color=#B8F2E6>Ready to Undo:</color> arrival snapshot captured for {EventsHistoryService.UndoTileLabel}."
                    : "Undo Snapshot: enter a Bazaar, Workshop, Hearth, Shrine, or Anomaly tile to arm undo.";
            }

            if (_liveEventText != null)
            {
                var ev = EventsHistoryService.CaptureLiveEvent();
                if (ev == null)
                {
                    _liveEventText.text = "No Anomaly event screen currently open.";
                }
                else
                {
                    var lines = new List<string> { $"<b>{ev.Title}</b> ({ev.Id})" };
                    foreach (var ch in ev.Choices)
                    {
                        string pv = string.IsNullOrEmpty(ch.PreviewDelta) ? "" : $" -> <color=#B8F2E6>{ch.PreviewDelta}</color>";
                        string blk = string.IsNullOrEmpty(ch.BlockedReason) ? "" : $" <color=#FF9AA2>[Blocked: {ch.BlockedReason}]</color>";
                        lines.Add($"  • [{ch.Index + 1}] {ch.Label}{blk}{pv}");
                    }
                    _liveEventText.text = string.Join("\n", lines);
                }
            }

            if (_forcedStatus != null)
            {
                _forcedStatus.text =
                    $"Forced Relic: {EventsHistoryService.ForcedRelic?.Name ?? "none"} · Forced Card: {EventsHistoryService.ForcedCard?.Name ?? "none"} · Last: {EventsHistoryService.LastForcedNote}";
            }

            _rulesList?.SetItems(EventsHistoryService.GetAllEventRulesCatalog());
        }

        private static VirtualScrollList<CatalogEntry>.RowHandle CreateRuleRow(RectTransform parent)
        {
            var row = PastelWidgets.CreateHorizontalRow("EventRuleRow", parent, spacing: 6f, minHeight: 24f);
            var st = new RuleRowState { Label = PastelWidgets.CreateLabel(row, "", fontSize: 12f) };
            return new VirtualScrollList<CatalogEntry>.RowHandle { Root = row, State = st };
        }

        private static void BindRuleRow(CatalogEntry item, VirtualScrollList<CatalogEntry>.RowHandle handle)
        {
            var st = (RuleRowState)handle.State;
            st.Label.text = $"<b>{item.Name}</b>  <color=#A9A4B8>{item.Detail}</color>";
        }
    }
}
