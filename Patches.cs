using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TugOfWar.Battle;
using TugOfWar.Buildings;
using TugOfWar.Buildings.Accords;
using TugOfWar.Cards;
using TugOfWar.Run;

namespace ProcessionDevMenu
{
    public class PatchStatus
    {
        public string Name, Group, Note = "";
        public int Ok, Failed;
    }

    /// <summary>
    /// Hooks into the game's own functions. Every hook checks a cheat switch first, so with the switch off
    /// the game behaves exactly as normal. Results are shown in the menu's Tools tab.
    /// </summary>
    public static class Patches
    {
        public static readonly List<PatchStatus> Status = new List<PatchStatus>();
        static Harmony H;
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        public static void Apply(Harmony h)
        {
            H = h;

            // ---- God Mode: damage
            P("God Mode", "Buildings take no damage", typeof(BuildingInstance), "ApplyDamage", pre: nameof(BuildingDamage));
            P("God Mode", "Units take no damage", typeof(TugOfWar.Units.UnitInstance), "ApplyDamage", pre: nameof(UnitDamage));
            P("God Mode", "Your keep takes no damage", typeof(Stronghold), "ApplyDamage", pre: nameof(KeepDamage));

            // ---- Free Play: cards cost nothing (supply spent also gets refunded by Game.Tick)
            P("Free Play", "Card cost shows 0", typeof(CardCost), "SpellCostOf", post: nameof(SpellZero));
            P("Free Play", "Card cost shows 0", typeof(CardCost), "ListedSpellCostOf", post: nameof(SpellZero));
            P("Free Play", "Card cost shows 0", typeof(CardCost), "DiscountedSpellCostOf", post: nameof(SpellZero));
            P("Free Play", "Cards always affordable", typeof(CardCost), "IsSpellAffordable", post: nameof(SpellTrue));
            P("Free Play", "Cards cost nothing to play", typeof(CardCost), "TryPaySpellCost", pre: nameof(SpellPay), filter: m => m.GetParameters().Length < 3);
            P("Free Play", "Cards cost nothing to play", typeof(CardCost), "TryPaySpellCost", pre: nameof(SpellPayPool), filter: m => m.GetParameters().Length == 3);

            // ---- Free Build: buildings are placed from your building list by the fight controller
            P("Free Build", "Building prices show 0", typeof(BattleController), "EffectiveBuildingCost", post: nameof(BuildZero));
            P("Free Build", "Building prices show 0", typeof(BattleController), "EffectiveBuildingCostOnceLanded", post: nameof(BuildZero));
            P("Free Build", "Building prices show 0", typeof(BattleController), "BuildingCostWith", post: nameof(BuildZero));
            P("Free Build", "Building prices show 0", typeof(BattleController), "WorldseedPriceAtTile", post: nameof(BuildZero));
            P("Free Build", "Building prices show 0", typeof(BattleController), "CheapestWorldseedPrice", post: nameof(BuildZero));
            P("Free Build", "Placing refunds its supply", typeof(BattleController), "TryPlaceFromCodex", pre: nameof(PlacePre), post: nameof(PlacePost));
            P("Free Build", "Building cards cost nothing", typeof(CardCost), "BuildResourceCostOf", post: nameof(BuildZero));
            P("Free Build", "Building cards always affordable", typeof(CardCost), "IsBuildAffordable", post: nameof(BuildTrue));

            // ---- Belt speed
            P("Belt", "Belt speed", typeof(DeckState), "Tick", pre: nameof(BeltTick));

            // ---- Keep other races' cards when the save loads
            P("Other races", "Keep other races' cards on load", typeof(RunSave), "IsForeignRaceCard", post: nameof(NotForeign));

            // ---- Co-Op synergies (partner accords) in single player
            P("Co-Op", "Partner accords open", typeof(AccordBoard), "get_PartnerAccordsOpen", post: nameof(CoopTrue));
            P("Co-Op", "Partner accords fit your seat", typeof(AccordBoard), "MixedSeatFits", post: nameof(CoopTrue));
            P("Co-Op", "Partner accords fit your seat", typeof(AccordBoard), "PartnerSeatsFit", post: nameof(CoopTrue));
            P("Co-Op", "Partner accords fit your seat", typeof(AccordBoard), "SeatsJoin", post: nameof(CoopTrue));
            P("Co-Op", "Your seat counts as mixed", typeof(AccordSeats), "Mixed", post: nameof(CoopTrue));
            P("Co-Op", "Your seat counts as mixed", typeof(AccordSeats), "get_AnyMixed", post: nameof(CoopTrue));

            P("Co-Op", "Partner accord view in menus", typeof(TugOfWar.UI.Accords.PartnerAccordTeam), "get_HasPartner", post: nameof(CoopUiTrue));
            P("Co-Op", "Partner accord view in menus", typeof(TugOfWar.UI.Accords.PartnerAccordView), "get_Available", post: nameof(CoopUiTrue));
            P("Co-Op", "Partner accord view in menus", typeof(TugOfWar.UI.Accords.PartnerAccordView), "get_CatalogAvailable", post: nameof(CoopUiTrue));
            P("Co-Op", "Other races count as your partner", typeof(TugOfWar.UI.Accords.PartnerAccordTeam), "IsPartnerRace", post: nameof(CoopPartnerRace));
            P("Co-Op", "Your buildings count as your partner's", typeof(TugOfWar.UI.Accords.PartnerAccordTeam), "PartnerOwns", post: nameof(CoopOwns));
            P("Co-Op", "Your buildings count as your partner's", typeof(TugOfWar.UI.Accords.PartnerAccordTeam), "PartnerStands", post: nameof(CoopOwns));
            P("Co-Op", "Your seat stands in for the partner seat", typeof(AccordSeats), "SeatOfRace", post: nameof(CoopSeat));
            P("Co-Op", "Your seat stands in for the partner seat", typeof(AccordSeats), "SeatFightingAs", post: nameof(CoopSeat));

            // ---- Events: force what random event rewards roll
            var anomaly = typeof(TugOfWar.Bootstrap.AnomalyScreen);
            P("Events", "Force the random relic", anomaly, "RollUnownedRelic", post: nameof(ForceRelic));
            P("Events", "Force the random cards", anomaly, "RollCards", post: nameof(ForceCards));
            P("Events", "Force the random cards", anomaly, "RollCardsOfRarity", post: nameof(ForceCards));
            P("Events", "Force the random deck card", anomaly, "RandomDeckCard", post: nameof(ForceDeckCard));
            P("Events", "Force the random deck card", anomaly, "RandomTradableCard", post: nameof(ForceDeckCard));
            P("Events", "Gambles always succeed", anomaly, "PressureTestSealsFail", post: nameof(SealsHold));
            P("Events", "Gamble results (shown in Events tab)", anomaly, "EmitGamble", pre: nameof(NoteGamble));

            // ---- Event preview safety: while a choice is tried on a copy of your run, nothing real may happen
            P("Event preview", "No saving during a preview", typeof(RunSave), "Save", pre: nameof(PreviewBlock));
            P("Event preview", "No saving during a preview", typeof(RunSave), "ShareLive", pre: nameof(PreviewBlock));
            P("Event preview", "No fights / screens during a preview", anomaly, "OweFight", pre: nameof(PreviewBlock));
            foreach (var m in new[] { "StartBattle", "OpenBattleScreen", "EnterNode", "EnterNodeScreenOnly", "ShowMap", "ShowPendingReward", "ShowEtchService", "ShowBossBoard", "ShowLattice" })
                P("Event preview", "No fights / screens during a preview", typeof(TugOfWar.Bootstrap.GameDirector), m, pre: nameof(PreviewBlock));
            foreach (var m in new[] { "EmitCardOffer", "EmitCardPick", "EmitCardGrant" })
                P("Event preview", "No stats recorded during a preview", anomaly, m, pre: nameof(PreviewBlock));
            P("Event preview", "Card pickers answered automatically in a preview", anomaly, "ShowPicker", pre: nameof(PreviewPicker));

            // ---- Modes: conditions on every fight, several conditions at once, random cost
            P("Modes", "Conditions on every fight", typeof(TugOfWar.Bootstrap.GameDirector), "StartBattle", pre: nameof(FightConditionsPre));
            P("Modes", "Several conditions at once", typeof(BattleController), "ApplyBattlefieldCondition", post: nameof(ApplyConditionPost));
            P("Modes", "Random cost: cards", typeof(CardCost), "TryPaySpellCost", pre: nameof(PayPre), post: nameof(CardPaidPost));
            P("Modes", "Random cost: buildings", typeof(BattleController), "TryPlaceFromCodex", pre: nameof(PayPre), post: nameof(BuildingPaidPost));
            // (Never hook PlaceWall: it crashes. Wall prices go through WallButtonUI below.)

            // ---- Random cost: the multiplied price is what the game shows and charges
            foreach (var m in new[] { "SpellCostOf", "ListedSpellCostOf", "DiscountedSpellCostOf" })
                P("Modes", "Random cost: card prices", typeof(CardCost), m, pre: nameof(CostIn), post: nameof(CostOutInt));
            P("Modes", "Random cost: building prices", typeof(CardCost), "BuildResourceCostOf", pre: nameof(CostIn), post: nameof(CostOutFloat));
            foreach (var m in new[] { "EffectiveBuildingCost", "EffectiveBuildingCostOnceLanded", "BuildingCostWith" })
                P("Modes", "Random cost: building prices", typeof(BattleController), m, pre: nameof(CostIn), post: nameof(CostOutFloat));

            // ---- Conditions: lattice ticks for every condition, one name for all of them before / after the fight
            P("Modes", "Lattice ticks for every condition", typeof(TugOfWar.Bootstrap.GameDirector), "ComputeBonusTicks", post: nameof(BonusTicksPost), filter: m => m.IsStatic);
            P("Modes", "All conditions listed in tooltips", typeof(TugOfWar.Battle.Conditions.BattlefieldConditions), "DisplayName", post: nameof(CondNamePost));
            P("Modes", "All conditions listed in tooltips", typeof(TugOfWar.Battle.Conditions.BattlefieldConditions), "Description", post: nameof(CondDescPost));
            P("Modes", "All conditions listed in tooltips", typeof(TugOfWar.Battle.Conditions.BattlefieldConditions.Condition), "get_DisplayName", post: nameof(CondObjNamePost));
            P("Modes", "All conditions listed in tooltips", typeof(TugOfWar.Battle.Conditions.BattlefieldConditions.Condition), "get_Description", post: nameof(CondObjDescPost));

            // ---- Time Rush
            P("Settings", "Clear run settings when a run ends", typeof(TugOfWar.Bootstrap.GameDirector), "EndRun", pre: nameof(RunEndPre));
            foreach (var m in new[] { "StartNewRun", "StartCustomRun" })
                P("Time Rush", "Timer restarts with every new run", typeof(TugOfWar.Bootstrap.GameDirector), m, pre: nameof(NewRunPre));
            P("Time Rush", "Bonus time for wins", typeof(TugOfWar.Bootstrap.GameDirector), "CommitBattleVictory", pre: nameof(VictoryPre));

            // ---- Show everything in the Codex (only while the Codex screen is open; nothing is saved or unlocked)
            P("Codex", "Show all in Codex", typeof(TugOfWar.Bootstrap.GameDirector), "ShowCodexBrowser", pre: nameof(CodexOpening));
            foreach (var t in new[] { typeof(MetaProgress), typeof(UnlockTable) })
                foreach (var m in new[] { "HasSeenBuilding", "HasSeenCard", "HasSeenEnemyBuilding", "HasSeenRelic", "HasSeenUnit", "HasDiscoveredAccord",
                                          "HasDiscoveredFusion", "HasDiscoveredImbue", "HasRaceLevelSeen", "IsBuildingUnlocked", "IsCardUnlocked",
                                          "IsRelicUnlocked", "IsPassiveUnlocked", "IsWallUnlocked", "IsRaceUnlocked" })
                    if (t.GetMethods(All).Any(x => x.Name == m)) P("Codex", "Show all in Codex", t, m, post: nameof(RevealTrue));
            // (IsLockedNow is not hooked: its by-ref "entry" parameter broke the hook and crashed the Codex screen.)
            P("Codex", "Show all in Codex", typeof(AccordDiscovery), "IsRevealed", post: nameof(RevealTrue));
            // Nothing may be recorded or unlocked while the Codex is showing everything.
            foreach (var t in new[] { typeof(MetaProgress), typeof(UnlockTable) })
                foreach (var m in new[] { "MarkAccordDiscovered", "MarkFusionDiscovered", "MarkImbueDiscovered", "MarkRaceUnlocked", "MarkMember", "TryUnlockRaceFromLifetimeProgress", "BookCredit" })
                    if (t.GetMethods(All).Any(x => x.Name == m)) P("Codex", "No unlocks / achievements while revealing", t, m, pre: nameof(RevealBlock));
            foreach (var tn in new[] { "TugOfWar.Steam.AchievementHub", "Steamworks.SteamUserStats" })
            {
                var t = Il2Reflect.FindType(tn) ?? AppDomain.CurrentDomain.GetAssemblies().Select(a => { try { return a.GetType(tn); } catch { return null; } }).FirstOrDefault(x => x != null);
                if (t == null) continue;
                foreach (var name in t.GetMethods(All).Where(x => x.IsStatic || true).Select(x => x.Name).Distinct()
                         .Where(n => n.StartsWith("Unlock") || n.StartsWith("Grant") || n.StartsWith("Award") || n.StartsWith("SetAchievement") || n.StartsWith("IndicateAchievement")
                                  || n.StartsWith("Report") || n.StartsWith("StoreStats") || n.StartsWith("SetStat") || n.StartsWith("Increment") || n.StartsWith("Trigger")).ToList())
                    P("Codex", "No unlocks / achievements while revealing", t, name, pre: nameof(RevealBlock));
            }

            // ---- Walls: the WALL button's price follows random cost too
            foreach (var m in new[] { "CheapestWallPrice", "CheapestWallCost" })
                P("Modes", "Random cost: wall price", typeof(TugOfWar.UI.WallButtonUI), m, pre: nameof(CostIn), post: nameof(CostOutInt));

            // ---- Modded trials 11-13 in the game's own trial picker (the game itself still starts a Trial 10 run)
            var rsc = typeof(TugOfWar.UI.RaceSelectController);
            P("Trials", "Trials 11-13 in the trial picker", rsc, "RefreshTrialUI", post: nameof(TrialRefreshPost));
            P("Trials", "Trials 11-13 in the trial picker", rsc, "SetTrial", pre: nameof(TrialSetPre), post: nameof(TrialSetPost));
            P("Trials", "Remember the trial picked per race", rsc, "Select", pre: nameof(RaceSelectPre), post: nameof(RaceSelectPost));
            P("Trials", "Trial names and descriptions", typeof(TrialLadderInfo), "Name", post: nameof(TrialNamePost));
            P("Trials", "Trial names and descriptions", typeof(TrialLadderInfo), "Effect", post: nameof(TrialEffectPost));
            P("Trials", "Trial names and descriptions", typeof(TrialLadderInfo), "StackedRungs", post: nameof(TrialStackPost));
            // The game is only ever handed Trial 10; the modded pick is remembered here and the run is tagged after it starts.
            P("Trials", "Modded trial runs start as Trial 10", typeof(TugOfWar.Bootstrap.GameDirector), "StartNewRun", pre: nameof(TrialStartPre),
              filter: x => x.GetParameters().Select(q => q.ParameterType).SequenceEqual(new[] { typeof(TugOfWar.Bootstrap.RaceChoice), typeof(int), typeof(bool), typeof(string), typeof(string) }));

            // ---- Time Rush: Save & Quit then Continue (same session) puts the timer back to the fight's start
            foreach (var m in new[] { "ShowMainMenu", "ContinueRun" })
                P("Time Rush", "Timer back to fight start after Save & Quit", typeof(TugOfWar.Bootstrap.GameDirector), m, pre: nameof(TimerForgetPre));

            // ---- Steady Clock: a modded Lattice node (kept out of the game's own Lattice state)
            var ls = typeof(TugOfWar.Bootstrap.LatticeScreen);
            P("Lattice", "Steady Clock node", ls, "Enter", pre: nameof(LatticeEnterPre));
            P("Lattice", "Steady Clock node", ls, "OnDestroy", pre: nameof(LatticeLeftPre));
            P("Lattice", "Steady Clock node", ls, "LeaveForMap", pre: nameof(LatticeLeftPre));
            P("Lattice", "Steady Clock node", ls, "RefreshWeb", post: nameof(LatticeRefreshPost));
            P("Lattice", "Steady Clock node", ls, "BuildWebUI", post: nameof(LatticeRefreshPost));
            P("Lattice", "Steady Clock node", ls, "TryBuy", pre: nameof(LatticeBuyPre));
            P("Lattice", "Steady Clock node", ls, "BuyWithMoment", pre: nameof(LatticeBuyPre));
            P("Lattice", "Steady Clock node", ls, "IconPath", post: nameof(LatticeIconPost));
            P("Lattice", "Steady Clock node", typeof(LatticeContent), "IsUnlocked", post: nameof(LatticeUnlockedPost));
            P("Lattice", "Steady Clock node", typeof(LatticeContent), "IsOffered", post: nameof(LatticeOfferedPost));
            P("Lattice", "Steady Clock node", typeof(LatticeContent), "LockedDescription", post: nameof(LatticeLockedTextPost));
            P("Lattice", "Steady Clock node", typeof(LatticeInvestment), "get_DisplayName", post: nameof(LatticeNamePost));
            P("Lattice", "Steady Clock node", typeof(LatticeInvestment), "get_Description", post: nameof(LatticeDescPost));
            P("Lattice", "Steady Clock node", typeof(LatticeInvestment), "get_DescriptionRaw", post: nameof(LatticeDescPost));
            foreach (var m in new[] { "LevelOf", "TicksOf" })
                P("Lattice", "Steady Clock node", typeof(LatticeState), m, post: nameof(LatticeLevelPost));
            P("Lattice", "Steady Clock node", typeof(LatticeState), "Owns", post: nameof(LatticeOwnsPost));

            // ---- Co-op: a modded pick builds the run at Trial 10 on every player (read from the lobby on guests)
            P("Trials", "Co-op modded trial runs start as Trial 10", typeof(TugOfWar.Bootstrap.GameDirector), "FillRunState", pre: nameof(CoopFillRunPre),
              filter: x => x.GetParameters().Any(q => q.Name == "trialLevel" && q.ParameterType == typeof(int)));
            // ---- a modded run never marks a normal (or co-op) trial as beaten
            foreach (var m in new[] { "MarkTrialBeaten", "MarkCoopTrialBeaten" })
                P("Trials", "Modded wins don't unlock normal trials", typeof(MetaProgress), m, pre: nameof(MarkBeatenPre));

            // ---- Chronicle: MODDED tag, MODDED tab, modded runs left out of the normal tabs and stats
            var rhs = typeof(TugOfWar.Bootstrap.RunHistoryScreen);
            P("Trials", "Chronicle: MODDED tab", rhs, "Enter", pre: nameof(ChronicleEnterPre));
            // modded runs are taken out of the game's local run log and cloud Chronicle right after the game logs them
            P("Trials", "Chronicle: modded runs kept out of the game's files", typeof(RunTelemetry), "LogRunEnd", post: nameof(RunLoggedPost));
            P("Trials", "Chronicle: MODDED tab", rhs, "BuildTopBar", post: nameof(ChronicleTopBarPost));
            P("Trials", "Chronicle: MODDED tab", rhs, "RebuildList", pre: nameof(ChronicleFilterPre));
            P("Trials", "Chronicle: MODDED tab", rhs, "RefreshStatsBand", pre: nameof(ChronicleFilterPre));
            P("Trials", "Chronicle: MODDED tab", rhs, "RefreshFilterLabels", post: nameof(ChroniclePillsPost));
            P("Trials", "Chronicle: MODDED labels", rhs, "AddRow", post: nameof(ChronicleRowPost));
            P("Trials", "Chronicle: MODDED labels", rhs, "SetDetail", pre: nameof(ChronicleDetailPre), post: nameof(ChronicleDetailPost));

            // ---- Overhaul tiers above 1
            P("Overhaul", "Overhaul tiers above 1", typeof(BuildingInstance), "TryApplyRefit", pre: nameof(RefitPre), post: nameof(RefitPost));

            int ok = Status.Sum(s => s.Ok), bad = Status.Sum(s => s.Failed);
            Plugin.Logger.LogInfo($"[Patch] {ok} hooks installed, {bad} failed. See the Tools tab in the menu for details.");
        }

