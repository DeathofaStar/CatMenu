using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using CatMenu.Core;
using CatMenu.GameBridge;

namespace CatMenu.AI
{
    public sealed class CandidateThoughtDto
    {
        public int Rank { get; set; }
        public string Action { get; set; } = "";
        public int Verb { get; set; }
        public int Source { get; set; }
        public int Target { get; set; }
        public float Prior { get; set; }
        public float Visits { get; set; }
        public float QValue { get; set; }
        public float DeltaWinPct { get; set; }
        public string Forecast3s { get; set; } = "";
        public string Forecast10s { get; set; } = "";
        public List<string> CausalTags { get; set; } = new List<string>();
    }

    public sealed class CognitiveFrameDto
    {
        public long TickId { get; set; }
        public string TimestampUtc { get; set; } = "";
        public string SaveRealm { get; set; } = "Human";
        public string PilotMode { get; set; } = "CoachOnly";
        public string Phase { get; set; } = "MainMenu";
        public string TacticalHeadline { get; set; } = "Prowling · Ready";
        public string SituationDigest { get; set; } = "";
        public float PWinFight { get; set; } = 0.5f;
        public float PWinRun { get; set; } = 0.5f;
        public float CvarKeepHp { get; set; } = 100f;
        public float PredClearTimeSec { get; set; } = 45f;
        public int Act { get; set; }
        public int Floor { get; set; }
        public int TrialLevel { get; set; }
        public int RealGold { get; set; }
        public float Supply { get; set; }
        public string ActiveBasaltModel { get; set; } = "offline-local";
        public string ActiveSteeringDirective { get; set; } = "";
        public List<CandidateThoughtDto> TopCandidates { get; set; } = new List<CandidateThoughtDto>();
        public List<CognitiveFrameDto> RecentHistory { get; set; }
    }

    public sealed class CognitiveControlPayload
    {
        public long CommandSeq { get; set; }
        public string Command { get; set; } = ""; // pause, resume, step_once, mode_overdrive, mode_onnx, mode_heuristic, mode_coach_only
        public string DirectiveText { get; set; } = "";
        public List<int> BoostVerbs { get; set; } = new List<int>();
        public List<string> BoostKeywords { get; set; } = new List<string>();
        public List<string> ForbidKeywords { get; set; } = new List<string>();
        public float[] SteeringVector3 { get; set; } = new float[3];
        public double ExpiresAtUnixSec { get; set; }
        public int RemainingNodesTtl { get; set; }
        public List<string> Breakpoints { get; set; } = new List<string>();
        public string LatestAssistantReply { get; set; } = "";
    }

    /// <summary>
    /// Publishes atomic temp-write-rename Cognitive Frames (with 32-tick history ring) to
    /// /dev/shm/catmenu_cognitive_&lt;instance&gt;.json and reads incoming OpenCode / In-Game Chat
    /// steering directives &amp; conditional breakpoints from /dev/shm/catmenu_ctrl_&lt;instance&gt;.json.
    /// </summary>
    public static class CognitiveTelemetryHub
    {
        public const int HistoryRingCapacity = 32;

        private static readonly LinkedList<CognitiveFrameDto> HistoryRing = new LinkedList<CognitiveFrameDto>();
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        private static long _tickCounter;
        private static long _lastAppliedControlSeq;
        private static DateTime _lastCtrlWriteTimeUtc;
        private static float _nextPublishAt;
        private static float _nextPollCtrlAt;

        public static CognitiveFrameDto LatestFrame { get; private set; } = new CognitiveFrameDto();
        public static CognitiveControlPayload ActiveControl { get; private set; } = new CognitiveControlPayload();
        public static bool IsPausedByBreakpointOrUser { get; set; }
        public static bool StepOnceRequested { get; set; }

        public static string InstanceId => CatMenuConfig.ShmWorkerName?.Value ?? "0";
        public static string CognitiveJsonPath => ShmRingBuffer.ResolveShmFilePath("catmenu_cognitive", InstanceId) + ".json";
        public static string ControlJsonPath => ShmRingBuffer.ResolveShmFilePath("catmenu_ctrl", InstanceId) + ".json";

        public static float[] GetActiveSteeringVector()
        {
            if (ActiveControl == null) return new float[3];
            double nowUnix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
            if (ActiveControl.ExpiresAtUnixSec > 0 && nowUnix > ActiveControl.ExpiresAtUnixSec)
            {
                ActiveControl.DirectiveText = "";
                ActiveControl.SteeringVector3 = new float[3];
                return ActiveControl.SteeringVector3;
            }
            return ActiveControl.SteeringVector3 ?? new float[3];
        }

