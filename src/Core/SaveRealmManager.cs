using System;
using TugOfWar.Bootstrap;
using TugOfWar.Run;

namespace CatMenu.Core
{
    /// <summary>
    /// Central coordinator enforcing Invariant #2: Total AI-vs-Human Save &amp; UI Realm Isolation.
    /// </summary>
    public static class SaveRealmManager
    {
        public const string IsolatedHeaderBadge = "=^･^= AI SANDBOX VAULT · HUMAN SAVES UNTOUCHED";
        public const string HumanHeaderBadge = "HUMAN REALM · VANILLA SAVE SAFE";

        public static SaveRealm Current { get; private set; } = SaveRealm.Human;
        public static AiPilotMode PilotMode { get; private set; } = AiPilotMode.CoachOnly;
        public static string ActiveSessionTag { get; private set; } = "human";
        public static int AiActionsExecutedInSession { get; private set; }
        public static bool IsAiIsolated => Current == SaveRealm.AiIsolated;

        /// <summary>True briefly while vanilla UI (Main Menu Continue) queries real human RunSave state.</summary>
        [ThreadStatic]
        internal static bool BypassIsolationForHumanCheck;

        public static event Action<SaveRealm, AiPilotMode> OnRealmChanged;

        public static string RealmBadgeText => IsAiIsolated ? IsolatedHeaderBadge : HumanHeaderBadge;

        public static void Initialize()
        {
            AiVaultStore.EnsureDirectories();
            if (AiVaultStore.IsHeadlessWorker)
            {
                Current = SaveRealm.AiIsolated;
                PilotMode = AiPilotMode.Overdrive;
                ActiveSessionTag = "headless-worker-" + (string.IsNullOrEmpty(AiVaultStore.WorkerId) ? "0" : AiVaultStore.WorkerId);
                Plugin.LogInfo($"[SaveRealm] Headless worker initialized strictly in SaveRealm.AiIsolated ({AiVaultStore.VaultRoot}).");
            }
            else
            {
                Current = SaveRealm.Human;
                PilotMode = AiPilotMode.CoachOnly;
                ActiveSessionTag = "human";
            }
        }

        /// <summary>
        /// Sets the AI Pilot mode. Read-only CoachOnly executes 0 actions and stays in SaveRealm.Human
        /// if the session is currently Human. Switching into any active AI execution mode while in a Human
        /// run automatically forks the run into CatMenu_AI_Vault, freezing the player's Human save untouched.
        /// </summary>
        public static bool SetPilotMode(AiPilotMode mode, out string statusMessage)
        {
            if (mode == AiPilotMode.CoachOnly)
            {
                PilotMode = AiPilotMode.CoachOnly;
                statusMessage = IsAiIsolated
                    ? "Coach Only active (session remains in AI Sandbox Vault until you exit to Human Realm)."
                    : "Coach Only (Read-Only): Human saves remain active and 100% untouched.";
                OnRealmChanged?.Invoke(Current, PilotMode);
                return true;
            }

            // Active AI execution requested!
            if (Current == SaveRealm.Human)
            {
                var liveRun = TryGetLiveRun();
                if (liveRun != null)
                {
                    bool forked = ForkHumanRunToAiVault($"PilotMode->{mode}", out string forkNote);
                    if (!forked)
                    {
                        statusMessage = "Blocked AI activation: could not fork human run safely (" + forkNote + ").";
                        return false;
                    }
                    PilotMode = mode;
                    statusMessage = $"Forked run to AI Sandbox Vault ({mode}). Pre-handover Human save is frozen & untouched!";
                    OnRealmChanged?.Invoke(Current, PilotMode);
                    return true;
                }

                EnterIsolatedAiSession($"PilotMode->{mode}");
            }

            PilotMode = mode;
            statusMessage = $"AI Pilot mode set to {mode} inside isolated AI Sandbox Vault.";
            OnRealmChanged?.Invoke(Current, PilotMode);
            return true;
        }

        /// <summary>
        /// Parks any human disk save untouched and switches the live session to SaveRealm.AiIsolated.
        /// </summary>
        public static void EnterIsolatedAiSession(string reason)
        {
            Current = SaveRealm.AiIsolated;
            ActiveSessionTag = string.IsNullOrWhiteSpace(reason) ? "ai-isolated" : reason;
            AiActionsExecutedInSession = 0;
            AiVaultStore.EnsureDirectories();
            Plugin.LogInfo($"[SaveRealm] Switched to SaveRealm.AiIsolated ({ActiveSessionTag}) -> {AiVaultStore.VaultRoot}");
            OnRealmChanged?.Invoke(Current, PilotMode);
        }

