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
    public sealed class FightTab : ICatMenuTab
    {
        public string Id => "fight";
        public string Title => "Fight";
        public bool IsAiAccent => false;

        private readonly List<Action> _valueSyncs = new List<Action>();
        private Func<bool> _spareYardsSync;
        private TextMeshProUGUI _teamLabel;

        public void Build(RectTransform parent)
        {
            PastelWidgets.CreateVerticalScrollView(parent, out var content);

            _valueSyncs.Add(PastelWidgets.CreateValueControl(
                content, "Real Gold Purse", 0, 50000, 100, true,
                () => RunContext.RealGold,
                v => ToastBus.Push(RunContext.SetGold((int)Math.Round(v)).Message),
                onReset: () => ToastBus.Push(RunContext.ResetGold().Message)));

            _valueSyncs.Add(PastelWidgets.CreateValueControl(
                content, "Starting Supply Bonus", 0, 500, 5, false,
                () => RunContext.StartingSupplyBonus,
                v => ToastBus.Push(RunContext.SetStartingSupplyBonus(v).Message),
                onReset: () => ToastBus.Push(RunContext.ResetStartingSupplyBonus().Message)));

            _valueSyncs.Add(PastelWidgets.CreateValueControl(
                content, "Live Fight Supply", 0, 1000, 25, false,
                () => RunContext.FightSupply,
                v => ToastBus.Push(RunContext.SetFightSupply(v).Message),
                onReset: () => ToastBus.Push(RunContext.ResetFightSupply().Message)));

            _valueSyncs.Add(PastelWidgets.CreateValueControl(
                content, "Escalation Stacks", 0, 100, 1, true,
                () => RunContext.Escalation,
                v => ToastBus.Push(RunContext.SetEscalation((long)Math.Round(v)).Message),
                onReset: () => ToastBus.Push(RunContext.ResetEscalation().Message)));

            var actCard = PastelWidgets.CreateCard("CombatActions", content);
            PastelWidgets.CreateSectionHeader(actCard, "Instant Combat Controls & Waves");
            var row1 = PastelWidgets.CreateHorizontalRow("Row1", actCard, spacing: 8f);
            PastelWidgets.CreateButton(row1, "Instant Victory", () => ToastBus.Push(BattleBridge.ForceInstantVictory().Message), palette: PastelNoirTheme.MintSafeButtonColors, minWidth: 132f);
            PastelWidgets.CreateButton(row1, "Send Enemy Wave", () => ToastBus.Push(BattleBridge.SendReinforcementWave().Message), palette: PastelNoirTheme.IceAccentButtonColors, minWidth: 142f);
            PastelWidgets.CreateButton(row1, "Spawn Elite Wave", () => ToastBus.Push(BattleBridge.SpawnEliteWave(CheatsService.EliteCount).Message), palette: PastelNoirTheme.SakuraAccentButtonColors, minWidth: 142f);

            _valueSyncs.Add(PastelWidgets.CreateValueControl(
                actCard, "Elites Per Lane", 1, 25, 1, true,
                () => CheatsService.EliteCount,
                v => CheatsService.EliteCount = Math.Clamp((int)Math.Round(v), 1, 50)));

            var nukeCard = PastelWidgets.CreateCard("NukeCard", content, sakuraBorder: false);
            PastelWidgets.CreateSectionHeader(nukeCard, "Lane Unit Clearing & Team Resolver", iceGradient: true);
            _spareYardsSync = PastelWidgets.CreateToggleRow(
                nukeCard, "Spare Units Inside Yards", "Prevents unit nukes from killing units standing inside stronghold yards.",
                () => CheatsService.NukeSparesYards, v => CheatsService.NukeSparesYards = v);

            var nukeRow = PastelWidgets.CreateHorizontalRow("NukeBtns", nukeCard, spacing: 8f);
            PastelWidgets.CreateButton(nukeRow, "Nuke All Enemies", () => ToastBus.Push(BattleBridge.NukeUnits(-1, true, false, CheatsService.NukeSparesYards).Message), palette: PastelNoirTheme.CoralDangerButtonColors, minWidth: 138f);
            PastelWidgets.CreateButton(nukeRow, "Nuke Lane A Enemies", () => ToastBus.Push(BattleBridge.NukeUnits(0, true, false, CheatsService.NukeSparesYards).Message), minWidth: 146f);
            PastelWidgets.CreateButton(nukeRow, "Nuke Lane B Enemies", () => ToastBus.Push(BattleBridge.NukeUnits(1, true, false, CheatsService.NukeSparesYards).Message), minWidth: 146f);
            PastelWidgets.CreateButton(nukeRow, "Nuke Friendly Units", () => ToastBus.Push(BattleBridge.NukeUnits(-1, false, true, CheatsService.NukeSparesYards).Message), minWidth: 144f);

            var teamRow = PastelWidgets.CreateHorizontalRow("TeamRow", nukeCard, spacing: 8f);
            _teamLabel = PastelWidgets.CreateLabel(teamRow, "", fontSize: 12.5f, color: PastelNoirTheme.MutedLilacSubtext);
            PastelWidgets.CreateButton(teamRow, "Cycle Player Team", () => { ToastBus.Push(RunContext.CyclePlayerTeam()); Refresh(); }, minWidth: 140f);

            Refresh();
        }

        public void Refresh()
        {
            for (int i = 0; i < _valueSyncs.Count; i++) _valueSyncs[i]();
            _spareYardsSync?.Invoke();
            if (_teamLabel != null)
                _teamLabel.text = "Detected Player Team: " + RunContext.PlayerTeamName;
        }
    }
}
