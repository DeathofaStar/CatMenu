using System;
using System.Collections.Generic;
using System.Linq;
using CatMenu.Core;
using CatMenu.Features;
using TugOfWar.Battle;
using TugOfWar.Bootstrap;
using TugOfWar.Run;

namespace CatMenu.GameBridge
{
    /// <summary>
    /// Typed run state, active SaveRealm, shadow-gold 99,999 wallet (Invariant #8), player team detection,
    /// and reversible per-run / per-fight value modifications.
    /// </summary>
    public static class RunContext
    {
        public const int ShadowDisplayWalletGold = 99999;
        public const string NoRunMsg = "Start or continue a run first.";

        private static int _shadowRealGold = -1;
        private static float _supplyLock = -1f;
        private static string _origRunScope = "";
        private static readonly Dictionary<string, double> Originals = new Dictionary<string, double>();
        private static readonly Dictionary<string, string> InitialRaceByRun = new Dictionary<string, string>();
        private static int _cachedPlayerTeam = int.MinValue;

        public static string CurrentRunId { get; private set; } = "";
        public static bool IsShadowWalletActive => _shadowRealGold >= 0;

        public static GameDirector Director => InstanceRegistry.Director;
        public static RunState Run
        {
            get
            {
                try { return Director?.Run; }
                catch { return null; }
            }
        }

        public static BattleController Fight => InstanceRegistry.Battle;
        public static bool InRun => Run != null;
        public static bool InFight
        {
            get
            {
                var b = Fight;
                try { return b != null && b.IsFightActive; }
                catch { return false; }
            }
        }

        public static SaveRealm ActiveRealm => SaveRealmManager.Current;

        public static int RealGold
        {
            get
            {
                if (_shadowRealGold >= 0) return _shadowRealGold;
                var r = Run;
                try { return r == null ? 0 : r.Gold; }
                catch { return 0; }
            }
        }

        public static int CurrentAct
        {
            get
            {
                var r = Run;
                try { return r == null ? 0 : r.CurrentAct; }
                catch { return 0; }
            }
        }

        public static int CurrentFloor
        {
            get
            {
                var r = Run;
                try { return r == null ? 0 : r.CurrentFloor; }
                catch { return 0; }
            }
        }

        public static int ActCount
        {
            get
            {
                try { return RunState.ActCount; }
                catch { return 3; }
            }
        }

        public static int EffectiveTrialLevel
        {
            get
            {
                int modded = TrialsService.ActiveModdedLevel;
                if (modded > TrialsService.VanillaMax) return modded;
                var r = Run;
                try { return r == null ? 0 : r.TrialLevel; }
                catch { return 0; }
            }
        }

        public static string OwnRaceId
        {
            get
            {
                var r = Run;
                if (r == null) return "";
                if (!string.IsNullOrEmpty(CurrentRunId) && InitialRaceByRun.TryGetValue(CurrentRunId, out string cached))
                    return cached;
                string id = Safe(() => r.Race.RaceId, "");
                if (id.Length > 0 && !string.IsNullOrEmpty(CurrentRunId))
                    InitialRaceByRun[CurrentRunId] = id;
                return id;
            }
        }

        public static int Escalation
        {
            get
            {
                try
                {
                    var b = Fight;
                    if (b != null && b.IsFightActive && b.Escalation != null) return b.Escalation.Stacks;
                    var r = Run;
                    return r == null ? 0 : r.PendingEscalationStacks;
                }
                catch { return 0; }
            }
        }

        public static float FightSupply
        {
            get
            {
                try { return Fight?.PlayerResource?.Amount ?? 0f; }
                catch { return 0f; }
            }
        }

        public static float FightSupplyCap
        {
            get
            {
                try { return Fight?.PlayerResource?.Capacity ?? 0f; }
                catch { return 0f; }
            }
        }

        public static string SupplyDisplayName
        {
            get
            {
                try { return Safe(() => Fight?.PlayerResource?.DisplayName, "Supply"); }
                catch { return "Supply"; }
            }
        }

        public static float StartingSupplyBonus
        {
            get
            {
                var r = Run;
                try { return r == null ? 0f : r.BonusStartingResource; }
                catch { return 0f; }
            }
        }

        public static float StartingSupplyTotal
        {
            get
            {
                var r = Run;
                try { return r == null ? 0f : RunState.FightStartSupply(r, ""); }
                catch { return StartingSupplyBonus; }
            }
        }

