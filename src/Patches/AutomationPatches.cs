using System;
using CatMenu.Core;
using TugOfWar.Bootstrap;
using UnityEngine;

namespace CatMenu.Patches
{
    /// <summary>
    /// Headless CATMENU_AI_WORKER=1 acceleration hooks: strips rendering/audio overhead, locks deterministic
    /// fixed-delta stepping, and tracks screen transitions for ModalWatchdog auto-recovery.
    /// </summary>
    public static class AutomationPatches
    {
        public static float FixedWorkerStepSeconds { get; set; } = 0.05f;
        public static float LastScreenTransitionClock { get; private set; }

        public static void Register()
        {
            var me = typeof(AutomationPatches);

            foreach (string nav in new[] { "ShowMap", "ShowMainMenu", "StartBattle", "EnterNode", "ShowPendingReward", "ShowLattice" })
                PatchRegistry.PatchMethod("Automation", "Track screen transition heartbeat", typeof(GameDirector), nav,
                    postfix: PatchRegistry.ResolveHandler(me, nameof(ScreenTransition_Postfix)), optional: true);

            if (AiVaultStore.IsHeadlessWorker)
                ApplyHeadlessProcessSettings();
        }

        public static void ApplyHeadlessProcessSettings()
        {
            try
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = -1;
                Application.runInBackground = true;
                AudioListener.pause = true;
                AudioListener.volume = 0f;
                Time.fixedDeltaTime = FixedWorkerStepSeconds;

                var cams = Camera.allCameras;
                if (cams != null)
                    for (int i = 0; i < cams.Length; i++)
                        if (cams[i] != null) cams[i].enabled = false;
            }
            catch (Exception e) { Plugin.LogWarn("AutomationPatches.ApplyHeadlessProcessSettings", e); }
        }

        private static void ScreenTransition_Postfix()
        {
            LastScreenTransitionClock = InstanceRegistry.Clock;
            InstanceRegistry.InvalidateCombatCaches();
        }
    }
}
