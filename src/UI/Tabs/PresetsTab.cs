using System.Collections.Generic;
using System.Linq;
using CatMenu.Core;
using CatMenu.Features;
using CatMenu.GameBridge;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using TMPro;
using UnityEngine;

namespace CatMenu.UI.Tabs
{
    public sealed class PresetsTab : ICatMenuTab
    {
        public string Id => "presets";
        public string Title => "Presets";
        public bool IsAiAccent => false;

        private sealed class PresetRowState
        {
            public TextMeshProUGUI Label;
            public string Name;
        }

        private readonly List<System.Func<bool>> _toggles = new List<System.Func<bool>>();
        private TextMeshProUGUI _activeSummary;
        private TMP_InputField _nameInput;
        private VirtualScrollList<KeyValuePair<string, string>> _presetList;

        public void Build(RectTransform parent)
        {
            PastelWidgets.CreateVerticalScrollView(parent, out var content);

            var lifeCard = PastelWidgets.CreateCard("LifecycleCard", content);
            PastelWidgets.CreateSectionHeader(lifeCard, "Run-Settings Persistence & Clean Reset");
            _activeSummary = PastelWidgets.CreateLabel(lifeCard, "", fontSize: 12.5f, color: PastelNoirTheme.SakuraLight);

            _toggles.Add(PastelWidgets.CreateToggleRow(
                lifeCard, "Keep Settings After Run Ends", "Prevents automatic reset to vanilla defaults on run start/end.",
                () => PresetsService.KeepAfterRun, PresetsService.SetKeepAfterRun));
            _toggles.Add(PastelWidgets.CreateToggleRow(
                lifeCard, "Keep Settings Across Game Launches", "Restores active run-settings snapshot on next Procession Engine boot.",
                () => PresetsService.KeepBetweenLaunches, PresetsService.SetKeepBetweenLaunches));

            var rstRow = PastelWidgets.CreateHorizontalRow("ResetBtns", lifeCard, spacing: 8f);
            PastelWidgets.CreateButton(rstRow, "Reset Everything to Defaults", () =>
            {
                PresetsService.ApplyDefaults();
                ToastBus.Push("All CatMenu run settings reset to defaults.");
                Refresh();
            }, palette: PastelNoirTheme.CoralDangerButtonColors, minWidth: 196f);
            PastelWidgets.CreateButton(rstRow, "Reset Cheats Only (Keep Modes)", () =>
            {
                PresetsService.ResetCheatsOnly();
                ToastBus.Push("Cheats reset; Modes & Time Rush kept.");
                Refresh();
            }, minWidth: 204f);

            var saveCard = PastelWidgets.CreateCard("SavePresetCard", content, sakuraBorder: false);
            PastelWidgets.CreateSectionHeader(saveCard, "Named JSON Presets (CatMenu_presets.json)", iceGradient: true);
            var saveRow = PastelWidgets.CreateHorizontalRow("SaveRow", saveCard, spacing: 8f);
            _nameInput = PastelWidgets.CreateInputField(saveRow, "Preset name (e.g. 'Practice Accord', 'Insanity Speedrun')...");
            PastelWidgets.CreateButton(saveRow, "Save Preset", () =>
            {
                ToastBus.Push(PresetsService.SavePreset(_nameInput.text));
                _nameInput.text = "";
                Refresh();
            }, palette: PastelNoirTheme.SakuraAccentButtonColors, minWidth: 112f);

            _presetList = new VirtualScrollList<KeyValuePair<string, string>>(saveCard, CreatePresetRow, BindPresetRow, minHeight: 200f);
            Refresh();
        }

        public void Refresh()
        {
            for (int i = 0; i < _toggles.Count; i++) _toggles[i]();
            if (_activeSummary != null)
                _activeSummary.text = "Active Profile: " + PresetsService.DescribeSnapshot(PresetsService.SerializeCurrent());
            _presetList?.SetItems(PresetsService.Presets.ToList());
        }

        private VirtualScrollList<KeyValuePair<string, string>>.RowHandle CreatePresetRow(RectTransform parent)
        {
            var row = PastelWidgets.CreateHorizontalRow("PresetRow", parent, spacing: 6f, minHeight: 26f);
            var st = new PresetRowState { Label = PastelWidgets.CreateLabel(row, "", fontSize: 12.5f) };
            PastelWidgets.CreateButton(row, "Load", () =>
            {
                if (!string.IsNullOrEmpty(st.Name)) { ToastBus.Push(PresetsService.LoadPreset(st.Name)); Refresh(); }
            }, palette: PastelNoirTheme.MintSafeButtonColors, minWidth: 70f, height: 24f);
            PastelWidgets.CreateButton(row, "Delete", () =>
            {
                if (!string.IsNullOrEmpty(st.Name)) { ToastBus.Push(PresetsService.DeletePreset(st.Name)); Refresh(); }
            }, palette: PastelNoirTheme.CoralDangerButtonColors, minWidth: 74f, height: 24f);
            return new VirtualScrollList<KeyValuePair<string, string>>.RowHandle { Root = row, State = st };
        }

        private static void BindPresetRow(KeyValuePair<string, string> kv, VirtualScrollList<KeyValuePair<string, string>>.RowHandle handle)
        {
            var st = (PresetRowState)handle.State;
            st.Name = kv.Key;
            st.Label.text = $"<b>{kv.Key}</b>  <color=#A9A4B8>({PresetsService.DescribeSnapshot(kv.Value)})</color>";
        }
    }
}
