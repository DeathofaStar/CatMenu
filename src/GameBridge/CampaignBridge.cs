using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using CatMenu.Core;
using CatMenu.Diagnostics;
using CatMenu.Features;
using TugOfWar.Bootstrap;
using TugOfWar.Buildings;
using TugOfWar.Map;
using TugOfWar.Run;
using TugOfWar.Run.Custom;
using UnityEngine;

namespace CatMenu.GameBridge
{
    /// <summary>
    /// Typed inspection &amp; action dispatch across all 14 campaign screens (MainMenu, RaceSelect, CustomRunSetup,
    /// Map, PostFightReward, BuildingReward, Bazaar, Workshop, Hearth, Anomaly, RelicShrine, Lattice, Chronicle, EndOfRun).
    /// </summary>
    public static class CampaignBridge
    {
        private static readonly Dictionary<IntPtr, int> EtchPriceCache = new Dictionary<IntPtr, int>();
        private static float _etchPriceCacheAt;

        public static CampaignPhase DetectCurrentPhase()
        {
            if (RunContext.InFight) return CampaignPhase.Combat;
            if (InstanceRegistry.ActiveLatticeScreen != null && SteadyClockService.ScreenOpen) return CampaignPhase.Lattice;
            if (InstanceRegistry.ActiveAnomalyScreen != null) return CampaignPhase.Anomaly;

            string scr = InstanceRegistry.ActiveScreenName;
            if (!string.IsNullOrEmpty(scr))
            {
                if (scr.IndexOf("RaceSelect", StringComparison.OrdinalIgnoreCase) >= 0) return CampaignPhase.RaceSelect;
                if (scr.IndexOf("CustomRun", StringComparison.OrdinalIgnoreCase) >= 0) return CampaignPhase.CustomRunSetup;
                if (scr.IndexOf("Bazaar", StringComparison.OrdinalIgnoreCase) >= 0 || scr.IndexOf("Shop", StringComparison.OrdinalIgnoreCase) >= 0) return CampaignPhase.Bazaar;
                if (scr.IndexOf("Workshop", StringComparison.OrdinalIgnoreCase) >= 0 || scr.IndexOf("Etch", StringComparison.OrdinalIgnoreCase) >= 0) return CampaignPhase.Workshop;
                if (scr.IndexOf("Hearth", StringComparison.OrdinalIgnoreCase) >= 0 || scr.IndexOf("Camp", StringComparison.OrdinalIgnoreCase) >= 0) return CampaignPhase.Hearth;
                if (scr.IndexOf("Anomaly", StringComparison.OrdinalIgnoreCase) >= 0 || scr.IndexOf("Event", StringComparison.OrdinalIgnoreCase) >= 0) return CampaignPhase.Anomaly;
                if (scr.IndexOf("Shrine", StringComparison.OrdinalIgnoreCase) >= 0) return CampaignPhase.RelicShrine;
                if (scr.IndexOf("Lattice", StringComparison.OrdinalIgnoreCase) >= 0) return CampaignPhase.Lattice;
                if (scr.IndexOf("BuildingReward", StringComparison.OrdinalIgnoreCase) >= 0) return CampaignPhase.BuildingReward;
                if (scr.IndexOf("Reward", StringComparison.OrdinalIgnoreCase) >= 0 || scr.IndexOf("PostFight", StringComparison.OrdinalIgnoreCase) >= 0) return CampaignPhase.PostFightReward;
                if (scr.IndexOf("History", StringComparison.OrdinalIgnoreCase) >= 0 || scr.IndexOf("Chronicle", StringComparison.OrdinalIgnoreCase) >= 0) return CampaignPhase.Chronicle;
                if (scr.IndexOf("EndOfRun", StringComparison.OrdinalIgnoreCase) >= 0 || scr.IndexOf("GameOver", StringComparison.OrdinalIgnoreCase) >= 0) return CampaignPhase.EndOfRun;
                if (scr.IndexOf("Map", StringComparison.OrdinalIgnoreCase) >= 0) return CampaignPhase.Map;
            }

            return RunContext.InRun ? CampaignPhase.Map : CampaignPhase.MainMenu;
        }

