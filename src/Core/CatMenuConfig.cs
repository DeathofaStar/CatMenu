using System;
using System.Collections.Generic;
using BepInEx.Configuration;

namespace CatMenu.Core
{
    public static class CatMenuConfig
    {
        public static ConfigEntry<bool> DumpOnStartup { get; private set; }
        public static ConfigEntry<float> WindowX { get; private set; }
        public static ConfigEntry<float> WindowY { get; private set; }
        public static ConfigEntry<float> WindowWidth { get; private set; }
        public static ConfigEntry<float> WindowHeight { get; private set; }
        public static ConfigEntry<float> UiScale { get; private set; }
        public static ConfigEntry<string> PlayerTeamOverride { get; private set; }
        public static ConfigEntry<string> BasaltBaseUrl { get; private set; }
        public static ConfigEntry<string> ShmWorkerName { get; private set; }
        public static ConfigEntry<bool> ShowCoachOverlay { get; private set; }

        public static void BindAll(ConfigFile cfg)
        {
            DumpOnStartup = cfg.Bind("Dump", "DumpOnStartup", true, "Write key_classes_1..7 dumps on startup when missing.");
            WindowX = cfg.Bind("Menu", "WindowX", -1f, "Menu X offset in reference canvas coordinates.");
            WindowY = cfg.Bind("Menu", "WindowY", -1f, "Menu Y offset in reference canvas coordinates.");
            WindowWidth = cfg.Bind("Menu", "WindowWidth", 1220f, "Menu width in reference canvas pixels.");
            WindowHeight = cfg.Bind("Menu", "WindowHeight", 760f, "Menu height in reference canvas pixels.");
            UiScale = cfg.Bind("Menu", "UiScale", 1.0f, "User UI scale multiplier (0.6 - 2.2).");
            PlayerTeamOverride = cfg.Bind("General", "PlayerTeam", "", "Which Team enum represents the local player (empty = auto-detect).");
            BasaltBaseUrl = cfg.Bind("AI", "BasaltUrl", Environment.GetEnvironmentVariable("CATMENU_BASALT_URL") ?? "http://127.0.0.1:8080/v1",
                "OpenAI-compatible basalt-start server base URL.");
            ShmWorkerName = cfg.Bind("AI", "ShmWorkerName", Environment.GetEnvironmentVariable("CATMENU_WORKER_ID") ?? "0",
                "Instance/worker identifier for /dev/shm/catmenu_rl_<id> and catmenu_cognitive_<id>.json.");
            ShowCoachOverlay = cfg.Bind("AI", "ShowCoachOverlay", true, "Display the draggable Pastel Noir Stockfish-style Coach HUD.");
        }
    }

    public readonly struct ToastEntry
    {
        public readonly string Message;
        public readonly float Timestamp;
        public ToastEntry(string message, float timestamp) { Message = message; Timestamp = timestamp; }
    }

    /// <summary>
    /// Decouples domain/patch notifications from the UI layer so Core, GameBridge, Patches, and AI
    /// never depend on IMGUI or uGUI implementation details.
    /// </summary>
    public static class ToastBus
    {
        private static readonly List<ToastEntry> Recent = new List<ToastEntry>();

        public static IReadOnlyList<ToastEntry> Entries => Recent;

        public static void Push(string message, bool log = true)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            float now = InstanceRegistry.Clock;
            if (!log && Recent.Count > 0 && now - Recent[Recent.Count - 1].Timestamp < 0.45f)
                Recent.RemoveAt(Recent.Count - 1);
            Recent.Add(new ToastEntry(message, now));
            while (Recent.Count > 6)
                Recent.RemoveAt(0);
            if (log)
                Plugin.LogInfo("[Toast] " + message);
        }

        public static ToastEntry? Latest(float maxAgeSeconds = 6f)
        {
            if (Recent.Count == 0) return null;
            var last = Recent[Recent.Count - 1];
            return InstanceRegistry.Clock - last.Timestamp <= maxAgeSeconds ? last : (ToastEntry?)null;
        }
    }
}
