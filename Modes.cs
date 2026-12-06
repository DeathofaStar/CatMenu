using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using TugOfWar.Battle;
using TugOfWar.Map;
using BC = TugOfWar.Battle.Conditions.BattlefieldConditions;

namespace ProcessionDevMenu
{
    /// <summary>
    /// Game-wide modes: battlefield conditions on every fight (random or picked, several at once, duplicates)
    /// and Random cost mode. Settings are saved in the BepInEx config.
    /// </summary>
    public static class Modes
    {
        static readonly Random Rng = new Random();

        // ================================================================== settings

        public static int CondMode;               // 0 off, 1 random, 2 your list
        public static int RandMin = 1, RandMax = 1;
        public static bool AllowDupes, IncludeBoss;
        public static readonly List<string> Picked = new List<string>();
        public const int MaxConditions = 6;   // 7+ crashed the game in testing; capped until that's understood

        public static bool RandomCost;

        // Effective settings: a modded trial (Trials.cs) adds its own on top of what the menu says.
        public static bool CondActive => CondMode != 0 || Trials.Level >= 13;
        public static bool CostOn => RandomCost || Trials.RandomCost;
        static double CostLo => Trials.RandomCost ? 0.5 : Math.Min(CostMin, CostMax);
        static double CostHi => Trials.RandomCost ? 2.0 : Math.Max(CostMin, CostMax);
        static int CostEveryEff => Trials.RandomCost ? 3 : Math.Max(1, CostEvery);
        public static void Rerolled() { Reroll(false); _assignKey = ""; }
        public static double CostMin = 0.5, CostMax = 2.0;
        public static int CostEvery = 1;

        static ConfigEntry<int> _cMode, _cMin, _cMax, _cEvery;
        static ConfigEntry<bool> _cDupes, _cBoss, _cCost;
        static ConfigEntry<string> _cPicked;
        static ConfigEntry<float> _cCostMin, _cCostMax;
        static bool _dirty;
        static float _saveAt;

        public static void Load(ConfigFile cfg)
        {
            _cMode = cfg.Bind("Conditions", "Mode", 0, "0 = off, 1 = random conditions every fight, 2 = your picked list every fight.");
            _cMin = cfg.Bind("Conditions", "RandomMin", 1, "Fewest random conditions per fight.");
            _cMax = cfg.Bind("Conditions", "RandomMax", 1, "Most random conditions per fight.");
            _cDupes = cfg.Bind("Conditions", "AllowDuplicates", false, "The same condition can be applied more than once (its numbers stack).");
            _cBoss = cfg.Bind("Conditions", "IncludeBossFights", false, "Also give boss fights the conditions.");
            _cPicked = cfg.Bind("Conditions", "PickedList", "", "Condition ids for mode 2, comma separated.");
            _cCost = cfg.Bind("RandomCost", "Enabled", false, "Random cost mode.");
            _cCostMin = cfg.Bind("RandomCost", "Lowest", 0.5f, "Lowest cost multiplier.");
            _cCostMax = cfg.Bind("RandomCost", "Highest", 2.0f, "Highest cost multiplier.");
            _cEvery = cfg.Bind("RandomCost", "EveryPlays", 1, "A new multiplier every this many plays (cards, buildings, walls).");
            _cShowMult = cfg.Bind("RandomCost", "ShowMultiplierBox", true, "Show the current cost multiplier above the field box in fights.");
            ShowMultBox = _cShowMult.Value;
            CondMode = Math.Clamp(_cMode.Value, 0, 2);
            RandMin = Math.Max(0, _cMin.Value); RandMax = Math.Max(RandMin, _cMax.Value);
            AllowDupes = _cDupes.Value; IncludeBoss = _cBoss.Value;
            Picked.Clear();
            Picked.AddRange((_cPicked.Value ?? "").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0));
            RandomCost = _cCost.Value;
            CostMin = Math.Max(0, _cCostMin.Value); CostMax = Math.Max(CostMin, _cCostMax.Value);
            CostEvery = Math.Max(1, _cEvery.Value);
            Reroll(false);
        }