        // ------------------------------------------------------------------ map & acts

        public static List<List<MapNodeSnapshot>> CaptureMapFloors()
        {
            var floors = new List<List<MapNodeSnapshot>>();
            var r = RunContext.Run;
            if (r?.Map?.Nodes == null) return floors;
            try
            {
                var byFloor = new SortedDictionary<int, List<MapNodeSnapshot>>();
                int curId = r.CurrentNodeId;
                var nextIds = new HashSet<int>();
                var curNode = r.Map.Get(curId);
                if (curNode?.NextNodeIds != null)
                {
                    for (int i = 0; i < curNode.NextNodeIds.Count; i++)
                        nextIds.Add(curNode.NextNodeIds[i]);
                }

                var nodes = r.Map.Nodes;
                for (int i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    if (n == null) continue;
                    bool visited = false;
                    try { visited = r.VisitedNodeIds != null && r.VisitedNodeIds.Contains(n.Id); } catch { }
                    bool reachable = curId < 0 ? n.Floor == 0 : nextIds.Contains(n.Id);
                    var snap = new MapNodeSnapshot
                    {
                        Node = n,
                        Id = n.Id,
                        Floor = n.Floor,
                        Column = n.Column,
                        TypeLabel = RunContext.Safe(() => n.Type.ToString()),
                        ConditionId = RunContext.Safe(() => n.BattleConditionId),
                        IsCurrent = n.Id == curId,
                        IsVisited = visited,
                        IsReachableNext = reachable
                    };
                    if (!byFloor.TryGetValue(n.Floor, out var list))
                        byFloor[n.Floor] = list = new List<MapNodeSnapshot>();
                    list.Add(snap);
                }

                foreach (var kv in byFloor)
                {
                    kv.Value.Sort((a, b) => a.Column.CompareTo(b.Column));
                    floors.Add(kv.Value);
                }
            }
            catch (Exception e) { Plugin.LogWarn("CampaignBridge.CaptureMapFloors", e); }
            return floors;
        }

        public static BridgeResult<bool> TravelToNode(MapNodeSnapshot target)
        {
            var d = RunContext.Director;
            if (d == null || !RunContext.InRun) return BridgeResult<bool>.Fail(RunContext.NoRunMsg, "ERR_NO_RUN");
            if (RunContext.InFight) return BridgeResult<bool>.Fail("Finish or exit the active fight first.", "ERR_IN_FIGHT");
            if (target?.Node == null) return BridgeResult<bool>.Fail("Invalid map node.", "ERR_NODE");
            try
            {
                d.EnterNode(target.Node);
                return BridgeResult<bool>.Success(true, $"Traveling to Floor {target.Floor + 1}: {target.TypeLabel}.");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("CampaignBridge.TravelToNode", e);
                return BridgeResult<bool>.Fail("Could not enter map node.", "ERR_TRAVEL");
            }
        }

        public static BridgeResult<int> SwitchAct(long targetAct)
        {
            var r = RunContext.Run;
            var d = RunContext.Director;
            if (r == null || d == null) return BridgeResult<int>.Fail(RunContext.NoRunMsg, "ERR_NO_RUN");
            if (RunContext.InFight) return BridgeResult<int>.Fail("Finish or exit the fight before switching acts.", "ERR_IN_FIGHT");
            int act = (int)Math.Clamp(targetAct, 0, 99);
            int prev = RunContext.CurrentAct;
            try
            {
                r.CurrentAct = act;
                try { r.MapSeed = GameDirector.NewMapSeed(); } catch { }
                var map = RunRules.GenerateMap(r);
                if (map == null)
                {
                    r.CurrentAct = prev;
                    return BridgeResult<int>.Fail("Engine could not generate map for requested act.", "ERR_MAP_GEN");
                }
                r.Map = map;
                r.CurrentNodeId = -1;
                r.CurrentFloor = 0;
                try { r.VisitedNodeIds.Clear(); } catch { }
                try { r.ResolvedNodeIds.Clear(); } catch { }
                try { r.PendingRewardNodeId = -1; r.PendingEventFightNodeId = -1; r.PendingBossBoard = false; } catch { }
                try { d.EmitActStart(); } catch { }
                try { d.ShowMap(); } catch { }
                return BridgeResult<int>.Success(act, $"Switched to Act {act} with freshly generated map.");
            }
            catch (Exception e)
            {
                try { r.CurrentAct = prev; } catch { }
                Plugin.LogWarn("CampaignBridge.SwitchAct", e);
                return BridgeResult<int>.Fail("Act switch failed.", "ERR_ACT_SWITCH");
            }
        }

