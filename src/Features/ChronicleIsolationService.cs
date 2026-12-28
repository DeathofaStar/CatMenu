using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BepInEx;
using CatMenu.Core;
using TugOfWar.Run;

namespace CatMenu.Features
{
    /// <summary>
    /// Isolates human-played modded runs (Trial 11-13) into BepInEx/config/CatMenu_modded_chronicle.jsonl
    /// and drops them from both vanilla RunTelemetry and Steam Cloud ChronicleCloud (Invariant #1).
    ///
    /// NOTE (Invariant #2): AI-executed runs (SaveRealm.AiIsolated) NEVER call this service and NEVER write
    /// to CatMenu_modded_chronicle.jsonl; they are intercepted before vanilla logging by SaveIsolationPatches
    /// and written exclusively to CatMenu_AI_Vault/ai_chronicle.jsonl.
    /// </summary>
    public static class ChronicleIsolationService
    {
        public static string HumanModdedChroniclePath => Path.Combine(Paths.ConfigPath, "CatMenu_modded_chronicle.jsonl");
        private static readonly Regex RunIdRx = new Regex("\"RunId\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.Compiled);

        private static string ExtractRunId(string jsonLine)
        {
            var m = RunIdRx.Match(jsonLine ?? "");
            return m.Success ? m.Groups[1].Value : null;
        }

        private static List<string> ReadHumanModdedLines()
        {
            try
            {
                return File.Exists(HumanModdedChroniclePath)
                    ? File.ReadAllLines(HumanModdedChroniclePath).Where(l => !string.IsNullOrWhiteSpace(l)).ToList()
                    : new List<string>();
            }
            catch (Exception e)
            {
                Plugin.LogWarn("ChronicleIsolationService.ReadHumanModdedLines", e);
                return new List<string>();
            }
        }

        private static string FindMatchingRow(Il2CppSystem.Collections.Generic.List<string> rows, string runId)
        {
            if (rows == null) return null;
            string found = null;
            for (int i = 0; i < rows.Count; i++)
            {
                string line = rows[i];
                bool match;
                try { match = RunTelemetry.IsRowOf(line, runId); }
                catch { match = ExtractRunId(line) == runId; }
                if (match) found = line;
            }
            return found;
        }

        public static void AfterHumanRunLogged(RunState run)
        {
            if (SaveRealmManager.IsAiIsolated) return; // Guard: AI runs are strictly isolated to CatMenu_AI_Vault!
            string id = null;
            try { id = run?.RunId; } catch { }
            if (string.IsNullOrEmpty(id) || !TrialsService.IsModdedRun(id)) return;

            try
            {
                string row = null;
                try { row = FindMatchingRow(RunTelemetry.ReadLogRows(), id); } catch { }
                if (row == null)
                {
                    try { row = FindMatchingRow(ChronicleCloud.ReadAllDevices(), id); } catch { }
                }

                if (row != null)
                {
                    var existing = new HashSet<string>(ReadHumanModdedLines().Select(ExtractRunId).Where(x => x != null));
                    if (!existing.Contains(id))
                        File.AppendAllLines(HumanModdedChroniclePath, new[] { row });
                }

                try { RunTelemetry.DropRunRow(run); } catch (Exception e) { Plugin.LogWarn("RunTelemetry.DropRunRow", e); }
                try { ChronicleCloud.DropRun(id); } catch (Exception e) { Plugin.LogWarn("ChronicleCloud.DropRun", e); }
            }
            catch (Exception e) { Plugin.LogWarn("ChronicleIsolationService.AfterHumanRunLogged", e); }
        }

        public static List<RunTelemetry.Record> LoadHumanModdedRecords()
        {
            var list = new List<RunTelemetry.Record>();
            try
            {
                var lines = ReadHumanModdedLines();
                if (lines.Count == 0) return list;
                var rows = new Il2CppSystem.Collections.Generic.List<string>();
                foreach (string l in lines) rows.Add(l);
                bool demo = false;
                try { demo = RunTelemetry.ThisBuildIsDemo; } catch { }
                var recs = RunTelemetry.RecordsOf(rows.Cast<Il2CppSystem.Collections.Generic.IEnumerable<string>>(), demo);
                if (recs != null)
                    for (int i = 0; i < recs.Count; i++) list.Add(recs[i]);
            }
            catch (Exception e) { Plugin.LogWarn("ChronicleIsolationService.LoadHumanModdedRecords", e); }
            return list;
        }
    }
}
