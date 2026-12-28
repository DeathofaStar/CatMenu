using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CatMenu.Core;
using CatMenu.GameBridge;
using TugOfWar.Cards;

namespace CatMenu.AI
{
    public sealed class ScoredCandidateAction
    {
        public FactoredAction Action;
        public float Score;
        public float Prior;
        public float DeltaWinPct;
        public string Label = "";
        public string CausalWhy = "";
    }

    /// <summary>
    /// Combinatorial Accord / Yard placement &amp; combat solver used both for standalone zero-latency fallback
    /// and for BC/DAgger demonstration generation via DemoRecorder.
    /// Scores Accord synergy deltas + Permanent +15% Haste column alignment + Stronghold turret splash arcs
    /// + Carrion Walker building-hunter lane shielding + Belt expiry urgency (time_to_expiry &lt; 1.8s).
    /// </summary>
    public static class HeuristicPilot
    {
        public static List<ScoredCandidateAction> RankCandidates(
            FullGameObservation obs,
            FactoredLegalMasks masks,
            float[] steeringBias3 = null,
            int topK = 5)
        {
            var candidates = new List<ScoredCandidateAction>();
            if (obs == null || masks == null)
                return candidates;

            float steerAggro = steeringBias3 != null && steeringBias3.Length > 0 ? steeringBias3[0] : 0f;
            float steerHaste = steeringBias3 != null && steeringBias3.Length > 1 ? steeringBias3[1] : 0f;
            float steerWall = steeringBias3 != null && steeringBias3.Length > 2 ? steeringBias3[2] : 0f;

            if (obs.Phase == CampaignPhase.Combat)
            {
                // Baseline Wait candidate
                candidates.Add(new ScoredCandidateAction
                {
                    Action = new FactoredAction(AiVerb.Wait, 0, FactoredLegalMasks.UntargetedIndex),
                    Score = 0.25f,
                    Label = "Bank Supply (Wait)",
                    CausalWhy = "Conserve supply for higher-synergy Accord placement or emergency defense"
                });

                // Compute per-lane threat urgency & Carrion Walker presence
                float[] laneThreat = new float[4];
                bool[] laneHasCarrion = new bool[4];
                for (int l = 0; l < 4; l++)
                {
                    for (int b = 0; b < 16; b++)
                    {
                        int idx = ((l * 16) + b) * FullGameObservation.LaneC;
                        float prox = 1f - (b / 15f);
                        laneThreat[l] += obs.Lanes[idx + 6] * (0.4f + prox);
                        if (obs.Lanes[idx + 15] > 0.01f) laneHasCarrion[l] = true;
                    }
                }

                var yard = obs.YardSnap;
                foreach (var tok in obs.TokenRecords)
                {
                    if (!tok.Affordable) continue;

                    if (tok.Kind == AiEntityKind.BeltCard)
                    {
                        bool urgent = tok.TimeToExpiry < 1.8f;
                        float urgencyBonus = urgent ? 2.4f : Math.Max(0f, (4.5f - tok.TimeToExpiry) * 0.25f);
                        float effScore = 0.9f + urgencyBonus + steerAggro * 0.35f - (tok.Cost * 0.04f);

                        if (tok.Targeting == TargetingMode.None &&
                            masks.IsLegal(AiVerb.PlayCard, tok.Index, FactoredLegalMasks.UntargetedIndex))
                        {
                            candidates.Add(new ScoredCandidateAction
                            {
                                Action = new FactoredAction(AiVerb.PlayCard, tok.Index, FactoredLegalMasks.UntargetedIndex),
                                Score = effScore,
                                Label = $"Play {tok.DisplayName}",
                                CausalWhy = urgent ? $"Belt expiry < 1.8s ({tok.TimeToExpiry:0.1}s left)" : "Positive tempo untargeted card"
                            });
                        }
                        else if (tok.Targeting == TargetingMode.Lane)
                        {
                            for (int l = 0; l < 4; l++)
                            {
                                int tgt = FactoredLegalMasks.LaneTargetOffset + l;
                                if (!masks.IsLegal(AiVerb.PlayCard, tok.Index, tgt)) continue;
                                float sc = effScore + laneThreat[l] * 0.8f + (laneHasCarrion[l] ? 0.9f : 0f);
                                candidates.Add(new ScoredCandidateAction
                                {
                                    Action = new FactoredAction(AiVerb.PlayCard, tok.Index, tgt),
                                    Score = sc,
                                    Label = $"Play {tok.DisplayName} -> Lane {l + 1}",
                                    CausalWhy = laneHasCarrion[l]
                                        ? $"Intercept Carrion Walker building-hunter in Lane {l + 1}"
                                        : (urgent ? $"Belt expiry urgency ({tok.TimeToExpiry:0.1}s)" : $"Highest pressure lane ({laneThreat[l]:0.00})")
                                });
                            }
                        }
                    }
                    else if (tok.Kind == AiEntityKind.CodexBuildable && yard?.TileKind != null)
                    {
                        for (int y = 0; y < Math.Min(6, yard.Height); y++)
                        {
                            for (int x = 0; x < Math.Min(12, yard.Width); x++)
                            {
                                int tgt = y * 12 + x;
                                if (!masks.IsLegal(AiVerb.PlaceBuilding, tok.Index, tgt)) continue;

                                int accordNeighbors = CountDistinctAdjacentBuildings(yard, x, y, tok.EntityId);
                                bool onHaste = yard.PermanentHasteColumn != null && yard.PermanentHasteColumn[x, y];
                                bool inTurretArc = x <= 4;
                                int laneIdx = Math.Clamp(y / 2, 0, 3);
                                bool exposedToCarrion = laneHasCarrion[laneIdx] && x >= 7;

                                float sc = 1.0f
                                           + accordNeighbors * 1.15f
                                           + (onHaste ? 0.85f + steerHaste * 0.6f : 0f)
                                           + (inTurretArc ? 0.35f : 0f)
                                           - (exposedToCarrion ? 1.1f : 0f);

                                var tags = new List<string>();
                                if (accordNeighbors > 0) tags.Add($"+{accordNeighbors} Accord link(s)");
                                if (onHaste) tags.Add("Permanent +15% Haste col");
                                if (inTurretArc) tags.Add("Stronghold turret cover");
                                if (exposedToCarrion) tags.Add("Carrion risk penalty");

                                candidates.Add(new ScoredCandidateAction
                                {
                                    Action = new FactoredAction(AiVerb.PlaceBuilding, tok.Index, tgt),
                                    Score = sc,
                                    Label = $"Build {tok.DisplayName} @ ({x},{y})",
                                    CausalWhy = tags.Count > 0 ? string.Join(" · ", tags) : "Open yard expansion"
                                });
                            }
                        }
                    }
                    else if (tok.Kind == AiEntityKind.WallButton && yard?.TileKind != null)
                    {
                        for (int y = 0; y < Math.Min(6, yard.Height); y++)
                        {
                            int laneIdx = Math.Clamp(y / 2, 0, 3);
                            if (!laneHasCarrion[laneIdx] && laneThreat[laneIdx] < 0.8f && steerWall <= 0.1f)
                                continue;
                            int frontX = Math.Min(11, yard.Width - 2);
                            int tgt = y * 12 + frontX;
                            if (!masks.IsLegal(AiVerb.PlaceWall, tok.Index, tgt)) continue;
                            float sc = 0.7f + (laneHasCarrion[laneIdx] ? 1.6f : 0f) + laneThreat[laneIdx] * 0.5f + steerWall * 0.8f;
                            candidates.Add(new ScoredCandidateAction
                            {
                                Action = new FactoredAction(AiVerb.PlaceWall, tok.Index, tgt),
                                Score = sc,
                                Label = $"Place Wall @ ({frontX},{y})",
                                CausalWhy = laneHasCarrion[laneIdx] ? "Shield buildings from Carrion Walker" : "Stabilize threatened front"
                            });
                        }
                    }
                }
            }
            else
            {
                for (int v = 0; v < FactoredLegalMasks.NumVerbs; v++)
                {
                    if (masks.VerbMask[v] == 0) continue;
                    var verb = (AiVerb)v;
                    for (int s = 0; s < Math.Max(1, obs.TokenRecords.Count); s++)
                    {
                        if (!masks.IsLegal(verb, s, FactoredLegalMasks.UntargetedIndex)) continue;
                        string name = s < obs.TokenRecords.Count ? obs.TokenRecords[s].DisplayName : verb.ToString();
                        float sc = 1.0f + (name.IndexOf("Workshop", StringComparison.OrdinalIgnoreCase) >= 0 ? 0.35f : 0f)
                                        + (name.IndexOf("Elite", StringComparison.OrdinalIgnoreCase) >= 0 ? 0.2f * steerAggro : 0f);
                        candidates.Add(new ScoredCandidateAction
                        {
                            Action = new FactoredAction(verb, s, FactoredLegalMasks.UntargetedIndex),
                            Score = sc,
                            Label = $"{verb}: {name}",
                            CausalWhy = "Highest expected run value transition"
                        });
                    }
                }
            }

            candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
            if (candidates.Count > topK)
                candidates.RemoveRange(topK, candidates.Count - topK);

            // Softmax priors & estimated DeltaWinPct relative to runner-up / baseline
            if (candidates.Count > 0)
            {
                float maxS = candidates[0].Score;
                double sumExp = 0.0;
                foreach (var c in candidates) sumExp += Math.Exp(c.Score - maxS);
                float baseScore = candidates.Count > 1 ? candidates[1].Score : 0.25f;
                foreach (var c in candidates)
                {
                    c.Prior = (float)(Math.Exp(c.Score - maxS) / Math.Max(1e-6, sumExp));
                    c.DeltaWinPct = (float)Math.Clamp((c.Score - baseScore) * 4.2, -25.0, 25.0);
                }
            }

            return candidates;
        }

