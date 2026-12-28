using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using CatMenu.Core;

namespace CatMenu.Diagnostics
{
    /// <summary>
    /// Runtime IL2CPP class &amp; signature dumper writing BepInEx/CatMenu_dump/key_classes{,_2.._6,_7_ai}.txt.
    /// Includes Dump Set 6 (Co-op &amp; Steam networking from origin/coop) and Dump Set 7 (AI policies,
    /// Accord/Yard solvers, Ghost recorders, Save/Chronicle stores, and all 14 campaign screens).
    /// </summary>
    public static class Dumper
    {
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        public static string OutDir => Path.Combine(Paths.BepInExRootPath, "CatMenu_dump");
        public static string KeyFile => Path.Combine(OutDir, "key_classes.txt");
        public static string KeyFile2 => Path.Combine(OutDir, "key_classes_2.txt");
        public static string KeyFile3 => Path.Combine(OutDir, "key_classes_3.txt");
        public static string KeyFile4 => Path.Combine(OutDir, "key_classes_4.txt");
        public static string KeyFile5 => Path.Combine(OutDir, "key_classes_5.txt");
        public static string KeyFile6 => Path.Combine(OutDir, "key_classes_6.txt");
        public static string KeyFile7 => Path.Combine(OutDir, "key_classes_7_ai.txt");
        public static string AllTypesFile => Path.Combine(OutDir, "all_types.txt");

        private static readonly HashSet<string> Exact1 = new HashSet<string>
        {
            "TugOfWar.Core.SessionMode", "TugOfWar.Core.SessionPolicy", "TugOfWar.Core.SoloPolicy", "TugOfWar.Core.CustomRunPolicy",
            "TugOfWar.Core.CoopHostPolicy", "TugOfWar.Core.CoopGuestPolicy", "TugOfWar.Core.CoopPresence", "TugOfWar.Core.PeQa", "TugOfWar.Core.PeQaHotkeys",
            "TugOfWar.Core.IDamageable", "TugOfWar.Core.PlayerSeat", "TugOfWar.Core.SessionFacts",
            "TugOfWar.Bootstrap.GameDirector", "TugOfWar.Bootstrap.MapScreen", "TugOfWar.Bootstrap.BazaarScreen", "TugOfWar.Bootstrap.LatticeScreen",
            "TugOfWar.Bootstrap.WorkshopScreen", "TugOfWar.Bootstrap.RelicShrineScreen", "TugOfWar.Bootstrap.CustomRunSetupScreen",
            "TugOfWar.Battle.EscalationSystem", "TugOfWar.Battle.ResourcePool", "TugOfWar.Battle.SimPlace", "TugOfWar.Battle.RacePlacement",
            "TugOfWar.Battle.DamageCause", "TugOfWar.Battle.DamageRecord", "TugOfWar.Battle.PlacementRefusalLog",
            "TugOfWar.Cards.DeckState", "TugOfWar.Cards.CardDefinition", "TugOfWar.Cards.CardCost", "TugOfWar.Cards.CardPlayContext",
            "TugOfWar.Cards.Catalog.CardCatalog", "TugOfWar.Cards.Catalog.CardUpgrades", "TugOfWar.Cards.Catalog.BlueprintRegistry",
            "TugOfWar.Cards.Catalog.BlueprintUpgrades", "TugOfWar.Cards.Catalog.CardIds", "TugOfWar.Cards.Catalog.CurseCatalog",
            "TugOfWar.Buildings.BuildingCatalogs", "TugOfWar.Buildings.BuildingDefinition", "TugOfWar.Buildings.BuildingInstance",
            "TugOfWar.Buildings.BuildingUpgrades", "TugOfWar.Buildings.BuildingRequirements", "TugOfWar.Buildings.BuildingFactory",
            "TugOfWar.Buildings.Blueprints.BlueprintRoster",
            "TugOfWar.Relics.RelicCatalog", "TugOfWar.Relics.RelicDefinition", "TugOfWar.Relics.RelicStack", "TugOfWar.Relics.Runtime.RelicRuntime",
            "TugOfWar.Map.MapNode", "TugOfWar.Map.MapGraph", "TugOfWar.Map.NodeType",
        };
        private static readonly string[] TopNs1 = { "TugOfWar.Run.", "TugOfWar.Run.Custom." };