        public static BridgeResult<bool> SetNodeCondition(MapNodeSnapshot nodeSnap, string conditionId)
        {
            if (!RunContext.InRun) return BridgeResult<bool>.Fail(RunContext.NoRunMsg, "ERR_NO_RUN");
            if (nodeSnap?.Node == null) return BridgeResult<bool>.Fail("Invalid map node.", "ERR_NODE");
            try
            {
                var t = nodeSnap.Node.Type;
                if (t != NodeType.Skirmish && t != NodeType.Elite)
                    return BridgeResult<bool>.Fail("Conditions apply to Skirmish or Elite nodes.", "ERR_NODE_TYPE");
                nodeSnap.Node.BattleConditionId = string.IsNullOrEmpty(conditionId) ? null : conditionId;
                return BridgeResult<bool>.Success(true,
                    string.IsNullOrEmpty(conditionId)
                        ? $"Cleared condition on Floor {nodeSnap.Floor + 1} {nodeSnap.TypeLabel}."
                        : $"Set condition '{CatalogIndex.ConditionNameSafe(conditionId)}' on Floor {nodeSnap.Floor + 1}.");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("SetNodeCondition", e);
                return BridgeResult<bool>.Fail("Could not update tile condition.", "ERR_COND");
            }
        }

        // ------------------------------------------------------------------ workshop & etches

        internal static BuildingDefinition ResolveEtchBuildingDef(RunState r, string buildingName)
        {
            if (r == null || string.IsNullOrEmpty(buildingName)) return null;
            try { var d = RunYard.RosterBuilding(r, buildingName); if (d != null) return d; } catch { }
            try { var d = WorkshopScreen.FindBuildingDef(r, buildingName); if (d != null) return d; } catch { }
            return null;
        }

        public static List<EtchEntry> GetEtches()
        {
            var list = new List<EtchEntry>();
            var r = RunContext.Run;
            if (r?.EtchedBuildings == null) return list;
            try
            {
                for (int i = 0; i < r.EtchedBuildings.Count; i++)
                {
                    var eb = r.EtchedBuildings[i];
                    if (eb == null) continue;
                    string bname = RunContext.Safe(() => eb.BuildingName);
                    var def = ResolveEtchBuildingDef(r, bname);
                    int bps = 0;
                    bool refit = false;
                    try
                    {
                        var effs = eb.EffectIds;
                        if (effs != null)
                        {
                            for (int k = 0; k < effs.Count; k++)
                            {
                                if (Codex.IsRefitEffectId(effs[k])) refit = true;
                                else bps++;
                            }
                        }
                    }
                    catch { }
                    list.Add(new EtchEntry
                    {
                        Etch = eb,
                        Definition = def,
                        Name = def != null ? CatalogIndex.BuildingName(def) : bname,
                        TileX = eb.TileX,
                        TileY = eb.TileY,
                        PaidGold = eb.PaidGold,
                        Detail = $"({eb.TileX},{eb.TileY}) · {bps} bp{(bps == 1 ? "" : "s")}{(refit ? " · overhauled" : "")} · paid {eb.PaidGold}g"
                    });
                }
            }
            catch (Exception e) { Plugin.LogWarn("CampaignBridge.GetEtches", e); }
            return list;
        }

