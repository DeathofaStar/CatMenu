using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TugOfWar.Battle;
using TugOfWar.Bootstrap;
using TugOfWar.Buildings;
using TugOfWar.Cards;
using TugOfWar.Cards.Catalog;
using TugOfWar.Relics;
using TugOfWar.Buildings.Blueprints;
using TugOfWar.Map;
using TugOfWar.Run;
using TugOfWar.Run.Custom;
using UnityEngine;

namespace ProcessionDevMenu
{
    /// <summary>
    /// v0.5 additions: reset values, own-race filter, blueprint sync between buildings and etches, new etches,
    /// act switcher, battlefield conditions, autoplay, elite waves.
    /// </summary>
    public static partial class Game
    {
        // ================================================================== original values (Reset buttons)

        static readonly Dictionary<string, double> _orig = new Dictionary<string, double>();
        static string _origRun;

        static void OrigScope()
        {
            if (_origRun == CurrentRunId) return;
            _orig.Clear();
            _origRun = CurrentRunId;
        }

        /// <summary>Remembers a value the first time the menu changes it (per run).</summary>
        internal static void Remember(string key, double current)
        {
            OrigScope();
            if (!_orig.ContainsKey(key)) _orig[key] = current;
        }

        public static bool HasOrig(string key) { OrigScope(); return _orig.ContainsKey(key); }
        public static double Orig(string key) { OrigScope(); return _orig.TryGetValue(key, out var v) ? v : 0; }

        static string FightKey(string k)
        {
            var b = Fight;
            try { return k + ":" + (b == null ? "none" : b.Pointer.ToString()); } catch { return k; }
        }

        public const string GoldKey = "gold", StartKey = "start";
        public static string EscKey => InFight ? FightKey("esc") : "esc:next";
        public static string SupplyKey => FightKey("supply");

        static string ResetTo(string key, Func<double, string> set, string what)
        {
            OrigScope();
            if (!_orig.TryGetValue(key, out var v)) return $"{what} hasn't been changed by the menu.";
            string msg = set(v);
            _orig.Remove(key);
            return "Reset. " + msg;
        }

        public static string ResetGold() => ResetTo(GoldKey, v => SetGold((int)v), "Gold");
        public static string ResetStartBonus() => ResetTo(StartKey, v => SetStartBonus(v), "Starting supply");
        public static string ResetEscalation() => ResetTo(EscKey, v => SetEscalation((long)v), "Escalation");
        public static string ResetSupply() => ResetTo(SupplyKey, v => SetSupply(v), "Supply");
        public static bool BeltChanged => Math.Abs(Cheats.BeltSpeed - 1f) > 0.0001f;
        public static string ResetBelt() => "Reset. " + SetBeltSpeed(1);

        /// <summary>Spending gold (etching) without counting it as a menu change.</summary>
        static void SpendGold(int amount)
        {
            var r = Run;
            if (r == null || amount <= 0) return;
            try
            {
                if (_realGold >= 0) _realGold = Math.Max(0, _realGold - amount);
                else r.Gold = Math.Max(0, r.Gold - amount);
            }
            catch (Exception e) { Warn("Spend gold", e); }
        }

        // ================================================================== own race vs other races

        static readonly Dictionary<string, string> _ownRace = new Dictionary<string, string>();

        /// <summary>The race the player picked for this run (remembered before Mixed Blood widens it).</summary>
        public static string OwnRaceId
        {
            get
            {
                var r = Run;
                if (r == null) return "";
                if (_ownRace.TryGetValue(CurrentRunId, out var id)) return id;
                id = S(() => r.Race.RaceId, "");
                if (id.Length > 0) _ownRace[CurrentRunId] = id;
                return id;
            }
        }

        static string _raceCheckedFor;
        static bool _raceKnown;

        /// <summary>Should a catalog row of this race be listed right now?</summary>
        public static bool ShowRace(string race)
        {
            if (Cheats.OtherRaces || string.IsNullOrEmpty(race)) return true;
            string own = Norm(OwnRaceId);
            if (own != _raceCheckedFor) { _raceCheckedFor = own; _raceKnown = own.Length > 0 && RaceIds().Any(x => Norm(x) == own); }
            if (!_raceKnown) return true;   // unknown race name: don't hide anything
            return Norm(race) == own;
        }

        static bool _tagLogged;

        /// <summary>Which race a card belongs to ("" = neutral / unknown), read from its race tags.</summary>
        static string CardRace(CardDefinition c)
        {
            string a = S(() => c.ChromeRace.ToString(), ""), b = S(() => c.Pool.ToString(), "");
            if (!_tagLogged) { _tagLogged = true; Plugin.Logger.LogInfo($"[Game] Card race tags look like: ChromeRace={a}, Pool={b}; races: {string.Join(", ", RaceIds())}"); }
            foreach (var t in new[] { a, b })
            {
                string nt = Norm(t);
                if (nt.Length < 3) continue;
                foreach (var rid in RaceIds())
                {
                    string nr = Norm(rid);
                    if (nr.Length < 3) continue;
                    if (nt == nr || nt.Contains(nr) || (nt.Length >= 4 && nr.Contains(nt))) return rid;
                }
            }
            return "";
        }

        public static string SetOtherRaces(bool on)
        {
            Cheats.OtherRaces = on;
            Cheats.SaveOtherRaces();
            if (!on) return "Other races hidden. Only your race (and neutral things) are listed.";
            string extra = "";
            if (!Cheats.CoopSynergies) { Cheats.CoopSynergies = true; extra = " Co-Op race synergies switched ON."; }
            var r = Run;
            string note = "";
            if (r != null) EnsureMixedBlood(r, out note);
            ClearRunCaches();
            return "Other races shown in Cards, Relics and Buildings." + extra + note;
        }

        // ================================================================== buildings <-> etches (blueprints stay in step)

        internal static bool SameBuilding(BuildingDefinition a, BuildingDefinition b)
        {
            if (a == null || b == null) return false;
            try { if (a.Pointer == b.Pointer) return true; } catch { }
            var na = NamesOf(a).Select(Norm).Where(x => x.Length > 0).ToList();
            return NamesOf(b).Select(Norm).Any(x => x.Length > 0 && na.Contains(x));
        }

        static bool EtchIsOf(RunState r, EtchedBuilding eb, BuildingDefinition def)
        {
            string name = S(() => eb.BuildingName, "");
            var d = EtchDef(r, name);
            if (d != null) return SameBuilding(d, def);
            string n = Norm(name);
            return n.Length > 0 && NamesOf(def).Any(x => Norm(x) == n);
        }

        /// <summary>The run's own (Codex) copy of a building, or null if you don't own it.</summary>
        internal static BuildingDefinition CodexDefFor(RunState r, BuildingDefinition d)
        {
            if (r == null || d == null) return null;
            try { foreach (var u in r.Codex._unlocked) if (u != null && SameBuilding(u, d)) return u; } catch { }
            return null;
        }

