using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TugOfWar.Run;

namespace ProcessionDevMenu
{
    /// <summary>
    /// Keeps modded (Trial 11+) runs out of the game's own Chronicle.
    ///
    /// The game stores every finished run twice: in its local run log and in its cloud Chronicle folder
    /// (Saves/Chronicle/&lt;device&gt;.jsonl, synced through Steam Cloud). Editing one file by hand is not enough: the other
    /// copy puts the run back. So the mod uses the game's own calls instead. Right after the game logs a modded run
    /// (RunTelemetry.LogRunEnd), the mod copies that run's line, exactly as the game wrote it, into its own file
    /// (BepInEx/config/CatMenu_modded_chronicle.jsonl) and then removes the run from BOTH game stores with the game's
    /// own removal methods (RunTelemetry.DropRunRow and ChronicleCloud.DropRun). The game's files never hold a modded
    /// run afterwards, with or without the mod installed.
    ///
    /// The Chronicle's MOD view reads the mod's file and turns its lines into records with the game's own parser.
    /// </summary>
    public static class ChronicleStore
    {
        static string ModFile => Path.Combine(BepInEx.Paths.ConfigPath, "CatMenu_modded_chronicle.jsonl");
        static readonly Regex RunIdRx = new Regex("\"RunId\"\\s*:\\s*\"([^\"]+)\"");

        static string IdOf(string line)
        {
            var m = RunIdRx.Match(line ?? "");
            return m.Success ? m.Groups[1].Value : null;
        }

        static List<string> ModLines()
        {
            try { return File.Exists(ModFile) ? File.ReadAllLines(ModFile).Where(l => !string.IsNullOrWhiteSpace(l)).ToList() : new List<string>(); }
            catch (Exception e) { Game.Warn("Read modded chronicle", e); return new List<string>(); }
        }

        /// <summary>The newest line for this run in one of the game's stores (or null).</summary>
        static string FindRow(Il2CppSystem.Collections.Generic.List<string> rows, string runId)
        {
            if (rows == null) return null;
            string found = null;
            for (int i = 0; i < rows.Count; i++)
            {
                string l = rows[i];
                bool hit;
                try { hit = RunTelemetry.IsRowOf(l, runId); } catch { hit = IdOf(l) == runId; }
                if (hit) found = l;
            }
            return found;
        }

        /// <summary>RunTelemetry.LogRunEnd postfix: a modded run is moved out of both of the game's stores.</summary>
        public static void AfterRunLogged(RunState run)
        {
            string id = null;
            try { id = run?.RunId; } catch { }
            if (string.IsNullOrEmpty(id) || !Trials.IsModdedRun(id)) return;
            try
            {
                string row = null;
                try { row = FindRow(RunTelemetry.ReadLogRows(), id); } catch (Exception e) { Game.Warn("Chronicle read local", e); }
                if (row == null) try { row = FindRow(ChronicleCloud.ReadAllDevices(), id); } catch (Exception e) { Game.Warn("Chronicle read cloud", e); }

                if (row != null)
                {
                    var have = new HashSet<string>(ModLines().Select(IdOf).Where(x => x != null));
                    if (!have.Contains(id)) File.AppendAllLines(ModFile, new[] { row });
                }
                else Plugin.Logger.LogWarning($"[Chronicle] Modded run {id}: the game's row was not found, so it could not be copied.");

                try { RunTelemetry.DropRunRow(run); } catch (Exception e) { Game.Warn("Chronicle drop local", e); }
                try { ChronicleCloud.DropRun(id); } catch (Exception e) { Game.Warn("Chronicle drop cloud", e); }

                // check, with the game's own readers, that it is really gone
                bool leftLocal = false, leftCloud = false;
                try { leftLocal = FindRow(RunTelemetry.ReadLogRows(), id) != null; } catch { }
                try { leftCloud = FindRow(ChronicleCloud.ReadAllDevices(), id) != null; } catch { }
                Plugin.Logger.LogInfo($"[Chronicle] Modded run {id}: copied to the mod's file = {row != null}; " +
                                      $"still in game local log = {leftLocal}; still in game cloud chronicle = {leftCloud}");
            }
            catch (Exception e) { Game.Warn("Chronicle keep-out", e); }
        }

        /// <summary>The modded runs as game records, for the MOD view (parsed with the game's own reader).</summary>
        public static List<RunTelemetry.Record> ModRecords()
        {
            var list = new List<RunTelemetry.Record>();
            try
            {
                var lines = ModLines();
                if (lines.Count == 0) return list;
                var rows = new Il2CppSystem.Collections.Generic.List<string>();
                foreach (var l in lines) rows.Add(l);
                bool demo = false;
                try { demo = RunTelemetry.ThisBuildIsDemo; } catch { }
                var recs = RunTelemetry.RecordsOf(rows.Cast<Il2CppSystem.Collections.Generic.IEnumerable<string>>(), demo);
                if (recs != null) for (int i = 0; i < recs.Count; i++) list.Add(recs[i]);
            }
            catch (Exception e) { Game.Warn("Load modded chronicle", e); }
            return list;
        }
    }
}