        public static void Tick()
        {
            try { CoopSyncService.Tick(); } catch (Exception e) { Plugin.LogWarn("CoopSyncService.Tick", e); }

            var r = Run;
            if (r == null)
            {
                _shadowRealGold = -1;
                CurrentRunId = "";
                _supplyLock = -1f;
                return;
            }

            string id = Safe(() => r.RunId, "");
            if (id != CurrentRunId)
            {
                CurrentRunId = id;
                _shadowRealGold = -1;
                CatalogIndex.InvalidateRunCaches();
            }

            _ = OwnRaceId;
            TickShadowWallet(r);
            TickSupplyLock();

            try
            {
                if (CheatsService.NoBuildingDamage && r.StrongholdHP < r.StrongholdMaxHP)
                    r.StrongholdHP = r.StrongholdMaxHP;
            }
            catch { }
        }

        /// <summary>
        /// Invariant #8: Never fake shop item prices to 0. Maintain 99,999 display wallet while storing
        /// earned/spent deltas cleanly against _shadowRealGold, restoring exact real gold when turned off.
        /// </summary>
        public static void TickShadowWallet(RunState r)
        {
            if (r == null) return;
            try
            {
                if (CheatsService.GoldFree)
                {
                    int g = r.Gold;
                    if (_shadowRealGold < 0)
                    {
                        _shadowRealGold = g;
                        r.Gold = ShadowDisplayWalletGold;
                        return;
                    }
                    if (g > ShadowDisplayWalletGold)
                        _shadowRealGold += g - ShadowDisplayWalletGold;
                    if (g != ShadowDisplayWalletGold)
                        r.Gold = ShadowDisplayWalletGold;
                }
                else if (_shadowRealGold >= 0)
                {
                    r.Gold = _shadowRealGold;
                    _shadowRealGold = -1;
                }
            }
            catch (Exception e) { Plugin.LogWarn("RunContext.TickShadowWallet", e); }
        }

        public static void RestoreRealGoldBeforeSave(RunState r)
        {
            if (r == null || _shadowRealGold < 0) return;
            try { r.Gold = _shadowRealGold; }
            catch { }
        }

        private static void TickSupplyLock()
        {
            if (!CheatsService.SpellFree || !InFight) { _supplyLock = -1f; return; }
            var pool = Fight?.PlayerResource;
            if (pool == null) { _supplyLock = -1f; return; }
            try
            {
                float a = pool.Amount;
                if (_supplyLock < 0f || a > _supplyLock) _supplyLock = a;
                else if (a < _supplyLock - 0.001f) pool._amount = _supplyLock;
            }
            catch { }
        }

        public static string BuildStatusLine()
        {
            var r = Run;
            if (r == null)
                return $"[{SaveRealmManager.RealmBadgeText}] Not in a run.";
            int deckCount = 0, relicCount = 0;
            try { deckCount = r.Deck.Count; } catch { }
            try { relicCount = r.Relics.Count; } catch { }
            string supplyPart = InFight ? $" · {SupplyDisplayName} {FightSupply:0}/{FightSupplyCap:0}" : "";
            string walletTag = IsShadowWalletActive ? " (99,999 purse)" : "";
            return $"Gold {RealGold}{walletTag} · Act {CurrentAct} · Floor {CurrentFloor} · Trial {EffectiveTrialLevel} · Deck {deckCount} · Relics {relicCount}{supplyPart} · Esc {Escalation}";
        }

        // ------------------------------------------------------------------ reversible mutations

        public const string KeyGold = "gold";
        public const string KeyStartSupply = "start_supply";
        public static string KeyEscalation => InFight ? ("esc:" + (Fight?.Pointer.ToString() ?? "0")) : "esc:next";
        public static string KeyFightSupply => "supply:" + (Fight?.Pointer.ToString() ?? "0");

        private static void EnsureOrigScope()
        {
            if (_origRunScope == CurrentRunId) return;
            Originals.Clear();
            _origRunScope = CurrentRunId;
        }

        public static void RememberOriginal(string key, double current)
        {
            EnsureOrigScope();
            if (!Originals.ContainsKey(key)) Originals[key] = current;
        }

        public static bool HasOriginal(string key)
        {
            EnsureOrigScope();
            return Originals.ContainsKey(key);
        }