        static void P(string group, string label, Type t, string method, string pre = null, string post = null, Func<MethodInfo, bool> filter = null)
        {
            var st = Status.FirstOrDefault(s => s.Name == label);
            if (st == null) { st = new PatchStatus { Name = label, Group = group }; Status.Add(st); }
            try
            {
                var targets = t.GetMethods(All).Where(m => m.Name == method && (filter == null || filter(m))).ToList();
                if (targets.Count == 0) { st.Failed++; st.Note += $" {method}: not found."; Plugin.Logger.LogWarning($"[Patch] not found: {t.Name}.{method}"); return; }
                foreach (var m in targets)
                {
                    try
                    {
                        H.Patch(m, prefix: pre == null ? null : HM(pre), postfix: post == null ? null : HM(post));
                        st.Ok++;
                    }
                    catch (Exception e)
                    {
                        st.Failed++; st.Note += $" {method}: {e.Message}";
                        Plugin.Logger.LogWarning($"[Patch] failed {t.Name}.{method}: {e.Message}");
                    }
                }
            }
            catch (Exception e)
            {
                st.Failed++; st.Note += $" {method}: {e.Message}";
                Plugin.Logger.LogWarning($"[Patch] failed {t.Name}.{method}: {e.Message}");
            }
        }

        static HarmonyMethod HM(string name) =>
            new HarmonyMethod(typeof(Patches).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));

