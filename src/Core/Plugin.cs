using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using CatMenu.Diagnostics;
using CatMenu.Features;
using CatMenu.GameBridge;
using CatMenu.Patches;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace CatMenu.Core
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class Plugin : BasePlugin
    {
        public const string PluginGuid = "CatMenu";
        public const string PluginName = "Cat Menu by Tiamavri";
        public const string PluginVersion = "1.0.0";

        public static ManualLogSource LoggerInstance { get; private set; }
        public static ConfigFile ConfigInstance { get; private set; }
        private static readonly HashSet<string> WarnedKeys = new HashSet<string>();

        /// <summary>Optional UI &amp; AI tick callbacks registered cleanly during startup.</summary>
        public static event Action OnMainThreadTick;
        public static Action<GameObject> UiInstaller { get; set; }

        static Plugin()
        {
            StateStore.RenameLegacyProcessionDevMenuFiles();
        }

        public override void Load()
        {
            LoggerInstance = Log;
            ConfigInstance = Config;

            CatMenuConfig.BindAll(Config);
            StateStore.InitializeAndMigrate();
            SaveRealmManager.Initialize();

            PresetsService.InitRegistry();
            HotkeyManager.Init(Config);

            if (CatMenuConfig.DumpOnStartup.Value)
                Dumper.EnsureStartupDumps();

            CheatsService.Load(Config);
            ModesService.Load(Config);
            TimeRushService.Load(Config);
            CoopSyncService.Load(Config);
            PresetsService.Load(Config);

            ClassInjector.RegisterTypeInIl2Cpp<CatMenuHostBehaviour>();
            var hostGo = new GameObject("CatMenuHost_v1");
            UnityEngine.Object.DontDestroyOnLoad(hostGo);
            hostGo.hideFlags = HideFlags.HideAndDontSave;
            hostGo.AddComponent<CatMenuHostBehaviour>();

            UiInstaller ??= CatMenu.UI.CatMenuController.Install;
            UiInstaller.Invoke(hostGo);
            CatMenu.AI.OnnxPolicyRunner.Initialize();
            CatMenu.AI.SimAccelerator.Initialize();

            PatchRegistry.ApplyAll(new Harmony(PluginGuid));
            LogInfo($"{PluginName} v{PluginVersion} loaded ({SaveRealmManager.RealmBadgeText}). Press F1 to toggle Pastel Noir uGUI.");
        }

        public static void TickAllSubsystems()
        {
            try { HotkeyManager.PollInput(); } catch (Exception e) { LogWarn("HotkeyManager.PollInput", e); }
            try { RunContext.Tick(); } catch (Exception e) { LogWarn("RunContext.Tick", e); }
            try { CheatsService.TickAutoplay(); } catch (Exception e) { LogWarn("CheatsService.TickAutoplay", e); }
            try { EventsHistoryService.Tick(); } catch (Exception e) { LogWarn("EventsHistoryService.Tick", e); }
            try { ModesService.Tick(); } catch (Exception e) { LogWarn("ModesService.Tick", e); }
            try { TrialsService.Tick(); } catch (Exception e) { LogWarn("TrialsService.Tick", e); }
            try { TimeRushService.Tick(); } catch (Exception e) { LogWarn("TimeRushService.Tick", e); }
            try { PresetsService.Tick(); } catch (Exception e) { LogWarn("PresetsService.Tick", e); }
            try { OnMainThreadTick?.Invoke(); } catch (Exception e) { LogWarn("OnMainThreadTick", e); }
        }

        public static void LogInfo(string msg) => LoggerInstance?.LogInfo(msg);

        public static void LogWarn(string scope, Exception ex)
        {
            if (WarnedKeys.Add(scope))
                LoggerInstance?.LogWarning($"[CatMenu:{scope}] {(ex?.InnerException ?? ex)?.Message}");
        }
    }

    public sealed class CatMenuHostBehaviour : MonoBehaviour
    {
        public CatMenuHostBehaviour(IntPtr ptr) : base(ptr) { }

        public void Update()
        {
            Plugin.TickAllSubsystems();
        }
    }
}
