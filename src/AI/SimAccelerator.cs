using System;
using System.Collections.Generic;
using System.Diagnostics;
using CatMenu.Core;
using CatMenu.Diagnostics;
using CatMenu.GameBridge;
using CatMenu.Patches;
using TugOfWar.Bootstrap;
using TugOfWar.Run;
using UnityEngine;

namespace CatMenu.AI
{
    /// <summary>
    /// Simulation accelerator, live visual Overdrive SHM client, &amp; &lt;1 ms in-memory RunSave fork/restore engine
    /// for hybrid MCTS leaf rollouts and continuous visual/headless training strictly inside SaveRealm.AiIsolated.
    /// </summary>
    public static class SimAccelerator
    {
        private const float OverdriveTimeoutSec = 1.5f;
        private const float AutoRestartDelaySec = 2.5f;

        private static readonly Dictionary<int, string> InMemoryForkSlots = new Dictionary<int, string>();
        private static readonly ShmRingBuffer RingBuffer = new ShmRingBuffer();
        private static float _nextDecisionAt;

        // Non-blocking Overdrive state so visible Steam window never hitches waiting on Python MCTS
        private static bool _overdriveAwaitingResponse;
        private static float _overdriveRequestSentAt;
        private static FullGameObservation _pendingOverdriveObs;
        private static FactoredLegalMasks _pendingOverdriveMasks;
        private static float[] _pendingOverdriveSteer;

        // Live dense reward & terminal tracking across ticks
        private static string _rewardRunId = "";
        private static bool _hadActiveRun;
        private static float _prevKeepHpRatio = 1f;
        private static int _prevGold;
        private static int _prevAct;
        private static int _prevFloor;
        private static bool _prevInFight;
        private static bool _sentTerminalForRun;
        private static float _nextAutoRestartAt;

        /// <summary>When true in SaveRealm.AiIsolated, automatically starts a new isolated AI run after EndOfRun/MainMenu.</summary>
        public static bool AutoRestartAiRuns { get; set; }
        public static RaceChoice AutoRestartRace { get; set; } = RaceChoice.Bloomwardens;
        public static int AutoRestartTrial { get; set; } = 10;

        /// <summary>Live status telemetry for the in-game AI Pilot UI.</summary>
        public static bool OverdriveConnected { get; private set; }
        public static double LastOverdriveRttMs { get; private set; }

        /// <summary>Optional standalone ONNX delegate registered by OnnxPolicyRunner in M6.</summary>
        public static Func<FullGameObservation, FactoredLegalMasks, (FactoredAction action, float pWinFight, float pWinRun, float cvarHp, float clearSec, List<ScoredCandidateAction> top)>
            OnnxInferenceHook { get; set; }

        public static void Initialize()
        {
            Plugin.OnMainThreadTick += TickPilotLoop;
            if (AiVaultStore.IsHeadlessWorker)
            {
                AutomationPatches.ApplyHeadlessProcessSettings();
                StripVisualAndAudioEffects();
                RingBuffer.Open(AiVaultStore.WorkerId);
            }
        }

        public static void StripVisualAndAudioEffects()
        {
            if (!AiVaultStore.IsHeadlessWorker) return;
            try
            {
                AudioListener.volume = 0f;
                foreach (var ps in Il2Reflect.FindAll<ParticleSystem>())
                {
                    try { ps?.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear); ps?.Clear(true); } catch { }
                }
                var cams = Camera.allCameras;
                if (cams != null)
                    for (int i = 0; i < cams.Length; i++)
                        if (cams[i] != null) cams[i].enabled = false;
            }
            catch { }
        }

        /// <summary>
        /// Captures an in-memory RunSave JSON snapshot (&lt;1 ms) into forkSlotId (and persists to CatMenu_AI_Vault/ai_forks/).
        /// Strictly requires SaveRealm.AiIsolated.
        /// </summary>
        public static bool SaveInMemoryFork(int forkSlotId, bool persistToVault = false)
        {
            if (!SaveRealmManager.IsAiIsolated) return false;
            var r = RunContext.Run;
            if (r == null) return false;
            try
            {
                string json = RunSave.ToJson(r);
                if (string.IsNullOrEmpty(json)) return false;
                InMemoryForkSlots[forkSlotId] = json;
                if (persistToVault)
                    AiVaultStore.SaveForkSnapshot($"slot_{forkSlotId}", json);
                return true;
            }
            catch (Exception e)
            {
                Plugin.LogWarn("SimAccelerator.SaveInMemoryFork", e);
                return false;
            }
        }