        public static bool ShowMultBox = true;
        static ConfigEntry<bool> _cShowMult;
        public static void SetShowMultBox(bool v) { ShowMultBox = v; try { _cShowMult.Value = v; } catch { } }

        public static void Changed() { _dirty = true; _saveAt = Game.Clock + 1.5f; }

        static void SaveNow()
        {
            _dirty = false;
            try
            {
                _cMode.Value = CondMode; _cMin.Value = RandMin; _cMax.Value = RandMax;
                _cDupes.Value = AllowDupes; _cBoss.Value = IncludeBoss; _cPicked.Value = string.Join(",", Picked);
                _cCost.Value = RandomCost; _cCostMin.Value = (float)CostMin; _cCostMax.Value = (float)CostMax; _cEvery.Value = CostEvery;
            }
            catch (Exception e) { Game.Warn("Save modes", e); }
        }

        /// <summary>Main thread, every frame (from Game.Tick).</summary>
        public static void Tick()
        {
            _depth = 0;   // every play finishes within a frame; never let a failed one block counting
            if (_dirty && Game.Clock > _saveAt) SaveNow();
            if (!string.IsNullOrEmpty(PendingToast)) { DevMenu.Toast(PendingToast); PendingToast = null; }
            TickRestore();
            TickMap();
            TickCodex();
        }

        public static string PendingToast;

        // ================================================================== condition list

        public static List<string> AllIds()
        {
            var l = new List<string>();
            try { var a = BC.AllIds; if (a != null) for (int i = 0; i < a.Length; i++) if (!string.IsNullOrEmpty(a[i])) l.Add(a[i]); } catch { }
            return l;
        }

        // The game's DisplayName/Description crashed when called while a fight was starting (log, v0.6.1), so names
        // come from the condition's own property name ("ColdMuster" -> "Cold Muster") and descriptions are only read
        // from the game while you're safely on the map with the menu open, then remembered.
        static Dictionary<string, string> _names;
        static readonly Dictionary<string, string> _descs = new Dictionary<string, string>();