        public static int GetEtchPrice(BuildingDefinition def)
        {
            var r = RunContext.Run;
            if (r == null || def == null) return 0;
            if (InstanceRegistry.Clock - _etchPriceCacheAt > 2f)
            {
                EtchPriceCache.Clear();
                _etchPriceCacheAt = InstanceRegistry.Clock;
            }
            IntPtr ptr = def.Pointer;
            if (EtchPriceCache.TryGetValue(ptr, out int cached)) return cached;
            int price = 0;
            try { price = WorkshopScreen.EtchPlatePrice(r, def); } catch { }
            EtchPriceCache[ptr] = price;
            return price;
        }

        public static Vector2Int ResolveEtchOrigin(BuildingDefinition def, int clickX, int clickY, out bool agreed)
        {
            agreed = false;
            var r = RunContext.Run;
            if (r == null || def == null) return new Vector2Int(clickX, clickY);
            try
            {
                var m = typeof(WorkshopScreen).GetMethod("ResolveEtchOrigin", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (m != null)
                {
                    var args = new object[] { r, def, clickX, clickY, 0, 0 };
                    object ok = m.Invoke(null, args);
                    agreed = ok is bool b && b;
                    if (agreed) return new Vector2Int((int)args[4], (int)args[5]);
                }
            }
            catch { }
            return new Vector2Int(clickX, clickY);
        }

        public static BridgeResult<EtchedBuilding> PlaceNewEtch(BuildingDefinition def, int ox, int oy)
        {
            var r = RunContext.Run;
            if (r == null) return BridgeResult<EtchedBuilding>.Fail(RunContext.NoRunMsg, "ERR_NO_RUN");
            if (def == null) return BridgeResult<EtchedBuilding>.Fail("Select a building to etch.", "ERR_NO_BLD");
            if (RunContext.InFight) return BridgeResult<EtchedBuilding>.Fail("Etches can only be placed outside combat.", "ERR_IN_FIGHT");

            var yard = BattleBridge.CaptureYardSnapshot();
            if (!BattleBridge.FitsOnYard(yard, def, ox, oy, out string why))
                return BridgeResult<EtchedBuilding>.Fail("Cannot etch there: " + why, "ERR_DOES_NOT_FIT");

            int price = GetEtchPrice(def);
            bool free = CheatsService.GoldFree;
            if (!free && RunContext.RealGold < price)
                return BridgeResult<EtchedBuilding>.Fail($"Etching costs {price}g (you have {RunContext.RealGold}g).", "ERR_GOLD");

            try
            {
                var eb = new EtchedBuilding
                {
                    BuildingName = ResolveStoredEtchName(r, def),
                    TileX = ox,
                    TileY = oy,
                    PaidGold = free ? 0 : price,
                    EffectIds = new Il2CppSystem.Collections.Generic.List<string>(),
                    AttachedImbues = new Il2CppSystem.Collections.Generic.List<string>()
                };

                try
                {
                    foreach (var bp in CatalogIndex.GetAppliedBlueprints(def))
                        if (!string.IsNullOrEmpty(bp.Id)) eb.EffectIds.Add(bp.Id);
                    if (r.Codex != null && r.Codex.IsRefit(def))
                    {
                        string refitId = Codex.RefitEffectIdOf(def);
                        if (!string.IsNullOrEmpty(refitId)) eb.EffectIds.Add(refitId);
                    }
                }
                catch { }

                if (r.EtchedBuildings == null)
                    r.EtchedBuildings = new Il2CppSystem.Collections.Generic.List<EtchedBuilding>();
                r.EtchedBuildings.Add(eb);
                if (!free) RunContext.SpendGoldDirect(price);

                return BridgeResult<EtchedBuilding>.Success(eb, $"Etched {CatalogIndex.BuildingName(def)} at ({ox},{oy}).");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("PlaceNewEtch", e);
                return BridgeResult<EtchedBuilding>.Fail("Could not place etch.", "ERR_ETCH");
            }
        }

        public static BridgeResult<bool> RemoveEtch(EtchEntry entry, bool refundGold)
        {
            var r = RunContext.Run;
            if (r == null || entry?.Etch == null) return BridgeResult<bool>.Fail("Select an etch first.", "ERR_ARGS");
            try
            {
                bool ok = r.EtchedBuildings.Remove(entry.Etch);
                if (!ok) return BridgeResult<bool>.Fail("Etch already removed.", "ERR_NOT_FOUND");
                if (refundGold && entry.PaidGold > 0)
                    RunContext.AddGold(entry.PaidGold, recordOriginal: false);
                return BridgeResult<bool>.Success(true,
                    $"Removed {entry.Name} etch" + (refundGold && entry.PaidGold > 0 ? $" (+{entry.PaidGold}g refunded)." : "."));
            }
            catch (Exception e)
            {
                Plugin.LogWarn("RemoveEtch", e);
                return BridgeResult<bool>.Fail("Could not remove etch.", "ERR_ETCH_REM");
            }
        }

        internal static int SyncEtchEffects(RunState r, BuildingDefinition def, string[] removeIds, string addId)
        {
            if (r?.EtchedBuildings == null || def == null) return 0;
            int updated = 0;
            try
            {
                for (int i = 0; i < r.EtchedBuildings.Count; i++)
                {
                    var eb = r.EtchedBuildings[i];
                    if (eb == null) continue;
                    var ebDef = ResolveEtchBuildingDef(r, eb.BuildingName);
                    if (ebDef == null || !CatalogIndex.SameBuilding(ebDef, def)) continue;
                    if (eb.EffectIds == null) eb.EffectIds = new Il2CppSystem.Collections.Generic.List<string>();
                    if (removeIds != null)
                        foreach (string rem in removeIds)
                            if (!string.IsNullOrEmpty(rem))
                                while (eb.EffectIds.Remove(rem)) { }
                    if (!string.IsNullOrEmpty(addId) && !eb.EffectIds.Contains(addId))
                        eb.EffectIds.Add(addId);
                    updated++;
                }
            }
            catch { }
            return updated;
        }

        private static string ResolveStoredEtchName(RunState r, BuildingDefinition def)
        {
            foreach (string candidate in CatalogIndex.BuildingCandidateKeys(def))
            {
                var d = ResolveEtchBuildingDef(r, candidate);
                if (d != null && CatalogIndex.SameBuilding(d, def)) return candidate;
            }
            return RunContext.Safe(() => def.CatalogId, RunContext.Safe(() => def.name, "building"));
        }

        // ------------------------------------------------------------------ generic screen option clicker for AI executor

        public static List<UnityEngine.UI.Button> DiscoverActiveScreenButtons()
        {
            var buttons = new List<UnityEngine.UI.Button>();
            try
            {
                var root = RunContext.Director?.ActiveScreen;
                if (root == null) return buttons;
                foreach (var btn in root.GetComponentsInChildren<UnityEngine.UI.Button>(includeInactive: false))
                {
                    if (btn != null && btn.interactable && btn.gameObject != null && btn.gameObject.activeInHierarchy)
                        buttons.Add(btn);
                }
            }
            catch { }
            return buttons;
        }

        public static BridgeResult<bool> InvokeScreenButton(int index)
        {
            var buttons = DiscoverActiveScreenButtons();
            if (index < 0 || index >= buttons.Count)
                return BridgeResult<bool>.Fail($"Screen button index {index} out of range ({buttons.Count} active).", "ERR_BTN_RANGE");
            try
            {
                buttons[index].onClick?.Invoke();
                return BridgeResult<bool>.Success(true, $"Clicked screen option #{index} ({buttons[index].gameObject?.name}).");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("InvokeScreenButton", e);
                return BridgeResult<bool>.Fail("Button click failed.", "ERR_BTN_CLICK");
            }
        }
    }
}
