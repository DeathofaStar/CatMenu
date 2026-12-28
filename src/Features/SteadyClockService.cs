using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using CatMenu.Core;
using CatMenu.GameBridge;
using TugOfWar.Bootstrap;
using TugOfWar.Run;
using UnityEngine;

namespace CatMenu.Features
{
    /// <summary>
    /// Modded outer-ring Lattice node "Steady Clock" (catmenu_steady_clock).
    /// Enforces Invariant #1: Level is stored exclusively in CatMenu_state.json (never vanilla LatticeState)
    /// and reports Level &gt; 0 ONLY while LatticeScreen is open (ScreenOpen == true).
    /// </summary>
    public static class SteadyClockService
    {
        public const string NodeId = "catmenu_steady_clock";
        public const string NodeTitle = "Steady Clock";
        public const int MaxLevel = 4;
        private static readonly int[] LevelCosts = { 50, 100, 150, 200 };

        public static bool ScreenOpen { get; private set; }
        private static LatticeInvestment _investment;
        private static readonly Dictionary<IntPtr, GameObject> LockedQuestionMarks = new Dictionary<IntPtr, GameObject>();

        public static bool Unlocked => TimeRushService.EffectiveOn;

        public static int CurrentLevel
        {
            get
            {
                string runId = RunContext.CurrentRunId;
                return !string.IsNullOrEmpty(runId) && StateStore.State.SteadyClockLevels.TryGetValue(runId, out int lv) ? lv : 0;
            }
        }

        public static string NodeDescription =>
            "Time Attack's timer runs as fast as battle speed. Each level slows it down.\n" +
            "Lv 1: 2x -> 1.5x. Lv 2: 2x -> 1x. Lv 3: 3x -> 2x. Lv 4: always 1x.";

        public const string LockedDescription =
            "Locked. Opens on Trial 11 (The Quickening) and above, or when Time Rush is active in CatMenu.";

        public static double ComputeTimerRate(double battleSpeed)
        {
            double s = Math.Max(0.0, battleSpeed);
            int lv = Unlocked ? CurrentLevel : 0;
            if (lv >= 4) return Math.Min(s, 1.0);
            double f2 = lv >= 2 ? 1.0 : lv >= 1 ? 1.5 : 2.0;
            double f3 = lv >= 3 ? 2.0 : 3.0;
            if (s <= 1.0) return s;
            if (s <= 2.0) return 1.0 + (s - 1.0) * (f2 - 1.0);
            if (s <= 3.0) return f2 + (s - 2.0) * (f3 - f2);
            return f3 * s / 3.0;
        }

        private static string FormatStatusLine(int lv) => lv switch
        {
            1 => "2x speed: timer runs at 1.5x.",
            2 => "2x speed: timer runs at 1x.",
            3 => "2x speed: 1x. 3x speed: timer runs at 2x.",
            4 => "The timer always runs at 1x at any battle speed.",
            _ => "The timer runs as fast as battle speed."
        };

        public static bool IsSteadyClock(LatticeInvestment inv)
        {
            try { return inv != null && inv.Id == NodeId; }
            catch { return false; }
        }

        private static LatticeInvestment CreateInvestment()
        {
            var inv = new LatticeInvestment(IL2CPP.il2cpp_object_new(Il2CppClassPointerStore<LatticeInvestment>.NativeClassPtr));
            inv.Id = NodeId;
            inv.MaxLevel = MaxLevel;
            inv.CostByLevel = new Il2CppStructArray<int>(LevelCosts);
            inv.UnlockTrial = 0;
            inv.Available = DelegateSupport.ConvertDelegate<Il2CppSystem.Func<RunState, bool>>(new Func<RunState, bool>(_ => true));
            inv.Status = DelegateSupport.ConvertDelegate<Il2CppSystem.Func<LatticeState, int, string>>(new Func<LatticeState, int, string>((_, lv) => FormatStatusLine(lv)));
            inv.DescriptionArgs = DelegateSupport.ConvertDelegate<Il2CppSystem.Func<Il2CppReferenceArray<Il2CppSystem.Object>>>(
                new Func<Il2CppReferenceArray<Il2CppSystem.Object>>(() => new Il2CppReferenceArray<Il2CppSystem.Object>(0)));
            inv.OnNodeTick = DelegateSupport.ConvertDelegate<LatticeTick>(new Action<RunState, LatticeState, int>((_, __, ___) => { }));
            return inv;
        }