        // ================================================================ damage

        static bool BuildingDamage(BuildingInstance __instance, ref float __result)
        {
            if (!Cheats.NoBuildingDamage) return true;
            try
            {
                if (Game.IsPlayerTeam(__instance._team)) { __result = 0f; return false; }
            }
            catch { }
            return true;
        }

        static bool KeepDamage(Stronghold __instance, ref float __result)
        {
            if (!Cheats.NoBuildingDamage) return true;
            try
            {
                var bc = BattleController.Instance;
                if (bc == null) return true;
                var enemy = bc.EnemyStronghold;
                if (enemy != null && enemy.Pointer == __instance.Pointer) return true;   // the enemy keep still takes damage
                __result = 0f;
                return false;
            }
            catch { return true; }
        }

        static PropertyInfo _unitTeam;
        static bool _unitTeamSearched;

        static bool UnitDamage(TugOfWar.Units.UnitInstance __instance, ref float __result)
        {
            if (!Cheats.NoUnitDamage) return true;
            try
            {
                if (!_unitTeamSearched)
                {
                    _unitTeamSearched = true;
                    var props = typeof(TugOfWar.Units.UnitInstance).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                        .Where(p => p.PropertyType == typeof(TugOfWar.Core.Team) && p.GetIndexParameters().Length == 0).ToList();
                    _unitTeam = props.FirstOrDefault(p => p.Name == "_team") ?? props.FirstOrDefault(p => p.Name == "Team") ?? props.FirstOrDefault();
                    if (_unitTeam == null) Plugin.Logger.LogWarning("[Patch] Couldn't find a team on units; unit protection is off.");
                }
                if (_unitTeam != null && Game.IsPlayerTeam(_unitTeam.GetValue(__instance))) { __result = 0f; return false; }
            }
            catch { }
            return true;
        }

