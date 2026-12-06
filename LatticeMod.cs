using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TugOfWar.Bootstrap;
using TugOfWar.Run;
using UnityEngine;

namespace ProcessionDevMenu
{
    /// <summary>
    /// A modded Lattice node, "Steady Clock", that slows the Time Attack / Time Rush timer at higher battle speeds.
    ///   Lv 1 (50g):  2x speed -> timer runs at 1.5x
    ///   Lv 2 (100g): 2x speed -> timer runs at 1x
    ///   Lv 3 (150g): 3x speed -> timer runs at 2x
    ///   Lv 4 (200g): the timer always runs at 1x
    /// Locked (shown as "?") unless Time Attack (Trial 11+) or the menu's Time Rush is on.
    ///
    /// Save safety: the node's level is kept in the mod's own file (per run), never in the game's Lattice state, and
    /// the game's buy is skipped for it (the mod takes the gold itself). The game only sees it as "owned" while the
    /// Lattice screen is open, so its own Lattice ticks never record it.
    /// </summary>
    public static class LatticeMod
    {
        public const string Id = "catmenu_steady_clock";
        public const string Title = "Steady Clock";
        static readonly int[] Costs = { 50, 100, 150, 200 };
        public const int MaxLevel = 4;

        static readonly Dictionary<string, int> _levels = new Dictionary<string, int>();
        static string FilePath => Path.Combine(BepInEx.Paths.ConfigPath, "CatMenu_lattice.txt");
        static bool _loaded;

        static LatticeInvestment _inv;
        public static bool ScreenOpen;
        static LatticeScreen _screen;

        // ------------------------------------------------------------------ level and effect

