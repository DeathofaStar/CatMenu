using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using BepInEx;

namespace CatMenu.Core
{
    public sealed class AiChronicleEntry
    {
        public string RunId { get; set; } = "";
        public string TimestampUtc { get; set; } = "";
        public string ModelTag { get; set; } = "heuristic-v1";
        public string PilotMode { get; set; } = "HeuristicPilot";
        public string RaceId { get; set; } = "";
        public int Seed { get; set; }
        public int TrialLevel { get; set; }
        public int FinalAct { get; set; }
        public int FinalFloor { get; set; }
        public bool Victory { get; set; }
        public double DurationSeconds { get; set; }
        public int DecisionsTaken { get; set; }
        public int WorstBlunderTurn { get; set; } = -1;
        public double WorstBlunderDeltaWin { get; set; }
        public string WorstBlunderSummary { get; set; } = "";
        public string ForkId { get; set; } = "";
    }

    /// <summary>
    /// Dedicated persistence store for SaveRealm.AiIsolated under BepInEx/config/CatMenu_AI_Vault/
    /// (or $CATMENU_AI_VAULT_DIR, automatically scoped to workers/worker_&lt;id&gt;/ for fleet workers).
    /// NEVER reads or writes human RunSave or human CatMenu_modded_chronicle.jsonl.
    /// </summary>
    public static class AiVaultStore
    {
        private static readonly object Sync = new object();
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        public static string BaseVaultRoot
        {
            get
            {
                string envDir = Environment.GetEnvironmentVariable("CATMENU_AI_VAULT_DIR");
                if (!string.IsNullOrWhiteSpace(envDir))
                    return envDir.Trim();
                return Path.Combine(Paths.ConfigPath, "CatMenu_AI_Vault");
            }
        }

        public static string WorkerId => Environment.GetEnvironmentVariable("CATMENU_WORKER_ID")?.Trim() ?? "";

        public static bool IsHeadlessWorker =>
            string.Equals(Environment.GetEnvironmentVariable("CATMENU_AI_WORKER"), "1", StringComparison.Ordinal);

        public static string VaultRoot
        {
            get
            {
                string root = BaseVaultRoot;
                string wid = WorkerId;
                if (!string.IsNullOrEmpty(wid))
                    return Path.Combine(root, "workers", "worker_" + SanitizeId(wid));
                return root;
            }
        }

        public static string ActiveRunPath => Path.Combine(VaultRoot, "ai_active_run.json");
        public static string ChroniclePath => Path.Combine(VaultRoot, "ai_chronicle.jsonl");
        public static string GhostsDir => Path.Combine(BaseVaultRoot, "ai_ghosts");
        public static string ForksDir => Path.Combine(VaultRoot, "ai_forks");
        public static string DemosDir => Path.Combine(VaultRoot, "demos");
        public static string LogsDir => Path.Combine(VaultRoot, "logs");
        public static string MechanicsCachePath => Path.Combine(BaseVaultRoot, "mechanics_ir_cache.json");

        public static void EnsureDirectories()
        {
            Directory.CreateDirectory(VaultRoot);
            Directory.CreateDirectory(GhostsDir);
            Directory.CreateDirectory(ForksDir);
            Directory.CreateDirectory(DemosDir);
            Directory.CreateDirectory(LogsDir);
        }

        public static bool HasActiveRun()
        {
            try { return File.Exists(ActiveRunPath) && new FileInfo(ActiveRunPath).Length > 2; }
            catch { return false; }
        }

        public static string ReadActiveRunJson()
        {
            lock (Sync)
            {
                try { return File.Exists(ActiveRunPath) ? File.ReadAllText(ActiveRunPath, Encoding.UTF8) : null; }
                catch (Exception ex) { Plugin.LogWarn("AiVaultStore.ReadActiveRun", ex); return null; }
            }
        }

        public static void WriteActiveRunJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return;
            lock (Sync)
            {
                try
                {
                    EnsureDirectories();
                    AtomicWriteText(ActiveRunPath, json);
                }
                catch (Exception ex) { Plugin.LogWarn("AiVaultStore.WriteActiveRun", ex); }
            }
        }

        public static void DeleteActiveRun()
        {
            lock (Sync)
            {
                try
                {
                    if (File.Exists(ActiveRunPath) && !IsSymlink(ActiveRunPath))
                        File.Delete(ActiveRunPath);
                }
                catch (Exception ex) { Plugin.LogWarn("AiVaultStore.DeleteActiveRun", ex); }
            }
        }