        // ================================================================ card / building costs

        static void SpellZero(ref int __result) { if (Cheats.SpellFree) __result = 0; }
        static void SpellTrue(ref bool __result) { if (Cheats.SpellFree) __result = true; }

        static bool SpellPay(ref bool __result)
        {
            if (!Cheats.SpellFree) return true;
            __result = true;
            return false;   // skip the game's payment
        }

        static bool SpellPayPool(ref bool __result, ref int paidFromPool)
        {
            if (!Cheats.SpellFree) return true;
            __result = true;
            paidFromPool = 0;
            return false;
        }

        static void BuildZero(ref float __result) { if (Cheats.BuildFree) __result = 0f; }
        static void BuildTrue(ref bool __result) { if (Cheats.BuildFree) __result = true; }

        // ================================================================ free build: refund placement

        static void PlacePre(BattleController __instance, out float __state)
        {
            __state = float.NaN;
            if (!Cheats.BuildFree) return;
            try { var p = __instance.PlayerResource; if (p != null) __state = p.Amount; } catch { }
        }

        static void PlacePost(BattleController __instance, float __state)
        {
            if (float.IsNaN(__state)) return;
            try { var p = __instance.PlayerResource; if (p != null && p.Amount < __state) p._amount = __state; } catch { }
        }

