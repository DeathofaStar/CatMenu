using System;
using System.Collections.Generic;
using Steamworks;
using TugOfWar.Bootstrap.Coop;
using BepInEx.Configuration;
using CatMenu.Core;

namespace CatMenu.Features
{
    /// <summary>
    /// Reconciled Co-op Steam lobby service from origin/coop + main v0.10.7:
    /// - Publishes lobby key "catmenu" and member key "catmenu_v"
    /// - Automatically disables cheats upon entering a co-op lobby
    /// - Enables modded Trials 11-13 and shared random-cost flags in co-op iff all members run the same CatMenu version.
    /// </summary>
    public static class CoopSyncService
    {
        public const string LobbyKey = "catmenu";
        public const string MemberKey = "catmenu_v";

        public static bool SharedCost { get; private set; }
        public static bool SharedCountsBoth { get; private set; }

        public static int LobbyModTrial { get; private set; }
        public static bool LobbySharedCost { get; private set; }
        public static bool LobbySharedBoth { get; private set; }
        public static bool EveryoneHasCatMenu { get; private set; }
        public static string Problem { get; private set; } = "";

        private static ConfigEntry<bool> _sharedCostCfg;
        private static ConfigEntry<bool> _sharedBothCfg;
        private static float _nextPollAt;
        private static string _lastPublished = "";
        private static bool _wasInCoop;

        public static bool InCoop
        {
            get
            {
                try { return CoopLobbyContext.Active; }
                catch { return false; }
            }
        }

        public static bool IsHost
        {
            get
            {
                try { return CoopLobbyContext.AsHost; }
                catch { return false; }
            }
        }

        public static bool IsGuest => InCoop && !IsHost;
        public static bool ModdedAllowed => !InCoop || EveryoneHasCatMenu;

        public static int NativeTrialTop
        {
            get
            {
                if (!InCoop) return TrialsService.VanillaMax;
                try { return Math.Max(1, Math.Min(TrialsService.VanillaMax, CoopLobbyContext.TrialCap())); }
                catch { return TrialsService.VanillaMax; }
            }
        }

        public static int HostCoopBest
        {
            get
            {
                try { return CoopLobbyContext.LocalTrialBest(); }
                catch { return 0; }
            }
        }

        public static int StartingModTrial =>
            !InCoop || !EveryoneHasCatMenu ? 0 : (IsHost ? TrialsService.PickerModPick : LobbyModTrial);

        public static void Load(ConfigFile cfg)
        {
            _sharedCostCfg = cfg.Bind("Coop", "SharedCostMultiplier", false, "Random cost: every player shares one multiplier.");
            _sharedBothCfg = cfg.Bind("Coop", "SharedCostCountsEveryone", false, "Shared multiplier: every player's plays count toward rerolls.");
            SharedCost = _sharedCostCfg.Value;
            SharedCountsBoth = _sharedBothCfg.Value;
        }

        public static void SetSharedCost(bool v)
        {
            SharedCost = v;
            if (_sharedCostCfg != null) _sharedCostCfg.Value = v;
        }

        public static void SetSharedCountsBoth(bool v)
        {
            SharedCountsBoth = v;
            if (_sharedBothCfg != null) _sharedBothCfg.Value = v;
        }

        public static void Tick()
        {
            bool inCoop = InCoop;
            if (inCoop && !_wasInCoop)
            {
                PresetsService.ResetCheatsOnly();
                ToastBus.Push("Co-op lobby active: cheats disabled; modded Trials 11-13 & modes only.");
            }
            else if (!inCoop && _wasInCoop)
            {
                LobbyModTrial = 0;
                EveryoneHasCatMenu = false;
                Problem = "";
                _lastPublished = "";
            }
            _wasInCoop = inCoop;
            if (!inCoop) return;

            float now = InstanceRegistry.Clock;
            if (now < _nextPollAt) return;
            _nextPollAt = now + 1f;

            ulong lobbyRaw = 0;
            try { var l = CoopLobbyContext.Lobby; if (l != null) lobbyRaw = l.LobbyId; } catch { }
            if (lobbyRaw == 0) return;

            var lid = new CSteamID { m_SteamID = lobbyRaw };
            try
            {
                SteamMatchmaking.SetLobbyMemberData(lid, MemberKey, Plugin.PluginVersion);
                int memberCount = SteamMatchmaking.GetNumLobbyMembers(lid);
                int matching = 0;
                var missing = new List<string>();

                for (int i = 0; i < memberCount; i++)
                {
                    var member = SteamMatchmaking.GetLobbyMemberByIndex(lid, i);
                    string ver = SteamMatchmaking.GetLobbyMemberData(lid, member, MemberKey) ?? "";
                    if (ver == Plugin.PluginVersion) matching++;
                    else missing.Add(string.IsNullOrEmpty(ver) ? "player without CatMenu" : "player on CatMenu " + ver);
                }

                EveryoneHasCatMenu = memberCount > 0 && matching == memberCount;
                Problem = EveryoneHasCatMenu
                    ? ""
                    : $"Modded trials off ({string.Join(", ", missing)}; requires CatMenu {Plugin.PluginVersion}).";

                if (IsHost)
                {
                    int t = EveryoneHasCatMenu ? TrialsService.PickerModPick : 0;
                    string payload = $"v={Plugin.PluginVersion}|t={t}|sc={(SharedCost ? 1 : 0)}|sb={(SharedCountsBoth ? 1 : 0)}";
                    if (payload != _lastPublished)
                    {
                        SteamMatchmaking.SetLobbyData(lid, LobbyKey, payload);
                        _lastPublished = payload;
                    }
                    LobbyModTrial = t;
                    LobbySharedCost = SharedCost;
                    LobbySharedBoth = SharedCountsBoth;
                }
                else
                {
                    ParseLobbyPayload(SteamMatchmaking.GetLobbyData(lid, LobbyKey));
                }
            }
            catch (Exception e) { Plugin.LogWarn("CoopSyncService.Tick", e); }
        }

        private static void ParseLobbyPayload(string payload)
        {
            int t = 0;
            bool sc = false, sb = false;
            string v = "";
            foreach (string part in (payload ?? "").Split('|'))
            {
                var kv = part.Split('=');
                if (kv.Length != 2) continue;
                switch (kv[0])
                {
                    case "v": v = kv[1]; break;
                    case "t": int.TryParse(kv[1], out t); break;
                    case "sc": sc = kv[1] == "1"; break;
                    case "sb": sb = kv[1] == "1"; break;
                }
            }
            if (v != Plugin.PluginVersion || !EveryoneHasCatMenu) t = 0;
            LobbyModTrial = t;
            LobbySharedCost = sc;
            LobbySharedBoth = sb;
        }
    }
}