        public static bool LoadInMemoryFork(int forkSlotId)
        {
            if (!SaveRealmManager.IsAiIsolated) return false;
            if (!InMemoryForkSlots.TryGetValue(forkSlotId, out string json))
                json = AiVaultStore.LoadForkSnapshot($"slot_{forkSlotId}");
            if (string.IsNullOrEmpty(json)) return false;

            try
            {
                var d = RunContext.Director;
                var restored = RunSave.FromJson(json, false);
                if (d == null || restored == null) return false;
                d.Run = restored;
                CatalogIndex.InvalidateRunCaches();
                return true;
            }
            catch (Exception e)
            {
                Plugin.LogWarn("SimAccelerator.LoadInMemoryFork", e);
                return false;
            }
        }

        private static void TickPilotLoop()
        {
            CognitiveTelemetryHub.PollIncomingControls();

            float now = InstanceRegistry.Clock;

            // Poll pending non-blocking Overdrive response every frame so visible gameplay stays 60+ FPS
            if (SaveRealmManager.PilotMode == AiPilotMode.Overdrive && _overdriveAwaitingResponse)
            {
                if (!SaveRealmManager.IsAiIsolated || CognitiveTelemetryHub.IsPausedByBreakpointOrUser)
                {
                    ClearPendingOverdrive();
                    return;
                }

                if (RingBuffer.IsOpen && RingBuffer.TryPollActionResponse(0, out var readyResp, requireCurrentObsSeq: true))
                {
                    LastOverdriveRttMs = Math.Max(0.1, (now - _overdriveRequestSentAt) * 1000.0);
                    OverdriveConnected = true;
                    var pObs = _pendingOverdriveObs;
                    var pMasks = _pendingOverdriveMasks;
                    var pSteer = _pendingOverdriveSteer;
                    ClearPendingOverdrive();
                    HandleOverdriveResponse(readyResp, pObs, pMasks, pSteer);
                    _nextDecisionAt = now + (AiVaultStore.IsHeadlessWorker ? 0.02f : 0.16f);
                    return;
                }

                if (now - _overdriveRequestSentAt < OverdriveTimeoutSec)
                    return;

                // Timed out waiting for Python Overdrive trainer -> fall back smoothly to HeuristicPilot
                OverdriveConnected = false;
                var fbObs = _pendingOverdriveObs;
                var fbMasks = _pendingOverdriveMasks;
                var fbSteer = _pendingOverdriveSteer;
                ClearPendingOverdrive();
                if (fbObs != null && fbMasks != null)
                {
                    ExecuteHeuristicFallback(fbObs, fbMasks, fbSteer);
                    _nextDecisionAt = now + (AiVaultStore.IsHeadlessWorker ? 0.02f : 0.18f);
                    return;
                }
            }
            else if (SaveRealmManager.PilotMode != AiPilotMode.Overdrive)
            {
                ClearPendingOverdrive();
                OverdriveConnected = false;
            }

            float interval = AiVaultStore.IsHeadlessWorker ? 0.02f : 0.18f;
            if (now < _nextDecisionAt) return;
            _nextDecisionAt = now + interval;

            float[] steer = CognitiveTelemetryHub.GetActiveSteeringVector();
            var obs = ObservationExtractor.Extract(steer);
            var masks = LegalActionMasker.Compute(obs);

            // Read-only CoachOnly mode: 0 actions executed, 100% safe in SaveRealm.Human!
            if (SaveRealmManager.PilotMode == AiPilotMode.CoachOnly)
            {
                var coachRanked = HeuristicPilot.RankCandidates(obs, masks, steer, topK: 5);
                float estWin = EstimateHeuristicWinProb(obs);
                CognitiveTelemetryHub.PublishFrame(obs, coachRanked, estWin, estWin * 0.92f, obs.Global[15] * 100f, 42f);
                return;
            }

            if (CognitiveTelemetryHub.ShouldTripBreakpoint(obs.Phase, CognitiveTelemetryHub.LatestFrame.PWinFight))
                CognitiveTelemetryHub.IsPausedByBreakpointOrUser = true;

            if (CognitiveTelemetryHub.IsPausedByBreakpointOrUser && !CognitiveTelemetryHub.StepOnceRequested)
                return;
            CognitiveTelemetryHub.StepOnceRequested = false;

            float stepReward = ComputeLiveStepReward(obs, out bool isDone);

            // Optional continuous visual training loop: auto-restart isolated AI run after EndOfRun / MainMenu
            if (SaveRealmManager.IsAiIsolated && AutoRestartAiRuns &&
                (obs.Phase == CampaignPhase.EndOfRun || (obs.Phase == CampaignPhase.MainMenu && !RunContext.InRun)))
            {
                if (SaveRealmManager.PilotMode == AiPilotMode.Overdrive && _hadActiveRun && !_sentTerminalForRun)
                {
                    PublishTerminalToOverdrive(obs, masks, stepReward);
                    _sentTerminalForRun = true;
                    _hadActiveRun = false;
                    _nextAutoRestartAt = now + AutoRestartDelaySec;
                    return;
                }

                if (_nextAutoRestartAt <= 0f)
                {
                    _nextAutoRestartAt = now + (_hadActiveRun ? AutoRestartDelaySec : 0.5f);
                    return;
                }

                if (now >= _nextAutoRestartAt)
                {
                    _nextAutoRestartAt = 0f;
                    _sentTerminalForRun = false;
                    _hadActiveRun = false;
                    bool restarted = SaveRealmManager.StartNewIsolatedAiRun(AutoRestartRace, AutoRestartTrial);
                    if (restarted)
                    {
                        ToastBus.Push($"=^･^= Auto-restarted isolated {AutoRestartRace} T{AutoRestartTrial} AI training run.");
                        return;
                    }
                }
                else
                {
                    return;
                }
            }
            else
            {
                _nextAutoRestartAt = 0f;
            }

            // Active execution modes require SaveRealm.AiIsolated (enforced by SaveRealmManager & ActionExecutor)
            if (SaveRealmManager.PilotMode == AiPilotMode.Overdrive)
            {
                if (!RingBuffer.IsOpen) RingBuffer.Open(CognitiveTelemetryHub.InstanceId);
                if (RingBuffer.IsOpen && SaveRealmManager.IsAiIsolated)
                {
                    bool publishDone = isDone && _hadActiveRun && !_sentTerminalForRun;
                    RingBuffer.PublishObservation(obs, masks, stepReward, RunContext.InFight, publishDone, RunContext.Run?.MapSeed ?? 0, RunContext.EffectiveTrialLevel);
                    if (publishDone)
                    {
                        _sentTerminalForRun = true;
                        _hadActiveRun = false;
                    }

                    int quickWaitMs = AiVaultStore.IsHeadlessWorker ? 50 : 4;
                    var sw = Stopwatch.StartNew();
                    if (RingBuffer.TryPollActionResponse(quickWaitMs, out var resp, requireCurrentObsSeq: true))
                    {
                        sw.Stop();
                        LastOverdriveRttMs = Math.Max(0.1, sw.Elapsed.TotalMilliseconds);
                        OverdriveConnected = true;
                        HandleOverdriveResponse(resp, obs, masks, steer);
                        return;
                    }

                    // Keep rendering smoothly while Python Gumbel MuZero computes its reply
                    _overdriveAwaitingResponse = true;
                    _overdriveRequestSentAt = now;
                    _pendingOverdriveObs = obs;
                    _pendingOverdriveMasks = masks;
                    _pendingOverdriveSteer = steer;
                    return;
                }
            }

            if (SaveRealmManager.PilotMode == AiPilotMode.StandaloneOnnx && OnnxInferenceHook != null)
            {
                var (onnxAct, pwf, pwr, cvar, csec, onnxTop) = OnnxInferenceHook(obs, masks);
                CognitiveTelemetryHub.PublishFrame(obs, onnxTop, pwf, pwr, cvar, csec);
                ActionExecutor.Execute(obs, masks, onnxAct);
                return;
            }

            ExecuteHeuristicFallback(obs, masks, steer);
        }

