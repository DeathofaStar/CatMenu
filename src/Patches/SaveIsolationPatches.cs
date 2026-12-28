using System;
using System.Linq;
using System.Reflection;
using CatMenu.Core;
using CatMenu.Diagnostics;
using CatMenu.Features;
using CatMenu.GameBridge;
using TugOfWar.Bootstrap;
using TugOfWar.Buildings.Accords;
using TugOfWar.Run;

namespace CatMenu.Patches
{
    /// <summary>
    /// Hard Save, Telemetry, Steam Cloud, MetaProgress, Achievement, Ghost, and Chronicle UI Firewall.
    /// Enforces Invariant #2 (SaveRealm.Human vs SaveRealm.AiIsolated) and Invariant #4 (never touches by-ref lock checks).
    /// </summary>
    public static class SaveIsolationPatches
    {
        private const BindingFlags AllDeclared =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        public static void Register()
        {
            var me = typeof(SaveIsolationPatches);

            // 1. RunSave firewall: redirect all reads/writes/clears in SaveRealm.AiIsolated to CatMenu_AI_Vault/ai_active_run.json
            PatchRegistry.PatchMethod("Save Firewall", "RunSave.Save isolated routing", typeof(RunSave), "Save",
                prefix: PatchRegistry.ResolveHandler(me, nameof(RunSave_Save_Prefix)));
            PatchRegistry.PatchMethod("Save Firewall", "RunSave.Load isolated routing", typeof(RunSave), "Load",
                prefix: PatchRegistry.ResolveHandler(me, nameof(RunSave_Load_Prefix)), optional: true);
            PatchRegistry.PatchMethod("Save Firewall", "RunSave.Has isolated routing", typeof(RunSave), "Has",
                prefix: PatchRegistry.ResolveHandler(me, nameof(RunSave_Has_Prefix)), optional: true);
            PatchRegistry.PatchMethod("Save Firewall", "RunSave.SlotOfferable isolated routing", typeof(RunSave), "SlotOfferable",
                prefix: PatchRegistry.ResolveHandler(me, nameof(RunSave_Has_Prefix)), optional: true);
            PatchRegistry.PatchMethod("Save Firewall", "RunSave.Clear isolated routing", typeof(RunSave), "Clear",
                prefix: PatchRegistry.ResolveHandler(me, nameof(RunSave_Clear_Prefix)), optional: true);
            PatchRegistry.PatchMethod("Save Firewall", "RunSave.ClearSlot isolated routing", typeof(RunSave), "ClearSlot",
                prefix: PatchRegistry.ResolveHandler(me, nameof(RunSave_Clear_Prefix)), optional: true);
            PatchRegistry.PatchMethod("Save Firewall", "RunSave.DeleteSlot isolated routing", typeof(RunSave), "DeleteSlot",
                prefix: PatchRegistry.ResolveHandler(me, nameof(RunSave_Clear_Prefix)), optional: true);
            PatchRegistry.PatchMethod("Save Firewall", "RunSave.WriteSlot isolated routing", typeof(RunSave), "WriteSlot",
                prefix: PatchRegistry.ResolveHandler(me, nameof(RunSave_WriteSlot_Prefix)), optional: true);
            PatchRegistry.PatchMethod("Save Firewall", "RunSave.RestoreRaw isolated routing", typeof(RunSave), "RestoreRaw",
                prefix: PatchRegistry.ResolveHandler(me, nameof(RunSave_RestoreRaw_Prefix)), optional: true);
            PatchRegistry.PatchMethod("Save Firewall", "RunSave.ShareLive block during AI/preview", typeof(RunSave), "ShareLive",
                prefix: PatchRegistry.ResolveHandler(me, nameof(RunSave_ShareLive_Prefix)), optional: true);

            // 2. RunTelemetry & ChronicleCloud firewall: AI runs log ONLY to CatMenu_AI_Vault/ai_chronicle.jsonl
            PatchRegistry.PatchMethod("Save Firewall", "RunTelemetry.LogRunEnd AI/Modded routing", typeof(RunTelemetry), "LogRunEnd",
                prefix: PatchRegistry.ResolveHandler(me, nameof(RunTelemetry_LogRunEnd_Prefix)),
                postfix: PatchRegistry.ResolveHandler(me, nameof(RunTelemetry_LogRunEnd_Postfix)));

            // 3. MetaProgress & UnlockTable mutation firewall (blocks AI runs + Codex viewer mode)
            // Note: Never hook by-ref lock entry methods (Invariant #4).
            string[] revealGetters =
            {
                "HasSeenBuilding", "HasSeenCard", "HasSeenEnemyBuilding", "HasSeenRelic", "HasSeenUnit",
                "HasDiscoveredAccord", "HasDiscoveredFusion", "HasDiscoveredImbue", "HasRaceLevelSeen",
                "IsBuildingUnlocked", "IsCardUnlocked", "IsRelicUnlocked", "IsPassiveUnlocked", "IsWallUnlocked", "IsRaceUnlocked"
            };
            string[] metaMutators =
            {
                "MarkAccordDiscovered", "MarkFusionDiscovered", "MarkImbueDiscovered", "MarkRaceUnlocked",
                "MarkMember", "TryUnlockRaceFromLifetimeProgress", "BookCredit", "MarkTrialBeaten", "MarkCoopTrialBeaten"
            };

            foreach (var t in new[] { typeof(MetaProgress), typeof(UnlockTable) })
            {
                foreach (string g in revealGetters)
                    if (t.GetMethods(AllDeclared).Any(m => m.Name == g))
                        PatchRegistry.PatchMethod("Codex & Meta Firewall", "Codex view-only reveal", t, g,
                            postfix: PatchRegistry.ResolveHandler(me, nameof(CodexReveal_Postfix)), optional: true);

                foreach (string mut in metaMutators)
                    if (t.GetMethods(AllDeclared).Any(m => m.Name == mut))
                        PatchRegistry.PatchMethod("Save Firewall", "Block meta/unlock mutations in AI/Codex/Modded", t, mut,
                            prefix: PatchRegistry.ResolveHandler(me, nameof(MetaMutation_Prefix)), optional: true);
            }

            PatchRegistry.PatchMethod("Codex & Meta Firewall", "Codex browser opening tracker", typeof(GameDirector), "ShowCodexBrowser",
                prefix: PatchRegistry.ResolveHandler(me, nameof(ShowCodexBrowser_Prefix)), optional: true);
            PatchRegistry.PatchMethod("Codex & Meta Firewall", "Codex AccordDiscovery reveal", typeof(AccordDiscovery), "IsRevealed",
                postfix: PatchRegistry.ResolveHandler(me, nameof(CodexReveal_Postfix)), optional: true);

            // 4. Steam achievements & stats firewall during AI runs or Codex reveal
            foreach (string typeName in new[] { "TugOfWar.Steam.AchievementHub", "Steamworks.SteamUserStats" })
            {
                var stType = Il2Reflect.FindType(typeName)
                             ?? AppDomain.CurrentDomain.GetAssemblies().Select(a => { try { return a.GetType(typeName); } catch { return null; } }).FirstOrDefault(x => x != null);
                if (stType == null) continue;
                var mutNames = stType.GetMethods(AllDeclared)
                    .Select(m => m.Name)
                    .Distinct()
                    .Where(n => n.StartsWith("Unlock") || n.StartsWith("Grant") || n.StartsWith("Award") ||
                                n.StartsWith("SetAchievement") || n.StartsWith("IndicateAchievement") ||
                                n.StartsWith("Report") || n.StartsWith("StoreStats") || n.StartsWith("SetStat") ||
                                n.StartsWith("Increment") || n.StartsWith("Trigger"))
                    .ToList();
                foreach (string mn in mutNames)
                    PatchRegistry.PatchMethod("Save Firewall", "Block Steam achievements/stats in AI/Codex", stType, mn,
                        prefix: PatchRegistry.ResolveHandler(me, nameof(BlockInAiOrCodex_Prefix)), optional: true);
            }

            // 5. Vanilla Gauntlet Ghosts firewall (AI ghosts live strictly in CatMenu_AI_Vault/ai_ghosts/)
            foreach (string ghostTypeName in new[] { "TugOfWar.Ghosts.GhostRecorder", "TugOfWar.Ghosts.GhostRepository" })
            {
                var gt = Il2Reflect.FindType(ghostTypeName);
                if (gt == null) continue;
                foreach (var m in gt.GetMethods(AllDeclared).Where(m => !m.IsSpecialName && (m.Name.Contains("Save") || m.Name.Contains("Record") || m.Name.Contains("Upload") || m.Name.Contains("Write"))).Select(m => m.Name).Distinct())
                {
                    PatchRegistry.PatchMethod("Save Firewall", "Block vanilla Ghost writes in AI realm", gt, m,
                        prefix: PatchRegistry.ResolveHandler(me, nameof(BlockInAiOnly_Prefix)), optional: true);
                }
            }
        }