        /// <summary>Removes / adds effect ids on every etch of this building. Returns how many etches changed.</summary>
        internal static int SyncEtches(RunState r, BuildingDefinition def, string[] remove, string add)
        {
            int n = 0;
            if (r == null || def == null) return 0;
            try
            {
                if (r.EtchedBuildings == null) return 0;
                foreach (var eb in r.EtchedBuildings)
                {
                    if (eb == null || !EtchIsOf(r, eb, def)) continue;
                    var ids = eb.EffectIds;
                    if (ids == null) { ids = new Il2CppSystem.Collections.Generic.List<string>(); eb.EffectIds = ids; }
                    if (remove != null) foreach (var x in remove) if (!string.IsNullOrEmpty(x)) while (ids.Remove(x)) { }
                    if (!string.IsNullOrEmpty(add) && !ids.Contains(add)) ids.Add(add);
                    n++;
                }
            }
            catch (Exception e) { Warn("Sync etches", e); }
            return n;
        }

        static string EtchNote(int n) => n <= 0 ? "" : $" Also on its {n} etch{(n == 1 ? "" : "es")}.";

        /// <summary>Removes a blueprint (plain and upgraded) from the building and every etch of it.</summary>
        public static string RemoveBlueprintBase(BuildingDefinition def, string baseId)
        {
            var r = Run;
            if (r == null) return NoRun;
            if (def == null) return "Pick a building first.";
            string tier = TierId(baseId);
            bool a = RemoveEffectRaw(r.Codex, def, baseId), b = RemoveEffectRaw(r.Codex, def, tier);
            try { r.Codex.Changed(); } catch { }
            int n = SyncEtches(r, def, new[] { baseId, tier }, null);
            string name = BpName(BpKey(def) ?? "", baseId);
            return (a || b || n > 0) ? $"Removed {name} from {BuildingName(def)}.{EtchNote(n)}" : $"{name} wasn't on {BuildingName(def)}.";
        }

        /// <summary>Copies an etch's own blueprints/overhaul onto the building itself and every etch of it.</summary>
        public static string SyncFromEtch(EtchInfo ei)
        {
            var r = Run;
            if (r == null) return NoRun;
            if (ei?.Etch == null || ei.Def == null) return "Pick an etch first.";
            var cdef = CodexDefFor(r, ei.Def);
            if (cdef == null) return $"You don't own {ei.Name} as a building (add it in the Buildings tab first).";
            int n = 0;
            var ids = new List<string>();
            try { foreach (var id in ei.Etch.EffectIds) ids.Add(id); } catch { }
            foreach (var id in ids)
            {
                bool refit = false, up = false;
                try { refit = Codex.IsRefitEffectId(id); } catch { }
                if (refit) { if (Overhauls.Get(cdef) == 0) { Overhauls.Set(cdef, Math.Max(1, EtchOverhaulTier(ei))); n++; } continue; }
                try { up = Codex.IsUpgradedTierEffectId(id); } catch { }
                string baseId = id;
                if (up) try { baseId = Codex.BaseEffectIdOf(id); } catch { }
                AddBlueprint(cdef, baseId, up);
                n++;
            }
            return n == 0 ? "That etch has no blueprints to copy." : $"Copied {n} effect(s) from the etch to {BuildingName(cdef)} and all its etches.";
        }

        // ================================================================== new etches

        public class YardInfo
        {
            public int W, H;
            public int[,] Kind;            // 0 = not yard (lane), 1 = open, 2 = stronghold, 3 = already etched
            public string[,] EtchName;
            public string Error;
        }

        public static Vector2Int SizeOf(BuildingDefinition d)
        {
            try { var s = d.Size; return new Vector2Int(Math.Max(1, s.x), Math.Max(1, s.y)); } catch { return new Vector2Int(1, 1); }
        }

        public static YardInfo Yard()
        {
            var info = new YardInfo();
            var r = Run;
            if (r == null) { info.Error = NoRun; return info; }
            try
            {
                int w = TugOfWar.UI.YardGridLayout.WidthFor(r);
                int h = TugOfWar.UI.YardGridLayout.Height;
                var shape = TugOfWar.UI.YardGridShape.Solo(w);
                try { h = Math.Max(h, shape.Height); w = Math.Max(w, shape.Width); } catch { }
                info.W = w; info.H = h;
                info.Kind = new int[w, h];
                info.EtchName = new string[w, h];
                RectInt keep = default;
                bool haveKeep = false;
                try { keep = shape.OwnStronghold; haveKeep = true; } catch { }
                for (int x = 0; x < w; x++)
                    for (int y = 0; y < h; y++)
                    {
                        bool sh = false;
                        try { sh = TugOfWar.UI.YardGridLayout.IsStronghold(x, y); } catch { }
                        if (!sh && haveKeep) try { sh = keep.Contains(new Vector2Int(x, y)); } catch { haveKeep = false; }
                        bool yard = true;
                        try { yard = shape.IsYard(x, y); } catch { }
                        info.Kind[x, y] = sh ? 2 : yard ? 1 : 0;
                    }
                if (r.EtchedBuildings != null)
                    foreach (var eb in r.EtchedBuildings)
                    {
                        if (eb == null) continue;
                        var d = EtchDef(r, S(() => eb.BuildingName, ""));
                        var sz = d != null ? SizeOf(d) : new Vector2Int(1, 1);
                        string nm = d != null ? BuildingName(d) : S(() => eb.BuildingName);
                        int ex = eb.TileX, ey = eb.TileY;
                        for (int dx = 0; dx < sz.x; dx++)
                            for (int dy = 0; dy < sz.y; dy++)
                            {
                                int x = ex + dx, y = ey + dy;
                                if (x < 0 || y < 0 || x >= w || y >= h) continue;
                                info.Kind[x, y] = 3;
                                info.EtchName[x, y] = nm;
                            }
                    }
            }
            catch (Exception e) { Warn("Yard grid", e); info.Error = "Couldn't read your yard (see log)."; }
            return info;
        }

        public static bool FitsAt(YardInfo y, BuildingDefinition def, int ox, int oy, out string why)
        {
            why = "";
            if (y?.Kind == null) { why = "No yard."; return false; }
            var sz = SizeOf(def);
            for (int dx = 0; dx < sz.x; dx++)
                for (int dy = 0; dy < sz.y; dy++)
                {
                    int x = ox + dx, yy = oy + dy;
                    if (x < 0 || yy < 0 || x >= y.W || yy >= y.H) { why = "It doesn't fit there (goes off the yard)."; return false; }
                    int k = y.Kind[x, yy];
                    if (k == 3) { why = $"That overlaps your {y.EtchName[x, yy]} etch."; return false; }
                    if (k == 2) { why = "That overlaps your stronghold."; return false; }
                    if (k == 0) { why = "That's not yard ground (a lane)."; return false; }
                }
            return true;
        }

