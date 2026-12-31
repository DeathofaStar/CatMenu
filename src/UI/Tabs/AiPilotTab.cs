using System;
using CatMenu.AI;
using CatMenu.Core;
using CatMenu.UI.Overlays;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using TMPro;
using TugOfWar.Bootstrap;
using UnityEngine;

namespace CatMenu.UI.Tabs
{
    /// <summary>
    /// Flagship Tab 14 — `AiPilotTab`:
    /// - Mode Switcher (Coach Only Read-Only · Overdrive MuZero+basalt-start · Standalone &lt;2ms ONNX · Heuristic Pilot)
    /// - Step / Pause / Conditional Breakpoints controls
    /// - Isolated AI Run Launcher (New Isolated AI Run, Resume Parked AI Vault Run, Fork Current Human Run -> AI Vault, Return to Human Realm)
    /// - Live Conversational Coach Chat Drawer + Isolated `AI Vault Chronicle` sub-view
    /// </summary>
    public sealed class AiPilotTab : ICatMenuTab
    {
        public string Id => "ai_pilot";
        public string Title => "AI Pilot";
        public bool IsAiAccent => true;

        private readonly CoachHudOverlay _coachOverlay;
        private readonly LiveCoachChatDrawer _chatDrawer = new LiveCoachChatDrawer();
        private readonly AiVaultChronicleView _vaultChronicle = new AiVaultChronicleView();
        private readonly DemoRecorder _demoRecorder = new DemoRecorder();

        private TextMeshProUGUI _realmStatusBanner;
        private TextMeshProUGUI _modeStatusLabel;
        private TextMeshProUGUI _onnxStatusLabel;
        private int _launchTrial = 10;
        private RaceChoice _launchRace = RaceChoice.Bloomwardens;
        private Action _trialSync;
        private Func<bool> _hudToggleSync;
        private Func<bool> _demoToggleSync;
        private Func<bool> _autoRestartSync;
        private bool _recordingDemos;

        public AiPilotTab(CoachHudOverlay coachOverlay)
        {
            _coachOverlay = coachOverlay;
        }