        private static bool RunSave_Save_Prefix(RunState __0)
        {
            if (EventsHistoryService.IsPreviewActive) return false;
            if (SaveRealmManager.Current == SaveRealm.AiIsolated)
            {
                try
                {
                    var target = __0 ?? RunContext.Run;
                    if (target != null)
                        AiVaultStore.WriteActiveRunJson(RunSave.ToJson(target));
                }
                catch (Exception e) { Plugin.LogWarn("SaveIsolationPatches.RunSave_Save", e); }
                return false; // NEVER touch human RunSave on disk!
            }
            return true;
        }

        private static bool RunSave_Load_Prefix(ref RunState __result)
        {
            if (SaveRealmManager.Current == SaveRealm.AiIsolated && !SaveRealmManager.BypassIsolationForHumanCheck)
            {
                string json = AiVaultStore.ReadActiveRunJson();
                __result = string.IsNullOrWhiteSpace(json) ? null : RunSave.FromJson(json, false);
                return false;
            }
            return true;
        }

        private static bool RunSave_Has_Prefix(ref bool __result)
        {
            if (SaveRealmManager.Current == SaveRealm.AiIsolated && !SaveRealmManager.BypassIsolationForHumanCheck)
            {
                __result = AiVaultStore.HasActiveRun();
                return false;
            }
            return true;
        }

