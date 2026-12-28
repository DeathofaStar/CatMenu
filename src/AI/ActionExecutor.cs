using System;
using CatMenu.Core;
using CatMenu.Features;
using CatMenu.GameBridge;
using TugOfWar.Bootstrap;
using TugOfWar.Buildings;

namespace CatMenu.AI
{
    /// <summary>
    /// Deterministic factored action dispatcher across Combat and all 14 Campaign screens,
    /// paired with ModalWatchdog auto-recovery.
    /// Hard-gated by SaveRealmManager.AssertAndRecordAiAction so 0 AI actions ever execute in SaveRealm.Human.
    /// </summary>
    public static class ActionExecutor
    {
        public static BridgeResult<string> Execute(FullGameObservation obs, FactoredLegalMasks masks, FactoredAction action)
        {
            // Core Invariant #2: Never execute >= 1 AI action in SaveRealm.Human!
            SaveRealmManager.AssertAndRecordAiAction(action.ToString());

            if (obs == null || masks == null || !masks.IsLegal(action.Verb, action.SourceIndex, action.TargetIndex))
                return BridgeResult<string>.Fail($"Illegal or stale action masked out: {action}", "ERR_ILLEGAL_ACTION");

            var srcToken = action.SourceIndex >= 0 && action.SourceIndex < obs.TokenRecords.Count
                ? obs.TokenRecords[action.SourceIndex]
                : null;

            switch (action.Verb)
            {
                case AiVerb.Wait:
                    ModalWatchdog.CheckAndRecoverIfStuck();
                    return BridgeResult<string>.Success("Wait", "Held supply / waited one decision tick.");

                case AiVerb.PlayCard:
                {
                    if (!(srcToken?.NativeRef is BeltCardSnapshot beltSnap))
                        return BridgeResult<string>.Fail("Missing BeltCardSnapshot on source token.", "ERR_SRC_TOKEN");
                    int lane = action.DecodeLane();
                    var (tx, ty) = action.TargetIndex < FactoredLegalMasks.YardTargets ? action.DecodeYardTile() : (0, 0);
                    bool preferFriendly = action.TargetIndex >= FactoredLegalMasks.FriendlyClusterOffset
                                          && action.TargetIndex < FactoredLegalMasks.EnemyClusterOffset;
                    var res = BattleBridge.PlayBeltCard(beltSnap, lane, tx, ty, preferFriendly);
                    return res.Ok
                        ? BridgeResult<string>.Success(res.Message, res.Message)
                        : BridgeResult<string>.Fail(res.Message, res.ErrorCode);
                }

                case AiVerb.PlaceBuilding:
                {
                    var def = srcToken?.NativeRef as BuildingDefinition;
                    var (tx, ty) = action.DecodeYardTile();
                    var res = BattleBridge.PlaceCodexBuilding(def, tx, ty);
                    return res.Ok
                        ? BridgeResult<string>.Success(res.Message, res.Message)
                        : BridgeResult<string>.Fail(res.Message, res.ErrorCode);
                }

                case AiVerb.PlaceWall:
                {
                    // Invariant #3: Dispatched safely through FightActions.Sink without patching PlaceWall
                    var (tx, ty) = action.DecodeYardTile();
                    var res = BattleBridge.PlaceWallSafe(tx, ty);
                    return res.Ok
                        ? BridgeResult<string>.Success(res.Message, res.Message)
                        : BridgeResult<string>.Fail(res.Message, res.ErrorCode);
                }

                case AiVerb.ClearRubble:
                {
                    var (tx, ty) = action.DecodeYardTile();
                    var res = BattleBridge.ClearRubbleSafe(tx, ty);
                    return res.Ok
                        ? BridgeResult<string>.Success(res.Message, res.Message)
                        : BridgeResult<string>.Fail(res.Message, res.ErrorCode);
                }

                case AiVerb.MapChooseNode:
                {
                    if (srcToken?.NativeRef is MapNodeSnapshot nodeSnap)
                    {
                        var res = CampaignBridge.TravelToNode(nodeSnap);
                        return res.Ok
                            ? BridgeResult<string>.Success(res.Message, res.Message)
                            : BridgeResult<string>.Fail(res.Message, res.ErrorCode);
                    }
                    return BridgeResult<string>.Fail("Invalid MapNode token.", "ERR_MAP_TOKEN");
                }

                case AiVerb.WorkshopEtch:
                {
                    var def = srcToken?.NativeRef as BuildingDefinition;
                    var (tx, ty) = action.DecodeYardTile();
                    var res = CampaignBridge.PlaceNewEtch(def, tx, ty);
                    return res.Ok
                        ? BridgeResult<string>.Success(res.Message, res.Message)
                        : BridgeResult<string>.Fail(res.Message, res.ErrorCode);
                }

                case AiVerb.RunLifecycle:
                {
                    if (!RunContext.InRun)
                    {
                        bool started = SaveRealmManager.StartNewIsolatedAiRun(RaceChoice.Bloomwardens, 10);
                        return started
                            ? BridgeResult<string>.Success("Started isolated AI Vault run.", "Started isolated AI Vault run.")
                            : BridgeResult<string>.Fail("Could not start isolated AI run.", "ERR_LIFECYCLE");
                    }
                    goto default;
                }

                default:
                {
                    if (srcToken?.NativeRef is int btnIdx)
                    {
                        var res = CampaignBridge.InvokeScreenButton(btnIdx);
                        return res.Ok
                            ? BridgeResult<string>.Success(res.Message, res.Message)
                            : BridgeResult<string>.Fail(res.Message, res.ErrorCode);
                    }
                    var fallback = CampaignBridge.InvokeScreenButton(0);
                    return fallback.Ok
                        ? BridgeResult<string>.Success(fallback.Message, fallback.Message)
                        : BridgeResult<string>.Fail("No screen control available.", "ERR_UI_OPT");
                }
            }
        }
    }

    /// <summary>
    /// Detects and safely recovers stuck confirmation dialogs or card sub-pickers during automated AI Vault sessions.
    /// </summary>
    public static class ModalWatchdog
    {
        private static string _lastPhaseSignature = "";
        private static float _phaseEnteredAt;
        public const float StuckThresholdSeconds = 12f;

        public static bool CheckAndRecoverIfStuck()
        {
            if (!SaveRealmManager.IsAiIsolated) return false;
            var phase = CampaignBridge.DetectCurrentPhase();
            if (phase == CampaignPhase.Combat) return false;

            string sig = $"{phase}:{RunContext.CurrentAct}:{RunContext.CurrentFloor}:{InstanceRegistry.ActiveScreenName}";
            float now = InstanceRegistry.Clock;
            if (sig != _lastPhaseSignature)
            {
                _lastPhaseSignature = sig;
                _phaseEnteredAt = now;
                return false;
            }

            if (now - _phaseEnteredAt < StuckThresholdSeconds)
                return false;

            _phaseEnteredAt = now;
            var buttons = CampaignBridge.DiscoverActiveScreenButtons();
            for (int i = 0; i < buttons.Count; i++)
            {
                string nm = (buttons[i].gameObject?.name ?? "").ToLowerInvariant();
                if (nm.Contains("confirm") || nm.Contains("continue") || nm.Contains("leave") || nm.Contains("close") || nm.Contains("skip"))
                {
                    try
                    {
                        buttons[i].onClick?.Invoke();
                        Plugin.LogInfo($"[ModalWatchdog] Auto-recovered stuck modal via '{buttons[i].gameObject?.name}'.");
                        return true;
                    }
                    catch { }
                }
            }
            return false;
        }
    }
}