        public static string NameOf(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            if (_names == null)
            {
                _names = new Dictionary<string, string>();
                try
                {
                    foreach (var p in typeof(BC).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
                    {
                        if (p.PropertyType != typeof(string) || p.Name == "AllIds") continue;
                        string v = null;
                        try { v = p.GetValue(null) as string; } catch { }
                        if (!string.IsNullOrEmpty(v) && !_names.ContainsKey(v))
                            _names[v] = System.Text.RegularExpressions.Regex.Replace(p.Name, "(?<=[a-z])(?=[A-Z])", " ");
                    }
                }
                catch { }
            }
            return _names.TryGetValue(id, out var n) ? n : id;
        }

        /// <summary>Keeps the game's own description of a condition whenever the game shows one (before we change it).</summary>
        public static void RememberDesc(string id, string desc)
        {
            if (_combining || string.IsNullOrEmpty(id) || string.IsNullOrEmpty(desc) || _descs.ContainsKey(id)) return;
            if (Current.Count > 1 && id == Current[0] && desc.Contains("\n")) return;   // our combined text, not the game's
            _descs[id] = desc;
        }

        /// <summary>Description for the menu (read from the game only when it's safe: on the map, not during a fight).</summary>
        public static string DescOf(string id, bool mayAskGame)
        {
            if (string.IsNullOrEmpty(id)) return "";
            if (_descs.TryGetValue(id, out var d)) return d;
            if (!mayAskGame || Game.InFight || Game.Fight != null || Game.Run == null) return "";
            try { d = BC.Description(id) ?? ""; } catch { d = ""; }
            if (_descs.TryGetValue(id, out var raw)) return raw;   // the hook already kept the game's own text
            _descs[id] = d;
            return d;
        }

        public static string Describe(IEnumerable<string> ids)
        {
            var groups = ids.GroupBy(x => x).Select(g => NameOf(g.Key) + (g.Count() > 1 ? " x" + g.Count() : ""));
            string s = string.Join(", ", groups);
            return s.Length == 0 ? "none" : s;
        }

        // ================================================================== applying conditions to fights

        /// <summary>The conditions given to the current / last fight by this mode (first one is the game's main one).</summary>
        public static readonly List<string> Current = new List<string>();

        static bool Eligible(MapNode node)
        {
            try
            {
                var t = node.Type;
                return t == NodeType.Skirmish || t == NodeType.Elite || ((IncludeBoss || Trials.Level >= 13) && t == NodeType.Boss);
            }
            catch { return false; }
        }

        static List<string> Roll() => Roll(null);

        static List<string> Roll(MapNode node)
        {
            var all = AllIds();
            var list = new List<string>();
            if (all.Count == 0) return list;
            if (Trials.Level >= 13 && node != null)
            {
                // Trial 13: elites 2-3 / 2-4 / 2-5 by act, normal fights 1 (act 3: 2), no repeats.
                bool elite = false;
                try { elite = node.Type == NodeType.Elite || Trials.IsHiddenElite(node); } catch { }
                int act = 1;
                try { act = Game.Run.CurrentAct; } catch { }
                int want = Math.Min(Math.Min(MaxConditions, all.Count), Trials.ConditionCount(elite, act, Rng));
                var pool13 = new List<string>(all);
                for (int i = 0; i < want; i++) { int k = Rng.Next(pool13.Count); list.Add(pool13[k]); pool13.RemoveAt(k); }
                return list;
            }
            if (CondMode == 2)
            {
                foreach (var id in Picked) if (all.Contains(id) && (AllowDupes || !list.Contains(id)) && list.Count < MaxConditions) list.Add(id);
                return list;
            }
            int lo = Math.Max(0, Math.Min(RandMin, RandMax)), hi = Math.Max(RandMin, RandMax);
            int n = Math.Min(MaxConditions, Rng.Next(lo, hi + 1));
            if (!AllowDupes) n = Math.Min(n, all.Count);
            var pool = new List<string>(all);
            for (int i = 0; i < n; i++)
            {
                if (AllowDupes) list.Add(all[Rng.Next(all.Count)]);
                else { int k = Rng.Next(pool.Count); list.Add(pool[k]); pool.RemoveAt(k); }
            }
            return list;
        }

        /// <summary>GameDirector.StartBattle prefix: choose this fight's conditions and put the main one on the tile.</summary>
        public static void BeforeFight(MapNode node)
        {
            try { Trials.RevealIfHidden(node); } catch { }
            if (!CondActive || node == null || !Eligible(node)) return;
            try
            {
                RestoreStatics();
                Current.Clear();
                if (_nodeConds.TryGetValue(node.Id, out var pre)) Current.AddRange(pre);
                else Current.AddRange(Roll(node));
                if (Current.Count > MaxConditions) Current.RemoveRange(MaxConditions, Current.Count - MaxConditions);
                FightNodeId = node.Id;
                node.BattleConditionId = Current.Count > 0 ? Current[0] : null;
                ScaleStatics();
                Plugin.Logger.LogInfo($"[Modes] Fight conditions: {Describe(Current)}");
                PendingToast = "Battlefield conditions this fight: " + Describe(Current);
            }
            catch (Exception e) { Game.Warn("Fight conditions", e); }
        }

        static bool _applying;

        /// <summary>
        /// BattleController.ApplyBattlefieldCondition postfix: the game only applies one condition, so each extra
        /// condition is applied in turn and every condition's switch is kept on.
        /// </summary>
        public static void AfterApply(BattleController bc)
        {
            if (_applying || !CondActive || Current.Count < 2 || bc == null) return;
            string primary = null;
            try { primary = bc.BattleConditionId; } catch { }
            if (primary != Current[0]) return;   // not one of ours
            _applying = true;
            bool blood = false, buried = false, cold = false, brood = false, revel = false;
            void Read()
            {
                try { blood |= bc.BloodMoonEnemyDeathAoe; } catch { }
                try { buried |= bc.BuriedYardDebris; } catch { }
                try { cold |= bc.ColdMusterHurtsPlayerSpawns; } catch { }
                try { brood |= bc.LastBroodEnemySpawnersBurst; } catch { }
                try { revel |= bc.NightRevelLightShow; } catch { }
            }
            try
            {
                Read();
                foreach (var id in Current.Skip(1).Distinct())
                {
                    if (id == primary) continue;
                    try { bc.BattleConditionId = id; bc.ApplyBattlefieldCondition(); } catch (Exception e) { Game.Warn("Apply extra condition " + id, e); }
                    Read();
                }
            }
            finally
            {
                try { bc.BattleConditionId = primary; } catch { }
                try { bc.BloodMoonEnemyDeathAoe = blood; } catch { }
                try { bc.BuriedYardDebris = buried; } catch { }
                try { bc.ColdMusterHurtsPlayerSpawns = cold; } catch { }
                try { bc.LastBroodEnemySpawnersBurst = brood; } catch { }
                try { bc.NightRevelLightShow = revel; } catch { }
                _applying = false;
            }
        }

        // Duplicates: a condition taken N times has its numbers multiplied by N for that fight.
        static readonly Dictionary<string, object> _saved = new Dictionary<string, object>();
        static bool _scaled, _sawFight;
        static float _scaledAt;

        static void ScaleStatics()
        {
            var counts = Current.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
            int N(string id) { try { return id != null && counts.TryGetValue(id, out int c) ? c : 0; } catch { return 0; } }
            int cold = N(S(() => BC.ColdMuster)), brood = N(S(() => BC.LastBrood)), blood = N(S(() => BC.BloodMoon));
            int early = N(S(() => BC.EarlyEscalation)), shortS = N(S(() => BC.ShortSupply)), buried = N(S(() => BC.BuriedYard));
            if (cold < 2 && brood < 2 && blood < 2 && early < 2 && shortS < 2 && buried < 2) return;
            try
            {
                Save("cm1", BC.ColdMusterSpawnDamageActOne); Save("cm2", BC.ColdMusterSpawnDamageActTwo); Save("cm3", BC.ColdMusterSpawnDamageActThree);
                Save("lb1", BC.LastBroodBurstCountActOne); Save("lb2", BC.LastBroodBurstCountActTwo); Save("lb3", BC.LastBroodBurstCountActThree);
                Save("bm1", BC.BloodMoonDeathDamageActOne); Save("bm2", BC.BloodMoonDeathDamageActTwo); Save("bm3", BC.BloodMoonDeathDamageActThree);
                Save("ee", BC.EarlyEscalationStacks); Save("ssk", BC.ShortSupplyKeptFraction); Save("ssc", BC.ShortSupplyCutPercent);
                Save("deb", TugOfWar.Run.Tuning.Debris.ConditionCountMultiplier);
                if (cold > 1) { BC.ColdMusterSpawnDamageActOne *= cold; BC.ColdMusterSpawnDamageActTwo *= cold; BC.ColdMusterSpawnDamageActThree *= cold; }
                if (brood > 1) { BC.LastBroodBurstCountActOne *= brood; BC.LastBroodBurstCountActTwo *= brood; BC.LastBroodBurstCountActThree *= brood; }
                if (blood > 1) { BC.BloodMoonDeathDamageActOne *= blood; BC.BloodMoonDeathDamageActTwo *= blood; BC.BloodMoonDeathDamageActThree *= blood; }
                if (early > 1) BC.EarlyEscalationStacks *= early;
                if (shortS > 1)
                {
                    float kept = (float)Math.Pow(BC.ShortSupplyKeptFraction, shortS);
                    BC.ShortSupplyKeptFraction = kept;
                    BC.ShortSupplyCutPercent = (int)Math.Round(100 * (1 - kept));
                }
                if (buried > 1) TugOfWar.Run.Tuning.Debris.ConditionCountMultiplier *= buried;
                _scaled = true; _sawFight = false; _scaledAt = Game.Clock;
            }
            catch (Exception e) { Game.Warn("Stack duplicate conditions", e); RestoreStatics(); }
        }

        static string S(Func<string> f) { try { return f(); } catch { return null; } }
        static void Save(string k, object v) { if (!_saved.ContainsKey(k)) _saved[k] = v; }

        static void RestoreStatics()
        {
            if (_saved.Count == 0) { _scaled = false; return; }
            try
            {
                object v;
                if (_saved.TryGetValue("cm1", out v)) BC.ColdMusterSpawnDamageActOne = (float)v;
                if (_saved.TryGetValue("cm2", out v)) BC.ColdMusterSpawnDamageActTwo = (float)v;
                if (_saved.TryGetValue("cm3", out v)) BC.ColdMusterSpawnDamageActThree = (float)v;
                if (_saved.TryGetValue("lb1", out v)) BC.LastBroodBurstCountActOne = (int)v;
                if (_saved.TryGetValue("lb2", out v)) BC.LastBroodBurstCountActTwo = (int)v;
                if (_saved.TryGetValue("lb3", out v)) BC.LastBroodBurstCountActThree = (int)v;
                if (_saved.TryGetValue("bm1", out v)) BC.BloodMoonDeathDamageActOne = (float)v;
                if (_saved.TryGetValue("bm2", out v)) BC.BloodMoonDeathDamageActTwo = (float)v;
                if (_saved.TryGetValue("bm3", out v)) BC.BloodMoonDeathDamageActThree = (float)v;
                if (_saved.TryGetValue("ee", out v)) BC.EarlyEscalationStacks = (int)v;
                if (_saved.TryGetValue("ssk", out v)) BC.ShortSupplyKeptFraction = (float)v;
                if (_saved.TryGetValue("ssc", out v)) BC.ShortSupplyCutPercent = (int)v;
                if (_saved.TryGetValue("deb", out v)) TugOfWar.Run.Tuning.Debris.ConditionCountMultiplier = (int)v;
            }
            catch (Exception e) { Game.Warn("Restore condition numbers", e); }
            _saved.Clear();
            _scaled = false;
        }

        static void TickRestore()
        {
            if (!_scaled) return;
            bool fight = Game.InFight;
            if (fight) _sawFight = true;
            else if (_sawFight || Game.Clock - _scaledAt > 120f) RestoreStatics();   // fight over (or it never started)
        }


        // ================================================================== conditions shown on the campaign map

        static readonly Dictionary<int, List<string>> _nodeConds = new Dictionary<int, List<string>>();
        static readonly Dictionary<int, string> _origCond = new Dictionary<int, string>();
        static string _assignKey = "", _pendingHash = "";
        static bool _descsWarm;
        static float _pendingAt, _mapNext;
        public static int FightNodeId = int.MinValue;
        static string FilePath => System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "ProcessionDevMenu_conditions.txt");

