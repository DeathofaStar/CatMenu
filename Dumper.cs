using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;

namespace ProcessionDevMenu
{
    /// <summary>
    /// Writes the fields / properties / methods of the game's classes to text files, so no external
    /// dump tool is needed. Output goes to BepInEx/CatMenu_dump/
    /// </summary>
    public static class Dumper
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        // Classes found in your class lists that look relevant to the features. Nested types (Foo+Bar) come along automatically.
        static readonly HashSet<string> Exact = new HashSet<string>
        {
            // run / session / mode
            "TugOfWar.Core.SessionMode", "TugOfWar.Core.SessionPolicy", "TugOfWar.Core.SoloPolicy", "TugOfWar.Core.CustomRunPolicy",
            "TugOfWar.Core.CoopHostPolicy", "TugOfWar.Core.CoopGuestPolicy", "TugOfWar.Core.CoopPresence", "TugOfWar.Core.PeQa", "TugOfWar.Core.PeQaHotkeys",
            "TugOfWar.Core.IDamageable", "TugOfWar.Core.PlayerSeat", "TugOfWar.Core.SessionFacts",
            "TugOfWar.Bootstrap.GameDirector", "TugOfWar.Bootstrap.MapScreen", "TugOfWar.Bootstrap.BazaarScreen", "TugOfWar.Bootstrap.LatticeScreen",
            "TugOfWar.Bootstrap.WorkshopScreen", "TugOfWar.Bootstrap.RelicShrineScreen", "TugOfWar.Bootstrap.CustomRunSetupScreen",
            // battle
            "TugOfWar.Battle.EscalationSystem", "TugOfWar.Battle.ResourcePool", "TugOfWar.Battle.SimPlace", "TugOfWar.Battle.RacePlacement",
            "TugOfWar.Battle.DamageCause", "TugOfWar.Battle.DamageRecord", "TugOfWar.Battle.PlacementRefusalLog",
            // cards / catalog
            "TugOfWar.Cards.DeckState", "TugOfWar.Cards.CardDefinition", "TugOfWar.Cards.CardCost", "TugOfWar.Cards.CardPlayContext",
            "TugOfWar.Cards.Catalog.CardCatalog", "TugOfWar.Cards.Catalog.CardUpgrades", "TugOfWar.Cards.Catalog.BlueprintRegistry",
            "TugOfWar.Cards.Catalog.BlueprintUpgrades", "TugOfWar.Cards.Catalog.CardIds", "TugOfWar.Cards.Catalog.CurseCatalog",
            // buildings / blueprints
            "TugOfWar.Buildings.BuildingCatalogs", "TugOfWar.Buildings.BuildingDefinition", "TugOfWar.Buildings.BuildingInstance",
            "TugOfWar.Buildings.BuildingUpgrades", "TugOfWar.Buildings.BuildingRequirements", "TugOfWar.Buildings.BuildingFactory",
            "TugOfWar.Buildings.Blueprints.BlueprintRoster",
            // relics
            "TugOfWar.Relics.RelicCatalog", "TugOfWar.Relics.RelicDefinition", "TugOfWar.Relics.RelicStack", "TugOfWar.Relics.Runtime.RelicRuntime",
            // map
            "TugOfWar.Map.MapNode", "TugOfWar.Map.MapGraph", "TugOfWar.Map.NodeType",
        };

        // Whole namespaces where we take every top-level class (not sub-namespaces).
        static readonly string[] TopLevelNamespaces = { "TugOfWar.Run.", "TugOfWar.Run.Custom." };

        static string OutDir => Path.Combine(Paths.BepInExRootPath, "CatMenu_dump");

        public static string KeyFile => Path.Combine(OutDir, "key_classes.txt");
        public static string KeyFile2 => Path.Combine(OutDir, "key_classes_2.txt");