        /// <summary>Where the game would put the building if you clicked this tile (its footprint origin).</summary>
        public static Vector2Int EtchOrigin(BuildingDefinition def, int x, int y, out bool gameAgrees)
        {
            gameAgrees = false;
            var r = Run;
            try
            {
                var m = typeof(WorkshopScreen).GetMethod("ResolveEtchOrigin", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (m != null && r != null)
                {
                    var args = new object[] { r, def, x, y, 0, 0 };
                    var ok = m.Invoke(null, args);
                    gameAgrees = ok is bool b && b;
                    if (gameAgrees) return new Vector2Int((int)args[4], (int)args[5]);
                }
            }
            catch (Exception e) { Warn("ResolveEtchOrigin", e); }
            return new Vector2Int(x, y);
        }

        static readonly Dictionary<IntPtr, int> _priceCache = new Dictionary<IntPtr, int>();
        static float _priceCacheAt;

        public static int EtchPrice(BuildingDefinition def)
        {
            var r = Run;
            if (r == null || def == null) return 0;
            if (Clock - _priceCacheAt > 2f) { _priceCache.Clear(); _priceCacheAt = Clock; }
            IntPtr key = IntPtr.Zero;
            try { key = def.Pointer; } catch { }
            if (_priceCache.TryGetValue(key, out int p)) return p;
            try { p = WorkshopScreen.EtchPlatePrice(r, def); } catch (Exception e) { Warn("EtchPlatePrice", e); p = 0; }
            _priceCache[key] = p;
            return p;
        }

        /// <summary>The building name in the form the game stores in etches.</summary>
        static string EtchNameFor(RunState r, BuildingDefinition def)
        {
            foreach (var n in NamesOf(def))
            {
                var d = EtchDef(r, n);
                if (d != null && SameBuilding(d, def)) return n;
            }
            return S(() => def.CatalogId, S(() => def.name));
        }

        public static string AddEtch(BuildingDefinition def, int ox, int oy)
        {
            var r = Run;
            if (r == null) return NoRun;
            if (def == null) return "Pick a building to etch first.";
            if (InFight) return "Etch from the campaign map, not during a fight.";
            var yard = Yard();
            if (!FitsAt(yard, def, ox, oy, out var why)) return "Can't etch there: " + why;

            int price = EtchPrice(def);
            bool free = Cheats.GoldFree;
            if (!free && RealGold < price) return $"Etching {BuildingName(def)} costs {price} gold; you have {RealGold}. (Everything Free or God Mode makes it free.)";
            try
            {
                var eb = new EtchedBuilding();
                eb.BuildingName = EtchNameFor(r, def);
                var ids = new Il2CppSystem.Collections.Generic.List<string>();
                var src = CodexDefFor(r, def) ?? def;
                try
                {
                    if (r.Codex._appliedBlueprints.TryGetValue(src, out var set))
                        foreach (var id in set) ids.Add(id);
                }
                catch { }
                eb.EffectIds = ids;
                eb.TileX = ox; eb.TileY = oy;
                eb.PaidGold = free ? 0 : price;
                try { eb.AttachedImbues = new Il2CppSystem.Collections.Generic.List<string>(); } catch { }
                if (r.EtchedBuildings == null) r.EtchedBuildings = new Il2CppSystem.Collections.Generic.List<EtchedBuilding>();
                r.EtchedBuildings.Add(eb);
                if (!free) SpendGold(price);
                return $"Etched {BuildingName(def)} at tile {ox},{oy}" + (free ? " for free." : $" for {price} gold.") + (ids.Count > 0 ? $" It has your {ids.Count} blueprint/overhaul effect(s)." : "");
            }
            catch (Exception e) { Warn("Add etch", e); return "Couldn't add the etch (see log)."; }
        }

        // ================================================================== acts

        public static int ActCount { get { try { return RunState.ActCount; } catch { return 3; } } }
        public static int CurrentAct { get { var r = Run; try { return r == null ? 0 : r.CurrentAct; } catch { return 0; } } }

        /// <summary>Moves the run to another act with a freshly generated map for it.</summary>
        public static string SetAct(long target)
        {
            var r = Run;
            var d = Director;
            if (r == null || d == null) return NoRun;
            if (InFight) return "Finish or leave the fight first, then switch acts from the campaign map.";
            int act = (int)Math.Clamp(target, 0, 99);
            int old = CurrentAct;
            try
            {
                Plugin.Logger.LogInfo($"[Game] Act switch {old} -> {act}. Before: node {r.CurrentNodeId}, floor {r.CurrentFloor}");
                r.CurrentAct = act;
                try { r.MapSeed = GameDirector.NewMapSeed(); } catch (Exception e) { Warn("NewMapSeed", e); }
                var map = RunRules.GenerateMap(r);
                if (map == null) { r.CurrentAct = old; return "The game couldn't make a map for that act."; }
                r.Map = map;
                r.CurrentNodeId = -1;
                r.CurrentFloor = 0;
                try { r.VisitedNodeIds.Clear(); } catch { }
                try { r.ResolvedNodeIds.Clear(); } catch { }
                try { r.PendingRewardNodeId = -1; } catch { }
                try { r.PendingEventFightNodeId = -1; } catch { }
                try { r.PendingBossBoard = false; } catch { }
                try { d.EmitActStart(); } catch (Exception e) { Warn("EmitActStart", e); }
                try { d.ShowMap(); } catch (Exception e) { Warn("ShowMap", e); }
                return $"Now in act {act} with a new map. (The status bar shows the act number the way the game counts it.)";
            }
            catch (Exception e) { Warn("Act switch", e); try { r.CurrentAct = old; } catch { } return "Couldn't switch acts (see log)."; }
        }

        // ================================================================== battlefield conditions on map tiles

        static List<MenuEntry> _conds;

        static bool LooksLikeId(string s) => !string.IsNullOrEmpty(s) && s.Length <= 64 && s.IndexOf(' ') < 0;

        public static bool CanHaveCondition(NodeInfo n)
        {
            try { return n?.Node != null && (n.Node.Type == NodeType.Skirmish || n.Node.Type == NodeType.Elite); } catch { return false; }
        }

        public static string NodeCondition(NodeInfo n) { try { return n?.Node?.BattleConditionId ?? ""; } catch { return ""; } }

        /// <summary>Every battlefield condition the game knows (read from TugOfWar.Battle.Conditions.BattlefieldConditions).</summary>
        public static List<MenuEntry> ConditionList(bool refresh)
        {
            if (_conds != null && !refresh) return _conds;
            var list = new List<MenuEntry>();
            var seen = new HashSet<string>();
            Func<string, string> nameOf = null;

            void Add(string id, string name, string from)
            {
                if (!LooksLikeId(id) || !seen.Add(id)) return;
                string nice = name;
                if (string.IsNullOrEmpty(nice) && nameOf != null) try { nice = nameOf(id); } catch { }
                list.Add(new MenuEntry { Id = id, Name = string.IsNullOrEmpty(nice) || nice == id ? id : $"{nice}", Detail = id + (from.Length > 0 ? "   (" + from + ")" : "") });
            }

            // The game's own list (key_classes_4): BattlefieldConditions.AllIds + DisplayName / Description.
            try
            {
                var ids = TugOfWar.Battle.Conditions.BattlefieldConditions.AllIds;
                if (ids != null)
                    for (int i = 0; i < ids.Length; i++)
                    {
                        string id = ids[i];
                        if (!LooksLikeId(id) || !seen.Add(id)) continue;
                        string nm = null, desc = null;
                        nm = Modes.NameOf(id);
                        desc = Modes.DescOf(id, true);
                        list.Add(new MenuEntry { Id = id, Name = string.IsNullOrEmpty(nm) ? id : nm, Detail = string.IsNullOrEmpty(desc) ? id : desc });
                    }
            }
            catch (Exception e) { Warn("BattlefieldConditions.AllIds", e); }

            if (list.Count == 0)
            try
            {
                var t = Il2Reflect.FindType("TugOfWar.Battle.Conditions.BattlefieldConditions");
                if (t == null) Plugin.Logger.LogWarning("[Game] BattlefieldConditions class not found.");
                else
                {
                    const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                    var namer = t.GetMethods(F).FirstOrDefault(m => m.ReturnType == typeof(string) && m.GetParameters().Length == 1
                                 && m.GetParameters()[0].ParameterType == typeof(string) && (m.Name.Contains("Name") || m.Name.Contains("Title")));
                    if (namer != null) nameOf = id => namer.Invoke(null, new object[] { id }) as string;

                    var found = new List<object>();
                    foreach (var f in t.GetFields(F)) { try { if (!f.Name.StartsWith("NativeFieldInfoPtr")) found.Add(f.GetValue(null)); } catch { } }
                    foreach (var p in t.GetProperties(F)) { try { if (p.GetIndexParameters().Length == 0) found.Add(p.GetValue(null)); } catch { } }
                    foreach (var m in t.GetMethods(F))
                    {
                        if (m.IsSpecialName || m.GetParameters().Length != 0 || m.ReturnType == typeof(void) || m.ContainsGenericParameters) continue;
                        string n = m.Name;
                        if (!(n.StartsWith("All") || n.StartsWith("Get") || n.Contains("Ids") || n.Contains("List") || n.Contains("Pool") || n.Contains("Catalog") || n.Contains("Every"))) continue;
                        try { found.Add(m.Invoke(null, null)); } catch { }
                    }
                    foreach (var v in found)
                    {
                        if (v == null) continue;
                        if (v is string s) { Add(s, null, "game"); continue; }
                        foreach (var item in Il2Reflect.Enumerate(v))
                        {
                            if (item == null) continue;
                            if (item is string si) { Add(si, null, "game"); continue; }
                            if (item.GetType().FullName == "Il2CppSystem.String") { Add(item.ToString(), null, "game"); continue; }
                            string id = null, name = null;
                            foreach (var key in new[] { "Id", "ConditionId", "Key", "Slug" })
                                if (id == null) id = Il2Reflect.Get(item, key) as string;
                            foreach (var key in new[] { "DisplayName", "Name", "Title" })
                                if (name == null) name = Il2Reflect.Get(item, key) as string;
                            if (id != null) Add(id, name, "game");
                        }
                    }
                }
            }
            catch (Exception e) { Warn("Condition list", e); }

            // Conditions the game already put on this run's map are certainly valid.
            try
            {
                var r = Run;
                if (r?.Map != null)
                    foreach (var n in r.Map.Nodes)
                    {
                        string c = null;
                        try { c = n?.BattleConditionId; } catch { }
                        if (!string.IsNullOrEmpty(c)) Add(c, null, "seen on your map");
                    }
            }
            catch { }

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            Plugin.Logger.LogInfo($"[Game] Battlefield conditions found: {list.Count}: {string.Join(", ", list.Select(x => x.Id).Take(40))}");
            _conds = list;
            return list;
        }

        public static string SetNodeCondition(NodeInfo n, string id)
        {
            if (Run == null) return NoRun;
            if (!CanHaveCondition(n)) return "Battlefield conditions only go on Skirmish or Elite fights.";
            try
            {
                n.Node.BattleConditionId = string.IsNullOrEmpty(id) ? null : id;
                return string.IsNullOrEmpty(id) ? $"Floor {n.Floor + 1} {n.Label}: condition removed." : $"Floor {n.Floor + 1} {n.Label}: battlefield condition set to {id}.";
            }
            catch (Exception e) { Warn("Set condition", e); return "Couldn't set the condition (see log)."; }
        }

        // ================================================================== autoplay

        static float _apNext;
        static readonly Dictionary<int, float> _apSkip = new Dictionary<int, float>();
        static readonly System.Random _rng = new System.Random();
        static readonly HashSet<string> _apRefusalLogged = new HashSet<string>();
        public static string AutoplayLast = "";

        public static readonly string[] LaneModes = { "Random lane", "Lane pushed furthest toward you", "Lane pushed furthest toward the enemy" };

        static bool PlayerIsLeft(BattleController bc, int seat)
        {
            try { return BattleGrid.PlayerStrongholdCentre(seat).x < BattleGrid.EnemyStrongholdCentre().x; } catch { return true; }
        }

        static List<int> Lanes()
        {
            var l = new List<int>();
            for (int i = 0; i < 4; i++) { bool ok = i < 2; try { ok = BattleGrid.IsLane(i); } catch { } if (ok) l.Add(i); }
            if (l.Count == 0) { l.Add(0); l.Add(1); }
            return l;
        }

        static int PickLane(BattleController bc, int seat)
        {
            var lanes = Lanes();
            int mode = Cheats.AutoplayLaneMode;
            if (mode == 0 || lanes.Count == 1) return lanes[_rng.Next(lanes.Count)];
            bool left = PlayerIsLeft(bc, seat);
            int best = lanes[0];
            double bestScore = double.NegativeInfinity;
            foreach (int lane in lanes)
            {
                float fx;
                try { fx = BattleFront.FriendlyFrontX(bc, lane); } catch { continue; }
                double forward = left ? fx : -fx;                 // bigger = your front is further toward the enemy
                double score = mode == 2 ? forward : -forward;
                if (score > bestScore) { bestScore = score; best = lane; }
            }
            return best;
        }

        /// <summary>Only cards that don't need a specific spot, building or unit.</summary>
        static bool AutoPlayable(CardDefinition c, out TargetingMode mode)
        {
            mode = TargetingMode.None;
            try
            {
                if (c == null || c.Effect == null) return false;
                if (c.BuildingTarget != null) return false;
                if (S(() => c.Type.ToString(), "").IndexOf("Curse", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                try { if (DeckState.IsHauntingCurse(c)) return false; } catch { }
                mode = c.Effect.Targeting;
                return mode == TargetingMode.None || mode == TargetingMode.Lane;
            }
            catch { return false; }
        }

        internal static void TickAutoplay()
        {
            if (!Cheats.Autoplay) return;
            if (!InFight) { _apSkip.Clear(); return; }
            // Runs every frame and plays every ready card (up to a cap) so it keeps up with very fast belts.
            if (Clock < _apNext) return;
            _apNext = Clock + 0.01f;
            int played = 0, maxPerFrame = 12;
            var bc = Fight;
            try
            {
                if (bc.IsPaused) return;
            }
            catch { }
            try
            {
                var hand = TugOfWar.UI.HandUI.Active;
                if (hand == null) return;
                var view = hand._deck;
                if (view == null) return;
                var deck = view.TryCast<DeckState>();
                if (deck == null || deck._belt == null) return;
                var sink = TugOfWar.UI.FightHud.FightActions.Sink;
                if (sink == null) return;
                int seat = 0;
                try { seat = bc.LocalRunSeat; } catch { }

                if (_apSkip.Count > 400) { foreach (var k in _apSkip.Where(kv => kv.Value < Clock).Select(kv => kv.Key).ToList()) _apSkip.Remove(k); }
                var slots = new List<BeltSlot>();
                foreach (var s in deck._belt) if (s != null) slots.Add(s);
                foreach (var slot in slots)
                {
                    int key = 0;
                    try { key = slot.Seq; } catch { }
                    if (_apSkip.TryGetValue(key, out var until) && until > Clock) continue;
                    var card = slot.Card;
                    if (!AutoPlayable(card, out var mode)) { _apSkip[key] = Clock + 3600f; continue; }

                    var ctx = new CardPlayContext();
                    try { ctx.Team = (TugOfWar.Core.Team)PlayerTeamValue; } catch { }
                    ctx.Lane = mode == TargetingMode.Lane ? PickLane(bc, seat) : 0;

                    bool can = true;
                    try { can = card.Effect.CanResolve(card, ref ctx); } catch { }
                    if (!can) { _apSkip[key] = Clock + 0.15f; continue; }

                    var t = sink.PlayCard(seat, view, slot, card, ref ctx, false, null);
                    bool refused = false;
                    try { refused = t.Refused; } catch { }
                    if (refused)
                    {
                        string why = S(() => t.Refusal.ToString(), "?");
                        if (_apRefusalLogged.Add(why)) Plugin.Logger.LogInfo($"[Autoplay] The game refused {CardName(card)}: {why}");
                        _apSkip[key] = Clock + 0.3f;
                        continue;
                    }
                    AutoplayLast = $"Played {CardName(card)}" + (mode == TargetingMode.Lane ? (ctx.Lane == 0 ? " in Lane A" : ctx.Lane == 1 ? " in Lane B" : $" in lane {ctx.Lane}") : "");
                    _apSkip[key] = Clock + 0.5f;
                    if (++played >= maxPerFrame) break;
                }
            }
            catch (Exception e) { Warn("Autoplay", e); }
        }

        // ================================================================== elite wave

        public static string SpawnEliteWave(int perLane, int laneOnly)
        {
            var bc = Fight;
            if (bc == null || !InFight) return "Only works during a fight.";
            perLane = Math.Clamp(perLane, 1, 50);
            try
            {
                var units = TugOfWar.Enemies.EnemyCatalog._units;
                if (units == null) units = TugOfWar.Enemies.EnemyCatalog.BuildUnits();
                var elites = new List<TugOfWar.Enemies.EnemyCatalog.UnitEntry>();
                foreach (var u in units)
                    if (u != null && u.Def != null && u.Role == TugOfWar.Enemies.EnemyCatalog.Role.Elite) elites.Add(u);
                if (elites.Count == 0) return "The game has no elite units listed.";

                // Prefer the faction you're fighting: look at which faction the enemy units on the field belong to.
                var tally = new Dictionary<int, int>();
                var byPtr = new Dictionary<IntPtr, int>();
                foreach (var u in units) { try { if (u?.Def != null) byPtr[u.Def.Pointer] = (int)u.Faction; } catch { } }
                foreach (var ui in Il2Reflect.FindAll<TugOfWar.Units.UnitInstance>())
                {
                    try
                    {
                        if (ui == null || ui.IsDead || IsPlayerTeam(ui.Team) || ui.Definition == null) continue;
                        if (byPtr.TryGetValue(ui.Definition.Pointer, out int f)) tally[f] = tally.TryGetValue(f, out int c) ? c + 1 : 1;
                    }
                    catch { }
                }
                var pool = elites;
                if (tally.Count > 0)
                {
                    int fac = tally.OrderByDescending(kv => kv.Value).First().Key;
                    var same = elites.Where(e => (int)e.Faction == fac).ToList();
                    if (same.Count > 0) pool = same;
                }

                var lanes = laneOnly >= 0 ? new List<int> { laneOnly } : Lanes();
                int spawned = 0;
                foreach (int lane in lanes)
                    for (int i = 0; i < perLane; i++)
                    {
                        var e = pool[_rng.Next(pool.Count)];
                        try { if (TugOfWar.Enemies.EnemyController.SpawnAtDoor(e.Def, lane) != null) spawned++; }
                        catch (Exception ex) { Warn("SpawnAtDoor", ex); }
                    }
                return spawned > 0 ? $"Elite wave: {spawned} elite unit{(spawned == 1 ? "" : "s")} sent in." : "Couldn't spawn elites (see log).";
            }
            catch (Exception e) { Warn("Elite wave", e); return "Couldn't spawn an elite wave (see log)."; }
        }

        // ================================================================== events (anomalies): what every choice does

        public class EventChoiceInfo { public string Label, Rule, Blocked, Last, Preview, Changes; public bool Exact; public object Choice; }
        public class EventInfo { public string Id, Title, Body; public List<EventChoiceInfo> Choices = new List<EventChoiceInfo>(); }

        static List<object> _ruleTable;   // AnomalyScreen.DescribeAllChoiceRules(): (id, title, minAct, maxAct, weight, [(label, describe)])

        static List<object> RuleTable()
        {
            if (_ruleTable != null) return _ruleTable;
            _ruleTable = new List<object>();
            try
            {
                var m = typeof(AnomalyScreen).GetMethod("DescribeAllChoiceRules", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                var res = m?.Invoke(null, null);
                foreach (var e in Il2Reflect.Enumerate(res)) if (e != null) _ruleTable.Add(e);
                Plugin.Logger.LogInfo($"[Game] Event rule table: {_ruleTable.Count} events.");
            }
            catch (Exception e) { Warn("DescribeAllChoiceRules", e); }
            return _ruleTable;
        }

        static string Str(object o) => o == null ? "" : o as string ?? (o.GetType().FullName == "Il2CppSystem.String" ? o.ToString() : "");

        /// <summary>"What each choice does" lines for one event, read from the game's own rule descriptions.</summary>
        static List<(string label, string rule)> RulesFor(string eventId, string key, RunState r)
        {
            var outList = new List<(string, string)>();
            foreach (var row in RuleTable())
            {
                string id = Str(Il2Reflect.Get(row, "Item1")), title = Str(Il2Reflect.Get(row, "Item2"));
                if (!(Same(id, eventId) || Same(id, key) || Same(title, eventId))) continue;
                object choices = Il2Reflect.Get(row, "Item6");
                foreach (var c in Il2Reflect.Enumerate(choices))
                {
                    string label = Str(Il2Reflect.Get(c, "Item1"));
                    string rule = "";
                    try { var f = Il2Reflect.Get(c, "Item2"); if (f != null && r != null) rule = Str(Il2Reflect.Call(f, "Invoke", r)); } catch { }
                    outList.Add((label, rule));
                }
                break;
            }
            return outList;
        }

        static bool Same(string a, string b) => !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && Norm(a) == Norm(b);

        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = System.Text.RegularExpressions.Regex.Replace(s, "<[^>]+>", "");   // drop rich-text tags
            return s.Replace("\n", "  ").Replace("\r", "").Trim();
        }

        static AnomalyScreen LiveEventScreen()
        {
            try { foreach (var sc in Il2Reflect.FindAll<AnomalyScreen>()) if (sc != null && sc._activeEvent != null) return sc; } catch { }
            return null;
        }

        public static bool InEvent => LiveEventScreen() != null;

        /// <summary>The event on screen right now with every choice and what it does.</summary>
        public static EventInfo CurrentEvent()
        {
            var sc = LiveEventScreen();
            if (sc == null) return null;
            var r = Run;
            var info = new EventInfo();
            try
            {
                var ev = sc._activeEvent;
                info.Id = S(() => ev.Id, "");
                info.Title = Clean(S(() => ev.Title, info.Id));
                info.Body = Clean(S(() => ev.Body, ""));
                var rules = RulesFor(info.Id, S(() => ev.Key, ""), r);
                var arr = ev.Choices;
                for (int i = 0; arr != null && i < arr.Length; i++)
                {
                    var ch = arr[i];
                    if (ch == null) continue;
                    var ci = new EventChoiceInfo { Choice = ch };
                    ci.Label = Clean(S(() => ch.Label, S(() => ch.LabelText.Invoke(), "Choice " + (i + 1))));
                    try { if (ch.Blocked != null && r != null) ci.Blocked = Clean(ch.Blocked.Invoke(r)); } catch { }
                    try { if (ch.LastResult != null) ci.Last = Clean(ch.LastResult.Invoke()); } catch { }
                    if (i < rules.Count) ci.Rule = Clean(rules[i].rule);   // the game's "why it's blocked" text
                    if (_previewFor == info.Id + "|" + CurrentRunId && _previews.TryGetValue(i, out var pv))
                    { ci.Preview = pv.text; ci.Changes = pv.changes; ci.Exact = pv.exact; }
                    info.Choices.Add(ci);
                }
            }
            catch (Exception e) { Warn("Current event", e); }
            return info;
        }

        /// <summary>Every event in the game with what each of its choices does (for browsing).</summary>
        public static List<MenuEntry> AllEventRules()
        {
            var list = new List<MenuEntry>();
            var r = Run;
            foreach (var row in RuleTable())
            {
                string id = Str(Il2Reflect.Get(row, "Item1")), title = Clean(Str(Il2Reflect.Get(row, "Item2")));
                string acts = "";
                try { acts = $"acts {Il2Reflect.Get(row, "Item3")}-{Il2Reflect.Get(row, "Item4")}"; } catch { }
                var lines = new List<string>();
                foreach (var c in Il2Reflect.Enumerate(Il2Reflect.Get(row, "Item6")))
                {
                    string label = Clean(Str(Il2Reflect.Get(c, "Item1")));
                    string rule = "";
                    try { var f = Il2Reflect.Get(c, "Item2"); if (f != null && r != null) rule = Clean(Str(Il2Reflect.Call(f, "Invoke", r))); } catch { }
                    lines.Add(label + (rule.Length > 0 ? "   (blocked now: " + rule + ")" : ""));
                }
                list.Add(new MenuEntry { Id = id, Name = string.IsNullOrEmpty(title) ? id : title, Detail = acts, Obj = lines });
            }
            return list;
        }

        static string SafeBlocked(AnomalyScreen.EventChoice c)
        {
            try { var r = Run; return r == null ? null : c.Blocked.Invoke(r); } catch { return null; }
        }

        /// <summary>Lets you pick choices the game greyed out (not enough gold, no relic, ...).</summary>
        public static string UnblockEventChoices()
        {
            var sc = LiveEventScreen();
            if (sc == null) return "No event is open.";
            int n = 0;
            try
            {
                var arr = sc._activeEvent.Choices;
                for (int i = 0; arr != null && i < arr.Length; i++)
                    if (arr[i] != null && arr[i].Blocked != null && !string.IsNullOrEmpty(SafeBlocked(arr[i])))
                    {
                        arr[i].Blocked = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Func<RunState, string>>(new Func<RunState, string>(_ => null));
                        n++;
                    }
                try { sc.RebuildChoicesInPlace(); } catch (Exception e) { Warn("RebuildChoicesInPlace", e); }
            }
            catch (Exception e) { Warn("Unblock choices", e); return "Couldn't unblock (see log)."; }
            return n == 0 ? "Nothing was blocked." : $"Unblocked {n} choice{(n == 1 ? "" : "s")}. (If they still look grey, they work anyway once the screen refreshes.)";
        }

        // ================================================================ building forced event rewards

        /// <summary>A fresh copy of a card (keeps it if it's another race's, by switching on Mixed Blood).</summary>
        public static CardDefinition MakeCard(string id)
        {
            var r = Run;
            if (r == null) return null;
            var c = BuildCard(id);
            if (c == null) return null;
            bool foreign = false;
            try { foreign = RunSave.IsForeignRaceCard(c, r.Race); } catch { }
            if (foreign) { EnsureMixedBlood(r, out _); c = BuildCard(id) ?? c; }
            return c;
        }

        public static RelicDefinition MakeRelic(MenuEntry e)
        {
            var r = Run;
            if (r == null || e == null) return null;
            var src = e.Obj as RelicDefinition;
            RelicDefinition def = null;
            try { def = RelicCatalog.Build(S(() => src.RaceId, ""), e.Id); } catch { }
            if (def == null) try { def = RelicCatalog.BuildFor(r.Race, e.Id); } catch { }
            if (def == null) def = src;
            if (def != null && IsForeignRace(r, S(() => def.RaceId, ""))) EnsureMixedBlood(r, out _);
            return def;
        }

        // ================================================================ event reward preview
        //
        // The game only works out an event's reward when you click a choice. To show it in advance, each choice is
        // played on a throw-away copy of your run (made from the game's own save format), then the copy is compared
        // with your real run. Saving, fights, screens and pickers are blocked while this happens (see Patches).

        static readonly Dictionary<int, (string text, string changes, bool exact)> _previews = new Dictionary<int, (string, string, bool)>();
        static string _previewFor = "";
        public static bool PreviewReady(EventInfo ev) => ev != null && _previewFor == ev.Id + "|" + CurrentRunId;

        public static string PreviewEvent()
        {
            var sc = LiveEventScreen();
            var r = Run;
            var d = Director;
            if (sc == null || r == null || d == null) return "No event is open.";
            string json;
            try { json = RunSave.ToJson(r); } catch (Exception e) { Warn("RunSave.ToJson", e); return "Couldn't copy your run for the preview (see log)."; }
            _previews.Clear();
            int n = 0;
            string id = "";
            try
            {
                var ev = sc._activeEvent;
                id = S(() => ev.Id, "");
                var arr = ev.Choices;
                EventPreview.Active = true;
                for (int i = 0; arr != null && i < arr.Length; i++)
                {
                    if (arr[i] == null) continue;
                    var a = PreviewOne(sc, d, r, json, arr[i]);
                    var b = PreviewOne(sc, d, r, json, arr[i]);
                    bool exact = a.text == b.text && a.changes == b.changes;
                    _previews[i] = (a.text, a.changes, exact);
                    n++;
                }
            }
            catch (Exception e) { Warn("Event preview", e); }
            finally
            {
                EventPreview.Active = false;
                try { if (d.Run == null || d.Run.Pointer != r.Pointer) d.Run = r; } catch { }
            }
            _previewFor = id + "|" + CurrentRunId;
            return n == 0 ? "Couldn't preview this event." : $"Previewed {n} choice{(n == 1 ? "" : "s")}. Nothing was actually taken.";
        }

        static (string text, string changes) PreviewOne(AnomalyScreen sc, GameDirector d, RunState real, string json, AnomalyScreen.EventChoice choice)
        {
            RunState copy = null;
            try { copy = RunSave.FromJson(json, false); } catch (Exception e) { Warn("RunSave.FromJson", e); }
            if (copy == null) return ("(couldn't copy your run)", "");
            string text = null;
            EventPreview.Notes.Clear();
            try
            {
                d.Run = copy;
                // The result callback can't be built from mod code (its parameter type isn't supported), so it's left
                // empty: the choice still runs on the copy, and the difference between the copy and your run is the reward.
                Il2CppSystem.Action<AnomalyScreen.Line> onDone = null;
                Il2CppSystem.Action onCancel = null;
                try { onCancel = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(() => { text = text ?? "(cancelled)"; })); } catch { }
                choice.Resolve.Invoke(sc, onDone, onCancel);
            }
            catch (Exception) { /* expected: the game calls the empty result callback at the end */ }
            finally { d.Run = real; }

            string changes = Diff(real, copy);
            if (EventPreview.Notes.Count > 0) changes = string.Join("; ", EventPreview.Notes) + (changes.Length > 0 ? "; " + changes : "");
            if (string.IsNullOrEmpty(text)) text = changes.Length > 0 ? "" : "(nothing changes now - it may start a fight or open a screen)";
            return (text, changes);
        }

        static Dictionary<string, int> Count(IEnumerable<string> names)
        {
            var dct = new Dictionary<string, int>();
            foreach (var n in names) dct[n] = dct.TryGetValue(n, out int c) ? c + 1 : 1;
            return dct;
        }

        static List<string> Gained(Dictionary<string, int> before, Dictionary<string, int> after)
        {
            var l = new List<string>();
            foreach (var kv in after)
            {
                int had = before.TryGetValue(kv.Key, out int c) ? c : 0;
                for (int i = had; i < kv.Value; i++) l.Add(kv.Key);
            }
            return l;
        }

        static IEnumerable<string> DeckNames(RunState r)
        {
            var l = new List<string>();
            try { foreach (var c in r.Deck) if (c != null) l.Add(CardName(c) + (IsUpgraded(r, c) ? "+" : "")); } catch { }
            return l;
        }

        static IEnumerable<string> RelicNames(RunState r)
        {
            var l = new List<string>();
            try { foreach (var x in r.Relics._relics) if (x != null) l.Add(RelicName(x)); } catch { }
            return l;
        }

        static IEnumerable<string> BuildingNames(RunState r)
        {
            var l = new List<string>();
            try { foreach (var x in r.Codex._unlocked) if (x != null) l.Add(BuildingName(x)); } catch { }
            return l;
        }

        static IEnumerable<string> BlueprintNames(RunState r)
        {
            var l = new List<string>();
            try
            {
                foreach (var kv in r.Codex._appliedBlueprints)
                {
                    string b = BuildingName(kv.Key);
                    foreach (var id in kv.Value) l.Add(b + ": " + id);
                }
            }
            catch { }
            return l;
        }

        /// <summary>What a choice changed, in words: gold, cards, relics, buildings, blueprints, keep health...</summary>
        static string Diff(RunState a, RunState b)
        {
            var parts = new List<string>();
            void Num(string what, double x, double y, string fmt = "0")
            {
                double dlt = y - x;
                if (Math.Abs(dlt) > 0.001) parts.Add($"{(dlt > 0 ? "+" : "")}{dlt.ToString(fmt)} {what}");
            }
            void Items(string what, IEnumerable<string> x, IEnumerable<string> y)
            {
                var cx = Count(x); var cy = Count(y);
                var plus = Gained(cx, cy); var minus = Gained(cy, cx);
                if (plus.Count > 0) parts.Add($"gain {what}: {string.Join(", ", plus)}");
                if (minus.Count > 0) parts.Add($"lose {what}: {string.Join(", ", minus)}");
            }
            try { Num("gold", a.Gold, b.Gold); } catch { }
            try { Num("keep health", a.StrongholdHP, b.StrongholdHP); } catch { }
            try { Num("keep max health", a.StrongholdMaxHP, b.StrongholdMaxHP); } catch { }
            try { Num("escalation", a.PendingEscalationStacks, b.PendingEscalationStacks); } catch { }
            try { Num("starting supply", a.BonusStartingResource, b.BonusStartingResource); } catch { }
            Items("card", DeckNames(a), DeckNames(b));
            Items("relic", RelicNames(a), RelicNames(b));
            Items("building", BuildingNames(a), BuildingNames(b));
            Items("blueprint", BlueprintNames(a), BlueprintNames(b));
            try { Num("etch", a.EtchedBuildings.Count, b.EtchedBuildings.Count); } catch { }
            return string.Join("; ", parts);
        }

        // ================================================================ undo an event choice
        //
        // When an event screen opens, a copy of your run is kept (the game's own save format). "Undo" puts that copy
        // back and reopens the event, as if you never clicked.

        static string _undoJson;
        static int _undoNode = int.MinValue;
        static string _undoTitle = "";
        static float _undoNextCheck;

        public static bool CanUndoEvent
        {
            get { var r = Run; try { return _undoJson != null && r != null && r.CurrentNodeId == _undoNode && !InFight; } catch { return false; } }
        }
        public static string UndoTitle => _undoTitle;

        /// <summary>
        /// Keeps a copy of the run from the moment you arrive at a shop, event, camp, workshop, shrine or building
        /// reward tile (not fights). Undo puts it back and reopens that tile's screen.
        /// </summary>
        internal static void TickEventSnapshot()
        {
            if (EventPreview.Active || Clock < _undoNextCheck) return;
            _undoNextCheck = Clock + 0.2f;
            var r = Run;
            if (r == null || InFight) return;
            int node;
            try { node = r.CurrentNodeId; } catch { return; }
            if (node == _undoNode && _undoJson != null) return;
            MapNode mn = null;
            try { mn = r.Map?.Get(node); } catch { }
            if (mn == null) return;
            NodeType t;
            try { t = mn.Type; } catch { return; }
            if (t == NodeType.Skirmish || t == NodeType.Elite || t == NodeType.Boss) { _undoJson = null; _undoNode = node; return; }
            try
            {
                _undoJson = RunSave.ToJson(r);
                _undoNode = node;
                _undoTitle = t == NodeType.Bazaar ? "the shop" : t == NodeType.Anomaly ? "the event" : t == NodeType.Workshop ? "the workshop"
                           : t == NodeType.Hearth ? "the camp" : t == NodeType.RelicShrine ? "the relic shrine" : t == NodeType.BuildingReward ? "the building reward" : t.ToString();
                Plugin.Logger.LogInfo($"[Game] Undo point saved: arrived at {_undoTitle} (tile {node}).");
            }
            catch (Exception e) { Warn("Undo snapshot", e); }
        }

        public static string UndoEvent()
        {
            var d = Director;
            var r = Run;
            if (d == null || r == null) return NoRun;
            if (!CanUndoEvent) return "Nothing to undo here. Undo works on the shop / event / camp tile you're on, until you move on (not fights).";
            RunState back = null;
            try { back = RunSave.FromJson(_undoJson, false); } catch (Exception e) { Warn("Undo FromJson", e); }
            if (back == null) return "Couldn't restore the run (see log).";
            try
            {
                d.Run = back;                   // the saved copy stays, so you can undo again
                ClearRunCaches();
                _previewFor = "";
                try { d.ShowCurrentNodeScreen(); }
                catch (Exception e)
                {
                    Warn("ShowCurrentNodeScreen", e);
                    try { d.EnterNodeScreenOnly(back.Map.Get(back.CurrentNodeId)); } catch (Exception e2) { Warn("EnterNodeScreenOnly", e2); }
                }
                return $"Undone: back to when you arrived at {_undoTitle}.";
            }
            catch (Exception e) { Warn("Undo event", e); return "Couldn't undo (see log)."; }
        }
    }
}

namespace ProcessionDevMenu
{
    /// <summary>What the next random event rewards should be (set in the Events tab, read by the event hooks).</summary>
    public static class EventForce
    {
        public static MenuEntry Relic, Card, DeckCard;
        public static bool Gambles;
        public static bool Once = true;
        public static string LastNote = "", LastGamble = "";