        private static readonly HashSet<string> Exact2 = new HashSet<string>
        {
            "TugOfWar.Core.Team", "TugOfWar.Core.TeamExtensions", "TugOfWar.Core.PartyShape", "TugOfWar.Core.CoopPresence",
            "TugOfWar.Cards.CardType", "TugOfWar.Cards.Catalog.CardContentContext", "TugOfWar.Cards.Catalog.CardBuilder",
            "TugOfWar.Races.RaceDefinition", "TugOfWar.Bootstrap.RaceChoice", "TugOfWar.Bootstrap.RaceChoices",
            "TugOfWar.Bootstrap.BattleScreen", "TugOfWar.Battle.BattleController", "TugOfWar.Units.UnitInstance",
            "TugOfWar.Run.RunYard", "TugOfWar.Run.Custom.RunRules", "TugOfWar.Run.Custom.RunSetup",
        };
        private static readonly string[] TopNs2 = { "TugOfWar.Buildings.Accords.", "TugOfWar.UI.Accords.", "TugOfWar.Run.Coop." };

        private static readonly HashSet<string> Exact3 = new HashSet<string>
        {
            "TugOfWar.Cards.CardResolver", "TugOfWar.Cards.CardAim", "TugOfWar.Cards.CardAimPreview", "TugOfWar.Cards.TargetingMode",
            "TugOfWar.Cards.CardEffect", "TugOfWar.Cards.BeltSlot", "TugOfWar.Cards.PassiveEffect", "TugOfWar.Cards.CardPlayLedger",
            "TugOfWar.Cards.EffectIntent", "TugOfWar.Cards.UnitTargetPreference", "TugOfWar.Cards.CardTag",
            "TugOfWar.Battle.SeatFightInput", "TugOfWar.Battle.BattleGrid", "TugOfWar.Battle.LaneRegistry", "TugOfWar.Battle.YardDebris",
            "TugOfWar.Battle.BattlePhase", "TugOfWar.Battle.EnemyFieldState", "TugOfWar.Battle.Stronghold", "TugOfWar.Battle.BoardLayout",
            "TugOfWar.Battle.SimActor", "TugOfWar.Battle.BattleFront", "TugOfWar.Battle.RacePlacement",
            "TugOfWar.Run.RunYardPiece", "TugOfWar.Run.EtchDoors", "TugOfWar.Run.EtchDoor", "TugOfWar.Run.EtchedBuilding", "TugOfWar.Run.RunYard",
            "TugOfWar.Run.Tuning",
            "TugOfWar.UI.YardDebrisController", "TugOfWar.UI.PlacementBus", "TugOfWar.UI.YardGridLayout", "TugOfWar.UI.YardGridShape",
            "TugOfWar.UI.YardGridStyle", "TugOfWar.UI.YardPlan", "TugOfWar.UI.YardTileKind", "TugOfWar.UI.HandUI",
            "TugOfWar.UI.RubblePlacementLine", "TugOfWar.UI.PlacementGridOverlay", "TugOfWar.UI.RedeployPlacement",
            "TugOfWar.UI.EtchedYardPictures", "TugOfWar.UI.CoopYard", "TugOfWar.UI.PlacementMarks",
            "TugOfWar.Buildings.Accords.AccordRuntime", "TugOfWar.UI.Accords.PartnerAccordTeam",
            "TugOfWar.Core.AutoplayPolicy", "TugOfWar.Core.PilotPolicy", "TugOfWar.Units.UnitDefinition",
            "TugOfWar.Bootstrap.WorkshopScreen", "TugOfWar.UI.Accords.PartnerAccordView",
        };
        private static readonly string[] TopNs3 = { "TugOfWar.Ghosts.", "TugOfWar.GameInput.", "TugOfWar.Battle.Commands.", "TugOfWar.UI.FightHud.", "TugOfWar.Enemies.", "TugOfWar.UI.BuildingCard." };