        /// <summary>
        /// Clones the live Human RunState via RunSave.ToJson into CatMenu_AI_Vault/ai_active_run.json,
        /// replaces GameDirector.Instance.Run with an isolated deserialized clone, and activates SaveRealm.AiIsolated.
        /// The player's vanilla Human RunSave on disk is NEVER modified or deleted.
        /// </summary>
        public static bool ForkHumanRunToAiVault(string reason, out string detail)
        {
            var director = TryGetDirector();
            var liveRun = director?.Run;
            if (liveRun == null)
            {
                EnterIsolatedAiSession(reason);
                detail = "No active human run in memory; entered clean AI Sandbox Vault.";
                return true;
            }

            try
            {
                string json = RunSave.ToJson(liveRun);
                if (string.IsNullOrWhiteSpace(json))
                {
                    detail = "RunSave.ToJson returned empty payload.";
                    return false;
                }

                AiVaultStore.WriteActiveRunJson(json);
                AiVaultStore.SaveForkSnapshot("handover_" + (liveRun.RunId ?? "run"), json);

                Current = SaveRealm.AiIsolated;
                ActiveSessionTag = "fork:" + (reason ?? "handover");
                AiActionsExecutedInSession = 0;

                // Hydrate an isolated RunState instance so mutations never touch the parked human RunState pointer
                var cloned = RunSave.FromJson(json, false);
                if (cloned != null && director != null)
                    director.Run = cloned;

                detail = $"Cloned RunId={liveRun.RunId} to {AiVaultStore.ActiveRunPath}";
                Plugin.LogInfo("[SaveRealm] ForkHumanRunToAiVault succeeded: " + detail);
                OnRealmChanged?.Invoke(Current, PilotMode);
                return true;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                Plugin.LogWarn("SaveRealmManager.ForkHumanRunToAiVault", ex);
                return false;
            }
        }

        public static bool StartNewIsolatedAiRun(RaceChoice race, int trialLevel, string passive = "", string wall = "")
        {
            EnterIsolatedAiSession($"new-ai-run:{race}:T{trialLevel}");
            if (PilotMode == AiPilotMode.CoachOnly)
                PilotMode = AiPilotMode.HeuristicPilot;

            try
            {
                var director = TryGetDirector();
                if (director == null) return false;
                int vanillaSafeTrial = Math.Clamp(trialLevel, 0, 10);
                if (trialLevel > 10)
                    Features.TrialsService.PendingModdedTrial = trialLevel;
                director.StartNewRun(race, vanillaSafeTrial, false, passive ?? "", wall ?? "");
                if (director.Run != null)
                    AiVaultStore.WriteActiveRunJson(RunSave.ToJson(director.Run));
                return true;
            }
            catch (Exception ex)
            {
                Plugin.LogWarn("SaveRealmManager.StartNewIsolatedAiRun", ex);
                return false;
            }
        }

        public static bool ResumeIsolatedAiRun()
        {
            string json = AiVaultStore.ReadActiveRunJson();
            if (string.IsNullOrWhiteSpace(json)) return false;
            EnterIsolatedAiSession("resume-ai-vault");
            try
            {
                var director = TryGetDirector();
                var loaded = RunSave.FromJson(json, false);
                if (director == null || loaded == null) return false;
                director.Run = loaded;
                director.ShowMap();
                return true;
            }
            catch (Exception ex)
            {
                Plugin.LogWarn("SaveRealmManager.ResumeIsolatedAiRun", ex);
                return false;
            }
        }

        /// <summary>
        /// Exits SaveRealm.AiIsolated back to SaveRealm.Human (disabling active AI execution first)
        /// and returns to Main Menu so the player's untouched Human RunSave is ready to continue.
        /// </summary>
        public static void ReturnToHumanRealm()
        {
            if (AiVaultStore.IsHeadlessWorker) return; // Headless fleet workers are locked permanently to AiIsolated

            var director = TryGetDirector();
            try
            {
                if (IsAiIsolated && director?.Run != null)
                    AiVaultStore.WriteActiveRunJson(RunSave.ToJson(director.Run));
            }
            catch { }

            PilotMode = AiPilotMode.CoachOnly;
            Current = SaveRealm.Human;
            ActiveSessionTag = "human";
            AiActionsExecutedInSession = 0;

            try
            {
                if (director != null)
                {
                    director.Run = null;
                    director.ShowMainMenu();
                }
            }
            catch { }

            Plugin.LogInfo("[SaveRealm] Returned cleanly to SaveRealm.Human; human saves untouched.");
            OnRealmChanged?.Invoke(Current, PilotMode);
        }

        /// <summary>
        /// Called before any AI action is dispatched to the game engine.
        /// Guarantees 0 AI actions can ever execute in SaveRealm.Human.
        /// </summary>
        public static void AssertAndRecordAiAction(string actionSummary)
        {
            if (Current != SaveRealm.AiIsolated)
            {
                bool ok = ForkHumanRunToAiVault("auto-guard:" + actionSummary, out string detail);
                if (!ok || Current != SaveRealm.AiIsolated)
                    throw new InvalidOperationException("SaveRealm Firewall blocked AI action in SaveRealm.Human: " + detail);
            }
            AiActionsExecutedInSession++;
        }

        public static bool HumanSaveExistsOnDisk()
        {
            try
            {
                BypassIsolationForHumanCheck = true;
                return RunSave.HasActiveRun();
            }
            catch { return false; }
            finally { BypassIsolationForHumanCheck = false; }
        }

        private static GameDirector TryGetDirector()
        {
            try { return InstanceRegistry.Director; } catch { return null; }
        }

        private static RunState TryGetLiveRun()
        {
            try { return InstanceRegistry.Director?.Run; } catch { return null; }
        }
    }
}