        static string SettingsHash() => $"T{Trials.Level}|{CondMode}|{RandMin}|{RandMax}|{AllowDupes}|{IncludeBoss}|{string.Join(",", Picked)}";

        static string MapKey(TugOfWar.Run.RunState r)
        {
            try { return Game.CurrentRunId + "|" + r.MapSeed + "|" + r.CurrentAct; } catch { return Game.CurrentRunId; }
        }

        /// <summary>The conditions this mode gave a tile (null if none).</summary>
        public static List<string> ConditionsForNode(MapNode node)
        {
            if (node == null) return null;
            int id;
            try { id = node.Id; } catch { return null; }
            if (id == FightNodeId && Current.Count > 0) return Current;
            return _nodeConds.TryGetValue(id, out var l) ? l : null;
        }

        /// <summary>Every second on the map: gives every upcoming fight tile its conditions so the map shows the icon.</summary>
        static void TickMap()
        {
            if (Game.Clock < _mapNext) return;
            _mapNext = Game.Clock + 1f;
            var r = Game.Run;
            if (r == null || Game.InFight || EventPreview.Active) return;
            if (!CondActive) { RestoreMapConditions(r); return; }
            if (Trials.Level >= 13) Trials.PlaceHiddenElites(r);
            if (!_descsWarm && Game.Fight == null) { _descsWarm = true; foreach (var id in AllIds()) DescOf(id, true); }
            string hash = SettingsHash();
            if (hash != _pendingHash) { _pendingHash = hash; _pendingAt = Game.Clock + 1.5f; return; }   // wait until you stop changing settings
            if (Game.Clock < _pendingAt) return;
            string key = MapKey(r) + "#" + hash;
            if (key == _assignKey) return;
            if (!LoadAssigned(r, key)) AssignMap(r);
            _assignKey = key;
            SaveAssigned(r, key);
            RefreshMapScreen();
        }

