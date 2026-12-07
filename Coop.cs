using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Steamworks;
using TugOfWar.Bootstrap.Coop;

namespace ProcessionDevMenu
{
    /// <summary>
    /// Co-op support (coop branch). Only modded trials and the modes are allowed in co-op; every cheat is off.
    ///
    /// The host's choices travel through the game's own Steam lobby: the game keeps its shared lobby values there
    /// (CoopLobbyKeys: Trial, CustomSetup, ...), and Cat Menu adds one more value of its own, "catmenu". Every player
    /// also puts their Cat Menu version in their own lobby member value "catmenu_v". Modded features are only offered
    /// when every player in the lobby runs the same Cat Menu version.
    /// </summary>
    public static class Coop
    {
        public const string LobbyKey = "catmenu";
        public const string MemberKey = "catmenu_v";
        public static string Version => Plugin.Version;

        // host settings (Co-op tab)
        public static bool SharedCost, SharedCountsBoth;
        static ConfigEntry<bool> _sharedCost, _sharedBoth;

        // what the host published (read by guests; the host's own values on the host)
        public static int LobbyModTrial;
        public static bool LobbySharedCost, LobbySharedBoth;
        public static bool EveryoneHasCatMenu;
        public static string Problem = "";

        static float _next;
        static string _lastWritten = "";
        static bool _wasInCoop;

        public static void Load(ConfigFile cfg)
        {
            _sharedCost = cfg.Bind("Coop", "SharedCostMultiplier", false, "Random cost: every player shares one multiplier.");
            _sharedBoth = cfg.Bind("Coop", "SharedCostCountsEveryone", false, "Shared multiplier: every player's plays count toward the reroll.");
            SharedCost = _sharedCost.Value; SharedCountsBoth = _sharedBoth.Value;
        }

        public static void SetSharedCost(bool v) { SharedCost = v; _sharedCost.Value = v; }
        public static void SetSharedBoth(bool v) { SharedCountsBoth = v; _sharedBoth.Value = v; }

        // ------------------------------------------------------------------ state

        public static bool InCoop
        {
            get { try { return CoopLobbyContext.Active; } catch { return false; } }
        }

        public static bool IsHost
        {
            get { try { return CoopLobbyContext.AsHost; } catch { return false; } }
        }

        static ulong LobbyId
        {
            get { try { var l = CoopLobbyContext.Lobby; return l == null ? 0 : l.LobbyId; } catch { return 0; } }
        }

        static CSteamID Id(ulong v) { var c = new CSteamID(); c.m_SteamID = v; return c; }

        /// <summary>Modded trials and modes may be used: not in co-op, or in co-op with the same Cat Menu everywhere.</summary>
        public static bool ModdedAllowed => !InCoop || EveryoneHasCatMenu;

        /// <summary>Co-op trial cap the game uses (the lowest of the players), or 10 outside co-op.</summary>
        public static int NativeTop
        {
            get
            {
                if (!InCoop) return Trials.VanillaMax;
                try { return Math.Max(1, Math.Min(Trials.VanillaMax, CoopLobbyContext.TrialCap())); } catch { return Trials.VanillaMax; }
            }
        }

        /// <summary>The host's co-op best (the game's own co-op ladder).</summary>
        public static int HostCoopBest
        {
            get { try { return CoopLobbyContext.LocalTrialBest(); } catch { return 0; } }
        }

        // ------------------------------------------------------------------ lobby traffic

        public static void Tick()
        {
            bool inCoop = InCoop;
            if (inCoop && !_wasInCoop) OnEnteredCoop();
            if (!inCoop && _wasInCoop) { LobbyModTrial = 0; EveryoneHasCatMenu = false; Problem = ""; _lastWritten = ""; }
            _wasInCoop = inCoop;
            if (!inCoop) return;

            float now = UnityEngine.Time.unscaledTime;
            if (now < _next) return;
            _next = now + 1f;

            ulong lobby = LobbyId;
            if (lobby == 0) return;
            var lid = Id(lobby);
            try
            {
                SteamMatchmaking.SetLobbyMemberData(lid, MemberKey, Version);

                // does everyone run the same Cat Menu?
                int n = SteamMatchmaking.GetNumLobbyMembers(lid), same = 0;
                var missing = new List<string>();
                for (int i = 0; i < n; i++)
                {
                    var m = SteamMatchmaking.GetLobbyMemberByIndex(lid, i);
                    string v = SteamMatchmaking.GetLobbyMemberData(lid, m, MemberKey) ?? "";
                    if (v == Version) same++;
                    else missing.Add(string.IsNullOrEmpty(v) ? "a player without Cat Menu" : "a player on Cat Menu " + v);
                }
                bool all = n > 0 && same == n;
                if (all != EveryoneHasCatMenu)
                    Plugin.Logger.LogInfo($"[Coop] {same}/{n} players on Cat Menu {Version} -> modded {(all ? "allowed" : "off")}");
                EveryoneHasCatMenu = all;
                Problem = all ? "" : "Modded trials and modes are off: " + string.Join(", ", missing) + ". Everyone needs Cat Menu " + Version + ".";

                if (IsHost)
                {
                    int t = EveryoneHasCatMenu ? TrialsUi.ModPick : 0;
                    string data = $"v={Version}|t={t}|sc={(SharedCost ? 1 : 0)}|sb={(SharedCountsBoth ? 1 : 0)}";
                    if (data != _lastWritten) { SteamMatchmaking.SetLobbyData(lid, LobbyKey, data); _lastWritten = data; Plugin.Logger.LogInfo("[Coop] lobby <- " + data); }
                    LobbyModTrial = t; LobbySharedCost = SharedCost; LobbySharedBoth = SharedCountsBoth;
                }
                else Read(SteamMatchmaking.GetLobbyData(lid, LobbyKey));
            }
            catch (Exception e) { Game.Warn("Co-op lobby", e); }
        }

        static void Read(string data)
        {
            int t = 0; bool sc = false, sb = false; string v = "";
            foreach (var part in (data ?? "").Split('|'))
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
            if (v != Version || !EveryoneHasCatMenu) t = 0;
            if (t != LobbyModTrial) Plugin.Logger.LogInfo($"[Coop] host picked modded trial {t}");
            LobbyModTrial = t; LobbySharedCost = sc; LobbySharedBoth = sb;
        }

        /// <summary>The modded trial for a co-op run starting now (host: own pick; guest: the host's).</summary>
        public static int StartingModTrial => !InCoop || !EveryoneHasCatMenu ? 0 : IsHost ? TrialsUi.ModPick : LobbyModTrial;

        /// <summary>Joining co-op: every cheat goes off (modes stay).</summary>
        static void OnEnteredCoop()
        {
            try { Settings.ResetCheats(); } catch (Exception e) { Game.Warn("Co-op cheats off", e); }
            DevMenu.Toast("Co-op: cheats are off. Modded trials and modes only.");
            Plugin.Logger.LogInfo("[Coop] entered co-op lobby; cheats reset");
        }
    }
}