        private static void HandleOverdriveResponse(
            ShmPlannerResponse resp,
            FullGameObservation obs,
            FactoredLegalMasks masks,
            float[] steer)
        {
            if (resp == null || obs == null || masks == null) return;
            if (resp.Command == ShmOpcode.SaveFork) { SaveInMemoryFork(resp.ForkSlotId); return; }
            if (resp.Command == ShmOpcode.LoadFork) { LoadInMemoryFork(resp.ForkSlotId); return; }
            if (resp.Command != ShmOpcode.Step) return;

            var top = BuildCandidatesFromShm(resp, obs);
            if (top.Count == 0)
                top = HeuristicPilot.RankCandidates(obs, masks, steer, topK: 5);

            CognitiveTelemetryHub.PublishFrame(
                obs, top, resp.RootPWinFight, resp.RootPWinRun, resp.RootCvarKeepHp, resp.RootPredClearSec, resp.RationaleHeadline);
            ActionExecutor.Execute(obs, masks, resp.ChosenAction);
        }

        private static List<ScoredCandidateAction> BuildCandidatesFromShm(ShmPlannerResponse resp, FullGameObservation obs)
        {
            var list = new List<ScoredCandidateAction>(5);
            if (resp?.TopCandidates == null) return list;
            for (int i = 0; i < resp.TopCandidates.Length; i++)
            {
                var c = resp.TopCandidates[i];
                if (c.Visits <= 0f && c.Prior <= 0f) continue;
                var act = new FactoredAction((AiVerb)Math.Clamp(c.Verb, 0, 15), c.Source, c.Target);
                string srcName = c.Source >= 0 && c.Source < obs.TokenRecords.Count
                    ? obs.TokenRecords[c.Source].DisplayName
                    : $"#{c.Source}";
                string tgtStr = c.Target == FactoredLegalMasks.UntargetedIndex
                    ? ""
                    : c.Target < FactoredLegalMasks.YardTargets
                        ? $" -> ({c.Target % 12},{c.Target / 12})"
                        : c.Target >= 72 && c.Target < 76
                            ? $" -> L{c.Target - 72 + 1}"
                            : $" -> T{c.Target}";
                list.Add(new ScoredCandidateAction
                {
                    Action = act,
                    Score = c.QValue,
                    Prior = c.Prior,
                    DeltaWinPct = (c.QValue - resp.RootPWinFight) * 100f,
                    Label = $"{act.Verb} {srcName}{tgtStr}",
                    CausalWhy = $"MuZero Q={c.QValue:0.00} · N={c.Visits:0} · P={c.Prior:0.00}"
                });
            }
            return list;
        }