        static bool Upcoming(TugOfWar.Run.RunState r, MapNode n)
        {
            try
            {
                if (n.Id == r.CurrentNodeId) return false;
                if (r.VisitedNodeIds != null && r.VisitedNodeIds.Contains(n.Id)) return false;
                return Eligible(n);
            }
            catch { return false; }
        }

        static void AssignMap(TugOfWar.Run.RunState r)
        {
            int n = 0;
            try
            {
                foreach (var node in r.Map.Nodes)
                {
                    if (node == null || !Upcoming(r, node)) continue;
                    if (!_origCond.ContainsKey(node.Id)) _origCond[node.Id] = node.BattleConditionId;
                    var list = Roll(node);
                    _nodeConds[node.Id] = list;
                    node.BattleConditionId = list.Count > 0 ? list[0] : null;
                    n++;
                }
            }
            catch (Exception e) { Game.Warn("Map conditions", e); }
            Plugin.Logger.LogInfo($"[Modes] Gave {n} upcoming fight tiles their battlefield conditions.");
        }

        static void RestoreMapConditions(TugOfWar.Run.RunState r)
        {
            if (_origCond.Count == 0 && _nodeConds.Count == 0) return;
            try
            {
                foreach (var node in r.Map.Nodes)
                    if (node != null && _origCond.TryGetValue(node.Id, out var orig) && Upcoming(r, node)) node.BattleConditionId = orig;
            }
            catch { }
            _origCond.Clear(); _nodeConds.Clear(); _assignKey = ""; _pendingHash = "";
            RefreshMapScreen();
        }

