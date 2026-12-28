using System;
using System.Collections.Generic;
using CatMenu.Core;
using CatMenu.Diagnostics;
using CatMenu.GameBridge;
using CatMenu.Patches;
using TugOfWar.Run;
using UnityEngine;

namespace CatMenu.AI
{
    /// <summary>
    /// Headless simulation accelerator &amp; &lt;1 ms in-memory RunSave fork/restore engine for hybrid MCTS leaf rollouts
    /// and Counterfactual Time-Machine replays under CATMENU_AI_WORKER=1 / SaveRealm.AiIsolated.
    /// </summary>
    public static class SimAccelerator
    {
        private static readonly Dictionary<int, string> InMemoryForkSlots = new Dictionary<int, string>();
        private static readonly ShmRingBuffer RingBuffer = new ShmRingBuffer();
        private static float _nextDecisionAt;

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

            // Active execution modes require SaveRealm.AiIsolated (enforced by SaveRealmManager & ActionExecutor)
            if (SaveRealmManager.PilotMode == AiPilotMode.Overdrive)
            {
                if (!RingBuffer.IsOpen) RingBuffer.Open(CognitiveTelemetryHub.InstanceId);
                if (RingBuffer.IsOpen && SaveRealmManager.IsAiIsolated)
                {
                    RingBuffer.PublishObservation(obs, masks, 0f, RunContext.InFight, false, RunContext.Run?.MapSeed ?? 0, RunContext.EffectiveTrialLevel);
                    if (RingBuffer.TryPollActionResponse(AiVaultStore.IsHeadlessWorker ? 50 : 8, out var resp))
                    {
                        if (resp.Command == ShmOpcode.SaveFork) { SaveInMemoryFork(resp.ForkSlotId); return; }
                        if (resp.Command == ShmOpcode.LoadFork) { LoadInMemoryFork(resp.ForkSlotId); return; }
                        if (resp.Command == ShmOpcode.Step)
                        {
                            var top = HeuristicPilot.RankCandidates(obs, masks, steer, topK: 5);
                            CognitiveTelemetryHub.PublishFrame(obs, top, resp.RootPWinFight, resp.RootPWinRun, resp.RootCvarKeepHp, resp.RootPredClearSec, resp.RationaleHeadline);
                            ActionExecutor.Execute(obs, masks, resp.ChosenAction);
                            return;
                        }
                    }
                }
            }

            if (SaveRealmManager.PilotMode == AiPilotMode.StandaloneOnnx && OnnxInferenceHook != null)
            {
                var (onnxAct, pwf, pwr, cvar, csec, onnxTop) = OnnxInferenceHook(obs, masks);
                CognitiveTelemetryHub.PublishFrame(obs, onnxTop, pwf, pwr, cvar, csec);
                ActionExecutor.Execute(obs, masks, onnxAct);
                return;
            }

            // HeuristicPilot (or graceful fallback when Overdrive / ONNX server is offline)
            var ranked = HeuristicPilot.RankCandidates(obs, masks, steer, topK: 5);
            if (ranked.Count > 0)
            {
                float pWin = EstimateHeuristicWinProb(obs);
                CognitiveTelemetryHub.PublishFrame(obs, ranked, pWin, pWin * 0.90f, obs.Global[15] * 100f, 45f);
                ActionExecutor.Execute(obs, masks, ranked[0].Action);
            }
        }

        private static float EstimateHeuristicWinProb(FullGameObservation obs)
        {
            float keepRatio = Math.Clamp(obs.Global[15], 0f, 1f);
            float supplyRatio = Math.Clamp(obs.Global[18], 0f, 1f);
            return Math.Clamp(0.25f + 0.55f * keepRatio + 0.15f * supplyRatio, 0.05f, 0.98f);
        }
    }
}