        public static void PublishFrame(
            FullGameObservation obs,
            IReadOnlyList<ScoredCandidateAction> rankedCandidates,
            float pWinFight,
            float pWinRun,
            float cvarKeepHp,
            float predClearSec,
            string headlineOverride = null)
        {
            float now = InstanceRegistry.Clock;
            if (now < _nextPublishAt) return;
            _nextPublishAt = now + 0.12f;

            _tickCounter++;
            var cands = new List<CandidateThoughtDto>();
            if (rankedCandidates != null)
            {
                for (int i = 0; i < Math.Min(5, rankedCandidates.Count); i++)
                {
                    var rc = rankedCandidates[i];
                    cands.Add(new CandidateThoughtDto
                    {
                        Rank = i + 1,
                        Action = rc.Label,
                        Verb = (int)rc.Action.Verb,
                        Source = rc.Action.SourceIndex,
                        Target = rc.Action.TargetIndex,
                        Prior = rc.Prior,
                        Visits = Math.Max(1f, (float)Math.Round(rc.Prior * 32f)),
                        QValue = (float)Math.Clamp(pWinFight + rc.DeltaWinPct * 0.01, 0.0, 1.0),
                        DeltaWinPct = rc.DeltaWinPct,
                        Forecast3s = $"Front +{rc.DeltaWinPct * 0.18f:+0.0;-0.0;0.0} tiles, Keep ΔHP 0",
                        Forecast10s = $"Supply vel +{(rc.Action.Verb == AiVerb.PlaceBuilding ? 0.6f : 0.1f):0.1}/s",
                        CausalTags = string.IsNullOrEmpty(rc.CausalWhy)
                            ? new List<string>()
                            : rc.CausalWhy.Split('·').Select(s => s.Trim()).ToList()
                    });
                }
            }

            string headline = !string.IsNullOrWhiteSpace(headlineOverride)
                ? headlineOverride
                : BuildCatTacticalHeadline(obs, cands, pWinFight);

            var frame = new CognitiveFrameDto
            {
                TickId = _tickCounter,
                TimestampUtc = DateTime.UtcNow.ToString("O"),
                SaveRealm = SaveRealmManager.Current.ToString(),
                PilotMode = SaveRealmManager.PilotMode.ToString(),
                Phase = (obs?.Phase ?? CampaignPhase.MainMenu).ToString(),
                TacticalHeadline = headline,
                SituationDigest = RunContext.BuildStatusLine(),
                PWinFight = Math.Clamp(pWinFight, 0f, 1f),
                PWinRun = Math.Clamp(pWinRun, 0f, 1f),
                CvarKeepHp = cvarKeepHp,
                PredClearTimeSec = predClearSec,
                Act = RunContext.CurrentAct,
                Floor = RunContext.CurrentFloor,
                TrialLevel = RunContext.EffectiveTrialLevel,
                RealGold = RunContext.RealGold,
                Supply = RunContext.FightSupply,
                ActiveSteeringDirective = ActiveControl?.DirectiveText ?? "",
                TopCandidates = cands
            };

            LatestFrame = frame;
            HistoryRing.AddLast(CloneWithoutNestedHistory(frame));
            while (HistoryRing.Count > HistoryRingCapacity)
                HistoryRing.RemoveFirst();

            frame.RecentHistory = HistoryRing.ToList();

            try
            {
                string json = JsonSerializer.Serialize(frame, JsonOpts);
                AiVaultStore.AtomicWriteText(CognitiveJsonPath, json);
            }
            catch (Exception e) { Plugin.LogWarn("CognitiveTelemetryHub.PublishFrame", e); }
        }

        public static void PollIncomingControls()
        {
            float now = InstanceRegistry.Clock;
            if (now < _nextPollCtrlAt) return;
            _nextPollCtrlAt = now + 0.1f;

            string path = ControlJsonPath;
            try
            {
                if (!File.Exists(path)) return;
                DateTime mtime = File.GetLastWriteTimeUtc(path);
                if (mtime <= _lastCtrlWriteTimeUtc) return;
                _lastCtrlWriteTimeUtc = mtime;

                var ctrl = JsonSerializer.Deserialize<CognitiveControlPayload>(File.ReadAllText(path, Encoding.UTF8), JsonOpts);
                if (ctrl == null || ctrl.CommandSeq <= _lastAppliedControlSeq) return;
                _lastAppliedControlSeq = ctrl.CommandSeq;
                ApplyControlPayload(ctrl);
            }
            catch { }
        }