        static void RefreshMapScreen()
        {
            try
            {
                var d = Game.Director;
                var scr = d?.ActiveScreen;
                if (scr != null && (scr.name ?? "").IndexOf("Map", StringComparison.OrdinalIgnoreCase) >= 0) d.ShowMap();
            }
            catch (Exception e) { Game.Warn("Refresh map", e); }
        }

        static void SaveAssigned(TugOfWar.Run.RunState r, string key)
        {
            try
            {
                var lines = new List<string>();
                if (System.IO.File.Exists(FilePath))
                    lines.AddRange(System.IO.File.ReadAllLines(FilePath).Where(l => !l.StartsWith(Game.CurrentRunId + "|")));
                foreach (var kv in _nodeConds)
                    lines.Add($"{key}\t{kv.Key}\t{string.Join(",", kv.Value)}\t{(_origCond.TryGetValue(kv.Key, out var o) ? o : "")}");
                System.IO.File.WriteAllLines(FilePath, lines);
            }
            catch (Exception e) { Game.Warn("Save map conditions", e); }
        }

        static bool LoadAssigned(TugOfWar.Run.RunState r, string key)
        {
            try
            {
                if (!System.IO.File.Exists(FilePath)) return false;
                var mine = System.IO.File.ReadAllLines(FilePath).Select(l => l.Split('\t')).Where(p => p.Length >= 3 && p[0] == key).ToList();
                if (mine.Count == 0) return false;
                _nodeConds.Clear();
                foreach (var p in mine)
                    if (int.TryParse(p[1], out int id))
                    {
                        _nodeConds[id] = p[2].Split(',').Where(x => x.Length > 0).ToList();
                        if (p.Length >= 4 && !_origCond.ContainsKey(id)) _origCond[id] = p[3].Length > 0 ? p[3] : null;
                    }
                foreach (var node in r.Map.Nodes)
                    if (node != null && _nodeConds.TryGetValue(node.Id, out var l) && Upcoming(r, node)) node.BattleConditionId = l.Count > 0 ? l[0] : null;
                return true;
            }
            catch { return false; }
        }