        // ================================================================ belt speed

        static void BeltTick(ref float dt)
        {
            float m = Cheats.BeltSpeed;
            if (m > 0f && Math.Abs(m - 1f) > 0.001f) dt *= m;
        }

        // ================================================================ other races / co-op

        static void NotForeign(ref bool __result) { __result = false; }
        static void CoopTrue(ref bool __result) { if (Cheats.CoopSynergies) __result = true; }
        static void CoopUiTrue(ref bool __result) { if (Cheats.CoopSynergies && Cheats.CoopUi) __result = true; }

        static void CoopPartnerRace(ref bool __result, string race)
        {
            if (!Cheats.CoopSynergies || !Cheats.CoopUi || __result || string.IsNullOrEmpty(race)) return;
            try { __result = !string.Equals(race, TugOfWar.UI.Accords.PartnerAccordTeam.LocalRace, StringComparison.OrdinalIgnoreCase); } catch { }
        }

        static void CoopOwns(ref bool __result, string catalogId)
        {
            if (Cheats.CoopSynergies && Cheats.CoopUi && !__result && Game.OwnsBuilding(catalogId)) __result = true;
        }

        static void CoopSeat(ref int __result)
        {
            if (!Cheats.CoopSynergies || !Cheats.CoopUi || __result >= 0) return;
            try { __result = TugOfWar.Core.PlayerSeat.Local; } catch { }
        }