        private static bool RunSave_Clear_Prefix()
        {
            if (EventsHistoryService.IsPreviewActive) return false;
            if (SaveRealmManager.Current == SaveRealm.AiIsolated)
            {
                AiVaultStore.DeleteActiveRun();
                return false; // Leave parked Human RunSave 100% intact!
            }
            return true;
        }

        private static bool RunSave_WriteSlot_Prefix(string __1)
        {
            if (EventsHistoryService.IsPreviewActive) return false;
            if (SaveRealmManager.Current == SaveRealm.AiIsolated)
            {
                if (!string.IsNullOrEmpty(__1))
                    AiVaultStore.WriteActiveRunJson(__1);
                return false;
            }
            return true;
        }

        private static bool RunSave_RestoreRaw_Prefix(string __0)
        {
            if (EventsHistoryService.IsPreviewActive) return false;
            if (SaveRealmManager.Current == SaveRealm.AiIsolated)
            {
                if (!string.IsNullOrEmpty(__0))
                    AiVaultStore.WriteActiveRunJson(__0);
                return false;
            }
            return true;
        }

        private static bool RunSave_ShareLive_Prefix() =>
            !EventsHistoryService.IsPreviewActive && SaveRealmManager.Current != SaveRealm.AiIsolated;

        private static bool RunTelemetry_LogRunEnd_Prefix(RunState run)
        {
            if (SaveRealmManager.Current != SaveRealm.AiIsolated)
                return true; // Human runs proceed (and modded human runs are moved in Postfix)

            try
            {
                var r = run ?? RunContext.Run;
                AiVaultStore.AppendAiChronicle(new AiChronicleEntry
                {
                    RunId = r?.RunId ?? ("ai_" + DateTime.UtcNow.Ticks),
                    ModelTag = SaveRealmManager.ActiveSessionTag,
                    PilotMode = SaveRealmManager.PilotMode.ToString(),
                    RaceId = RunContext.OwnRaceId,
                    Seed = r?.MapSeed ?? 0,
                    TrialLevel = RunContext.EffectiveTrialLevel,
                    FinalAct = r?.CurrentAct ?? 1,
                    FinalFloor = r?.CurrentFloor ?? 1,
                    Victory = r != null && r.StrongholdHP > 0f,
                    DurationSeconds = TimeRushService.Elapsed,
                    DecisionsTaken = SaveRealmManager.AiActionsExecutedInSession
                });
                AiVaultStore.DeleteActiveRun();
            }
            catch (Exception e) { Plugin.LogWarn("SaveIsolationPatches.LogAiRunEnd", e); }

            return false; // Skip vanilla RunTelemetry AND ChronicleCloud completely!
        }

        private static void RunTelemetry_LogRunEnd_Postfix(RunState run)
        {
            if (SaveRealmManager.Current == SaveRealm.Human)
                ChronicleIsolationService.AfterHumanRunLogged(run);
        }

        private static void ShowCodexBrowser_Prefix() => InstanceRegistry.IsCodexScreenOpen = true;

        private static void CodexReveal_Postfix(ref bool __result)
        {
            if (CheatsService.CodexRevealActive) __result = true;
        }

        private static bool MetaMutation_Prefix(MethodBase __originalMethod)
        {
            if (SaveRealmManager.Current == SaveRealm.AiIsolated || CheatsService.CodexRevealActive)
                return false;
            if (__originalMethod != null &&
                (__originalMethod.Name == "MarkTrialBeaten" || __originalMethod.Name == "MarkCoopTrialBeaten") &&
                TrialsService.ActiveModdedLevel > TrialsService.VanillaMax)
            {
                return false; // Modded Trial 11-13 wins never alter vanilla trial ladder unlocks
            }
            return true;
        }

        private static bool BlockInAiOrCodex_Prefix() =>
            SaveRealmManager.Current != SaveRealm.AiIsolated && !CheatsService.CodexRevealActive;

        private static bool BlockInAiOnly_Prefix() =>
            SaveRealmManager.Current != SaveRealm.AiIsolated;
    }
}
