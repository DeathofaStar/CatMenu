using System;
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
    public sealed class TimeRushTab : ICatMenuTab
    {
        public string Id => "timerush";
        public string Title => "Time Rush";
        public bool IsAiAccent => false;

        private readonly List<Func<bool>> _toggles = new List<Func<bool>>();
        private readonly List<Action> _syncs = new List<Action>();
        private TextMeshProUGUI _clockStatus;
        private TextMeshProUGUI _recordLabel;

        public void Build(RectTransform parent)
        {
            PastelWidgets.CreateVerticalScrollView(parent, out var content);

            var mainCard = PastelWidgets.CreateCard("TimeRushMain", content);
            PastelWidgets.CreateSectionHeader(mainCard, "Time Rush Countdown & Speedrun Clock");
            _clockStatus = PastelWidgets.CreateLabel(mainCard, "", fontSize: 13f, color: PastelNoirTheme.MintPurr, style: FontStyles.Bold);

            _toggles.Add(PastelWidgets.CreateToggleRow(
                mainCard, "Time Rush Enabled", "Starts countdown clock; reaching 0:00 forfeits the run.",
                () => TimeRushService.Enabled, v => ToastBus.Push(TimeRushService.SetEnabled(v))));
            _toggles.Add(PastelWidgets.CreateToggleRow(
                mainCard, "Hardcore Lock", "Disabling Time Rush mid-run forfeits immediately.",
                () => TimeRushService.Hardcore, v => TimeRushService.Hardcore = v));
            _toggles.Add(PastelWidgets.CreateToggleRow(
                mainCard, "Pause When Game Paused", "Freezes timer when combat pause menu is open.",
                () => TimeRushService.PauseWhenPaused, v => TimeRushService.PauseWhenPaused = v));
            _toggles.Add(PastelWidgets.CreateToggleRow(
                mainCard, "Tick Only In Fights", "Pauses countdown on campaign map & shop screens.",
                () => TimeRushService.OnlyInFights, v => TimeRushService.OnlyInFights = v));
            _toggles.Add(PastelWidgets.CreateToggleRow(
                mainCard, "Show Elapsed Run Clock When Off", "Displays speedrun elapsed timer even when Time Rush is off.",
                () => TimeRushService.ShowRunClock, TimeRushService.SetShowRunClock));

            _syncs.Add(PastelWidgets.CreateValueControl(
                content, "Starting Time Budget (Seconds)", 30, 7200, 60, true,
                () => TimeRushService.StartSeconds,
                v => TimeRushService.StartSeconds = Math.Max(10, v)));

            _syncs.Add(PastelWidgets.CreateValueControl(
                content, "Live Remaining Time (Seconds)", 0, 7200, 30, true,
                () => TimeRushService.Remaining,
                v => ToastBus.Push(TimeRushService.SetRemaining(v)),
                onReset: () => ToastBus.Push(TimeRushService.ResetTimeLeft())));

            var rulesCard = PastelWidgets.CreateCard("RulesCard", content, sakuraBorder: false);
            PastelWidgets.CreateSectionHeader(rulesCard, "Encounter Bonus & Act/Floor Reset Rules", iceGradient: true);
            for (int i = 0; i < TimeRushService.Rules.Count; i++)
            {
                int idx = i;
                var rule = TimeRushService.Rules[idx];
                _toggles.Add(PastelWidgets.CreateToggleRow(
                    rulesCard, rule.Title, $"Grants / resets {rule.Seconds:0}s when triggered.",
                    () => TimeRushService.Rules[idx].On, v => TimeRushService.Rules[idx].On = v));
            }

            var recCard = PastelWidgets.CreateCard("RecordCard", content);
            _recordLabel = PastelWidgets.CreateLabel(recCard, "", fontSize: 12.5f, color: PastelNoirTheme.MutedLilacSubtext);
            var btnRow = PastelWidgets.CreateHorizontalRow("RecBtns", recCard, spacing: 8f);
            PastelWidgets.CreateButton(btnRow, "Reset Options", () => { ToastBus.Push(TimeRushService.ResetOptions()); Refresh(); }, minWidth: 124f);
            PastelWidgets.CreateButton(btnRow, "Clear Fastest Record", () => { ToastBus.Push(TimeRushService.ClearFastestRecord()); Refresh(); }, palette: PastelNoirTheme.CoralDangerButtonColors, minWidth: 156f);

            Refresh();
        }

        public void Refresh()
        {
            for (int i = 0; i < _toggles.Count; i++) _toggles[i]();
            for (int i = 0; i < _syncs.Count; i++) _syncs[i]();
            if (_clockStatus != null)
            {
                _clockStatus.text =
                    $"Remaining: {TimeRushService.FormatTime(TimeRushService.Remaining)} · Elapsed: {TimeRushService.FormatTime(TimeRushService.Elapsed)} · Active: {(TimeRushService.EffectiveOn ? "YES" : "NO")}";
            }
            if (_recordLabel != null)
            {
                double best = TimeRushService.FastestClearSeconds;
                _recordLabel.text = best > 0
                    ? $"Personal Fastest Clear: {TimeRushService.FormatTime(best)} ({TimeRushService.FastestClearInfo})"
                    : "Personal Fastest Clear: none recorded yet.";
            }
        }
    }
}
