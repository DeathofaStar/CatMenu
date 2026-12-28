using System;
using System.Collections.Generic;
using CatMenu.Core;
using CatMenu.ModApi;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using TMPro;
using UnityEngine;

namespace CatMenu.UI.Tabs
{
    /// <summary>
    /// Flagship Tab 15 — `QaHarnessTab`: Batch playtest &amp; mod-balance runner executing strictly
    /// inside `SaveRealm.AiIsolated` via `ICatMenuTestApi` (`CatMenuModSdk.Api`).
    /// </summary>
    public sealed class QaHarnessTab : ICatMenuTab
    {
        public string Id => "qa_harness";
        public string Title => "QA Harness";
        public bool IsAiAccent => true;

        private int _runCount = 12;
        private int _trialLevel = 10;
        private int _stackedConditions = 1;
        private string _suiteName = "ModBalanceSuite";

        private readonly List<Action> _syncs = new List<Action>();
        private TMP_InputField _suiteInput;
        private TextMeshProUGUI _realmBanner;
        private TextMeshProUGUI _reportOutput;

        public void Build(RectTransform parent)
        {
            PastelWidgets.CreateVerticalScrollView(parent, out var content);

            var cfgCard = PastelWidgets.CreateCard("QaConfigCard", content, sakuraBorder: true);
            PastelWidgets.CreateSectionHeader(cfgCard, "Batch QA & Mod-Balance Playtest Harness (ICatMenuTestApi)");
            _realmBanner = PastelWidgets.CreateLabel(
                cfgCard,
                "Execution Firewall: 100% of QA runs execute inside SaveRealm.AiIsolated (CatMenu_AI_Vault/). Human saves & Steam Cloud untouched.",
                fontSize: 12f,
                color: PastelNoirTheme.MintPurr);

            var nameRow = PastelWidgets.CreateHorizontalRow("SuiteNameRow", cfgCard, spacing: 8f);
            PastelWidgets.CreateLabel(nameRow, "Suite Tag:", fontSize: 12.5f, preferredWidth: 86f);
            _suiteInput = PastelWidgets.CreateInputField(nameRow, "ModBalanceSuite", val => _suiteName = string.IsNullOrWhiteSpace(val) ? "ModBalanceSuite" : val.Trim());
            _suiteInput.text = _suiteName;

            _syncs.Add(PastelWidgets.CreateValueControl(
                cfgCard, "Batch Run Count (N)", 1, 200, 4, true,
                () => _runCount, v => _runCount = Math.Clamp((int)Math.Round(v), 1, 500)));

            _syncs.Add(PastelWidgets.CreateValueControl(
                cfgCard, "Target Trial Level (0..13)", 0, 13, 1, true,
                () => _trialLevel, v => _trialLevel = Math.Clamp((int)Math.Round(v), 0, 13)));

            _syncs.Add(PastelWidgets.CreateValueControl(
                cfgCard, "Stacked Battlefield Conditions", 0, 6, 1, true,
                () => _stackedConditions, v => _stackedConditions = Math.Clamp((int)Math.Round(v), 0, 6)));

            var btnRow = PastelWidgets.CreateHorizontalRow("RunQaRow", cfgCard, spacing: 8f);
            PastelWidgets.CreateButton(
                btnRow,
                "Run Isolated QA Batch",
                ExecuteBatchQa,
                palette: PastelNoirTheme.SakuraAccentButtonColors,
                minWidth: 186f,
                height: 30f);

            PastelWidgets.CreateButton(
                btnRow,
                "Register Sample Mod Assertion",
                () =>
                {
                    CatMenuModSdk.Api.RegisterQaAssertion(
                        "keep_hp_non_negative",
                        () => null);
                    ToastBus.Push("Registered ICatMenuTestApi assertion 'keep_hp_non_negative'.");
                },
                palette: PastelNoirTheme.IceAccentButtonColors,
                minWidth: 210f,
                height: 30f);

            var outCard = PastelWidgets.CreateCard("QaReportCard", content, sakuraBorder: false);
            PastelWidgets.CreateSectionHeader(outCard, "Latest Batch Balance & Assertion Report", iceGradient: true);
            _reportOutput = PastelWidgets.CreateLabel(
                outCard,
                "Click 'Run Isolated QA Batch' (or run `cm-bench --runs 16 --trials 0..13` in fish) to generate win-rate delta tables.",
                fontSize: 12f,
                color: PastelNoirTheme.SoftCreamText);

            Refresh();
        }

        public void Refresh()
        {
            for (int i = 0; i < _syncs.Count; i++) _syncs[i]();
            if (_realmBanner != null)
                _realmBanner.text = $"Active SaveRealm: {SaveRealmManager.Current} · Batch QA Target Vault: {AiVaultStore.VaultRoot}";
        }

        private void ExecuteBatchQa()
        {
            var req = new QaBatchRequest
            {
                SuiteName = _suiteName,
                RunCount = _runCount,
                TrialLevel = _trialLevel,
                PilotMode = AiPilotMode.HeuristicPilot,
                OutputReportPath = System.IO.Path.Combine(AiVaultStore.VaultRoot, $"qa_report_{_suiteName}.md")
            };
            req.Races.AddRange(new[] { "Bloomwarden", "IroncladConcord", "HollowChoir", "Worldseed" });
            for (int i = 0; i < _stackedConditions; i++)
                req.ForcedConditions.Add($"cond_{i}");

            QaBatchReport rep = CatMenuModSdk.Api.RunIsolatedBatchQa(req);
            var lines = new List<string>
            {
                $"<b>Suite:</b> {rep.SuiteName} · <b>Executed Realm:</b> <color=#B8F2E6>{rep.ExecutedInRealm}</color>",
                $"<b>Victories:</b> {rep.Victories} / {rep.TotalRuns} ({(double)rep.Victories / Math.Max(1, rep.TotalRuns):P1}) · <b>Mean Clear:</b> {rep.MeanDurationSeconds:0.1}s",
                $"<b>Assertion Failures:</b> {rep.Failures.Count} · <b>Saved Markdown:</b> {req.OutputReportPath}"
            };
            foreach (var kv in rep.EntityWinDelta)
                lines.Add($"  • {kv.Key}: Win-Delta Score {kv.Value:+0.00;-0.00;0.00}");

            _reportOutput.text = string.Join("\n", lines);
            ToastBus.Push($"Completed {rep.TotalRuns} isolated QA runs ({rep.Victories} wins). Human saves untouched.");
        }
    }
}