        public static BridgeResult<int> SetGold(int value, bool recordOriginal = true)
        {
            var r = Run;
            if (r == null) return BridgeResult<int>.Fail(NoRunMsg, "ERR_NO_RUN");
            int clamped = Math.Max(0, value);
            if (recordOriginal) RememberOriginal(KeyGold, RealGold);
            try
            {
                if (_shadowRealGold >= 0)
                {
                    _shadowRealGold = clamped;
                    return BridgeResult<int>.Success(clamped, $"Real gold is now {clamped} (shadow purse active).");
                }
                r.Gold = clamped;
                return BridgeResult<int>.Success(clamped, $"Gold is now {clamped}.");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("RunContext.SetGold", e);
                return BridgeResult<int>.Fail("Could not update gold.", "ERR_GOLD");
            }
        }

        public static BridgeResult<int> AddGold(int delta, bool recordOriginal = true) =>
            SetGold(RealGold + delta, recordOriginal);

        public static void SpendGoldDirect(int amount)
        {
            if (amount <= 0) return;
            SetGold(Math.Max(0, RealGold - amount), recordOriginal: false);
        }

        public static BridgeResult<int> ResetGold()
        {
            EnsureOrigScope();
            if (!Originals.TryGetValue(KeyGold, out double orig))
                return BridgeResult<int>.Fail("Gold has not been altered by CatMenu.", "ERR_NO_ORIG");
            Originals.Remove(KeyGold);
            var res = SetGold((int)Math.Round(orig), recordOriginal: false);
            return res.Ok ? BridgeResult<int>.Success(res.Value, "Reset. " + res.Message) : res;
        }

        public static BridgeResult<float> SetStartingSupplyBonus(double value)
        {
            var r = Run;
            if (r == null) return BridgeResult<float>.Fail(NoRunMsg, "ERR_NO_RUN");
            RememberOriginal(KeyStartSupply, StartingSupplyBonus);
            try
            {
                r.BonusStartingResource = (float)value;
                return BridgeResult<float>.Success(r.BonusStartingResource, $"Fights start with {StartingSupplyTotal:0} supply (bonus {value:0}).");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("RunContext.SetStartingSupplyBonus", e);
                return BridgeResult<float>.Fail("Could not update starting supply.", "ERR_START_SUPPLY");
            }
        }

        public static BridgeResult<float> ResetStartingSupplyBonus()
        {
            EnsureOrigScope();
            if (!Originals.TryGetValue(KeyStartSupply, out double orig))
                return BridgeResult<float>.Fail("Starting supply has not been altered.", "ERR_NO_ORIG");
            Originals.Remove(KeyStartSupply);
            var res = SetStartingSupplyBonus(orig);
            Originals.Remove(KeyStartSupply);
            return res.Ok ? BridgeResult<float>.Success(res.Value, "Reset. " + res.Message) : res;
        }

        public static BridgeResult<int> SetEscalation(long value)
        {
            int target = (int)Math.Clamp(value, 0, int.MaxValue);
            return AddEscalation(target - Escalation);
        }

        public static BridgeResult<int> AddEscalation(int delta)
        {
            if (!InRun) return BridgeResult<int>.Fail(NoRunMsg, "ERR_NO_RUN");
            RememberOriginal(KeyEscalation, Escalation);
            try
            {
                var b = Fight;
                if (b != null && b.IsFightActive && b.Escalation != null)
                {
                    int v = Math.Max(0, b.Escalation.Stacks + delta);
                    b.Escalation.Stacks = v;
                    return BridgeResult<int>.Success(v, $"Escalation (this fight): {v}");
                }
                var r = Run;
                int p = Math.Max(0, r.PendingEscalationStacks + delta);
                r.PendingEscalationStacks = p;
                return BridgeResult<int>.Success(p, $"Escalation (next fight): {p}");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("RunContext.AddEscalation", e);
                return BridgeResult<int>.Fail("Could not change escalation.", "ERR_ESCALATION");
            }
        }

        public static BridgeResult<int> ResetEscalation()
        {
            EnsureOrigScope();
            string key = KeyEscalation;
            if (!Originals.TryGetValue(key, out double orig))
                return BridgeResult<int>.Fail("Escalation has not been altered.", "ERR_NO_ORIG");
            Originals.Remove(key);
            var res = SetEscalation((long)Math.Round(orig));
            Originals.Remove(key);
            return res.Ok ? BridgeResult<int>.Success(res.Value, "Reset. " + res.Message) : res;
        }