        private static int CountDistinctAdjacentBuildings(YardSnapshot yard, int x, int y, string selfId)
        {
            var seen = new HashSet<string>();
            void Check(int nx, int ny)
            {
                if (nx < 0 || ny < 0 || nx >= yard.Width || ny >= yard.Height) return;
                if (yard.TileKind[nx, ny] == 3)
                {
                    string occ = yard.OccupantId[nx, ny] ?? "";
                    if (occ.Length > 0 && occ != selfId) seen.Add(occ);
                }
            }
            Check(x - 1, y); Check(x + 1, y); Check(x, y - 1); Check(x, y + 1);
            return seen.Count;
        }
    }

    /// <summary>
    /// Streams (obs, legal_mask, chosen_action, reward, done) binary demonstration trajectories
    /// strictly into CatMenu_AI_Vault/demos/ for Behavioral Cloning &amp; DAgger warm-start.
    /// </summary>
    public sealed class DemoRecorder : IDisposable
    {
        private const uint DemoMagic = 0x434D444D; // "CMDM"
        private BinaryWriter _writer;
        public string ActiveFilePath { get; private set; } = "";
        public int FramesRecorded { get; private set; }

        public void StartSession(string tag = "heuristic")
        {
            StopSession();
            AiVaultStore.EnsureDirectories();
            string fname = $"demo_{tag}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.bin";
            ActiveFilePath = Path.Combine(AiVaultStore.DemosDir, fname);
            var fs = new FileStream(ActiveFilePath, FileMode.Create, FileAccess.Write, FileShare.Read);
            _writer = new BinaryWriter(fs);
            _writer.Write(DemoMagic);
            _writer.Write(1u); // format version 1
            FramesRecorded = 0;
        }

        public void RecordStep(FullGameObservation obs, FactoredLegalMasks masks, FactoredAction action, float reward, bool done)
        {
            if (_writer == null || obs == null || masks == null) return;
            foreach (float v in obs.Global) _writer.Write(v);
            _writer.Write(masks.VerbMask);
            _writer.Write((int)action.Verb);
            _writer.Write(action.SourceIndex);
            _writer.Write(action.TargetIndex);
            _writer.Write(reward);
            _writer.Write(done ? (byte)1 : (byte)0);
            FramesRecorded++;
        }

        public void StopSession()
        {
            try { _writer?.Flush(); _writer?.Dispose(); }
            catch { }
            _writer = null;
        }

        public void Dispose() => StopSession();
    }
}
