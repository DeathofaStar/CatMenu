using CatMenu.Core;
using CatMenu.Features;
using CatMenu.GameBridge;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using TMPro;
using UnityEngine;

namespace CatMenu.UI.Tabs
{
    public sealed class TrialsCoopTab : ICatMenuTab
    {
        public string Id => "trials_coop";
        public string Title => "Trials & Co-Op";
        public bool IsAiAccent => false;

        private TextMeshProUGUI _activeTrialStatus;
        private TextMeshProUGUI _raceProgressLabel;
        private TextMeshProUGUI _coopStatusLabel;

        public void Build(RectTransform parent)
        {
            PastelWidgets.CreateVerticalScrollView(parent, out var content);

            var tCard = PastelWidgets.CreateCard("TrialsCard", content);
            PastelWidgets.CreateSectionHeader(tCard, "Modded Trials 11–13 (Vanilla Save & Steam Cloud Safe)");
            _activeTrialStatus = PastelWidgets.CreateLabel(tCard, "", fontSize: 13f, color: PastelNoirTheme.SakuraLight, style: FontStyles.Bold);

            for (int lv = 11; lv <= 13; lv++)
            {
                int captured = lv;
                var row = PastelWidgets.CreateCard($"Trial_{lv}", tCard, spacing: 3f, pad: 8, sakuraBorder: false);
                PastelWidgets.CreateLabel(row, $"Trial {TrialsService.FullName(captured)} — {TrialsService.PastelTag("MODDED")}", fontSize: 13f, style: FontStyles.Bold);
                PastelWidgets.CreateLabel(row, TrialsService.Description(captured), fontSize: 12f, color: PastelNoirTheme.MutedLilacSubtext);
            }

            _raceProgressLabel = PastelWidgets.CreateLabel(tCard, "", fontSize: 12f, color: PastelNoirTheme.CelestialLight);

            var latticeCard = PastelWidgets.CreateCard("LatticeCard", content, sakuraBorder: false);
            PastelWidgets.CreateSectionHeader(latticeCard, "Lattice 'Steady Clock' & Human Modded Chronicle", iceGradient: true);
            PastelWidgets.CreateLabel(
                latticeCard,
                "• <b>Steady Clock</b>: Modded Lattice upgrade visible strictly while LatticeScreen is open (reports 0 outside LatticeScreen to preserve vanilla save structs).\n" +
                "• <b>Human Modded Chronicle</b>: Human runs on Trials 11–13 or Steady Clock are archived in <color=#FFB3D9>CatMenu_modded_chronicle.jsonl</color> and stripped from vanilla Steam Cloud via RunTelemetry.DropRunRow + ChronicleCloud.DropRun.",
                fontSize: 12f,
                color: PastelNoirTheme.SoftCreamText);

            var coopCard = PastelWidgets.CreateCard("CoopCard", content);
            PastelWidgets.CreateSectionHeader(coopCard, "Steam Co-Op Handshake & Shared Rule Sync");
            _coopStatusLabel = PastelWidgets.CreateLabel(coopCard, "", fontSize: 12.5f, color: PastelNoirTheme.MintPurr);

            Refresh();
        }

        public void Refresh()
        {
            if (_activeTrialStatus != null)
            {
                int eff = RunContext.EffectiveTrialLevel;
                string tag = eff > 10 ? $" ({TrialsService.ShortName(eff)} · reports Trial 10 to vanilla engine)" : " (Vanilla)";
                _activeTrialStatus.text = $"Current Run Effective Trial: {eff}{tag} · Active Realm: {SaveRealmManager.Current}";
            }

            if (_raceProgressLabel != null)
            {
                var parts = new System.Collections.Generic.List<string>();
                foreach (string rid in CatalogIndex.AllRaceIds())
                    parts.Add($"{rid}: T{TrialsService.BestBeaten(rid)}");
                parts.Add($"Co-Op: T{TrialsService.BestBeaten(TrialsService.CoopProgressionKey)}");
                _raceProgressLabel.text = "Best Beaten Trials: " + string.Join(" · ", parts);
            }

            if (_coopStatusLabel != null)
            {
                _coopStatusLabel.text = CoopSyncService.InCoop
                    ? $"In Co-Op Session · Unanimous CatMenu Handshake: {(CoopSyncService.ModdedAllowed ? "YES (Trials 11–13 enabled)" : "NO (Vanilla-only fallback; cheats locked)")}"
                    : "Solo Session · Co-op Steam lobby metadata keys (catmenu / catmenu_v) standby.";
            }
        }
    }
}
