using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CatMenu.Core;
using HarmonyLib;

namespace CatMenu.Patches
{
    public sealed class PatchGroupHealth
    {
        public string Group { get; set; } = "";
        public string Label { get; set; } = "";
        public int InstalledCount { get; set; }
        public int FailedCount { get; set; }
        public string DiagnosticNote { get; set; } = "";
    }

    /// <summary>
    /// Ordered Harmony patch lifecycle coordinator and health registry displayed in Hotkeys &amp; Diag.
    /// </summary>
    public static class PatchRegistry
    {
        private const BindingFlags AllDeclared =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        public static readonly List<PatchGroupHealth> Health = new List<PatchGroupHealth>();
        private static Harmony _harmony;

        public static void ApplyAll(Harmony harmony)
        {
            _harmony = harmony;
            Health.Clear();

            // 1. Save-Realm Firewall MUST register first so every downstream hook respects SaveRealm.AiIsolated
            SaveIsolationPatches.Register();
            CombatPatches.Register();
            CoopAccordPatches.Register();
            ModesPatches.Register();
            TrialsAndLatticePatches.Register();
            AutomationPatches.Register();

            int ok = Health.Sum(h => h.InstalledCount);
            int fail = Health.Sum(h => h.FailedCount);
            Plugin.LogInfo($"[PatchRegistry] Installed {ok} Harmony hooks across {Health.Count} groups ({fail} failed).");
        }

        public static void PatchMethod(
            string group,
            string label,
            Type targetType,
            string methodName,
            MethodInfo prefix = null,
            MethodInfo postfix = null,
            Func<MethodInfo, bool> filter = null,
            bool optional = false)
        {
            var status = Health.FirstOrDefault(h => h.Group == group && h.Label == label);
            if (status == null)
            {
                status = new PatchGroupHealth { Group = group, Label = label };
                Health.Add(status);
            }

            if (targetType == null)
            {
                if (!optional)
                {
                    status.FailedCount++;
                    status.DiagnosticNote += $" [{methodName}: target type null]";
                }
                return;
            }

            try
            {
                var candidates = targetType.GetMethods(AllDeclared)
                    .Where(m => m.Name == methodName && (filter == null || filter(m)))
                    .ToList();

                if (candidates.Count == 0)
                {
                    if (!optional)
                    {
                        status.FailedCount++;
                        status.DiagnosticNote += $" [{targetType.Name}.{methodName}: not found]";
                    }
                    return;
                }

                foreach (var target in candidates)
                {
                    try
                    {
                        _harmony.Patch(
                            target,
                            prefix: prefix != null ? new HarmonyMethod(prefix) : null,
                            postfix: postfix != null ? new HarmonyMethod(postfix) : null);
                        status.InstalledCount++;
                    }
                    catch (Exception ex)
                    {
                        status.FailedCount++;
                        status.DiagnosticNote += $" [{methodName}: {ex.Message}]";
                        Plugin.LogWarn($"PatchRegistry({targetType.Name}.{methodName})", ex);
                    }
                }
            }
            catch (Exception ex)
            {
                status.FailedCount++;
                status.DiagnosticNote += $" [{methodName}: {ex.Message}]";
                Plugin.LogWarn($"PatchRegistry({methodName})", ex);
            }
        }

        public static MethodInfo ResolveHandler(Type patchHolder, string name) =>
            patchHolder.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
    }
}