        public static BridgeResult<float> AddFightSupply(int delta)
        {
            var pool = Fight?.PlayerResource;
            if (pool == null || !InFight)
                return BridgeResult<float>.Fail("Fight supply can only be changed during active combat.", "ERR_NOT_IN_FIGHT");
            RememberOriginal(KeyFightSupply, FightSupply);
            try
            {
                float amt = pool.Amount;
                if (delta > 0)
                {
                    float room = pool.Capacity - amt;
                    if (room < delta) pool.RaiseCapacity(delta - room);
                    pool.Add(delta);
                }
                else
                {
                    float take = Math.Min(-delta, amt);
                    if (take > 0f) pool._amount = amt - take;
                }
                if (_supplyLock >= 0f) _supplyLock = pool.Amount;
                return BridgeResult<float>.Success(pool.Amount, $"{SupplyDisplayName}: {pool.Amount:0} / {pool.Capacity:0}");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("RunContext.AddFightSupply", e);
                return BridgeResult<float>.Fail("Could not adjust fight supply.", "ERR_SUPPLY");
            }
        }

        public static BridgeResult<float> SetFightSupply(double value) =>
            !InFight
                ? BridgeResult<float>.Fail("Fight supply can only be changed during active combat.", "ERR_NOT_IN_FIGHT")
                : AddFightSupply((int)Math.Round(Math.Max(0.0, value) - FightSupply));

        public static BridgeResult<float> ResetFightSupply()
        {
            EnsureOrigScope();
            string key = KeyFightSupply;
            if (!Originals.TryGetValue(key, out double orig))
                return BridgeResult<float>.Fail("Fight supply has not been altered.", "ERR_NO_ORIG");
            Originals.Remove(key);
            var res = SetFightSupply(orig);
            Originals.Remove(key);
            return res.Ok ? BridgeResult<float>.Success(res.Value, "Reset. " + res.Message) : res;
        }

        // ------------------------------------------------------------------ player team detection

        public static string[] TeamNames
        {
            get
            {
                try { return Enum.GetNames(typeof(TugOfWar.Core.Team)); }
                catch { return Array.Empty<string>(); }
            }
        }

        public static int PlayerTeamValue
        {
            get
            {
                if (_cachedPlayerTeam != int.MinValue) return _cachedPlayerTeam;
                var names = TeamNames;
                string pick = CatMenuConfig.PlayerTeamOverride?.Value ?? "";
                if (string.IsNullOrEmpty(pick) || !names.Contains(pick))
                {
                    string[] prefer = { "Player", "Ally", "Allies", "Friendly", "Left", "Home", "Own", "Blue", "Hero", "Us" };
                    pick = names.FirstOrDefault(n => prefer.Any(p => n.Equals(p, StringComparison.OrdinalIgnoreCase)))
                           ?? names.FirstOrDefault(n => prefer.Any(p => n.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0))
                           ?? names.FirstOrDefault();
                }
                try { _cachedPlayerTeam = pick == null ? 0 : Convert.ToInt32(Enum.Parse(typeof(TugOfWar.Core.Team), pick)); }
                catch { _cachedPlayerTeam = 0; }
                return _cachedPlayerTeam;
            }
        }

        public static string PlayerTeamName
        {
            get
            {
                int v = PlayerTeamValue;
                try { return Enum.GetName(typeof(TugOfWar.Core.Team), v) ?? v.ToString(); }
                catch { return v.ToString(); }
            }
        }

        public static string CyclePlayerTeam()
        {
            var names = TeamNames;
            if (names.Length == 0) return "No Team values found.";
            int idx = Array.IndexOf(names, PlayerTeamName);
            string next = names[(idx + 1 + names.Length) % names.Length];
            if (CatMenuConfig.PlayerTeamOverride != null) CatMenuConfig.PlayerTeamOverride.Value = next;
            _cachedPlayerTeam = int.MinValue;
            return "Player team set to " + PlayerTeamName;
        }

        public static bool IsPlayerTeam(object team)
        {
            try { return team != null && Convert.ToInt32(team) == PlayerTeamValue; }
            catch { return false; }
        }

        internal static string Safe(Func<string> fn, string fallback = "")
        {
            try
            {
                string s = fn();
                return string.IsNullOrEmpty(s) ? fallback : s;
            }
            catch { return fallback; }
        }
    }
}