        public static void BeforeEnterScreen(LatticeScreen screen)
        {
            ScreenOpen = true;
            InstanceRegistry.ActiveLatticeScreen = screen;
            try
            {
                var all = LatticeContent._all;
                if (all == null)
                {
                    // Touching LatticeContent.All lazily initializes LatticeContent._all in TugOfWar.Runtime
                    var ro = LatticeContent.All;
                    all = LatticeContent._all;
                    if (all == null)
                    {
                        if (ro != null)
                        {
                            for (int i = 0; i < ro.Count; i++)
                                if (IsSteadyClock(ro[i])) return;
                        }
                        return;
                    }
                }
                for (int i = 0; i < all.Count; i++) if (IsSteadyClock(all[i])) return;
                _investment ??= CreateInvestment();

                int insertAt = -1;
                string cart = LatticeContent.Cartographer, bid = LatticeContent.OpenBidding;
                for (int i = 0; i < all.Count; i++) if (all[i].Id == bid) { insertAt = i; break; }
                if (insertAt < 0) for (int i = 0; i < all.Count; i++) if (all[i].Id == cart) { insertAt = i + 1; break; }
                if (insertAt < 0) insertAt = all.Count;
                all.Insert(insertAt, _investment);
            }
            catch (Exception e) { Plugin.LogWarn("SteadyClockService.BeforeEnterScreen", e); }
        }

        public static void OnExitScreen()
        {
            ScreenOpen = false;
            InstanceRegistry.ActiveLatticeScreen = null;
        }

        public static void TryPurchaseLevel(LatticeScreen screen)
        {
            if (!Unlocked) { ToastBus.Push(LockedDescription); return; }
            int lv = CurrentLevel;
            if (lv >= MaxLevel || string.IsNullOrEmpty(RunContext.CurrentRunId)) return;
            int cost = CheatsService.GoldFree ? 0 : LevelCosts[lv];
            if (RunContext.RealGold < cost) return;
            if (cost > 0) RunContext.SpendGoldDirect(cost);
            StateStore.State.SteadyClockLevels[RunContext.CurrentRunId] = lv + 1;
            StateStore.SaveState();
            ToastBus.Push($"{NodeTitle} upgraded to Level {lv + 1} ({cost}g).");
            try { screen?.SelectWebNode(_investment); } catch { }
            try { screen?.RefreshWeb(); } catch { }
        }

        public static void AfterRefreshWeb(LatticeScreen screen)
        {
            try
            {
                var nodes = screen?._webNodes;
                if (nodes == null) return;
                bool locked = !Unlocked;
                for (int i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    if (n == null || !IsSteadyClock(n.Inv) || n.Go == null) continue;
                    if (n.Icon != null) n.Icon.enabled = !locked;
                    if (!LockedQuestionMarks.TryGetValue(n.Go.Pointer, out var mark) || mark == null)
                    {
                        mark = new GameObject("CatMenuSteadyClockLocked");
                        mark.transform.SetParent(n.Go.transform, false);
                        var rt = mark.AddComponent<RectTransform>();
                        rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
                        rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
                        var txt = mark.AddComponent<TMPro.TextMeshProUGUI>();
                        if (n.Label != null) txt.font = n.Label.font;
                        txt.text = "?";
                        txt.fontSize = 42;
                        txt.alignment = TMPro.TextAlignmentOptions.Center;
                        txt.color = new Color(1f, 0.70f, 0.85f, 0.95f);
                        txt.raycastTarget = false;
                        LockedQuestionMarks[n.Go.Pointer] = mark;
                    }
                    mark.SetActive(locked);
                }
            }
            catch { }
        }

        public static string ResolveIconPath()
        {
            try
            {
                var all = LatticeContent._all;
                if (all == null) return null;
                for (int i = 0; i < all.Count; i++)
                    if (all[i].Id == LatticeContent.BeltGearing)
                        return LatticeScreen.IconPath(all[i]);
            }
            catch { }
            return null;
        }
    }
}