        // ================================================================== lattice credit for every condition

        static bool _bonusGuard;
        static System.Reflection.MethodInfo _bonusMethod;

        /// <summary>GameDirector.ComputeBonusTicks postfix: each extra condition pays what the first one pays.</summary>
        public static void BonusTicks(TugOfWar.Run.RunState run, MapNode node, ref int ticks, ref string source)
        {
            if (_bonusGuard || !CondActive) return;
            var list = ConditionsForNode(node);
            if (list == null || list.Count < 2) return;
            _bonusGuard = true;
            string old = null;
            try
            {
                old = node.BattleConditionId;
                if (_bonusMethod == null)
                    _bonusMethod = typeof(TugOfWar.Bootstrap.GameDirector).GetMethods().FirstOrDefault(m => m.Name == "ComputeBonusTicks" && m.IsStatic && m.GetParameters().Length == 3);
                node.BattleConditionId = null;
                var args = new object[] { run, node, null };
                int without = Convert.ToInt32(_bonusMethod.Invoke(null, args));
                int per = ticks - without;
                if (per > 0)
                {
                    ticks += per * (list.Count - 1);
                    source = (source ?? "") + $" + {list.Count - 1} more condition{(list.Count == 2 ? "" : "s")}";
                }
            }
            catch (Exception e) { Game.Warn("Condition lattice ticks", e); }
            finally { try { node.BattleConditionId = old; } catch { } _bonusGuard = false; }
        }

        // ================================================================== one name / description for all of a fight's conditions

        static bool _combining;

        static List<string> CombineList(string id)
        {
            if (_combining || _applying || !CondActive || Game.InFight || Current.Count < 2 || id != Current[0]) return null;
            try { if (Game.Run == null || Game.Run.CurrentNodeId != FightNodeId) return null; } catch { return null; }
            return Current;
        }

        public static void CombineName(string id, ref string result)
        {
            var list = CombineList(id);
            if (list == null) return;
            _combining = true;
            try { result = Describe(list); } finally { _combining = false; }
        }

        public static void CombineDescription(string id, ref string result)
        {
            var list = CombineList(id);
            if (list == null) return;
            _combining = true;
            try
            {
                var parts = new List<string>();
                foreach (var g in list.GroupBy(x => x))
                {
                    string d = "";
                    d = DescOf(g.Key, false);
                    parts.Add($"{NameOf(g.Key)}{(g.Count() > 1 ? " x" + g.Count() : "")}: {d}");
                }
                result = string.Join("\n", parts);
            }
            finally { _combining = false; }
        }

        // ================================================================== show everything in the Codex (view only)

        public static bool ShowAllCodex;
        public static bool CodexOpen;
        static float _codexNext;

        /// <summary>True only while the Codex screen is open and the option is on: the "is it unlocked/seen" questions say yes.</summary>
        public static bool CodexReveal => ShowAllCodex && CodexOpen;

        static void TickCodex()
        {
            if (Game.Clock < _codexNext) return;
            _codexNext = Game.Clock + 0.5f;
            bool open = false;
            try { open = Il2Reflect.FindObject("TugOfWar.Bootstrap.CodexBrowserScreen") != null; } catch { }
            if (!open) CodexOpen = false;
        }