        private static readonly HashSet<string> Exact4 = new HashSet<string>
        {
            "TugOfWar.Bootstrap.AnomalyScreen", "TugOfWar.UI.EventForge", "TugOfWar.UI.EventForgeRow", "TugOfWar.UI.ChoiceForge",
            "TugOfWar.UI.CardOptionTile", "TugOfWar.UI.ChoiceCardLight", "TugOfWar.UI.EventIcons", "TugOfWar.UI.EventArt",
            "TugOfWar.UI.ConditionRevealUI", "TugOfWar.UI.CoopEventPicks", "TugOfWar.Run.Coop.ForcedEventWalk",
            "TugOfWar.Relics.EventRelics", "TugOfWar.Cards.Catalog.EventCardBuilder", "TugOfWar.Bootstrap.MapScreen", "TugOfWar.UI.MapScreen",
        };
        private static readonly string[] TopNs4 = { "TugOfWar.Battle.Conditions.", "TugOfWar.Map.", "TugOfWar.Run.Events.", "TugOfWar.Events.", "TugOfWar.Anomalies." };

        private static readonly HashSet<string> Exact5 = new HashSet<string>
        {
            "TugOfWar.Bootstrap.RaceSelectScreen", "TugOfWar.UI.RaceSelectController", "TugOfWar.Bootstrap.CustomRunSetupScreen",
            "TugOfWar.Bootstrap.RunHistoryScreen", "TugOfWar.Run.ChronicleCloud", "TugOfWar.Run.TrialLadder", "TugOfWar.Run.TrialLadderInfo",
            "TugOfWar.Run.MetaProgress", "TugOfWar.Run.RunSave", "TugOfWar.UI.FightHud.LocalFightActionSink", "TugOfWar.UI.BuildPanel",
        };

        private static readonly HashSet<string> Exact6 = new HashSet<string>
        {
            "TugOfWar.Bootstrap.GameDirector", "TugOfWar.Run.RunState", "TugOfWar.Run.RunSave", "TugOfWar.Map.MapNode",
            "TugOfWar.Battle.BattleController",
        };

        // Dump Set 7: Complete AI Policies, Yard/Accord Solvers, Fight Command Sinks, Save/Chronicle/Steam Isolation, & all 14 Campaign Screens
        private static readonly HashSet<string> Exact7 = new HashSet<string>
        {
            "TugOfWar.Core.AutoplayPolicy", "TugOfWar.Core.PilotPolicy", "TugOfWar.Core.PeQa", "TugOfWar.Core.PeQaHotkeys",
            "TugOfWar.UI.YardPlan", "TugOfWar.Battle.SimPlace", "TugOfWar.Battle.RacePlacement",
            "TugOfWar.Buildings.Accords.AccordBoard", "TugOfWar.Buildings.Accords.AccordRuntime", "TugOfWar.Buildings.Accords.AccordDiscovery",
            "TugOfWar.UI.FightHud.LocalFightActionSink", "TugOfWar.UI.FightHud.FightActions", "TugOfWar.Battle.BattleController",
            "TugOfWar.Run.RunSave", "TugOfWar.Run.RunTelemetry", "TugOfWar.Run.ChronicleCloud",
            "TugOfWar.Run.MetaProgress", "TugOfWar.Run.UnlockTable", "TugOfWar.Steam.AchievementHub",
            // All 14 campaign & lifecycle screens + modal pickers
            "TugOfWar.Bootstrap.MainMenuScreen", "TugOfWar.Bootstrap.RaceSelectScreen", "TugOfWar.UI.RaceSelectController",
            "TugOfWar.Bootstrap.CustomRunSetupScreen", "TugOfWar.Bootstrap.MapScreen", "TugOfWar.Map.MapGraph",
            "TugOfWar.Bootstrap.PostFightRewardScreen", "TugOfWar.Bootstrap.BuildingRewardScreen",
            "TugOfWar.Bootstrap.BazaarScreen", "TugOfWar.Bootstrap.WorkshopScreen", "TugOfWar.Bootstrap.HearthScreen",
            "TugOfWar.Bootstrap.AnomalyScreen", "TugOfWar.Bootstrap.RelicShrineScreen", "TugOfWar.Bootstrap.LatticeScreen",
            "TugOfWar.Bootstrap.RunHistoryScreen", "TugOfWar.Bootstrap.ChronicleScreen", "TugOfWar.Bootstrap.EndOfRunScreen",
            "TugOfWar.Bootstrap.CodexBrowserScreen",
        };
        private static readonly string[] TopNs7 = { "TugOfWar.Ghosts.", "TugOfWar.Battle.Commands.", "TugOfWar.Buildings.Accords.", "TugOfWar.UI.FightHud." };
        private static readonly string[] Keywords7 =
        {
            "Autoplay", "Pilot", "YardPlan", "SimPlace", "Accord", "Ghost", "RunSave", "RunTelemetry", "Chronicle",
            "MetaProgress", "UnlockTable", "AchievementHub", "PostFight", "RewardScreen", "Bazaar", "Workshop",
            "Hearth", "Anomaly", "RelicShrine", "LatticeScreen", "EndOfRun", "Picker", "Modal", "ConfirmDialog"
        };