        // Second batch: what's needed for co-op synergies (accords), teams, card building and the fight controller.
        static readonly HashSet<string> Exact2 = new HashSet<string>
        {
            "TugOfWar.Core.Team", "TugOfWar.Core.TeamExtensions", "TugOfWar.Core.PartyShape", "TugOfWar.Core.CoopPresence",
            "TugOfWar.Cards.CardType", "TugOfWar.Cards.Catalog.CardContentContext", "TugOfWar.Cards.Catalog.CardBuilder",
            "TugOfWar.Races.RaceDefinition", "TugOfWar.Bootstrap.RaceChoice", "TugOfWar.Bootstrap.RaceChoices",
            "TugOfWar.Bootstrap.BattleScreen", "TugOfWar.Battle.BattleController", "TugOfWar.Units.UnitInstance",
            "TugOfWar.Run.RunYard", "TugOfWar.Run.Custom.RunRules", "TugOfWar.Run.Custom.RunSetup",
        };
        static readonly string[] TopLevelNamespaces2 = { "TugOfWar.Buildings.Accords.", "TugOfWar.UI.Accords.", "TugOfWar.Run.Coop." };

        static bool IsJunk(string fullName) =>
            fullName.Contains("__c") || fullName.Contains("DisplayClass") || fullName.Contains("_d__") ||
            fullName.Contains("MethodInfoStore") || fullName.Contains("<");

        static bool IsKey(Type t)
        {
            var n = t.FullName;
            if (n == null || IsJunk(n)) return false;
            var top = n.Split('+')[0];
            if (Exact.Contains(top)) return true;
            foreach (var ns in TopLevelNamespaces)
                if (top.StartsWith(ns) && top.IndexOf('.', ns.Length) < 0) return true;
            return false;
        }

        public static void DumpKeyClasses() => Write(KeyFile, IsKey);

        static bool IsKey2(Type t)
        {
            var n = t.FullName;
            if (n == null || IsJunk(n)) return false;
            var top = n.Split('+')[0];
            if (Exact2.Contains(top)) return true;
            foreach (var ns in TopLevelNamespaces2)
                if (top.StartsWith(ns) && top.IndexOf('.', ns.Length) < 0) return true;
            return false;
        }

        public static void DumpKeyClasses2() => Write(KeyFile2, IsKey2);

        // Third batch: playing cards, placing buildings, rubble, the yard grid, etches and enemy spawns.
        public static string KeyFile3 => Path.Combine(OutDir, "key_classes_3.txt");
        static readonly HashSet<string> Exact3 = new HashSet<string>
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
        static readonly string[] TopLevelNamespaces3 = { "TugOfWar.Ghosts.", "TugOfWar.GameInput.", "TugOfWar.Battle.Commands.", "TugOfWar.UI.FightHud.", "TugOfWar.Enemies.", "TugOfWar.UI.BuildingCard." };

        static bool IsKey3(Type t)
        {
            var n = t.FullName;
            if (n == null || IsJunk(n)) return false;
            var top = n.Split('+')[0];
            if (Exact3.Contains(top)) return true;
            foreach (var ns in TopLevelNamespaces3)
                if (top.StartsWith(ns) && top.IndexOf('.', ns.Length) < 0) return true;
            return false;
        }

        public static void DumpKeyClasses3() { Write(KeyFile3, IsKey3); WriteAllTypeNames(); }

        // ---- set 4: events (anomalies), battlefield conditions, map
        public static string KeyFile4 => Path.Combine(OutDir, "key_classes_4.txt");
        static readonly HashSet<string> Exact4 = new HashSet<string>
        {
            "TugOfWar.Bootstrap.AnomalyScreen", "TugOfWar.UI.EventForge", "TugOfWar.UI.EventForgeRow", "TugOfWar.UI.ChoiceForge",
            "TugOfWar.UI.CardOptionTile", "TugOfWar.UI.ChoiceCardLight", "TugOfWar.UI.EventIcons", "TugOfWar.UI.EventArt",
            "TugOfWar.UI.ConditionRevealUI", "TugOfWar.UI.CoopEventPicks", "TugOfWar.Run.Coop.ForcedEventWalk",
            "TugOfWar.Relics.EventRelics", "TugOfWar.Cards.Catalog.EventCardBuilder", "TugOfWar.Bootstrap.MapScreen", "TugOfWar.UI.MapScreen",
        };
        static readonly string[] TopLevelNamespaces4 = { "TugOfWar.Battle.Conditions.", "TugOfWar.Map.", "TugOfWar.Run.Events.", "TugOfWar.Events.", "TugOfWar.Anomalies." };