        static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (File.Exists(FilePath))
                    foreach (var l in File.ReadAllLines(FilePath))
                    {
                        var p = l.Split('\t');
                        if (p.Length == 2 && int.TryParse(p[1], out var v)) _levels[p[0]] = v;
                    }
            }
            catch (Exception e) { Game.Warn("Load lattice", e); }
        }

        static void Save()
        {
            try { File.WriteAllLines(FilePath, _levels.Select(kv => kv.Key + "\t" + kv.Value)); }
            catch (Exception e) { Game.Warn("Save lattice", e); }
        }

        public static int Level
        {
            get { Load(); var id = Game.CurrentRunId; return id != null && _levels.TryGetValue(id, out var l) ? l : 0; }
        }

        /// <summary>Open when the timer is in play: Trial 11+ (Time Attack) or Time Rush switched on in the menu.</summary>
        public static bool Unlocked => TimeRush.On;

        static int CostFor(int level) => level >= 0 && level < Costs.Length ? Costs[level] : 0;

        /// <summary>How fast the countdown runs at a given battle speed (cumulative levels).</summary>
        public static double TimerRate(double battleSpeed)
        {
            double s = Math.Max(0, battleSpeed);
            int lv = Unlocked ? Level : 0;
            if (lv >= 4) return Math.Min(s, 1.0);
            double f2 = lv >= 2 ? 1.0 : lv >= 1 ? 1.5 : 2.0;   // what 2x becomes
            double f3 = lv >= 3 ? 2.0 : 3.0;                    // what 3x becomes
            if (s <= 1) return s;
            if (s <= 2) return 1 + (s - 1) * (f2 - 1);
            if (s <= 3) return f2 + (s - 2) * (f3 - f2);
            return f3 * s / 3.0;
        }

        static string LevelLine(int lv) => lv switch
        {
            1 => "2x speed: timer runs at 1.5x.",
            2 => "2x speed: timer runs at 1x.",
            3 => "2x speed: 1x. 3x speed: timer runs at 2x.",
            4 => "The timer always runs at 1x, at any speed.",
            _ => "The timer runs as fast as the battle speed.",
        };

        public static string Description =>
            "Time Attack's timer runs as fast as the battle speed. Each level slows it down.\n" +
            "Lv 1: at 2x the timer runs at 1.5x. Lv 2: at 2x it runs at 1x. Lv 3: at 3x it runs at 2x. Lv 4: always 1x.";

        public const string LockedText = "Locked. Opens on Trial 11 (The Quickening) and above, or with Time Rush on in Cat Menu.";

        // ------------------------------------------------------------------ the node

        static LatticeInvestment Make()
        {
            var inv = new LatticeInvestment(IL2CPP.il2cpp_object_new(Il2CppClassPointerStore<LatticeInvestment>.NativeClassPtr));
            inv.Id = Id;
            inv.MaxLevel = MaxLevel;
            inv.CostByLevel = new Il2CppStructArray<int>(Costs);
            inv.UnlockTrial = 0;
            inv.Available = DelegateSupport.ConvertDelegate<Il2CppSystem.Func<RunState, bool>>(new Func<RunState, bool>(_ => true));
            inv.Status = DelegateSupport.ConvertDelegate<Il2CppSystem.Func<LatticeState, int, string>>(new Func<LatticeState, int, string>((_, lv) => LevelLine(lv)));
            inv.DescriptionArgs = DelegateSupport.ConvertDelegate<Il2CppSystem.Func<Il2CppReferenceArray<Il2CppSystem.Object>>>(
                new Func<Il2CppReferenceArray<Il2CppSystem.Object>>(() => new Il2CppReferenceArray<Il2CppSystem.Object>(0)));
            inv.OnNodeTick = DelegateSupport.ConvertDelegate<LatticeTick>(new Action<RunState, LatticeState, int>((a, b, c) => { }));
            return inv;
        }

        public static bool Is(LatticeInvestment inv)
        {
            try { return inv != null && inv.Id == Id; } catch { return false; }
        }

        /// <summary>LatticeScreen.Enter prefix: put the node into the game's list, on the outer ring between Cartographer and Open Bidding.</summary>
        public static void BeforeEnter(LatticeScreen s)
        {
            ScreenOpen = true;
            _screen = s;
            try
            {
                var all = LatticeContent._all;
                if (all == null) { var _ = LatticeContent.All; all = LatticeContent._all; }
                if (all == null) return;
                for (int i = 0; i < all.Count; i++) if (Is(all[i])) return;
                if (_inv == null) _inv = Make();
                int at = -1;
                string cart = LatticeContent.Cartographer, bid = LatticeContent.OpenBidding;
                for (int i = 0; i < all.Count; i++)
                {
                    string id = all[i].Id;
                    if (id == bid) { at = i; break; }
                }
                if (at < 0) for (int i = 0; i < all.Count; i++) if (all[i].Id == cart) { at = i + 1; break; }
                if (at < 0) at = all.Count;
                all.Insert(at, _inv);
                Plugin.Logger.LogInfo($"[Lattice] {Title} added at position {at} of {all.Count}");
            }
            catch (Exception e) { Game.Warn("Lattice node", e); }
        }

        public static void Left() { ScreenOpen = false; _screen = null; }

        /// <summary>Buy a level of the modded node (the game's own buy is skipped for it).</summary>
        public static void Buy(LatticeScreen s)
        {
            try
            {
                if (!Unlocked) { Modes.PendingToast = LockedText; return; }
                int lv = Level;
                if (lv >= MaxLevel) return;
                int cost = Cheats.FreeEverything ? 0 : CostFor(lv);
                if (Game.RealGold < cost) return;
                if (cost > 0) Game.AddGold(-cost);
                _levels[Game.CurrentRunId] = lv + 1;
                Save();
                Plugin.Logger.LogInfo($"[Lattice] {Title} -> level {lv + 1} for {cost}g");
                try { s.SelectWebNode(_inv); } catch { }
                try { s.RefreshWeb(); } catch { }
            }
            catch (Exception e) { Game.Warn("Lattice buy", e); }
        }

        // ------------------------------------------------------------------ the "?" when locked

        static readonly Dictionary<IntPtr, GameObject> _marks = new Dictionary<IntPtr, GameObject>();

        public static void AfterRefresh(LatticeScreen s)
        {
            try
            {
                var nodes = s._webNodes;
                if (nodes == null) return;
                for (int i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    if (!Is(n.Inv) || n.Go == null) continue;
                    bool locked = !Unlocked;
                    if (n.Icon != null) n.Icon.enabled = !locked;
                    if (!_marks.TryGetValue(n.Go.Pointer, out var q) || q == null)
                    {
                        q = new GameObject("CatMenuLockedMark");
                        q.transform.SetParent(n.Go.transform, false);
                        var rt = q.AddComponent<RectTransform>();
                        rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
                        rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
                        var t = q.AddComponent<TMPro.TextMeshProUGUI>();
                        if (n.Label != null) t.font = n.Label.font;
                        t.text = "?";
                        t.fontSize = 44;
                        t.alignment = TMPro.TextAlignmentOptions.Center;
                        t.color = new Color(0.85f, 0.72f, 0.45f, 1f);
                        t.raycastTarget = false;
                        _marks[n.Go.Pointer] = q;
                    }
                    q.SetActive(locked);
                }
            }
            catch (Exception e) { Game.Warn("Lattice ? mark", e); }
        }

        /// <summary>Icon: borrow Belt Gearing's (speed) icon.</summary>
        public static string IconPathFor()
        {
            try
            {
                var all = LatticeContent._all;
                for (int i = 0; i < all.Count; i++)
                    if (all[i].Id == LatticeContent.BeltGearing) return LatticeScreen.IconPath(all[i]);
            }
            catch { }
            return null;
        }
    }
}