        public static void EnsureStartupDumps()
        {
            if (!File.Exists(KeyFile)) DumpKeyClasses();
            if (!File.Exists(KeyFile2)) DumpKeyClasses2();
            if (!File.Exists(KeyFile3)) DumpKeyClasses3();
            if (!File.Exists(KeyFile4)) DumpKeyClasses4();
            if (!File.Exists(KeyFile5)) DumpKeyClasses5();
            if (!File.Exists(KeyFile6)) DumpKeyClasses6();
            if (!File.Exists(KeyFile7)) DumpKeyClasses7();
        }

        private static bool IsJunk(string fullName) =>
            fullName.Contains("__c") || fullName.Contains("DisplayClass") || fullName.Contains("_d__") ||
            fullName.Contains("MethodInfoStore") || fullName.Contains("<");

        private static bool NoiseMember(string name) =>
            name.StartsWith("NativeFieldInfoPtr_") || name.StartsWith("NativeMethodInfoPtr_") || name.StartsWith("NativeClassPtr") ||
            name.StartsWith("MethodInfoStoreGeneric_");

        private static bool MatchSet(Type t, HashSet<string> exact, string[] topNs)
        {
            string n = t.FullName;
            if (n == null || IsJunk(n)) return false;
            string top = n.Split('+')[0];
            if (exact.Contains(top)) return true;
            foreach (string ns in topNs)
                if (top.StartsWith(ns, StringComparison.Ordinal) && top.IndexOf('.', ns.Length) < 0) return true;
            return false;
        }

        public static void DumpKeyClasses() => Write(KeyFile, t => MatchSet(t, Exact1, TopNs1));
        public static void DumpKeyClasses2() => Write(KeyFile2, t => MatchSet(t, Exact2, TopNs2));
        public static void DumpKeyClasses3() { Write(KeyFile3, t => MatchSet(t, Exact3, TopNs3)); WriteAllTypeNames(); }

