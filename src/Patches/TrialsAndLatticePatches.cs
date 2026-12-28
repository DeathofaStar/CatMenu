using System.Linq;
using CatMenu.Features;
using TugOfWar.Bootstrap;
using TugOfWar.Run;
using TugOfWar.UI;

namespace CatMenu.Patches
{
    /// <summary>
    /// Harmony hooks for Modded Trials 11-13 (solo + co-op Trial 10 vanilla framing),
    /// Chronicle MOD pill (human modded runs only; 0 AI runs), and Steady Clock Lattice scoping (Invariant #1).
    /// </summary>
    public static class TrialsAndLatticePatches
    {
        public static void Register()
        {
            var me = typeof(TrialsAndLatticePatches);

            // RaceSelectController modded Trial 11-13 picker
            var rsc = typeof(RaceSelectController);
            PatchRegistry.PatchMethod("Trials", "RaceSelect RefreshTrialUI", rsc, "RefreshTrialUI",
                postfix: PatchRegistry.ResolveHandler(me, nameof(TrialRefresh_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Trials", "RaceSelect SetTrial", rsc, "SetTrial",
                prefix: PatchRegistry.ResolveHandler(me, nameof(TrialSet_Prefix)),
                postfix: PatchRegistry.ResolveHandler(me, nameof(TrialSet_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Trials", "RaceSelect Select race", rsc, "Select",
                prefix: PatchRegistry.ResolveHandler(me, nameof(RaceSelect_Prefix)),
                postfix: PatchRegistry.ResolveHandler(me, nameof(RaceSelect_Postfix)), optional: true);

            PatchRegistry.PatchMethod("Trials", "TrialLadderInfo.Name", typeof(TrialLadderInfo), "Name",
                postfix: PatchRegistry.ResolveHandler(me, nameof(TrialName_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Trials", "TrialLadderInfo.Effect", typeof(TrialLadderInfo), "Effect",
                postfix: PatchRegistry.ResolveHandler(me, nameof(TrialEffect_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Trials", "TrialLadderInfo.StackedRungs", typeof(TrialLadderInfo), "StackedRungs",
                postfix: PatchRegistry.ResolveHandler(me, nameof(TrialStack_Postfix)), optional: true);

            // Vanilla Trial 10 framing on run start (solo & co-op)
            PatchRegistry.PatchMethod("Trials", "Solo StartNewRun Trial 10 masking", typeof(GameDirector), "StartNewRun",
                prefix: PatchRegistry.ResolveHandler(me, nameof(SoloStartNewRun_Prefix)),
                filter: m => m.GetParameters().Any(p => p.Name == "trialLevel" && p.ParameterType == typeof(int)), optional: true);

            PatchRegistry.PatchMethod("Trials", "Co-op FillRunState Trial 10 masking", typeof(GameDirector), "FillRunState",
                prefix: PatchRegistry.ResolveHandler(me, nameof(CoopFillRunState_Prefix)),
                filter: m => m.GetParameters().Any(p => p.Name == "trialLevel" && p.ParameterType == typeof(int)), optional: true);

            // Steady Clock modded Lattice node (reports level > 0 ONLY while LatticeScreen.ScreenOpen == true)
            var ls = typeof(LatticeScreen);
            PatchRegistry.PatchMethod("Lattice", "Steady Clock Enter", ls, "Enter",
                prefix: PatchRegistry.ResolveHandler(me, nameof(LatticeEnter_Prefix)), optional: true);
            foreach (string m in new[] { "OnDestroy", "LeaveForMap" })
                PatchRegistry.PatchMethod("Lattice", "Steady Clock Exit", ls, m,
                    prefix: PatchRegistry.ResolveHandler(me, nameof(LatticeExit_Prefix)), optional: true);
            foreach (string m in new[] { "RefreshWeb", "BuildWebUI" })
                PatchRegistry.PatchMethod("Lattice", "Steady Clock Refresh", ls, m,
                    postfix: PatchRegistry.ResolveHandler(me, nameof(LatticeRefresh_Postfix)), optional: true);
            foreach (string m in new[] { "TryBuy", "BuyWithMoment" })
                PatchRegistry.PatchMethod("Lattice", "Steady Clock Buy", ls, m,
                    prefix: PatchRegistry.ResolveHandler(me, nameof(LatticeBuy_Prefix)), optional: true);
            PatchRegistry.PatchMethod("Lattice", "Steady Clock IconPath", ls, "IconPath",
                postfix: PatchRegistry.ResolveHandler(me, nameof(LatticeIcon_Postfix)), optional: true);

            PatchRegistry.PatchMethod("Lattice", "LatticeContent.IsUnlocked", typeof(LatticeContent), "IsUnlocked",
                postfix: PatchRegistry.ResolveHandler(me, nameof(LatticeUnlocked_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Lattice", "LatticeContent.IsOffered", typeof(LatticeContent), "IsOffered",
                postfix: PatchRegistry.ResolveHandler(me, nameof(LatticeOffered_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Lattice", "LatticeContent.LockedDescription", typeof(LatticeContent), "LockedDescription",
                postfix: PatchRegistry.ResolveHandler(me, nameof(LatticeLockedDesc_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Lattice", "LatticeInvestment.DisplayName", typeof(LatticeInvestment), "get_DisplayName",
                postfix: PatchRegistry.ResolveHandler(me, nameof(LatticeName_Postfix)), optional: true);
            foreach (string m in new[] { "get_Description", "get_DescriptionRaw" })
                PatchRegistry.PatchMethod("Lattice", "LatticeInvestment.Description", typeof(LatticeInvestment), m,
                    postfix: PatchRegistry.ResolveHandler(me, nameof(LatticeDesc_Postfix)), optional: true);

            foreach (string m in new[] { "LevelOf", "TicksOf" })
                PatchRegistry.PatchMethod("Lattice", "LatticeState screen-scoped level", typeof(LatticeState), m,
                    postfix: PatchRegistry.ResolveHandler(me, nameof(LatticeLevel_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Lattice", "LatticeState screen-scoped ownership", typeof(LatticeState), "Owns",
                postfix: PatchRegistry.ResolveHandler(me, nameof(LatticeOwns_Postfix)), optional: true);

            // Vanilla Chronicle screen: human normal vs human MODDED filter (0 AI runs ever mixed)
            var rhs = typeof(RunHistoryScreen);
            PatchRegistry.PatchMethod("Chronicle", "Chronicle Enter reset", rhs, "Enter",
                prefix: PatchRegistry.ResolveHandler(me, nameof(ChronicleEnter_Prefix)), optional: true);
            PatchRegistry.PatchMethod("Chronicle", "Chronicle BuildTopBar MOD pill", rhs, "BuildTopBar",
                postfix: PatchRegistry.ResolveHandler(me, nameof(ChronicleTopBar_Postfix)), optional: true);
            foreach (string m in new[] { "RebuildList", "RefreshStatsBand" })
                PatchRegistry.PatchMethod("Chronicle", "Chronicle human modded filter", rhs, m,
                    prefix: PatchRegistry.ResolveHandler(me, nameof(ChronicleFilter_Prefix)), optional: true);
            PatchRegistry.PatchMethod("Chronicle", "Chronicle RefreshFilterLabels", rhs, "RefreshFilterLabels",
                postfix: PatchRegistry.ResolveHandler(me, nameof(ChronicleLabels_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Chronicle", "Chronicle AddRow relabel", rhs, "AddRow",
                postfix: PatchRegistry.ResolveHandler(me, nameof(ChronicleRow_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Chronicle", "Chronicle SetDetail relabel", rhs, "SetDetail",
                postfix: PatchRegistry.ResolveHandler(me, nameof(ChronicleDetail_Postfix)), optional: true);
        }

        private static void TrialRefresh_Postfix(RaceSelectController __instance) => TrialsService.RefreshTrialUiPostfix(__instance);
        private static bool TrialSet_Prefix(RaceSelectController __instance, int level) => TrialsService.SetTrialPrefix(__instance, level);
        private static void TrialSet_Postfix(RaceSelectController __instance) => TrialsService.SetTrialPostfix(__instance);
        private static void RaceSelect_Prefix(RaceChoice choice) => TrialsService.BeginRaceSelect(choice);
        private static void RaceSelect_Postfix(RaceSelectController __instance) => TrialsService.EndRaceSelect(__instance);

        private static void TrialName_Postfix(int level, ref string __result)
        {
            string n = TrialsService.ShortName(level);
            if (n != null) __result = n;
        }

        private static void TrialEffect_Postfix(int level, ref string __result)
        {
            if (level > TrialsService.VanillaMax) __result = TrialsService.Description(level);
        }

        private static void TrialStack_Postfix(int level, ref string __result)
        {
            if (level > TrialsService.VanillaMax)
                __result = TrialLadderInfo.StackedRungs(TrialsService.VanillaMax) + "\n" + TrialsService.StackedExtraText(level);
        }

        private static void SoloStartNewRun_Prefix(ref int trialLevel)
        {
            if (trialLevel > TrialsService.VanillaMax)
            {
                TrialsService.PendingModdedTrial = trialLevel;
                trialLevel = TrialsService.VanillaMax;
                return;
            }
            int pick = TrialsService.PickerModPick;
            if (trialLevel == TrialsService.VanillaMax && pick > TrialsService.VanillaMax)
                TrialsService.PendingModdedTrial = pick;
        }

        private static void CoopFillRunState_Prefix(ref int trialLevel)
        {
            if (!CoopSyncService.InCoop) return;
            int want = CoopSyncService.StartingModTrial;
            if (want > TrialsService.VanillaMax)
                trialLevel = TrialsService.VanillaMax;
        }

        private static void LatticeEnter_Prefix(LatticeScreen __instance) => SteadyClockService.BeforeEnterScreen(__instance);
        private static void LatticeExit_Prefix() => SteadyClockService.OnExitScreen();
        private static void LatticeRefresh_Postfix(LatticeScreen __instance) => SteadyClockService.AfterRefreshWeb(__instance);

        private static bool LatticeBuy_Prefix(LatticeScreen __instance, LatticeInvestment inv)
        {
            if (!SteadyClockService.IsSteadyClock(inv)) return true;
            SteadyClockService.TryPurchaseLevel(__instance);
            return false;
        }

        private static void LatticeIcon_Postfix(LatticeInvestment inv, ref string __result)
        {
            if (SteadyClockService.IsSteadyClock(inv))
                __result = SteadyClockService.ResolveIconPath() ?? __result;
        }

        private static void LatticeUnlocked_Postfix(LatticeInvestment inv, ref bool __result)
        {
            if (SteadyClockService.IsSteadyClock(inv)) __result = SteadyClockService.Unlocked;
        }

        private static void LatticeOffered_Postfix(LatticeInvestment inv, ref bool __result)
        {
            if (SteadyClockService.IsSteadyClock(inv)) __result = true;
        }

        private static void LatticeLockedDesc_Postfix(LatticeInvestment inv, ref string __result)
        {
            if (SteadyClockService.IsSteadyClock(inv)) __result = SteadyClockService.LockedDescription;
        }

        private static void LatticeName_Postfix(LatticeInvestment __instance, ref string __result)
        {
            if (SteadyClockService.IsSteadyClock(__instance)) __result = SteadyClockService.NodeTitle;
        }

        private static void LatticeDesc_Postfix(LatticeInvestment __instance, ref string __result)
        {
            if (SteadyClockService.IsSteadyClock(__instance)) __result = SteadyClockService.NodeDescription;
        }

        private static void LatticeLevel_Postfix(string id, ref int __result)
        {
            if (id == SteadyClockService.NodeId)
                __result = SteadyClockService.ScreenOpen ? SteadyClockService.CurrentLevel : 0;
        }

        private static void LatticeOwns_Postfix(string id, ref bool __result)
        {
            if (id == SteadyClockService.NodeId)
                __result = SteadyClockService.ScreenOpen && SteadyClockService.CurrentLevel > 0;
        }

        private static void ChronicleEnter_Prefix(RunHistoryScreen __instance)
        {
            TrialsService.ChronicleModdedView = false;
            TrialsService.ForgetChronicleScreen(__instance);
        }

        private static void ChronicleTopBar_Postfix(RunHistoryScreen __instance) => TrialsService.AddChronicleModPill(__instance);
        private static void ChronicleFilter_Prefix(RunHistoryScreen __instance) => TrialsService.FilterChronicleRecords(__instance);
        private static void ChronicleLabels_Postfix(RunHistoryScreen __instance) => TrialsService.SyncChronicleModPill(__instance);

        private static void ChronicleRow_Postfix(RunHistoryScreen __instance, RunTelemetry.Record rec)
        {
            var content = __instance?._listContent;
            if (content != null && content.childCount > 0)
                TrialsService.RelabelModdedChronicleRow(content.GetChild(content.childCount - 1)?.gameObject, rec?.RunId);
        }

        private static void ChronicleDetail_Postfix(RunHistoryScreen __instance, RunTelemetry.Record rec)
        {
            string id = rec?.RunId;
            if (__instance?._detailChips != null) TrialsService.RelabelModdedChronicleRow(__instance._detailChips.gameObject, id);
            if (__instance?._detailTitle != null) TrialsService.RelabelModdedChronicleRow(__instance._detailTitle.gameObject, id);
            if (__instance?._detailContent != null) TrialsService.RelabelModdedChronicleRow(__instance._detailContent.gameObject, id);
        }
    }
}