        static bool IsKey4(Type t)
        {
            var n = t.FullName;
            if (n == null || IsJunk(n)) return false;
            var top = n.Split('+')[0];
            if (Exact4.Contains(top)) return true;
            if (top.IndexOf("Anomaly", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            foreach (var ns in TopLevelNamespaces4)
                if (top.StartsWith(ns)) return true;
            return false;
        }

        public static void DumpKeyClasses4() { Write(KeyFile4, IsKey4); }

        // ---- set 5: trial select, custom run setup, chronicle / run history, trial ladder; plus every member
        //      anywhere in TugOfWar.* whose name mentions walls (for wall costs)
        public static string KeyFile5 => Path.Combine(OutDir, "key_classes_5.txt");
        static readonly HashSet<string> Exact5 = new HashSet<string>
        {
            "TugOfWar.Bootstrap.RaceSelectScreen", "TugOfWar.UI.RaceSelectController", "TugOfWar.Bootstrap.CustomRunSetupScreen",
            "TugOfWar.Bootstrap.RunHistoryScreen", "TugOfWar.Run.ChronicleCloud", "TugOfWar.Run.TrialLadder", "TugOfWar.Run.TrialLadderInfo",
            "TugOfWar.Run.MetaProgress", "TugOfWar.Run.RunSave", "TugOfWar.UI.FightHud.LocalFightActionSink", "TugOfWar.UI.BuildPanel",
        };

        static bool IsKey5(Type t)
        {
            var n = t.FullName;
            if (n == null || IsJunk(n)) return false;
            var top = n.Split('+')[0];
            if (Exact5.Contains(top)) return true;
            foreach (var w in new[] { "Chronicle", "RunHistory", "RunRecord", "Trial", "WallCost", "WallPicker", "WallSlot" })
                if (top.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0 && top.StartsWith("TugOfWar.")) return true;
            return false;
        }

        public static void DumpKeyClasses5()
        {
            Write(KeyFile5, IsKey5);
            // every wall-related member anywhere in the game code
            try
            {
                var sb = new System.Text.StringBuilder();
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (!a.GetName().Name.StartsWith("TugOfWar")) continue;
                    Type[] types;
                    try { types = a.GetTypes(); } catch (System.Reflection.ReflectionTypeLoadException e) { types = e.Types.Where(x => x != null).ToArray(); }
                    foreach (var t in types)
                    {
                        if (t?.FullName == null || IsJunk(t.FullName)) continue;
                        foreach (var m in t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
                        {
                            if (m.Name.IndexOf("Wall", StringComparison.OrdinalIgnoreCase) < 0 || m.Name.StartsWith("get_") || m.Name.StartsWith("set_")) continue;
                            sb.AppendLine($"{t.FullName} :: {m.ReturnType.Name} {m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name))})");
                        }
                    }
                }
                File.AppendAllText(KeyFile5, "\n=== WALL MEMBERS (all game types) ===\n" + sb);
            }
            catch (Exception e) { Plugin.Logger.LogWarning("[Dump] wall members: " + e.Message); }
        }

        // ---- set 6: co-op / networking (for making modded trials and modes work in co-op)

        public static string KeyFile6 => Path.Combine(OutDir, "key_classes_6.txt");

        static readonly HashSet<string> Exact6 = new HashSet<string>
        {
            "TugOfWar.Bootstrap.GameDirector", "TugOfWar.Run.RunState", "TugOfWar.Run.RunSave", "TugOfWar.Map.MapNode",
            "TugOfWar.Battle.BattleController",
        };

        static bool IsKey6(Type t)
        {
            var n = t.FullName;
            if (n == null || IsJunk(n)) return false;
            var top = n.Split('+')[0];
            if (Exact6.Contains(top)) return true;
            if (!top.StartsWith("TugOfWar.")) return false;
            foreach (var w in new[] { "Coop", "Lockstep", "Session", "Party", "Lobby", "Net", "Steam", "Relay", "Peer", "Transport",
                                      "Message", "Packet", "Wire", "Agree", "Seam", "FightCommand", "Sync", "Host", "Guest", "Seat", "Presence" })
                if (top.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        public static void DumpKeyClasses6()
        {
            Write(KeyFile6, IsKey6);
            try
            {
                var sb = new StringBuilder();
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string an = a.GetName().Name;
                    bool game = an.StartsWith("TugOfWar"), steam = an.IndexOf("Steam", StringComparison.OrdinalIgnoreCase) >= 0 || an.IndexOf("Facepunch", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!game && !steam) continue;
                    Type[] types;
                    try { types = a.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(x => x != null).ToArray(); }
                    foreach (var t in types)
                    {
                        if (t?.FullName == null || IsJunk(t.FullName)) continue;
                        // Steam: only the networking / lobby / P2P parts
                        if (steam && !game)
                        {
                            var fn = t.FullName;
                            if (fn.IndexOf("Network", StringComparison.OrdinalIgnoreCase) < 0 && fn.IndexOf("Matchmaking", StringComparison.OrdinalIgnoreCase) < 0 &&
                                fn.IndexOf("Lobby", StringComparison.OrdinalIgnoreCase) < 0 && fn.IndexOf("P2P", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            try { DumpOne(sb, t); } catch { }
                            continue;
                        }
                        // game: every send / receive style method anywhere
                        foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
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
            catch (Exception e) { Plugin.Logger.LogWarning("[Dump] set 6 extras: " + e.Message); }
        }

        public static string AllTypesFile => Path.Combine(OutDir, "all_types.txt");

        /// <summary>Just the names of every game class (small), so nothing gets missed when picking what to dump next.</summary>
        public static void WriteAllTypeNames()
        {
            try
            {
                Directory.CreateDirectory(OutDir);
                var names = new List<string>();
                foreach (var asm in Il2Reflect.GameAssembliesPublic())
                {
                    Type[] types;
                    try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(x => x != null).ToArray(); }
                    names.AddRange(types.Where(t => t.FullName != null && !IsJunk(t.FullName)).Select(t => t.FullName));
                }
                names.Sort(StringComparer.Ordinal);
                File.WriteAllLines(AllTypesFile, names);
                Plugin.Logger.LogInfo($"[Dumper] wrote {names.Count} class names to {AllTypesFile}");
            }
            catch (Exception ex) { Plugin.Logger.LogError("[Dumper] " + ex); }
        }

        // Interop bookkeeping members that only make the dump bigger.
        static bool NoiseMember(string name) =>
            name.StartsWith("NativeFieldInfoPtr_") || name.StartsWith("NativeMethodInfoPtr_") || name.StartsWith("NativeClassPtr") ||
            name.StartsWith("MethodInfoStoreGeneric_");

        /// <summary>Dumps every non-junk type whose full name starts with the text (e.g. "TugOfWar.Relics.").</summary>
        public static string DumpPrefix(string prefix)
        {
            string safe = new string(prefix.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
            string file = Path.Combine(OutDir, "dump_" + safe + ".txt");
            Write(file, t => t.FullName != null && !IsJunk(t.FullName) && t.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            return file;
        }

        static void Write(string file, Func<Type, bool> want)
        {
            try
            {
                Directory.CreateDirectory(OutDir);
                var sb = new StringBuilder();
                int count = 0;
                foreach (var asm in Il2Reflect.GameAssembliesPublic())
                {
                    Type[] types;
                    try { types = asm.GetTypes(); }
                    catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(x => x != null).ToArray(); }
                    foreach (var t in types.Where(want).OrderBy(x => x.FullName))
                    {
                        try { DumpOne(sb, t); count++; }
                        catch (Exception ex) { sb.AppendLine($"=== {t.FullName} === (failed: {ex.GetType().Name})"); }
                    }
                }
                File.WriteAllText(file, sb.ToString());
                Plugin.Logger.LogInfo($"[Dumper] wrote {count} classes to {file}");
            }
            catch (Exception ex) { Plugin.Logger.LogError("[Dumper] " + ex); }
        }

        static string Pretty(Type t)
        {
            if (t == null) return "?";
            if (!t.IsGenericType) return t.Name;
            return t.Name.Split('`')[0] + "<" + string.Join(", ", t.GetGenericArguments().Select(Pretty)) + ">";
        }

        static void DumpOne(StringBuilder sb, Type t)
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
                if (m.IsSpecialName) continue; // getters/setters shown as props
                if (m.Name is "Finalize" or "MemberwiseClone" or "Equals" or "GetHashCode" or "ToString" or "GetType") continue;
                sb.AppendLine($"  method  {(m.IsStatic ? "static " : "")}{Pretty(m.ReturnType)} {m.Name}({string.Join(", ", m.GetParameters().Select(p => Pretty(p.ParameterType) + " " + p.Name))})");
            }
            sb.AppendLine();
        }
    }
}