        public static void ApplyControlPayload(CognitiveControlPayload ctrl)
        {
            if (ctrl == null) return;
            ActiveControl = ctrl;
            string cmd = (ctrl.Command ?? "").Trim().ToLowerInvariant();
            switch (cmd)
            {
                case "pause":
                    IsPausedByBreakpointOrUser = true;
                    ToastBus.Push("AI Pilot paused by OpenCode / Coach control.");
                    break;
                case "resume":
                    IsPausedByBreakpointOrUser = false;
                    ToastBus.Push("AI Pilot resumed.");
                    break;
                case "step_once":
                    IsPausedByBreakpointOrUser = true;
                    StepOnceRequested = true;
                    break;
                case "mode_overdrive":
                    SaveRealmManager.SetPilotMode(AiPilotMode.Overdrive, out string m1);
                    ToastBus.Push(m1);
                    break;
                case "mode_onnx":
                    SaveRealmManager.SetPilotMode(AiPilotMode.StandaloneOnnx, out string m2);
                    ToastBus.Push(m2);
                    break;
                case "mode_heuristic":
                    SaveRealmManager.SetPilotMode(AiPilotMode.HeuristicPilot, out string m3);
                    ToastBus.Push(m3);
                    break;
                case "mode_coach_only":
                    SaveRealmManager.SetPilotMode(AiPilotMode.CoachOnly, out string m4);
                    ToastBus.Push(m4);
                    break;
            }

            if (!string.IsNullOrWhiteSpace(ctrl.DirectiveText))
                ToastBus.Push($"=^･^= Coach Steering: \"{ctrl.DirectiveText}\"");
        }

        public static bool ShouldTripBreakpoint(CampaignPhase phase, float pWinFight)
        {
            var bps = ActiveControl?.Breakpoints;
            if (bps == null || bps.Count == 0) return false;
            foreach (string bp in bps)
            {
                if (string.IsNullOrWhiteSpace(bp)) continue;
                if (bp.Equals("AnomalyScreen", StringComparison.OrdinalIgnoreCase) && phase == CampaignPhase.Anomaly) return true;
                if (bp.Equals("BazaarScreen", StringComparison.OrdinalIgnoreCase) && phase == CampaignPhase.Bazaar) return true;
                if (bp.StartsWith("WinProbBelow:", StringComparison.OrdinalIgnoreCase) &&
                    float.TryParse(bp.Substring("WinProbBelow:".Length), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float thresh) &&
                    pWinFight < thresh)
                    return true;
            }
            return false;
        }

        private static string BuildCatTacticalHeadline(FullGameObservation obs, List<CandidateThoughtDto> cands, float pWin)
        {
            if (obs != null)
            {
                foreach (var t in obs.TokenRecords)
                {
                    if (t.Kind == AiEntityKind.LaneThreatCluster && t.EntityId.Contains("carrion"))
                        return $"Danger Whiskers · Carrion Walker Lane {t.Lane + 1}";
                }
            }
            if (cands.Count > 0 && cands[0].CausalTags.Any(x => x.Contains("Accord")))
                return $"Purrfect Accord Line {cands[0].DeltaWinPct:+0.0;-0.0}%";
            return $"Prowling · {pWin * 100f:0.0}% Win";
        }

        private static CognitiveFrameDto CloneWithoutNestedHistory(CognitiveFrameDto src) => new CognitiveFrameDto
        {
            TickId = src.TickId,
            TimestampUtc = src.TimestampUtc,
            SaveRealm = src.SaveRealm,
            PilotMode = src.PilotMode,
            Phase = src.Phase,
            TacticalHeadline = src.TacticalHeadline,
            SituationDigest = src.SituationDigest,
            PWinFight = src.PWinFight,
            PWinRun = src.PWinRun,
            CvarKeepHp = src.CvarKeepHp,
            PredClearTimeSec = src.PredClearTimeSec,
            Act = src.Act,
            Floor = src.Floor,
            TrialLevel = src.TrialLevel,
            RealGold = src.RealGold,
            Supply = src.Supply,
            ActiveBasaltModel = src.ActiveBasaltModel,
            ActiveSteeringDirective = src.ActiveSteeringDirective,
            TopCandidates = src.TopCandidates
        };
    }
}