        public void Build(RectTransform parent)
        {
            PastelWidgets.CreateVerticalScrollView(parent, out var content);

            // 1. Save-Realm Isolation & Mode Switcher Card
            var modeCard = PastelWidgets.CreateCard("AiModeCard", content, sakuraBorder: true);
            PastelWidgets.CreateSectionHeader(modeCard, "=^･^= Cognitive Pilot Mode & SaveRealm Firewall");
            _realmStatusBanner = PastelWidgets.CreateLabel(modeCard, "", fontSize: 13f, style: FontStyles.Bold);
            _modeStatusLabel = PastelWidgets.CreateLabel(modeCard, "", fontSize: 12f, color: PastelNoirTheme.MutedLilacSubtext);
            _onnxStatusLabel = PastelWidgets.CreateLabel(modeCard, "", fontSize: 11.5f, color: PastelNoirTheme.CelestialLight);

            var modeBtns = PastelWidgets.CreateHorizontalRow("ModeButtons", modeCard, spacing: 6f, minHeight: 30f);
            PastelWidgets.CreateButton(modeBtns, "Coach Only (Human Safe)", () => SwitchMode(AiPilotMode.CoachOnly), palette: PastelNoirTheme.MintSafeButtonColors, minWidth: 176f, height: 28f);
            PastelWidgets.CreateButton(modeBtns, "Overdrive (MuZero + Basalt)", () => SwitchMode(AiPilotMode.Overdrive), palette: PastelNoirTheme.SakuraAccentButtonColors, minWidth: 192f, height: 28f);
            PastelWidgets.CreateButton(modeBtns, "Standalone <2ms ONNX", () => SwitchMode(AiPilotMode.StandaloneOnnx), palette: PastelNoirTheme.IceAccentButtonColors, minWidth: 172f, height: 28f);
            PastelWidgets.CreateButton(modeBtns, "Heuristic Pilot", () => SwitchMode(AiPilotMode.HeuristicPilot), minWidth: 122f, height: 28f);

            // Execution step / pause / breakpoints bar
            var ctrlBtns = PastelWidgets.CreateHorizontalRow("ExecControlBar", modeCard, spacing: 6f, minHeight: 26f);
            PastelWidgets.CreateButton(ctrlBtns, "Pause AI", () => { CognitiveTelemetryHub.IsPausedByBreakpointOrUser = true; Refresh(); }, minWidth: 86f, height: 25f);
            PastelWidgets.CreateButton(ctrlBtns, "Resume AI", () => { CognitiveTelemetryHub.IsPausedByBreakpointOrUser = false; Refresh(); }, palette: PastelNoirTheme.MintSafeButtonColors, minWidth: 94f, height: 25f);
            PastelWidgets.CreateButton(ctrlBtns, "Step 1 Tick", () => { CognitiveTelemetryHub.IsPausedByBreakpointOrUser = true; CognitiveTelemetryHub.StepOnceRequested = true; Refresh(); }, palette: PastelNoirTheme.IceAccentButtonColors, minWidth: 96f, height: 25f);
            PastelWidgets.CreateButton(ctrlBtns, "Arm Breakpoints (Bazaar/Anomaly/<35%)", () =>
            {
                CognitiveTelemetryHub.ActiveControl.Breakpoints.Clear();
                CognitiveTelemetryHub.ActiveControl.Breakpoints.AddRange(new[] { "AnomalyScreen", "BazaarScreen", "BossFight", "WinProbBelow:0.35" });
                ToastBus.Push("Armed conditional breakpoints: Anomaly, Bazaar, Boss, P(Win) < 35%.");
            }, minWidth: 256f, height: 25f);

            _hudToggleSync = PastelWidgets.CreateToggleRow(
                modeCard,
                "Show Draggable Stockfish-Style Coach HUD Overlay (F6)",
                "Displays live P(Win Fight/Run), Top-3 recommended moves, Yard Haste/Accord highlights, and OpenCode directives.",
                () => _coachOverlay != null && _coachOverlay.IsVisible,
                v =>
                {
                    if (_coachOverlay != null) _coachOverlay.IsVisible = v;
                    if (CatMenuConfig.ShowCoachOverlay != null) CatMenuConfig.ShowCoachOverlay.Value = v;
                });

            _autoRestartSync = PastelWidgets.CreateToggleRow(
                modeCard,
                "Auto-Restart Isolated AI Runs (Continuous Visual Training)",
                "Automatically starts the next isolated AI Vault run after Victory/Defeat so you can watch live training nonstop.",
                () => SimAccelerator.AutoRestartAiRuns,
                v =>
                {
                    SimAccelerator.AutoRestartAiRuns = v;
                    SimAccelerator.AutoRestartRace = _launchRace;
                    SimAccelerator.AutoRestartTrial = _launchTrial;
                    ToastBus.Push(v ? "Enabled continuous visual AI run auto-restart (AI Vault only)." : "Disabled AI auto-restart.");
                });

            _demoToggleSync = PastelWidgets.CreateToggleRow(
                modeCard,
                "Record Demonstration Trajectories to CatMenu_AI_Vault/demos/",
                "Streams binary (obs, masks, action, reward) trajectories for MuZero BC/DAgger warm-start.",
                () => _recordingDemos,
                v =>
                {
                    _recordingDemos = v;
                    if (v) { _demoRecorder.StartSession("live"); ToastBus.Push("Recording BC/DAgger demo -> " + _demoRecorder.ActiveFilePath); }
                    else { _demoRecorder.StopSession(); ToastBus.Push("Stopped demo recording."); }
                });

            // 2. Isolated AI Run Launcher Card (Core Invariant #2)
            var launchCard = PastelWidgets.CreateCard("IsolatedLauncherCard", content, sakuraBorder: false);
            PastelWidgets.CreateSectionHeader(launchCard, "Isolated AI Sandbox Vault Run Launcher (Human Saves Frozen & Untouched)", iceGradient: true);

            _trialSync = PastelWidgets.CreateValueControl(
                launchCard, "Isolated AI Run Trial Level (0..13)", 0, 13, 1, true,
                () => _launchTrial, v =>
                {
                    _launchTrial = Math.Clamp((int)Math.Round(v), 0, 13);
                    SimAccelerator.AutoRestartTrial = _launchTrial;
                });

            var raceRow = PastelWidgets.CreateHorizontalRow("RacePickRow", launchCard, spacing: 6f);
            PastelWidgets.CreateLabel(raceRow, "AI Run Race:", fontSize: 12.5f, preferredWidth: 96f);
            foreach (RaceChoice rc in Enum.GetValues(typeof(RaceChoice)))
            {
                var captured = rc;
                PastelWidgets.CreateButton(raceRow, captured.ToString(), () =>
                {
                    _launchRace = captured;
                    SimAccelerator.AutoRestartRace = captured;
                    ToastBus.Push("Selected AI race: " + captured);
                }, minWidth: 118f, height: 25f);
            }

            var launchBtns = PastelWidgets.CreateHorizontalRow("LaunchButtons", launchCard, spacing: 8f, minHeight: 30f);
            PastelWidgets.CreateButton(
                launchBtns,
                "Start New Isolated AI Run",
                () =>
                {
                    SimAccelerator.AutoRestartRace = _launchRace;
                    SimAccelerator.AutoRestartTrial = _launchTrial;
                    bool ok = SaveRealmManager.StartNewIsolatedAiRun(_launchRace, _launchTrial);
                    ToastBus.Push(ok
                        ? $"Started isolated {_launchRace} T{_launchTrial} run in CatMenu_AI_Vault (Human save untouched)."
                        : "Enter Main Menu / GameDirector ready state to start isolated AI run.");
                    Refresh();
                },
                palette: PastelNoirTheme.SakuraAccentButtonColors,
                minWidth: 186f,
                height: 29f);

            PastelWidgets.CreateButton(
                launchBtns,
                "Resume Parked AI Vault Run",
                () =>
                {
                    bool ok = SaveRealmManager.ResumeIsolatedAiRun();
                    ToastBus.Push(ok ? "Resumed isolated AI Vault run." : "No parked ai_active_run.json in CatMenu_AI_Vault.");
                    Refresh();
                },
                palette: PastelNoirTheme.IceAccentButtonColors,
                minWidth: 196f,
                height: 29f);

            PastelWidgets.CreateButton(
                launchBtns,
                "Fork Human Run -> AI Vault",
                () =>
                {
                    SaveRealmManager.ForkHumanRunToAiVault("manual-ui-fork", out string detail);
                    ToastBus.Push("Forked to AI Vault (Human save frozen untouched): " + detail);
                    Refresh();
                },
                palette: PastelNoirTheme.MintSafeButtonColors,
                minWidth: 192f,
                height: 29f);

            PastelWidgets.CreateButton(
                launchBtns,
                "Return to Human Realm",
                () =>
                {
                    SimAccelerator.AutoRestartAiRuns = false;
                    SaveRealmManager.ReturnToHumanRealm();
                    ToastBus.Push("Returned to SaveRealm.Human. Your original Human save is ready & untouched.");
                    Refresh();
                },
                minWidth: 168f,
                height: 29f);

            // 3. Live Conversational Coach Chat Drawer
            _chatDrawer.Build(content);

            // 4. Isolated AI Vault Chronicle Sub-View
            _vaultChronicle.Build(content);

            Refresh();
        }