        public static string SetShowAllCodex(bool on)
        {
            ShowAllCodex = on;
            if (CodexOpen)
            {
                try { Game.Director?.ShowCodexBrowser(); } catch (Exception e) { Game.Warn("Reopen codex", e); }
                return on ? "Codex: showing everything (nothing is unlocked)." : "Codex: back to normal.";
            }
            return on ? "Codex: everything will show next time you open the Codex. Nothing is unlocked." : "Codex: normal.";
        }

        // ================================================================== random cost mode

        public static double Mult = 1.0;
        public static int PlaysLeft = 1;

        public static void Reroll(bool announce)
        {
            double lo = CostLo, hi = CostHi;
            Mult = Math.Round(lo + Rng.NextDouble() * (hi - lo), 2);
            PlaysLeft = CostEveryEff;
            if (announce) PendingToast = $"Random cost: everything now costs x{Mult:0.00}";
        }

        // Prices: every cost the game asks for (card cost, building cost) is multiplied, so the card shows it and
        // the game charges it. Nested cost calls are only multiplied once (outermost call).
        [ThreadStatic] static int _costDepth;
        static int _depth;
        static int _wallsBefore;
        static float _before;
        static bool _payUsedGetter;
        static bool _costActive => CostOn && Math.Abs(Mult - 1.0) > 0.0001;

        public static void CostIn() { _costDepth++; }

        public static void CostOutInt(ref int value)
        {
            if (--_costDepth > 0) return;
            if (_costDepth < 0) _costDepth = 0;
            if (!_costActive || value <= 0) return;
            value = (int)Math.Max(0, Math.Round(value * Mult, MidpointRounding.AwayFromZero));
            if (_depth > 0) _payUsedGetter = true;
        }

        public static void CostOutFloat(ref float value)
        {
            if (--_costDepth > 0) return;
            if (_costDepth < 0) _costDepth = 0;
            if (!_costActive || value <= 0) return;
            value = (float)Math.Max(0, Math.Round(value * Mult, 2));
            if (_depth > 0) _payUsedGetter = true;
        }

        public static void PayStart()
        {
            if (_depth++ != 0) return;
            _before = Game.Supply;
            _payUsedGetter = false;
        }

        /// <summary>
        /// A card was played / building or wall placed: count the play. If the game charged the price without asking
        /// the (multiplied) cost functions, the difference is charged or refunded here so the multiplier always applies.
        /// </summary>
        public static void PayEnd(bool success, bool free)
        {
            if (--_depth != 0) { if (_depth < 0) _depth = 0; return; }
            if (!success || !CostOn || !Game.InFight) return;
            try
            {
                var p = Game.Fight?.PlayerResource;
                if (p != null && !free && !_payUsedGetter && _costActive)
                {
                    float after = p.Amount, spent = _before - after;
                    if (spent > 0.0001f)
                    {
                        double m = Mult;
                        if (m > 1) p._amount = (float)Math.Max(0, after - spent * (m - 1));
                        else p._amount = (float)Math.Min(Math.Max(p.Capacity, after), after + spent * (1 - m));
                    }
                }
            }
            catch (Exception e) { Game.Warn("Random cost", e); }
            if (--PlaysLeft <= 0) Reroll(true);
        }

        public static void WallStart()
        {
            if (_depth == 0) { try { _wallsBefore = Il2Reflect.FindAll<TugOfWar.Buildings.BuildingInstance>().Count; } catch { _wallsBefore = -1; } }
            PayStart();
        }

        public static void WallEnd()
        {
            bool placed = false;
            if (_depth == 1) { try { placed = _wallsBefore >= 0 && Il2Reflect.FindAll<TugOfWar.Buildings.BuildingInstance>().Count > _wallsBefore; } catch { } }
            PayEnd(placed, Cheats.BuildFree);
        }
    }
}