        // ================================================================ events: forced random rewards

        static void ForceRelic(ref TugOfWar.Relics.RelicDefinition __result)
        {
            try { var d = EventForce.TakeRelic(); if (d != null) __result = d; } catch (Exception e) { Game.Warn("Force relic", e); }
        }

        static void ForceCards(ref Il2CppSystem.Collections.Generic.List<CardDefinition> __result)
        {
            try
            {
                int n = __result == null ? 1 : Math.Max(1, __result.Count);
                var list = EventForce.TakeCards(n);
                if (list != null) __result = list;
            }
            catch (Exception e) { Game.Warn("Force cards", e); }
        }

        static void ForceDeckCard(ref CardDefinition __result)
        {
            try { var c = EventForce.TakeDeckCard(); if (c != null) __result = c; } catch (Exception e) { Game.Warn("Force deck card", e); }
        }

        static void SealsHold(ref bool __result)
        {
            if (EventForce.Gambles) __result = false;
        }

        static bool NoteGamble(string eventId, string choice, double odds, bool won)
        {
            string txt = $"{(won ? "WON" : "lost")} the gamble ({odds:P0} odds)";
            if (EventPreview.Active) { EventPreview.Notes.Add(txt); return false; }
            EventForce.LastGamble = $"{choice} ({eventId}): {txt}";
            return true;
        }

        static bool PreviewBlock() => !EventPreview.Active;