        public void Refresh()
        {
            bool isolated = SaveRealmManager.IsAiIsolated;
            if (_realmStatusBanner != null)
            {
                _realmStatusBanner.text = SaveRealmManager.RealmBadgeText;
                _realmStatusBanner.color = isolated ? PastelNoirTheme.SakuraPink : PastelNoirTheme.MintPurr;
            }
            if (_modeStatusLabel != null)
            {
                bool humanDisk = SaveRealmManager.HumanSaveExistsOnDisk();
                bool aiDisk = AiVaultStore.HasActiveRun();
                _modeStatusLabel.text =
                    $"Active Mode: <b>{SaveRealmManager.PilotMode}</b> · Paused: {(CognitiveTelemetryHub.IsPausedByBreakpointOrUser ? "YES" : "NO")} · " +
                    $"Human Disk Save Parked: {(humanDisk ? "YES (Protected)" : "None")} · AI Vault Active Save: {(aiDisk ? "YES" : "None")}";
            }
            if (_onnxStatusLabel != null)
            {
                string overdriveTag = SaveRealmManager.PilotMode == AiPilotMode.Overdrive
                    ? (SimAccelerator.OverdriveConnected
                        ? $"Overdrive Live SHM: CONNECTED ({SimAccelerator.LastOverdriveRttMs:0.0} ms) · "
                        : "Overdrive Live SHM: Waiting for `cm-train --live` (Heuristic fallback active) · ")
                    : "";
                _onnxStatusLabel.text = overdriveTag + $"Embedded ONNX Engine: {OnnxPolicyRunner.StatusSummary}" +
                                        (OnnxPolicyRunner.LastInferenceMs > 0 ? $" · Last Step: {OnnxPolicyRunner.LastInferenceMs:0.20} ms" : "");
            }

            _trialSync?.Invoke();
            _hudToggleSync?.Invoke();
            _autoRestartSync?.Invoke();
            _demoToggleSync?.Invoke();
            _chatDrawer.Refresh();
            _vaultChronicle.Refresh();
        }

        private void SwitchMode(AiPilotMode mode)
        {
            SaveRealmManager.SetPilotMode(mode, out string msg);
            ToastBus.Push(msg);
            Refresh();
        }
    }
}
