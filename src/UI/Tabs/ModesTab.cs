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
    public sealed class ModesTab : ICatMenuTab
    {
        public string Id => "modes";
        public string Title => "Modes";
        public bool IsAiAccent => false;

        private sealed class CondRowState
        {
            public TextMeshProUGUI TitleLabel;
            public TextMeshProUGUI ButtonLabel;
            public CatalogEntry Bound;
        }

        private TextMeshProUGUI _modeLabel;
        private readonly List<Action> _syncs = new List<Action>();
        private readonly List<Func<bool>> _toggles = new List<Func<bool>>();
        private VirtualScrollList<CatalogEntry> _condList;

        public void Build(RectTransform parent)
        {
            PastelWidgets.CreateVerticalScrollView(parent, out var content);

            var condCard = PastelWidgets.CreateCard("ConditionsCard", content);
            PastelWidgets.CreateSectionHeader(condCard, $"Stacked Battlefield Conditions (Capped at MaxConditions = {ModesService.MaxConditions})");

            var modeRow = PastelWidgets.CreateHorizontalRow("CondModeRow", condCard, spacing: 6f);
            _modeLabel = PastelWidgets.CreateLabel(modeRow, "", fontSize: 13f, style: FontStyles.Bold);
            PastelWidgets.CreateButton(modeRow, "Off", () => SetCondMode(0), minWidth: 64f);
            PastelWidgets.CreateButton(modeRow, "Random", () => SetCondMode(1), palette: PastelNoirTheme.IceAccentButtonColors, minWidth: 82f);
            PastelWidgets.CreateButton(modeRow, "Picked List", () => SetCondMode(2), palette: PastelNoirTheme.SakuraAccentButtonColors, minWidth: 96f);

            _syncs.Add(PastelWidgets.CreateValueControl(
                condCard, "Random Conditions Min", 0, ModesService.MaxConditions, 1, true,
                () => ModesService.RandMin,
                v => { ModesService.RandMin = Math.Clamp((int)Math.Round(v), 0, ModesService.MaxConditions); if (ModesService.RandMax < ModesService.RandMin) ModesService.RandMax = ModesService.RandMin; ModesService.MarkChanged(); }));

            _syncs.Add(PastelWidgets.CreateValueControl(
                condCard, "Random Conditions Max", 0, ModesService.MaxConditions, 1, true,
                () => ModesService.RandMax,
                v => { ModesService.RandMax = Math.Clamp((int)Math.Round(v), ModesService.RandMin, ModesService.MaxConditions); ModesService.MarkChanged(); }));

            _toggles.Add(PastelWidgets.CreateToggleRow(
                condCard, "Allow Duplicate Conditions", "Permits stacking the same battlefield condition multiple times.",
                () => ModesService.AllowDupes, v => { ModesService.AllowDupes = v; ModesService.MarkChanged(); }));
            _toggles.Add(PastelWidgets.CreateToggleRow(
                condCard, "Include Boss Fights", "Applies stacked battlefield conditions to Act Boss encounters.",
                () => ModesService.IncludeBoss, v => { ModesService.IncludeBoss = v; ModesService.MarkChanged(); }));

            _condList = new VirtualScrollList<CatalogEntry>(
                condCard,
                CreateCondRow,
                BindCondRow,
                minHeight: 165f);

            var costCard = PastelWidgets.CreateCard("RandomCostCard", content, sakuraBorder: false);
            PastelWidgets.CreateSectionHeader(costCard, "Random Supply Cost Multiplier Mode", iceGradient: true);
            _toggles.Add(PastelWidgets.CreateToggleRow(
                costCard, "Random Cost Mode Enabled", "Rerolls card, building, and wall supply multiplier every N plays.",
                () => ModesService.RandomCost, v => { ModesService.RandomCost = v; ModesService.MarkChanged(); }));
            _toggles.Add(PastelWidgets.CreateToggleRow(
                costCard, "Show Active Multiplier HUD Pill", "Displays current multiplier and plays until reroll during combat.",
                () => ModesService.ShowMultBox, ModesService.SetShowMultiplierBox));

            _syncs.Add(PastelWidgets.CreateValueControl(
                costCard, "Lowest Cost Multiplier", 0.1, 3.0, 0.1, false,
                () => ModesService.CostMin,
                v => { ModesService.CostMin = Math.Max(0.0, v); if (ModesService.CostMax < ModesService.CostMin) ModesService.CostMax = ModesService.CostMin; ModesService.MarkChanged(); }));

            _syncs.Add(PastelWidgets.CreateValueControl(
                costCard, "Highest Cost Multiplier", 0.1, 5.0, 0.1, false,
                () => ModesService.CostMax,
                v => { ModesService.CostMax = Math.Max(ModesService.CostMin, v); ModesService.MarkChanged(); }));

            _syncs.Add(PastelWidgets.CreateValueControl(
                costCard, "Reroll Every N Plays", 1, 20, 1, true,
                () => ModesService.CostEvery,
                v => { ModesService.CostEvery = Math.Max(1, (int)Math.Round(v)); ModesService.MarkChanged(); }));

            Refresh();
        }

        public void Refresh()
        {
            string[] names = { "Off", "Random Per Fight", $"Picked ({ModesService.Picked.Count}/{ModesService.MaxConditions})" };
            if (_modeLabel != null)
                _modeLabel.text = "Condition Mode: " + names[Math.Clamp(ModesService.CondMode, 0, 2)];
            for (int i = 0; i < _syncs.Count; i++) _syncs[i]();
            for (int i = 0; i < _toggles.Count; i++) _toggles[i]();
            _condList?.SetItems(CatalogIndex.GetConditionCatalog());
        }

        private void SetCondMode(int m)
        {
            ModesService.CondMode = m;
            ModesService.MarkChanged();
            Refresh();
        }

        private VirtualScrollList<CatalogEntry>.RowHandle CreateCondRow(RectTransform parent)
        {
            var row = PastelWidgets.CreateHorizontalRow("CondRow", parent, spacing: 8f, minHeight: 26f);
            var lbl = PastelWidgets.CreateLabel(row, "", fontSize: 12.5f);
            var state = new CondRowState { TitleLabel = lbl };
            var (_, btnLbl, _) = PastelWidgets.CreateButton(
                row,
                "Pick",
                () =>
                {
                    if (state.Bound == null) return;
                    if (ModesService.Picked.Contains(state.Bound.Id))
                        ModesService.Picked.Remove(state.Bound.Id);
                    else if (ModesService.Picked.Count < ModesService.EffectiveConditionCap)
                        ModesService.Picked.Add(state.Bound.Id);
                    else
                        ToastBus.Push($"Capped at {ModesService.EffectiveConditionCap} stacked conditions.");
                    ModesService.MarkChanged();
                    Refresh();
                },
                minWidth: 84f,
                height: 24f);
            state.ButtonLabel = btnLbl;
            return new VirtualScrollList<CatalogEntry>.RowHandle { Root = row, State = state };
        }

        private static void BindCondRow(CatalogEntry item, VirtualScrollList<CatalogEntry>.RowHandle handle)
        {
            var st = (CondRowState)handle.State;
            st.Bound = item;
            bool picked = ModesService.Picked.Contains(item.Id);
            st.TitleLabel.text = $"<b>{item.Name}</b>  <color=#A9A4B8>{item.Detail}</color>";
            st.ButtonLabel.text = picked ? "Picked" : "+ Add";
            st.ButtonLabel.color = picked ? PastelNoirTheme.MintPurr : PastelNoirTheme.SoftCreamText;
        }
    }
}