        public static void AppendAiChronicle(AiChronicleEntry entry)
        {
            if (entry == null) return;
            lock (Sync)
            {
                try
                {
                    EnsureDirectories();
                    if (string.IsNullOrEmpty(entry.TimestampUtc))
                        entry.TimestampUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                    string line = JsonSerializer.Serialize(entry, JsonOpts) + "\n";
                    File.AppendAllText(ChroniclePath, line, Encoding.UTF8);
                }
                catch (Exception ex) { Plugin.LogWarn("AiVaultStore.AppendChronicle", ex); }
            }
        }

        public static List<AiChronicleEntry> ReadAiChronicle(int maxEntries = 200)
        {
            var list = new List<AiChronicleEntry>();
            lock (Sync)
            {
                try
                {
                    if (!File.Exists(ChroniclePath)) return list;
                    var lines = File.ReadAllLines(ChroniclePath, Encoding.UTF8);
                    for (int i = lines.Length - 1; i >= 0 && list.Count < maxEntries; i--)
                    {
                        string l = lines[i];
                        if (string.IsNullOrWhiteSpace(l)) continue;
                        try
                        {
                            var item = JsonSerializer.Deserialize<AiChronicleEntry>(l, JsonOpts);
                            if (item != null) list.Add(item);
                        }
                        catch { }
                    }
                }
                catch (Exception ex) { Plugin.LogWarn("AiVaultStore.ReadChronicle", ex); }
            }
            return list;
        }

        public static string SaveForkSnapshot(string forkId, string runJson, string metaJson = null)
        {
            if (string.IsNullOrWhiteSpace(runJson)) return null;
            string safeId = SanitizeId(string.IsNullOrWhiteSpace(forkId) ? ("fork_" + DateTime.UtcNow.Ticks) : forkId);
            lock (Sync)
            {
                try
                {
                    EnsureDirectories();
                    string runPath = Path.Combine(ForksDir, safeId + ".run.json");
                    AtomicWriteText(runPath, runJson);
                    if (!string.IsNullOrWhiteSpace(metaJson))
                        AtomicWriteText(Path.Combine(ForksDir, safeId + ".meta.json"), metaJson);
                    return safeId;
                }
                catch (Exception ex) { Plugin.LogWarn("AiVaultStore.SaveFork", ex); return null; }
            }
        }

        public static string LoadForkSnapshot(string forkId)
        {
            if (string.IsNullOrWhiteSpace(forkId)) return null;
            string runPath = Path.Combine(ForksDir, SanitizeId(forkId) + ".run.json");
            lock (Sync)
            {
                try { return File.Exists(runPath) ? File.ReadAllText(runPath, Encoding.UTF8) : null; }
                catch (Exception ex) { Plugin.LogWarn("AiVaultStore.LoadFork", ex); return null; }
            }
        }

        public static int ClearVault(bool keepGhosts = true)
        {
            int removed = 0;
            lock (Sync)
            {
                try
                {
                    if (File.Exists(ActiveRunPath) && !IsSymlink(ActiveRunPath)) { File.Delete(ActiveRunPath); removed++; }
                    if (File.Exists(ChroniclePath) && !IsSymlink(ChroniclePath)) { File.Delete(ChroniclePath); removed++; }
                    removed += ClearDirectoryFiles(ForksDir);
                    removed += ClearDirectoryFiles(DemosDir);
                    if (!keepGhosts) removed += ClearDirectoryFiles(GhostsDir);
                }
                catch (Exception ex) { Plugin.LogWarn("AiVaultStore.ClearVault", ex); }
            }
            return removed;
        }

        private static int ClearDirectoryFiles(string dir)
        {
            int count = 0;
            if (!Directory.Exists(dir)) return 0;
            foreach (string f in Directory.GetFiles(dir))
            {
                if (!IsSymlink(f)) { File.Delete(f); count++; }
            }
            return count;
        }

        internal static void AtomicWriteText(string targetPath, string content)
        {
            string dir = Path.GetDirectoryName(targetPath) ?? Paths.ConfigPath;
            Directory.CreateDirectory(dir);
            string tmp = Path.Combine(dir, "." + Path.GetFileName(targetPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(tmp, content, Encoding.UTF8);
                if (!IsSymlink(tmp))
                    File.Move(tmp, targetPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tmp) && !IsSymlink(tmp))
                    File.Delete(tmp);
            }
        }

        internal static bool IsSymlink(string path)
        {
            try
            {
                var info = new FileInfo(path);
                return (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget != null;
            }
            catch { return false; }
        }

        private static string SanitizeId(string raw)
        {
            var chars = (raw ?? "0").Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray();
            return chars.Length == 0 ? "0" : new string(chars);
        }
    }
}
