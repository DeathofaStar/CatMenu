using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using CatMenu.Core;
using CatMenu.GameBridge;
using TugOfWar.Battle;
using TugOfWar.Cards;

namespace CatMenu.Features
{
    /// <summary>
    /// Preserves 100% of CatMenu's user cheat toggles, cross-race Mixed Blood switch, Codex viewer mode,
    /// belt speed multiplier, and quick untargeted/lane card autoplay.
    /// </summary>
    public static class CheatsService
    {
        public static bool NoBuildingDamage;
        public static bool NoUnitDamage;
        public static bool FreeBuild;
        public static bool FreeShopBuy;
        public static bool TravelAnywhere;

        public static bool FreeEverything;
        public static bool FreePlay;
        public static bool CoopSynergies;
        public static bool CoopUi;
        public static bool RelicPickupEffect;
        public static float BeltSpeed = 1f;
        public static bool OtherRaces;
        public static bool Autoplay;
        public static int AutoplayLaneMode; // 0 random, 1 lane pushed toward you, 2 lane pushed toward enemy
        public static bool NukeSparesYards = true;
        public static int EliteCount = 3;
        public static bool ShowAllCodex;

        public static string AutoplayLastSummary { get; private set; } = "";
        public static readonly string[] LaneModeLabels =
        {
            "Random lane",
            "Lane pushed furthest toward you",
            "Lane pushed furthest toward enemy"
        };

        private static ConfigEntry<bool> _otherRacesCfg;
        private static ConfigEntry<int> _laneModeCfg;
        private static float _apNextAt;
        private static readonly Dictionary<int, float> ApSkipUntil = new Dictionary<int, float>();
        private static readonly System.Random Rng = new System.Random();

        public static bool GodMode
        {
            get => NoBuildingDamage && NoUnitDamage && FreeBuild && FreeShopBuy && TravelAnywhere;
            set => NoBuildingDamage = NoUnitDamage = FreeBuild = FreeShopBuy = TravelAnywhere = value;
        }

        public static bool GoldFree => !CoopSyncService.InCoop && (FreeEverything || FreeShopBuy);
        public static bool SpellFree => !CoopSyncService.InCoop && FreePlay;
        public static bool BuildFree => !CoopSyncService.InCoop && (FreePlay || FreeBuild);
        public static bool CodexRevealActive => ShowAllCodex && InstanceRegistry.IsCodexScreenOpen && !SaveRealmManager.IsAiIsolated;
        public static bool IsBeltSpeedModified => Math.Abs(BeltSpeed - 1f) > 0.0001f;

        public static void Load(ConfigFile cfg)
        {
            _otherRacesCfg = cfg.Bind("Menu", "EnableOtherRaces", false, "List other races' cards, relics, and buildings (enables Co-Op synergies & Mixed Blood).");
            _laneModeCfg = cfg.Bind("Autoplay", "LaneMode", 0, "0 = random lane, 1 = lane pushed toward you, 2 = lane pushed toward enemy.");
            OtherRaces = _otherRacesCfg.Value;
            if (OtherRaces) CoopSynergies = true;
            AutoplayLaneMode = Math.Clamp(_laneModeCfg.Value, 0, 2);
        }

        public static string SetOtherRaces(bool on)
        {
            OtherRaces = on;
            if (_otherRacesCfg != null) _otherRacesCfg.Value = on;
            if (!on) return "Other races hidden (showing your race and neutral items).";
            string extra = "";
            if (!CoopSynergies) { CoopSynergies = true; extra = " Co-Op race synergies ON."; }
            string note = "";
            if (RunContext.Run != null) CatalogIndex.EnsureMixedBlood(RunContext.Run, out note);
            CatalogIndex.InvalidateRunCaches();
            return "Other races visible in Cards, Relics, and Buildings." + extra + note;
        }

        public static string SetCoopSynergies(bool on)
        {
            CoopSynergies = on;
            if (!on) return "Co-Op synergies OFF.";
            string note = "";
            if (RunContext.Run != null) CatalogIndex.EnsureMixedBlood(RunContext.Run, out note);
            return "Co-Op synergies ON: cross-race buildings can form partner accords." + note;
        }

        public static void SetAutoplayLaneMode(int mode)
        {
            AutoplayLaneMode = Math.Clamp(mode, 0, 2);
            if (_laneModeCfg != null) _laneModeCfg.Value = AutoplayLaneMode;
        }

        public static string SetBeltSpeed(double value)
        {
            BeltSpeed = (float)Math.Max(0.01, value);
            return $"Belt & draw speed: {BeltSpeed:0.##}x";
        }

        public static string AddBeltSpeedSteps(int steps) =>
            SetBeltSpeed(Math.Round(BeltSpeed + steps * 0.1, 2));

        public static string ResetBeltSpeed() => "Reset. " + SetBeltSpeed(1.0);

        public static string SetShowAllCodex(bool on)
        {
            ShowAllCodex = on;
            if (InstanceRegistry.IsCodexScreenOpen)
            {
                try { RunContext.Director?.ShowCodexBrowser(); } catch { }
            }
            return on ? "Codex: showing all items (view-only; unlocks & achievements blocked)." : "Codex: normal unlock view.";
        }

        public static void TickAutoplay()
        {
            if (!Autoplay || CoopSyncService.InCoop) return;
            if (!RunContext.InFight) { ApSkipUntil.Clear(); return; }
            float now = InstanceRegistry.Clock;
            if (now < _apNextAt) return;
            _apNextAt = now + 0.01f;

            var bc = RunContext.Fight;
            try { if (bc == null || bc.IsPaused) return; } catch { return; }

            if (ApSkipUntil.Count > 400)
            {
                foreach (int k in ApSkipUntil.Where(kv => kv.Value < now).Select(kv => kv.Key).ToList())
                    ApSkipUntil.Remove(k);
            }

            int played = 0;
            var belt = BattleBridge.CaptureBeltCards();
            for (int i = 0; i < belt.Count && played < 12; i++)
            {
                var snap = belt[i];
                if (ApSkipUntil.TryGetValue(snap.Seq, out float until) && until > now) continue;
                if (snap.IsBuildingCard || snap.IsCurse || (snap.Targeting != TargetingMode.None && snap.Targeting != TargetingMode.Lane))
                {
                    ApSkipUntil[snap.Seq] = now + 3600f;
                    continue;
                }

                int lane = snap.Targeting == TargetingMode.Lane ? PickAutoplayLane(bc) : 0;
                var res = BattleBridge.PlayBeltCard(snap, lane);
                if (!res.Ok)
                {
                    ApSkipUntil[snap.Seq] = now + 0.25f;
                    continue;
                }
                AutoplayLastSummary = res.Message;
                ApSkipUntil[snap.Seq] = now + 0.5f;
                played++;
            }
        }

        private static int PickAutoplayLane(BattleController bc)
        {
            var lanes = BattleBridge.ActiveLanes();
            if (AutoplayLaneMode == 0 || lanes.Count <= 1) return lanes[Rng.Next(lanes.Count)];
            int seat = 0;
            try { seat = bc.LocalRunSeat; } catch { }
            bool left = BattleBridge.IsPlayerOnLeft(bc, seat);
            int best = lanes[0];
            double bestScore = double.NegativeInfinity;
            foreach (int lane in lanes)
            {
                float fx;
                try { fx = BattleFront.FriendlyFrontX(bc, lane); } catch { continue; }
                double forward = left ? fx : -fx;
                double score = AutoplayLaneMode == 2 ? forward : -forward;
                if (score > bestScore) { bestScore = score; best = lane; }
            }
            return best;
        }
    }
}
