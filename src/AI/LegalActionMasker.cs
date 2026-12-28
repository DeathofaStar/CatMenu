using System;
using System.Collections.Generic;
using CatMenu.GameBridge;
using TugOfWar.Buildings;
using TugOfWar.Cards;

namespace CatMenu.AI
{
    public enum AiVerb : int
    {
        Wait = 0,
        PlayCard = 1,
        PlaceBuilding = 2,
        PlaceWall = 3,
        ClearRubble = 4,
        CampaignSelectOption = 5,
        MapChooseNode = 6,
        BazaarBuy = 7,
        BazaarRemoveCard = 8,
        BazaarRerollOrLeave = 9,
        WorkshopEtch = 10,
        WorkshopAction = 11,
        HearthOrShrineChoice = 12,
        AnomalyOrSubPickerChoice = 13,
        LatticeInvest = 14,
        RunLifecycle = 15
    }

    public sealed class FactoredLegalMasks
    {
        public const int NumVerbs = 16;
        public const int NumSources = FullGameObservation.MaxEntities; // 96
        public const int NumTargets = 88; // 0..71 yard 12x6, 72..75 lanes 0..3, 76..79 friendly focus, 80..83 enemy focus, 84..86 sub-choice, 87 untargeted
        public const int YardTargets = 72;
        public const int LaneTargetOffset = 72;
        public const int FriendlyClusterOffset = 76;
        public const int EnemyClusterOffset = 80;
        public const int SubChoiceOffset = 84;
        public const int UntargetedIndex = 87;

        public readonly byte[] VerbMask = new byte[NumVerbs];
        public readonly byte[] SrcMask = new byte[NumVerbs * NumSources];
        public readonly byte[] TgtMask = new byte[NumVerbs * NumTargets];
        public readonly byte[] SrcYardMask = new byte[NumSources * YardTargets];

        public void Enable(AiVerb verb, int src, int tgt)
        {
            int v = (int)verb;
            VerbMask[v] = 1;
            if (src >= 0 && src < NumSources) SrcMask[v * NumSources + src] = 1;
            if (tgt >= 0 && tgt < NumTargets) TgtMask[v * NumTargets + tgt] = 1;
            if (src >= 0 && src < NumSources && tgt >= 0 && tgt < YardTargets)
                SrcYardMask[src * YardTargets + tgt] = 1;
        }

        public bool IsLegal(AiVerb verb, int src, int tgt)
        {
            int v = (int)verb;
            if (v < 0 || v >= NumVerbs || src < 0 || src >= NumSources || tgt < 0 || tgt >= NumTargets)
                return false;
            if (VerbMask[v] == 0 || SrcMask[v * NumSources + src] == 0 || TgtMask[v * NumTargets + tgt] == 0)
                return false;
            if ((verb == AiVerb.PlaceBuilding || verb == AiVerb.WorkshopEtch) && tgt < YardTargets)
                return SrcYardMask[src * YardTargets + tgt] != 0;
            return true;
        }
    }

    public readonly struct FactoredAction
    {
        public readonly AiVerb Verb;
        public readonly int SourceIndex;
        public readonly int TargetIndex;

        public FactoredAction(AiVerb verb, int src, int tgt)
        {
            Verb = verb;
            SourceIndex = src;
            TargetIndex = tgt;
        }

        public (int x, int y) DecodeYardTile() => (TargetIndex % 12, TargetIndex / 12);
        public int DecodeLane() => TargetIndex >= 72 && TargetIndex < 76 ? TargetIndex - 72 : Math.Clamp(TargetIndex % 4, 0, 3);
        public override string ToString() => $"{Verb}(src={SourceIndex}, tgt={TargetIndex})";
    }

