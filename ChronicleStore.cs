using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ProcessionDevMenu
{
    /// <summary>
    /// Keeps modded (Trial 11+) runs out of the game's own Chronicle file.
    /// The game writes every finished run into Saves/Chronicle/*.jsonl. A few seconds later the mod moves the lines of
    /// modded runs into its own file (BepInEx/config/CatMenu_modded_chronicle.jsonl), so the game's file only ever holds
    /// normal runs. While the Chronicle screen is open the modded lines are put back so the MOD tab can show them, and
    /// they are moved out again as soon as it closes (or at the next start, if the game was closed in between).
    /// Lines are moved exactly as the game wrote them, never edited.
    /// </summary>
    public static class ChronicleStore
    {
        static string ModFile => Path.Combine(BepInEx.Paths.ConfigPath, "CatMenu_modded_chronicle.jsonl");
        static readonly Regex RunIdRx = new Regex("\"RunId\"\\s*:\\s*\"([^\"]+)\"");

        static string _dir;
        static string Dir
        {
            get
            {
                if (_dir == null)
                {
                    try { _dir = Path.Combine(UnityEngine.Application.persistentDataPath, "Saves", "Chronicle"); }
                    catch { _dir = ""; }
                }
                return _dir;
            }
        }

        static bool _merged;
        static TugOfWar.Bootstrap.RunHistoryScreen _screen;
        static float _nextSweep;

        static string IdOf(string line)
        {
            var m = RunIdRx.Match(line ?? "");
            return m.Success ? m.Groups[1].Value : null;
        }

        static IEnumerable<string> GameFiles()
        {
            try { return Directory.Exists(Dir) ? Directory.GetFiles(Dir, "*.jsonl") : Enumerable.Empty<string>(); }
            catch { return Enumerable.Empty<string>(); }
        }

        static void WriteAll(string path, IEnumerable<string> lines)
        {
            // One untouched copy of the game's file, made the first time the mod ever changes it.
            try { string bak = path + ".catmenu-backup"; if (!File.Exists(bak)) File.Copy(path, bak); } catch { }
            string tmp = path + ".catmenu.tmp";
            File.WriteAllLines(tmp, lines);
            File.Copy(tmp, path, true);
            File.Delete(tmp);
        }

        /// <summary>Moves modded runs out of the game's Chronicle file(s) into the mod's own file.</summary>
        public static void Sweep()
        {
            if (_merged) return;
            try
            {
                var have = new HashSet<string>();
                if (File.Exists(ModFile))
                    foreach (var l in File.ReadAllLines(ModFile)) { var id = IdOf(l); if (id != null) have.Add(id); }

                foreach (var f in GameFiles())
                {
                    var lines = File.ReadAllLines(f);
                    var keep = new List<string>(lines.Length);
                    var move = new List<string>();
                    foreach (var l in lines)
                    {
                        var id = IdOf(l);
                        if (id != null && Trials.IsModdedRun(id)) { if (have.Add(id)) move.Add(l); }
                        else keep.Add(l);
                    }
                    if (keep.Count == lines.Length) continue;
                    if (move.Count > 0) File.AppendAllLines(ModFile, move);
                    WriteAll(f, keep);
                    Plugin.Logger.LogInfo($"[Chronicle] Moved {lines.Length - keep.Count} modded run(s) out of {Path.GetFileName(f)}");
                }
            }
            catch (Exception e) { Game.Warn("Chronicle sweep", e); }
        }

        /// <summary>Chronicle screen opening: put the modded runs back for the MOD tab (the normal tabs hide them).</summary>
        public static void Merge(TugOfWar.Bootstrap.RunHistoryScreen screen)
        {
            _screen = screen;
            if (_merged) return;
            try
            {
                if (!File.Exists(ModFile)) return;
                var mod = File.ReadAllLines(ModFile).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
                if (mod.Count == 0) return;
                var target = GameFiles().OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
                if (target == null) return;
                var present = new HashSet<string>(File.ReadAllLines(target).Select(IdOf).Where(x => x != null));
                var add = mod.Where(l => { var id = IdOf(l); return id != null && !present.Contains(id); }).ToList();
                if (add.Count > 0) File.AppendAllLines(target, add);
                _merged = true;
            }
            catch (Exception e) { Game.Warn("Chronicle merge", e); }
        }

        static bool ScreenOpen()
        {
            if (_screen == null) return false;
            try { return _screen.gameObject != null && _screen.gameObject.activeInHierarchy; }
            catch { return false; }
        }

        /// <summary>Every few seconds: once the Chronicle is closed, move modded runs back out of the game's file.</summary>
        public static void Tick()
        {
            float now = UnityEngine.Time.unscaledTime;
            if (now < _nextSweep) return;
            _nextSweep = now + 3f;
            if (ScreenOpen()) return;
            _screen = null;
            _merged = false;
            Sweep();
        }
    }
}