        private static void ExecuteHeuristicFallback(FullGameObservation obs, FactoredLegalMasks masks, float[] steer)
        {
            var ranked = HeuristicPilot.RankCandidates(obs, masks, steer, topK: 5);
            if (ranked.Count > 0)
            {
                float pWin = EstimateHeuristicWinProb(obs);
                CognitiveTelemetryHub.PublishFrame(obs, ranked, pWin, pWin * 0.90f, obs.Global[15] * 100f, 45f);
                ActionExecutor.Execute(obs, masks, ranked[0].Action);
            }
        }

        private static void PublishTerminalToOverdrive(FullGameObservation obs, FactoredLegalMasks masks, float reward)
        {
            if (!SaveRealmManager.IsAiIsolated) return;
            if (!RingBuffer.IsOpen) RingBuffer.Open(CognitiveTelemetryHub.InstanceId);
            if (RingBuffer.IsOpen)
                RingBuffer.PublishObservation(obs, masks, reward, false, true, RunContext.Run?.MapSeed ?? 0, RunContext.EffectiveTrialLevel);
        }

        private static void ClearPendingOverdrive()
        {
            _overdriveAwaitingResponse = false;
            _pendingOverdriveObs = null;
            _pendingOverdriveMasks = null;
            _pendingOverdriveSteer = null;
        }

        private static float ComputeLiveStepReward(FullGameObservation obs, out bool isDone)
        {
            string runId = RunContext.CurrentRunId ?? "";
            float hpRatio = Math.Clamp(obs.Global[15], 0f, 1.5f);
            int gold = RunContext.RealGold;
            int act = RunContext.CurrentAct;
            int floor = RunContext.CurrentFloor;
            bool inFight = RunContext.InFight;
            isDone = obs.Phase == CampaignPhase.EndOfRun || (_hadActiveRun && !RunContext.InRun && obs.Phase == CampaignPhase.MainMenu);

            // Preserve terminal reward even if Director.Run became null on EndOfRun (causing runId to flip to "")
            if (isDone)
            {
                float termReward = 0f;
                if (_hadActiveRun && !_sentTerminalForRun)
                {
                    float terminalHp = RunContext.Run != null ? hpRatio : _prevKeepHpRatio;
                    termReward = 1.5f * (terminalHp - _prevKeepHpRatio) + (terminalHp > 0.01f ? 1.0f : -1.0f);
                }
                _rewardRunId = "";
                _prevInFight = false;
                return Math.Clamp(termReward, -2f, 2f);
            }

            if (RunContext.InRun && !string.IsNullOrEmpty(runId))
                _hadActiveRun = true;

            if (runId != _rewardRunId)
            {
                _rewardRunId = runId;
                _prevKeepHpRatio = hpRatio;
                _prevGold = gold;
                _prevAct = act;
                _prevFloor = floor;
                _prevInFight = inFight;
                _sentTerminalForRun = false;
                return 0f;
            }

            float reward = 0f;
            reward += 1.5f * (hpRatio - _prevKeepHpRatio);
            if (_prevInFight && !inFight && obs.Phase != CampaignPhase.MainMenu)
                reward += 0.5f;
            if (act > _prevAct || floor > _prevFloor)
                reward += 0.25f;
            int goldDelta = Math.Clamp(gold - _prevGold, -50, 100);
            if (goldDelta != 0)
                reward += goldDelta * 0.002f;

            _prevKeepHpRatio = hpRatio;
            _prevGold = gold;
            _prevAct = act;
            _prevFloor = floor;
            _prevInFight = inFight;
            return Math.Clamp(reward, -2f, 2f);
        }

        private static float EstimateHeuristicWinProb(FullGameObservation obs)
        {
            float keepRatio = Math.Clamp(obs.Global[15], 0f, 1f);
            float supplyRatio = Math.Clamp(obs.Global[18], 0f, 1f);
            return Math.Clamp(0.25f + 0.55f * keepRatio + 0.15f * supplyRatio, 0.05f, 0.98f);
        }
    }
}