        /// <summary>In a preview, a "pick a card" popup is answered at once (your forced deck card, else the first card).</summary>
        static bool PreviewPicker(Il2CppSystem.Collections.Generic.IList<CardDefinition> cards, Il2CppSystem.Action<CardDefinition> onPick, ref UnityEngine.GameObject __result)
        {
            if (!EventPreview.Active) return true;
            __result = null;
            try
            {
                var list = new List<CardDefinition>();
                var asList = cards?.TryCast<Il2CppSystem.Collections.Generic.List<CardDefinition>>();
                if (asList != null) { for (int i = 0; i < asList.Count; i++) list.Add(asList[i]); }
                else
                {
                    var asArr = cards?.TryCast<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<CardDefinition>>();
                    if (asArr != null) for (int i = 0; i < asArr.Length; i++) list.Add(asArr[i]);
                }
                if (list.Count == 0) { EventPreview.Notes.Add("asks you to pick a card"); return false; }
                var card = list[0];
                var want = EventForce.DeckCard?.Name;
                if (want != null) foreach (var c in list) if (c != null && Game.CardName(c) == want) { card = c; break; }
                EventPreview.Notes.Add($"you pick a card (shown with {Game.CardName(card)})");
                if (card != null && onPick != null) onPick.Invoke(card);
            }
            catch (Exception e) { Game.Warn("Preview picker", e); }
            return false;
        }

        // ================================================================ modes

        static void FightConditionsPre(TugOfWar.Map.MapNode node) { try { Modes.BeforeFight(node); } catch { } }
        static void ApplyConditionPost(BattleController __instance) { try { Modes.AfterApply(__instance); } catch { } }
        static void PayPre() { Modes.PayStart(); }
        static void CardPaidPost(bool __result) { Modes.PayEnd(__result, Cheats.SpellFree); }
        static void BuildingPaidPost(BuildingInstance __result) { Modes.PayEnd(__result != null, Cheats.BuildFree); }

        static void CostIn() { Modes.CostIn(); }
        static void CostOutInt(ref int __result) { Modes.CostOutInt(ref __result); }
        static void CostOutFloat(ref float __result) { Modes.CostOutFloat(ref __result); }
        static void BonusTicksPost(TugOfWar.Run.RunState run, TugOfWar.Map.MapNode node, ref int __result, ref string source) { try { Modes.BonusTicks(run, node, ref __result, ref source); } catch { } }
        static void CondNamePost(string id, ref string __result) { try { Modes.CombineName(id, ref __result); } catch { } }
        static void CondDescPost(string id, ref string __result) { try { Modes.RememberDesc(id, __result); Modes.CombineDescription(id, ref __result); } catch { } }
        static void CondObjNamePost(TugOfWar.Battle.Conditions.BattlefieldConditions.Condition __instance, ref string __result)
        { try { Modes.CombineName(__instance.Id, ref __result); } catch { } }
        static void CondObjDescPost(TugOfWar.Battle.Conditions.BattlefieldConditions.Condition __instance, ref string __result)
        { try { Modes.RememberDesc(__instance.Id, __result); Modes.CombineDescription(__instance.Id, ref __result); } catch { } }
        static void TrialRefreshPost(TugOfWar.UI.RaceSelectController __instance) { TrialsUi.RefreshPost(__instance); }
        static bool TrialSetPre(TugOfWar.UI.RaceSelectController __instance, int level) => TrialsUi.SetTrialPre(__instance, level);
        static void TrialSetPost(TugOfWar.UI.RaceSelectController __instance) { TrialsUi.SetTrialPost(__instance); }
        static void RaceSelectPre(TugOfWar.Bootstrap.RaceChoice choice) { TrialsUi.BeginSelect(choice); }
        static void RaceSelectPost(TugOfWar.UI.RaceSelectController __instance) { TrialsUi.EndSelect(__instance); }
        static void TrialNamePost(int level, ref string __result) { var n = TrialsUi.Name(level); if (n != null) __result = n; }
        static void TrialEffectPost(int level, ref string __result) { if (level > Trials.VanillaMax) __result = Trials.Description(level); }
        static void TrialStackPost(int level, ref string __result)
        {
            if (level <= Trials.VanillaMax) return;
            try { __result = TrialLadderInfo.StackedRungs(Trials.VanillaMax) + "\n" + TrialsUi.StackedExtra(level); } catch { }
        }