    /// <summary>
    /// Computes exact factored legal action masks across all 16 verbs, 96 entity sources, and 88 spatial/pointer targets
    /// covering both live Combat and all 14 Campaign screens.
    /// </summary>
    public static class LegalActionMasker
    {
        public static FactoredLegalMasks Compute(FullGameObservation obs)
        {
            var masks = new FactoredLegalMasks();
            if (obs == null)
            {
                masks.Enable(AiVerb.Wait, 0, FactoredLegalMasks.UntargetedIndex);
                return masks;
            }

            if (obs.Phase == CampaignPhase.Combat)
            {
                // Wait is always legal in real-time combat (e.g. banking supply for a high-impact Accord building or wall)
                masks.Enable(AiVerb.Wait, 0, FactoredLegalMasks.UntargetedIndex);
                var activeLanes = BattleBridge.ActiveLanes();
                var yard = obs.YardSnap;

                foreach (var tok in obs.TokenRecords)
                {
                    if (!tok.Affordable) continue;

                    if (tok.Kind == AiEntityKind.BeltCard)
                    {
                        switch (tok.Targeting)
                        {
                            case TargetingMode.None:
                                masks.Enable(AiVerb.PlayCard, tok.Index, FactoredLegalMasks.UntargetedIndex);
                                break;
                            case TargetingMode.Lane:
                                foreach (int lane in activeLanes)
                                    masks.Enable(AiVerb.PlayCard, tok.Index, FactoredLegalMasks.LaneTargetOffset + Math.Clamp(lane, 0, 3));
                                break;
                            case TargetingMode.Tile:
                                for (int y = 0; y < 6; y++)
                                    for (int x = 0; x < 12; x++)
                                        masks.Enable(AiVerb.PlayCard, tok.Index, y * 12 + x);
                                break;
                            case TargetingMode.Building:
                            {
                                bool hasFriendly = BattleBridge.HasTargetableBuilding(friendly: true);
                                bool hasEnemy = BattleBridge.HasTargetableBuilding(friendly: false);
                                foreach (int lane in activeLanes)
                                {
                                    int clamped = Math.Clamp(lane, 0, 3);
                                    if (hasFriendly || !hasEnemy)
                                        masks.Enable(AiVerb.PlayCard, tok.Index, FactoredLegalMasks.FriendlyClusterOffset + clamped);
                                    if (hasEnemy)
                                        masks.Enable(AiVerb.PlayCard, tok.Index, FactoredLegalMasks.EnemyClusterOffset + clamped);
                                }
                                break;
                            }
                            case TargetingMode.Unit:
                            {
                                foreach (int lane in activeLanes)
                                {
                                    int clamped = Math.Clamp(lane, 0, 3);
                                    bool hasFriendly = BattleBridge.HasTargetableUnit(clamped, friendly: true);
                                    bool hasEnemy = BattleBridge.HasTargetableUnit(clamped, friendly: false);
                                    if (hasFriendly)
                                        masks.Enable(AiVerb.PlayCard, tok.Index, FactoredLegalMasks.FriendlyClusterOffset + clamped);
                                    if (hasEnemy || !hasFriendly)
                                        masks.Enable(AiVerb.PlayCard, tok.Index, FactoredLegalMasks.EnemyClusterOffset + clamped);
                                }
                                break;
                            }
                        }
                    }
                    else if (tok.Kind == AiEntityKind.CodexBuildable && yard?.TileKind != null)
                    {
                        var def = tok.NativeRef as BuildingDefinition;
                        int maxW = Math.Min(12, yard.Width);
                        int maxH = Math.Min(6, yard.Height);
                        for (int y = 0; y < maxH; y++)
                        {
                            for (int x = 0; x < maxW; x++)
                            {
                                bool fits = def != null
                                    ? NativeAutoPilotBridge.ValidateSimPlacement(RunContext.Fight, def, x, y)
                                    : (x + tok.Width <= maxW && y + tok.Height <= maxH && yard.TileKind[x, y] == 1);
                                if (fits)
                                    masks.Enable(AiVerb.PlaceBuilding, tok.Index, y * 12 + x);
                            }
                        }
                    }
                    else if (tok.Kind == AiEntityKind.WallButton && yard?.TileKind != null)
                    {
                        int maxW = Math.Min(12, yard.Width);
                        int maxH = Math.Min(6, yard.Height);
                        for (int y = 0; y < maxH; y++)
                            for (int x = 0; x < maxW; x++)
                                if (yard.TileKind[x, y] == 1)
                                    masks.Enable(AiVerb.PlaceWall, tok.Index, y * 12 + x);
                    }
                }

                // Rubble clearing targets
                if (yard?.TileKind != null)
                {
                    int maxW = Math.Min(12, yard.Width);
                    int maxH = Math.Min(6, yard.Height);
                    for (int y = 0; y < maxH; y++)
                        for (int x = 0; x < maxW; x++)
                            if (yard.TileKind[x, y] == 4)
                                masks.Enable(AiVerb.ClearRubble, 0, y * 12 + x);
                }
            }
            else
            {
                AiVerb phaseVerb = obs.Phase switch
                {
                    CampaignPhase.Map => AiVerb.MapChooseNode,
                    CampaignPhase.Bazaar => AiVerb.BazaarBuy,
                    CampaignPhase.Workshop => AiVerb.WorkshopAction,
                    CampaignPhase.Hearth => AiVerb.HearthOrShrineChoice,
                    CampaignPhase.RelicShrine => AiVerb.HearthOrShrineChoice,
                    CampaignPhase.Anomaly => AiVerb.AnomalyOrSubPickerChoice,
                    CampaignPhase.Lattice => AiVerb.LatticeInvest,
                    CampaignPhase.MainMenu => AiVerb.RunLifecycle,
                    CampaignPhase.EndOfRun => AiVerb.RunLifecycle,
                    _ => AiVerb.CampaignSelectOption
                };

                bool anyAdded = false;
                foreach (var tok in obs.TokenRecords)
                {
                    if (tok.Kind != AiEntityKind.CampaignChoice || !tok.Affordable) continue;
                    masks.Enable(phaseVerb, tok.Index, FactoredLegalMasks.UntargetedIndex);
                    anyAdded = true;
                }

                if (!anyAdded)
                    masks.Enable(AiVerb.Wait, 0, FactoredLegalMasks.UntargetedIndex);
            }

            return masks;
        }
    }
}