        public static void DumpKeyClasses4() => Write(KeyFile4, t =>
        {
            string n = t.FullName;
            if (n == null || IsJunk(n)) return false;
            string top = n.Split('+')[0];
            if (Exact4.Contains(top) || top.IndexOf("Anomaly", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return TopNs4.Any(ns => top.StartsWith(ns, StringComparison.Ordinal));
        });

        public static void DumpKeyClasses5()
        {
            Write(KeyFile5, t =>
            {
                string n = t.FullName;
                if (n == null || IsJunk(n)) return false;
                string top = n.Split('+')[0];
                if (Exact5.Contains(top)) return true;
                return top.StartsWith("TugOfWar.", StringComparison.Ordinal) &&
                       new[] { "Chronicle", "RunHistory", "RunRecord", "Trial", "WallCost", "WallPicker", "WallSlot" }
                           .Any(w => top.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
            });

            try
            {
                var sb = new StringBuilder();
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (!(a.GetName().Name ?? "").StartsWith("TugOfWar", StringComparison.Ordinal)) continue;
                    foreach (var t in SafeTypes(a))
                    {
                        if (t?.FullName == null || IsJunk(t.FullName)) continue;
                        foreach (var m in t.GetMethods(All))
                        {
                            if (m.Name.IndexOf("Wall", StringComparison.OrdinalIgnoreCase) < 0 || m.Name.StartsWith("get_") || m.Name.StartsWith("set_")) continue;
                            sb.AppendLine($"{t.FullName} :: {m.ReturnType.Name} {m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name))})");
                        }
                    }
                }
                File.AppendAllText(KeyFile5, "\n=== WALL MEMBERS (all game types) ===\n" + sb);
            }
            catch (Exception e) { Plugin.LogWarn("Dumper.Set5Walls", e); }
        }

        public static void DumpKeyClasses6()
        {
            Write(KeyFile6, t =>
            {
                string n = t.FullName;
                if (n == null || IsJunk(n)) return false;
                string top = n.Split('+')[0];
                if (Exact6.Contains(top)) return true;
                if (!top.StartsWith("TugOfWar.", StringComparison.Ordinal)) return false;
                return new[] { "Coop", "Lockstep", "Session", "Party", "Lobby", "Net", "Steam", "Relay", "Peer", "Transport",
                               "Message", "Packet", "Wire", "Agree", "Seam", "FightCommand", "Sync", "Host", "Guest", "Seat", "Presence" }
                    .Any(w => top.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
            });

            try
            {
                var sb = new StringBuilder();
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string an = a.GetName().Name ?? "";
                    bool game = an.StartsWith("TugOfWar", StringComparison.Ordinal);
                    bool steam = an.IndexOf("Steam", StringComparison.OrdinalIgnoreCase) >= 0 || an.IndexOf("Facepunch", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!game && !steam) continue;
                    foreach (var t in SafeTypes(a))
                    {
                        if (t?.FullName == null || IsJunk(t.FullName)) continue;
                        if (steam && !game)
                        {
                            string fn = t.FullName;
                            if (fn.IndexOf("Network", StringComparison.OrdinalIgnoreCase) < 0 && fn.IndexOf("Matchmaking", StringComparison.OrdinalIgnoreCase) < 0 &&
                                fn.IndexOf("Lobby", StringComparison.OrdinalIgnoreCase) < 0 && fn.IndexOf("P2P", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            try { DumpOne(sb, t); } catch { }
                            continue;
                        }
                        foreach (var m in t.GetMethods(All))
                        {
                            string mn = m.Name;
                            if (mn.StartsWith("get_") || mn.StartsWith("set_")) continue;
                            if (!new[] { "Send", "Receive", "Broadcast", "Rpc", "Message", "Packet", "Relay", "Agree", "Propose", "Vote", "Sync", "Seed", "Rng", "Random" }
                                    .Any(w => mn.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                            sb.AppendLine($"{t.FullName} :: {m.ReturnType.Name} {mn}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name))})");
                        }
                    }
                }
                File.AppendAllText(KeyFile6, "\n=== STEAM NETWORKING TYPES + GAME SEND/RECEIVE/RANDOM MEMBERS ===\n" + sb);
            }
            catch (Exception e) { Plugin.LogWarn("Dumper.Set6Extras", e); }
        }

        /// <summary>
        /// Dump Set 7 (key_classes_7_ai.txt): AI policies, Accord/Yard placement, Ghosts, Fight command sinks,
        /// Save/Telemetry/Meta/Steam isolation targets, and all 14 campaign screens + modal pickers.
        /// </summary>
        public static void DumpKeyClasses7()
        {
            Write(KeyFile7, t =>
            {
                string n = t.FullName;
                if (n == null || IsJunk(n)) return false;
                string top = n.Split('+')[0];
                if (Exact7.Contains(top)) return true;
                if (TopNs7.Any(ns => top.StartsWith(ns, StringComparison.Ordinal))) return true;
                if (top.StartsWith("TugOfWar.", StringComparison.Ordinal) &&
                    Keywords7.Any(k => top.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0))
                    return true;
                return false;
            });
        }

        public static void WriteAllTypeNames()
        {
            try
            {
                Directory.CreateDirectory(OutDir);
                var names = new List<string>();
                foreach (var asm in Il2Reflect.GameAssembliesPublic())
                    names.AddRange(SafeTypes(asm).Where(t => t?.FullName != null && !IsJunk(t.FullName)).Select(t => t.FullName));
                names.Sort(StringComparer.Ordinal);
                File.WriteAllLines(AllTypesFile, names);
                Plugin.LogInfo($"[Dumper] wrote {names.Count} class names to {AllTypesFile}");
            }
            catch (Exception ex) { Plugin.LogWarn("Dumper.WriteAllTypeNames", ex); }
        }

        private static Type[] SafeTypes(Assembly asm)
        {
            try { return asm.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { return ex.Types.Where(x => x != null).ToArray(); }
            catch { return Array.Empty<Type>(); }
        }

        private static void Write(string file, Func<Type, bool> want)
        {
            try
            {
                Directory.CreateDirectory(OutDir);
                var sb = new StringBuilder();
                int count = 0;
                foreach (var asm in Il2Reflect.GameAssembliesPublic())
                {
                    foreach (var t in SafeTypes(asm).Where(t => t != null && want(t)).OrderBy(x => x.FullName))
                    {
                        try { DumpOne(sb, t); count++; }
                        catch (Exception ex) { sb.AppendLine($"=== {t.FullName} === (failed: {ex.GetType().Name})"); }
                    }
                }
                File.WriteAllText(file, sb.ToString());
                Plugin.LogInfo($"[Dumper] wrote {count} classes to {file}");
            }
            catch (Exception ex) { Plugin.LogWarn("Dumper.Write " + Path.GetFileName(file), ex); }
        }

        private static string Pretty(Type t)
        {
            if (t == null) return "?";
            if (!t.IsGenericType) return t.Name;
            return t.Name.Split('`')[0] + "<" + string.Join(", ", t.GetGenericArguments().Select(Pretty)) + ">";
        }

        private static void DumpOne(StringBuilder sb, Type t)
        {
            sb.AppendLine($"=== {t.FullName} : {Pretty(t.BaseType)} ===");
            if (t.IsEnum)
            {
                sb.AppendLine("  enum: " + string.Join(", ", Enum.GetNames(t).Select(n => n + "=" + Convert.ToInt64(Enum.Parse(t, n)))));
                sb.AppendLine();
                return;
            }
            foreach (var f in t.GetFields(All).Where(f => !NoiseMember(f.Name)))
                sb.AppendLine($"  field   {(f.IsStatic ? "static " : "")}{Pretty(f.FieldType)} {f.Name}");
            foreach (var p in t.GetProperties(All))
                sb.AppendLine($"  prop    {(p.GetMethod?.IsStatic == true ? "static " : "")}{Pretty(p.PropertyType)} {p.Name} {{{(p.CanRead ? " get;" : "")}{(p.CanWrite ? " set;" : "")} }}");
            foreach (var m in t.GetMethods(All))
            {
                if (m.IsSpecialName) continue;
                if (m.Name is "Finalize" or "MemberwiseClone" or "Equals" or "GetHashCode" or "ToString" or "GetType") continue;
                sb.AppendLine($"  method  {(m.IsStatic ? "static " : "")}{Pretty(m.ReturnType)} {m.Name}({string.Join(", ", m.GetParameters().Select(p => Pretty(p.ParameterType) + " " + p.Name))})");
            }
            sb.AppendLine();
        }
    }
}
