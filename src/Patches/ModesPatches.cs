using System;
using System.Collections.Generic;
using CatMenu.Core;
using CatMenu.Features;
using CatMenu.GameBridge;
using TugOfWar.Battle;
using TugOfWar.Battle.Conditions;
using TugOfWar.Bootstrap;
using TugOfWar.Buildings;
using TugOfWar.Cards;
using TugOfWar.Map;
using TugOfWar.Relics;
using TugOfWar.Run;

namespace CatMenu.Patches
{
    /// <summary>
    /// Harmony hooks for stacked Battlefield Conditions (Invariant #6 &amp; #7), Random Cost Mode,
    /// Time Rush run/victory lifecycle, and Anomaly event forced-reward &amp; throwaway preview sandboxing.
    /// </summary>
    public static class ModesPatches
    {
        public static void Register()
        {
            var me = typeof(ModesPatches);

            // Stacked conditions & bonus Lattice credit
            PatchRegistry.PatchMethod("Modes", "Assign fight conditions on StartBattle", typeof(GameDirector), "StartBattle",
                prefix: PatchRegistry.ResolveHandler(me, nameof(StartBattle_Prefix)));
            PatchRegistry.PatchMethod("Modes", "Apply extra stacked conditions", typeof(BattleController), "ApplyBattlefieldCondition",
                postfix: PatchRegistry.ResolveHandler(me, nameof(ApplyCondition_Postfix)));
            PatchRegistry.PatchMethod("Modes", "Proportional Lattice bonus ticks", typeof(GameDirector), "ComputeBonusTicks",
                postfix: PatchRegistry.ResolveHandler(me, nameof(BonusTicks_Postfix)),
                filter: m => m.IsStatic, optional: true);

            PatchRegistry.PatchMethod("Modes", "Combined condition DisplayName", typeof(BattlefieldConditions), "DisplayName",
                postfix: PatchRegistry.ResolveHandler(me, nameof(CondName_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Modes", "Combined condition Description", typeof(BattlefieldConditions), "Description",
                postfix: PatchRegistry.ResolveHandler(me, nameof(CondDesc_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Modes", "Condition instance DisplayName", typeof(BattlefieldConditions.Condition), "get_DisplayName",
                postfix: PatchRegistry.ResolveHandler(me, nameof(CondObjName_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Modes", "Condition instance Description", typeof(BattlefieldConditions.Condition), "get_Description",
                postfix: PatchRegistry.ResolveHandler(me, nameof(CondObjDesc_Postfix)), optional: true);

            // Random cost mode
            PatchRegistry.PatchMethod("Random Cost", "Track spell payment", typeof(CardCost), "TryPaySpellCost",
                prefix: PatchRegistry.ResolveHandler(me, nameof(PayStart_Prefix)),
                postfix: PatchRegistry.ResolveHandler(me, nameof(SpellPaid_Postfix)));
            PatchRegistry.PatchMethod("Random Cost", "Track building placement payment", typeof(BattleController), "TryPlaceFromCodex",
                prefix: PatchRegistry.ResolveHandler(me, nameof(PayStart_Prefix)),
                postfix: PatchRegistry.ResolveHandler(me, nameof(BuildingPaid_Postfix)));

            foreach (string m in new[] { "SpellCostOf", "ListedSpellCostOf", "DiscountedSpellCostOf" })
                PatchRegistry.PatchMethod("Random Cost", "Multiply card costs", typeof(CardCost), m,
                    prefix: PatchRegistry.ResolveHandler(me, nameof(CostIn_Prefix)),
                    postfix: PatchRegistry.ResolveHandler(me, nameof(CostOutInt_Postfix)));

            PatchRegistry.PatchMethod("Random Cost", "Multiply building card costs", typeof(CardCost), "BuildResourceCostOf",
                prefix: PatchRegistry.ResolveHandler(me, nameof(CostIn_Prefix)),
                postfix: PatchRegistry.ResolveHandler(me, nameof(CostOutFloat_Postfix)));

            foreach (string m in new[] { "EffectiveBuildingCost", "EffectiveBuildingCostOnceLanded", "BuildingCostWith" })
                PatchRegistry.PatchMethod("Random Cost", "Multiply codex building costs", typeof(BattleController), m,
                    prefix: PatchRegistry.ResolveHandler(me, nameof(CostIn_Prefix)),
                    postfix: PatchRegistry.ResolveHandler(me, nameof(CostOutFloat_Postfix)), optional: true);

            // Time Rush & Run Settings lifecycle
            PatchRegistry.PatchMethod("Lifecycle", "EndRun hook", typeof(GameDirector), "EndRun",
                prefix: PatchRegistry.ResolveHandler(me, nameof(EndRun_Prefix)));
            foreach (string m in new[] { "StartNewRun", "StartCustomRun" })
                PatchRegistry.PatchMethod("Lifecycle", "NewRun hook", typeof(GameDirector), m,
                    prefix: PatchRegistry.ResolveHandler(me, nameof(NewRun_Prefix)), optional: true);
            PatchRegistry.PatchMethod("Time Rush", "CommitBattleVictory bonus time", typeof(GameDirector), "CommitBattleVictory",
                prefix: PatchRegistry.ResolveHandler(me, nameof(Victory_Prefix)), optional: true);
            foreach (string m in new[] { "ShowMainMenu", "ContinueRun" })
                PatchRegistry.PatchMethod("Time Rush", "Reload fight timer snapshot", typeof(GameDirector), m,
                    prefix: PatchRegistry.ResolveHandler(me, nameof(ForgetTimer_Prefix)), optional: true);

            // Anomaly events: forced rolls & throwaway preview sandboxing
            var anomaly = typeof(AnomalyScreen);
            PatchRegistry.PatchMethod("Events", "Force random relic", anomaly, "RollUnownedRelic",
                postfix: PatchRegistry.ResolveHandler(me, nameof(ForceRelic_Postfix)), optional: true);
            foreach (string m in new[] { "RollCards", "RollCardsOfRarity" })
                PatchRegistry.PatchMethod("Events", "Force random cards", anomaly, m,
                    postfix: PatchRegistry.ResolveHandler(me, nameof(ForceCards_Postfix)), optional: true);
            foreach (string m in new[] { "RandomDeckCard", "RandomTradableCard" })
                PatchRegistry.PatchMethod("Events", "Force random deck card", anomaly, m,
                    postfix: PatchRegistry.ResolveHandler(me, nameof(ForceDeckCard_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Events", "Force gamble success", anomaly, "PressureTestSealsFail",
                postfix: PatchRegistry.ResolveHandler(me, nameof(SealsHold_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Events", "Record gamble result", anomaly, "EmitGamble",
                prefix: PatchRegistry.ResolveHandler(me, nameof(EmitGamble_Prefix)), optional: true);

            PatchRegistry.PatchMethod("Event Preview", "Block OweFight during preview", anomaly, "OweFight",
                prefix: PatchRegistry.ResolveHandler(me, nameof(BlockDuringPreview_Prefix)), optional: true);
            foreach (string m in new[] { "StartBattle", "OpenBattleScreen", "EnterNode", "EnterNodeScreenOnly", "ShowMap", "ShowPendingReward", "ShowEtchService", "ShowBossBoard", "ShowLattice" })
                PatchRegistry.PatchMethod("Event Preview", "Block screen navigation during preview", typeof(GameDirector), m,
                    prefix: PatchRegistry.ResolveHandler(me, nameof(BlockDuringPreview_Prefix)), optional: true);
            foreach (string m in new[] { "EmitCardOffer", "EmitCardPick", "EmitCardGrant" })
                PatchRegistry.PatchMethod("Event Preview", "Block telemetry during preview", anomaly, m,
                    prefix: PatchRegistry.ResolveHandler(me, nameof(BlockDuringPreview_Prefix)), optional: true);
            PatchRegistry.PatchMethod("Event Preview", "Auto-answer card picker during preview", anomaly, "ShowPicker",
                prefix: PatchRegistry.ResolveHandler(me, nameof(PreviewPicker_Prefix)), optional: true);
        }

        private static void StartBattle_Prefix(MapNode node) => ModesService.BeforeStartBattle(node);
        private static void ApplyCondition_Postfix(BattleController __instance) => ModesService.AfterApplyBattlefieldCondition(__instance);
        private static void BonusTicks_Postfix(RunState run, MapNode node, ref int __result, ref string source) =>
            ModesService.AdjustBonusLatticeTicks(run, node, ref __result, ref source);

        private static void CondName_Postfix(string id, ref string __result) => ModesService.CombineTooltipName(id, ref __result);
        private static void CondDesc_Postfix(string id, ref string __result) => ModesService.CombineTooltipDescription(id, ref __result);
        private static void CondObjName_Postfix(BattlefieldConditions.Condition __instance, ref string __result)
        {
            if (__instance != null) ModesService.CombineTooltipName(__instance.Id, ref __result);
        }
        private static void CondObjDesc_Postfix(BattlefieldConditions.Condition __instance, ref string __result)
        {
            if (__instance != null) ModesService.CombineTooltipDescription(__instance.Id, ref __result);
        }

        private static void CostIn_Prefix() => ModesService.EnterCostGetter();
        private static void CostOutInt_Postfix(ref int __result) => ModesService.ExitCostGetterInt(ref __result);
        private static void CostOutFloat_Postfix(ref float __result) => ModesService.ExitCostGetterFloat(ref __result);
        private static void PayStart_Prefix() => ModesService.BeginTrackedPlay();
        private static void SpellPaid_Postfix(bool __result) => ModesService.EndTrackedPlay(__result, CheatsService.SpellFree);
        private static void BuildingPaid_Postfix(BuildingInstance __result) => ModesService.EndTrackedPlay(__result != null, CheatsService.BuildFree);

        private static void NewRun_Prefix()
        {
            PresetsService.OnNewRunStarting();
            TimeRushService.OnNewRunStarting();
            TrialsService.OnNewRunStarting();
        }

        private static void EndRun_Prefix(bool victory) => PresetsService.OnRunEnded(victory);
        private static void Victory_Prefix(MapNode node) => TimeRushService.OnBattleVictory(node);
        private static void ForgetTimer_Prefix() => TimeRushService.ForgetLiveSession();

        private static void ForceRelic_Postfix(ref RelicDefinition __result)
        {
            var forced = EventsHistoryService.ConsumeForcedRelic();
            if (forced != null) __result = forced;
        }

        private static void ForceCards_Postfix(ref Il2CppSystem.Collections.Generic.List<CardDefinition> __result)
        {
            int count = __result == null ? 1 : Math.Max(1, __result.Count);
            var forced = EventsHistoryService.ConsumeForcedCards(count);
            if (forced != null) __result = forced;
        }

        private static void ForceDeckCard_Postfix(ref CardDefinition __result)
        {
            var forced = EventsHistoryService.ConsumeForcedDeckCard();
            if (forced != null) __result = forced;
        }

        private static void SealsHold_Postfix(ref bool __result)
        {
            if (EventsHistoryService.GamblesAlwaysSucceed && !CoopSyncService.InCoop)
                __result = false;
        }

        private static bool EmitGamble_Prefix(string eventId, string choice, double odds, bool won)
        {
            string summary = $"{(won ? "WON" : "lost")} gamble ({odds:P0})";
            if (EventsHistoryService.IsPreviewActive)
            {
                EventsHistoryService.PreviewNotes.Add(summary);
                return false;
            }
            EventsHistoryService.LastGambleOutcome = $"{choice} ({eventId}): {summary}";
            return true;
        }

        private static bool BlockDuringPreview_Prefix() => !EventsHistoryService.IsPreviewActive;

        private static bool PreviewPicker_Prefix(
            Il2CppSystem.Collections.Generic.IList<CardDefinition> cards,
            Il2CppSystem.Action<CardDefinition> onPick,
            ref UnityEngine.GameObject __result)
        {
            if (!EventsHistoryService.IsPreviewActive) return true;
            __result = null;
            try
            {
                var list = new List<CardDefinition>();
                var asList = cards?.TryCast<Il2CppSystem.Collections.Generic.List<CardDefinition>>();
                if (asList != null)
                {
                    for (int i = 0; i < asList.Count; i++) list.Add(asList[i]);
                }
                if (list.Count == 0)
                {
                    EventsHistoryService.PreviewNotes.Add("opens card picker");
                    return false;
                }
                var chosen = list[0];
                EventsHistoryService.PreviewNotes.Add($"card picker (simulated {CatalogIndex.CardName(chosen)})");
                onPick?.Invoke(chosen);
            }
            catch { }
            return false;
        }
    }
}