        static double _heistOrig = double.NaN;

        public static TugOfWar.Relics.RelicDefinition TakeRelic()
        {
            if (Relic == null) return null;
            var d = Game.MakeRelic(Relic);
            if (d == null) return null;
            if (!EventPreview.Active) LastNote = $"Forced relic: {Relic.Name}";
            if (Once && !EventPreview.Active) Relic = null;
            return d;
        }

        public static Il2CppSystem.Collections.Generic.List<TugOfWar.Cards.CardDefinition> TakeCards(int count)
        {
            if (Card == null) return null;
            var list = new Il2CppSystem.Collections.Generic.List<TugOfWar.Cards.CardDefinition>();
            for (int i = 0; i < count; i++) { var c = Game.MakeCard(Card.Id); if (c != null) list.Add(c); }
            if (list.Count == 0) return null;
            LastNote = $"Forced card{(count == 1 ? "" : "s")}: {Card.Name}" + (count > 1 ? $" (all {count} offered)" : "");
            if (Once && !EventPreview.Active) Card = null;
            return list;
        }

        public static TugOfWar.Cards.CardDefinition TakeDeckCard()
        {
            if (DeckCard == null) return null;
            var c = DeckCard.Obj as TugOfWar.Cards.CardDefinition;
            var r = Game.Run;
            try { if (c == null || r == null || !r.Deck.Contains(c)) { DeckCard = null; return null; } } catch { return null; }
            LastNote = $"Forced deck card: {DeckCard.Name}";
            if (Once && !EventPreview.Active) DeckCard = null;
            return c;
        }

        /// <summary>Called every frame: keeps the Heist chance at 100% while "gambles always succeed" is on.</summary>
        public static void Tick()
        {
            try
            {
                if (Gambles)
                {
                    if (double.IsNaN(_heistOrig)) _heistOrig = TugOfWar.Bootstrap.AnomalyScreen.HeistCleanChance;
                    TugOfWar.Bootstrap.AnomalyScreen.HeistCleanChance = 1.0;
                }
                else if (!double.IsNaN(_heistOrig))
                {
                    TugOfWar.Bootstrap.AnomalyScreen.HeistCleanChance = _heistOrig;
                    _heistOrig = double.NaN;
                }
            }
            catch (Exception e) { Game.Warn("Heist chance", e); }
        }
    }
}

namespace ProcessionDevMenu
{
    /// <summary>True while an event choice is being tried on a copy of your run.</summary>
    public static class EventPreview
    {
        public static bool Active;
        public static readonly List<string> Notes = new List<string>();
    }
}