        static void TrialStartPre(int trialLevel)
        {
            int pick = TrialsUi.ModPick;
            Trials.Pending = trialLevel == Trials.VanillaMax && pick > Trials.VanillaMax ? pick : 0;
            Plugin.Logger.LogInfo($"[Trials] Starting run: game trial {trialLevel}, modded trial {(Trials.Pending > 10 ? Trials.Pending.ToString() : "none")}");
        }
        static void RunLoggedPost(RunState run) { ChronicleStore.AfterRunLogged(run); }
        static void CoopFillRunPre(ref int trialLevel)
        {
            if (!Coop.InCoop) return;
            int want = Coop.StartingModTrial;
            if (want <= Trials.VanillaMax) return;
            Plugin.Logger.LogInfo($"[Trials] Co-op run built at Trial {Trials.VanillaMax} (was {trialLevel}) for modded Trial {want}");
            trialLevel = Trials.VanillaMax;
        }
        static bool MarkBeatenPre()
        {
            if (Trials.Level <= Trials.VanillaMax) return true;
            Plugin.Logger.LogInfo("[Trials] Modded run won: the game's own trial progress is left untouched.");
            return false;
        }
        static void ChronicleEnterPre(TugOfWar.Bootstrap.RunHistoryScreen __instance) { TrialsUi.ModdedView = false; TrialsUi.Forget(__instance); }
        static void TimerForgetPre() { TimeRush.ForgetLive(); }
        static void LatticeEnterPre(TugOfWar.Bootstrap.LatticeScreen __instance) { LatticeMod.BeforeEnter(__instance); }
        static void LatticeLeftPre() { LatticeMod.Left(); }
        static void LatticeRefreshPost(TugOfWar.Bootstrap.LatticeScreen __instance) { LatticeMod.AfterRefresh(__instance); }
        static bool LatticeBuyPre(TugOfWar.Bootstrap.LatticeScreen __instance, LatticeInvestment inv)
        {
            if (!LatticeMod.Is(inv)) return true;
            LatticeMod.Buy(__instance);
            return false;
        }
        static void LatticeIconPost(LatticeInvestment inv, ref string __result) { if (LatticeMod.Is(inv)) { var p = LatticeMod.IconPathFor(); if (p != null) __result = p; } }
        static void LatticeUnlockedPost(LatticeInvestment inv, ref bool __result) { if (LatticeMod.Is(inv)) __result = LatticeMod.Unlocked; }
        static void LatticeOfferedPost(LatticeInvestment inv, ref bool __result) { if (LatticeMod.Is(inv)) __result = true; }
        static void LatticeLockedTextPost(LatticeInvestment inv, ref string __result) { if (LatticeMod.Is(inv)) __result = LatticeMod.LockedText; }
        static void LatticeNamePost(LatticeInvestment __instance, ref string __result) { if (LatticeMod.Is(__instance)) __result = LatticeMod.Title; }
        static void LatticeDescPost(LatticeInvestment __instance, ref string __result) { if (LatticeMod.Is(__instance)) __result = LatticeMod.Description; }
        // The game only sees the node's level while the Lattice screen is open, so its own Lattice ticks never record it.
        static void LatticeLevelPost(string id, ref int __result) { if (id == LatticeMod.Id) __result = LatticeMod.ScreenOpen ? LatticeMod.Level : 0; }
        static void LatticeOwnsPost(string id, ref bool __result) { if (id == LatticeMod.Id) __result = LatticeMod.ScreenOpen && LatticeMod.Level > 0; }
        static void ChroniclePillsPost(TugOfWar.Bootstrap.RunHistoryScreen __instance) { TrialsUi.SyncModPill(__instance); }
        static void ChronicleTopBarPost(TugOfWar.Bootstrap.RunHistoryScreen __instance) { TrialsUi.AddModdedPill(__instance); }
        static void ChronicleFilterPre(TugOfWar.Bootstrap.RunHistoryScreen __instance) { TrialsUi.Filter(__instance); }
        static void ChronicleRowPost(TugOfWar.Bootstrap.RunHistoryScreen __instance, RunTelemetry.Record rec) { TrialsUi.AfterAddRow(__instance, rec); }
        static void ChronicleDetailPre() { TrialsUi.BeforeSetDetail(); }
        static void ChronicleDetailPost(TugOfWar.Bootstrap.RunHistoryScreen __instance, RunTelemetry.Record rec) { TrialsUi.AfterSetDetail(__instance, rec); }
        static void NewRunPre() { Settings.OnNewRunStarting(); TimeRush.OnNewRunStarting(); Trials.OnNewRunStarting(); }
        static void RunEndPre(bool victory) { try { Settings.OnRunEnded(victory); } catch (Exception e) { Game.Warn("Run end", e); } }
        static void VictoryPre(TugOfWar.Map.MapNode node) { try { TimeRush.OnVictory(node); } catch (Exception e) { Game.Warn("Time Rush victory", e); } }
        static void CodexOpening() { Modes.CodexOpen = true; }
        static void RevealTrue(ref bool __result) { if (Modes.CodexReveal) __result = true; }
        static void RevealFalse(ref bool __result) { if (Modes.CodexReveal) __result = false; }
        static bool RevealBlock() => !Modes.CodexReveal;

        // ================================================================ overhaul tiers

        static void RefitPre(BuildingInstance __instance, out float __state)
        {
            __state = float.NaN;
            try
            {
                var def = __instance._def;
                if (def == null) return;
                int tier = Overhauls.TierForLive(def.CatalogId);
                if (tier > 1)
                {
                    __state = BuildingInstance.OverhaulUplift;
                    BuildingInstance.OverhaulUplift = __state * tier;
                }
            }
            catch { }
        }

        static void RefitPost(float __state)
        {
            if (float.IsNaN(__state)) return;
            try { BuildingInstance.OverhaulUplift = __state; } catch { }
        }
    }
}
