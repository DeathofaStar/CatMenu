using System;
using System.Collections.Generic;
using CatMenu.AI;
using CatMenu.Core;
using CatMenu.GameBridge;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using TMPro;
using TugOfWar.Run;
using UnityEngine;

namespace CatMenu.UI.Overlays
{
    /// <summary>
    /// Isolated `AI Vault Chronicle` sub-view reading STRICTLY from `CatMenu_AI_Vault/ai_chronicle.jsonl`.
    /// 100% separated from vanilla `ChronicleScreen` and human `CatMenu_modded_chronicle.jsonl`.
    /// Supports one-click Time-Machine fork re-solve and safe "Clear AI Vault" maintenance.
    /// </summary>
    public sealed class AiVaultChronicleView
    {
        private sealed class RowWidgets
        {
            public TextMeshProUGUI SummaryLabel;
            public TextMeshProUGUI BlunderLabel;
            public AiChronicleEntry BoundEntry;
        }

        private RectTransform _root;
        private TextMeshProUGUI _headerStats;
        private VirtualScrollList<AiChronicleEntry> _list;

        public void Build(Transform parent)
        {
            _root = PastelWidgets.CreateCard("AiVaultChronicleView", parent, spacing: 6f, pad: 10, sakuraBorder: false);

            var topRow = PastelWidgets.CreateHorizontalRow("TopBar", _root, spacing: 8f, minHeight: 28f);
            PastelWidgets.CreateSectionHeader(topRow, "AI Vault Chronicle (100% Isolated from Human Chronicle)", iceGradient: true);

            PastelWidgets.CreateButton(topRow, "Refresh", Refresh, minWidth: 78f, height: 26f);
            PastelWidgets.CreateButton(
                topRow,
                "Clear AI Vault",
                () =>
                {
                    int removed = AiVaultStore.ClearVault(keepGhosts: true);
                    ToastBus.Push($"Cleared {removed} AI Vault artifact(s). Human saves untouched.");
                    Refresh();
                },
                palette: PastelNoirTheme.CoralDangerButtonColors,
                minWidth: 112f,
                height: 26f);

            _headerStats = PastelWidgets.CreateLabel(
                _root,
                $"Vault Path: {AiVaultStore.ChroniclePath}",
                fontSize: 11.5f,
                color: PastelNoirTheme.MutedLilacSubtext);

            _list = new VirtualScrollList<AiChronicleEntry>(
                _root,
                CreateRow,
                BindRow,
                minHeight: 165f,
                maxPoolRows: 64);

            Refresh();
        }

        public void Refresh()
        {
            if (_list == null) return;
            List<AiChronicleEntry> entries = AiVaultStore.ReadAiChronicle(maxEntries: 64);
            int wins = 0;
            for (int i = 0; i < entries.Count; i++) if (entries[i].Victory) wins++;
            double wr = entries.Count > 0 ? (wins * 100.0 / entries.Count) : 0.0;

            _headerStats.text =
                $"Isolated Ledger: {entries.Count} AI run(s) · Win Rate {wr:0.1}% · Zero overlap with vanilla ChronicleScreen or CatMenu_modded_chronicle.jsonl";
            _list.SetItems(entries);
        }

        private VirtualScrollList<AiChronicleEntry>.RowHandle CreateRow(RectTransform parent)
        {
            var card = PastelWidgets.CreateCard("AiChronicleRow", parent, spacing: 3f, pad: 7, sakuraBorder: false);
            var line1 = PastelWidgets.CreateHorizontalRow("Line1", card, spacing: 6f, minHeight: 24f);
            var sumLbl = PastelWidgets.CreateLabel(line1, "", fontSize: 12.5f, style: FontStyles.Bold);

            var state = new RowWidgets { SummaryLabel = sumLbl };
            PastelWidgets.CreateButton(
                line1,
                "Re-Solve in Time-Machine",
                () =>
                {
                    if (state.BoundEntry == null) return;
                    ReSolveEntryInVault(state.BoundEntry);
                },
                palette: PastelNoirTheme.IceAccentButtonColors,
                minWidth: 168f,
                height: 23f,
                fontSize: 11.5f);

            state.BlunderLabel = PastelWidgets.CreateLabel(card, "", fontSize: 11f, color: PastelNoirTheme.MutedLilacSubtext);
            return new VirtualScrollList<AiChronicleEntry>.RowHandle { Root = card, State = state };
        }

        private static void BindRow(AiChronicleEntry item, VirtualScrollList<AiChronicleEntry>.RowHandle handle)
        {
            var w = (RowWidgets)handle.State;
            w.BoundEntry = item;
            string outcome = item.Victory
                ? "<color=#B8F2E6>VICTORY</color>"
                : "<color=#FF9AA2>DEFEAT</color>";
            w.SummaryLabel.text =
                $"[{outcome}] Seed {item.Seed} · Trial {item.TrialLevel} · {item.RaceId} · Model: <color=#A8D8FF>{item.ModelTag}</color>";

            string blunderTxt = item.WorstBlunderTurn >= 0
                ? $"Worst Blunder: Turn {item.WorstBlunderTurn} (ΔP(Win) {item.WorstBlunderDeltaWin * 100.0:+0.0;-0.0;0.0}%) {item.WorstBlunderSummary}"
                : $"Act {item.FinalAct} Floor {item.FinalFloor} · {item.DecisionsTaken} decisions · {item.DurationSeconds:0.1}s";
            w.BlunderLabel.text = blunderTxt;
        }

        private static void ReSolveEntryInVault(AiChronicleEntry entry)
        {
            SaveRealmManager.EnterIsolatedAiSession("time-machine:" + entry.RunId);
            if (!string.IsNullOrEmpty(entry.ForkId))
            {
                string forkJson = AiVaultStore.LoadForkSnapshot(entry.ForkId);
                if (!string.IsNullOrEmpty(forkJson) && RunContext.Director != null)
                {
                    try
                    {
                        var loaded = RunSave.FromJson(forkJson, false);
                        if (loaded != null)
                        {
                            RunContext.Director.Run = loaded;
                            RunContext.Director.ShowMap();
                            ToastBus.Push($"Loaded AI Vault Time-Machine fork '{entry.ForkId}' (Human save untouched).");
                            return;
                        }
                    }
                    catch { }
                }
            }
            ToastBus.Push($"Queued Time-Machine seed {entry.Seed} (Trial {entry.TrialLevel}) inside SaveRealm.AiIsolated.");
        }
    }
}
