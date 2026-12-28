using System;
using System.Collections.Generic;
using CatMenu.Core;

namespace CatMenu.ModApi
{
    public sealed class QaBatchRequest
    {
        public string SuiteName { get; set; } = "ModderRegressionSuite";
        public int RunCount { get; set; } = 10;
        public List<int> Seeds { get; set; } = new List<int>();
        public List<string> Races { get; set; } = new List<string> { "Bloomwarden", "IronConcord", "HollowChoir" };
        public int TrialLevel { get; set; } = 10;
        public List<string> ForcedConditions { get; set; } = new List<string>();
        public AiPilotMode PilotMode { get; set; } = AiPilotMode.StandaloneOnnx;
        public string OutputReportPath { get; set; } = "";
    }

    public sealed class QaAssertionFailure
    {
        public string AssertionId { get; set; } = "";
        public int Seed { get; set; }
        public int Act { get; set; }
        public int Floor { get; set; }
        public string Detail { get; set; } = "";
    }

    public sealed class QaBatchReport
    {
        public string SuiteName { get; set; } = "";
        public SaveRealm ExecutedInRealm { get; set; } = SaveRealm.AiIsolated;
        public int TotalRuns { get; set; }
        public int Victories { get; set; }
        public double WinRate => TotalRuns > 0 ? (double)Victories / TotalRuns : 0.0;
        public double MeanDurationSeconds { get; set; }
        public Dictionary<string, double> EntityWinDelta { get; set; } = new Dictionary<string, double>();
        public List<QaAssertionFailure> Failures { get; set; } = new List<QaAssertionFailure>();
        public string MarkdownSummary { get; set; } = "";
    }

    /// <summary>
    /// Public Modder QA &amp; AI Mechanics IR Extension SDK for third-party Procession Engine modders.
    /// All automated batch runs execute strictly inside SaveRealm.AiIsolated (CatMenu_AI_Vault/).
    /// </summary>
    public interface ICatMenuTestApi
    {
        string ApiVersion { get; }
        SaveRealm ActiveSaveRealm { get; }

        /// <summary>
        /// Attaches a custom 64-dim Mechanics IR vector or natural-language effect description to a custom
        /// card, building, relic, or battlefield condition ID so CatMenu's mod-invariant Relational + Mamba-2
        /// brain understands it on Frame 1 without retraining.
        /// </summary>
        void RegisterMechanicsHint(string entityId, string mechanicsSummary, float[] irOverride64 = null);

        /// <summary>
        /// Registers an invariant check evaluated at every decision tick and run completion during QA Harness runs.
        /// </summary>
        void RegisterQaAssertion(string assertionId, Func<string> checkReturningNullIfOk);

        bool TryGetMechanicsIr(string entityId, out float[] ir64);
        IReadOnlyList<QaAssertionFailure> EvaluateAssertions(int seed, int act, int floor);

        /// <summary>
        /// Executes an isolated batch playtest suite strictly inside SaveRealm.AiIsolated without touching human saves.
        /// </summary>
        QaBatchReport RunIsolatedBatchQa(QaBatchRequest request);
    }
}
