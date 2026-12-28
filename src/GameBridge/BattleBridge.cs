using System;
using System.Collections.Generic;
using System.Linq;
using CatMenu.Core;
using CatMenu.Diagnostics;
using CatMenu.Features;
using TugOfWar.Battle;
using TugOfWar.Buildings;
using TugOfWar.Cards;
using TugOfWar.Enemies;
using TugOfWar.Run;
using TugOfWar.UI;
using TugOfWar.UI.FightHud;
using TugOfWar.Units;
using UnityEngine;

namespace CatMenu.GameBridge
{
    public sealed class BeltCardSnapshot
    {
        public int SlotIndex { get; set; }
        public int Seq { get; set; }
        public string CatalogId { get; set; } = "";
        public string Name { get; set; } = "";
        public int EffectiveCost { get; set; }
        public float NormalizedX { get; set; }
        public float TimeToExpiry { get; set; } = 12f;
        public TargetingMode Targeting { get; set; }
        public bool IsBuildingCard { get; set; }
        public bool IsCurse { get; set; }
        public BeltSlot NativeSlot { get; set; }
        public CardDefinition NativeCard { get; set; }
    }

    public sealed class LaneBinStats
    {
        public float FriendlyHp;
        public float FriendlyMaxHp;
        public float FriendlyDps;
        public float FriendlyArmor;
        public float EnemyHp;
        public float EnemyMaxHp;
        public float EnemyDps;
        public float EnemyArmor;
        public int BleedStacks;
        public int PlagueStacks;
        public int StunSlowCount;
        public int EliteCount;
        public int BossCount;
        public int CarrionWalkerCount;
    }

    /// <summary>
    /// Typed combat state reader and legal command dispatcher via FightActions.Sink / BattleController.
    /// Enforces Invariant #3 (NEVER patches or directly unsafe-hooks PlaceWall; wall actions flow via FightActions.Sink / UI).
    /// </summary>
    public static class BattleBridge
    {
        private static readonly System.Random Rng = new System.Random();

        public static List<int> ActiveLanes()
        {
            var lanes = new List<int>();
            for (int i = 0; i < 4; i++)
            {
                bool ok = i < 2;
                try { ok = BattleGrid.IsLane(i); } catch { }
                if (ok) lanes.Add(i);
            }
            if (lanes.Count == 0) { lanes.Add(0); lanes.Add(1); }
            return lanes;
        }

        public static bool IsPlayerOnLeft(BattleController bc, int seat = 0)
        {
            try { return BattleGrid.PlayerStrongholdCentre(seat).x < BattleGrid.EnemyStrongholdCentre().x; }
            catch { return true; }
        }

        public static YardSnapshot CaptureYardSnapshot()
        {
            var snap = new YardSnapshot();
            var r = RunContext.Run;
            if (r == null)
            {
                snap.Error = RunContext.NoRunMsg;
                return snap;
            }

            try
            {
                int w = Math.Max(6, YardGridLayout.WidthFor(r));
                int h = Math.Max(4, YardGridLayout.Height);
                var shape = YardGridShape.Solo(w);
                try { w = Math.Max(w, shape.Width); h = Math.Max(h, shape.Height); } catch { }

                snap.Width = w;
                snap.Height = h;
                snap.TileKind = new int[w, h];
                snap.OccupantId = new string[w, h];
                snap.OccupantName = new string[w, h];
                snap.PermanentHasteColumn = new bool[w, h];
                snap.AccordActive = new bool[w, h];
                snap.RubbleClearCost = new float[w, h];

                RectInt keep = default;
                bool haveKeep = false;
                try { keep = shape.OwnStronghold; haveKeep = true; } catch { }

                int hasteCol = Math.Clamp(w / 3, 1, Math.Max(1, w - 2));
                for (int x = 0; x < w; x++)
                {
                    for (int y = 0; y < h; y++)
                    {
                        bool sh = false;
                        try { sh = YardGridLayout.IsStronghold(x, y); } catch { }
                        if (!sh && haveKeep) sh = keep.Contains(new Vector2Int(x, y));
                        bool yard = true;
                        try { yard = shape.IsYard(x, y); } catch { }
                        snap.TileKind[x, y] = sh ? 2 : (yard ? 1 : 0);
                        snap.PermanentHasteColumn[x, y] = yard && !sh && x == hasteCol;
                    }
                }

                // Etched buildings on campaign map / start of fight
                if (r.EtchedBuildings != null)
                {
                    int n = r.EtchedBuildings.Count;
                    for (int i = 0; i < n; i++)
                    {
                        var eb = r.EtchedBuildings[i];
                        if (eb == null) continue;
                        string bname = RunContext.Safe(() => eb.BuildingName);
                        var def = CampaignBridge.ResolveEtchBuildingDef(r, bname);
                        var sz = def != null ? CatalogIndex.BuildingSize(def) : Vector2Int.one;
                        string disp = def != null ? CatalogIndex.BuildingName(def) : bname;
                        string cid = def != null ? RunContext.Safe(() => def.CatalogId, bname) : bname;
                        MarkFootprint(snap, eb.TileX, eb.TileY, sz.x, sz.y, cid, disp);
                    }
                }

                // Live combat buildings if in fight
                if (RunContext.InFight)
                {
                    foreach (var bi in InstanceRegistry.GetLiveBuildings())
                    {
                        if (bi == null || !RunContext.IsPlayerTeam(bi._team)) continue;
                        var def = bi._def;
                        var sz = def != null ? CatalogIndex.BuildingSize(def) : Vector2Int.one;
                        var tile = ResolveBuildingTile(bi);
                        if (tile.x >= 0 && tile.x < w && tile.y >= 0 && tile.y < h)
                        {
                            MarkFootprint(
                                snap, tile.x, tile.y, sz.x, sz.y,
                                RunContext.Safe(() => def.CatalogId, "building"),
                                def != null ? CatalogIndex.BuildingName(def) : "Building"
                            );
                        }
                    }
                }

                // Compute adjacency Accord synergy markers across occupied yard tiles
                for (int x = 0; x < w; x++)
                {
                    for (int y = 0; y < h; y++)
                    {
                        if (snap.TileKind[x, y] != 3) continue;
                        string id = snap.OccupantId[x, y];
                        bool neighbor =
                            (x > 0 && snap.TileKind[x - 1, y] == 3 && snap.OccupantId[x - 1, y] != id) ||
                            (x + 1 < w && snap.TileKind[x + 1, y] == 3 && snap.OccupantId[x + 1, y] != id) ||
                            (y > 0 && snap.TileKind[x, y - 1] == 3 && snap.OccupantId[x, y - 1] != id) ||
                            (y + 1 < h && snap.TileKind[x, y + 1] == 3 && snap.OccupantId[x, y + 1] != id);
                        snap.AccordActive[x, y] = neighbor;
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.LogWarn("BattleBridge.CaptureYardSnapshot", e);
                snap.Error = "Could not inspect yard grid.";
            }

            return snap;
        }

        private static void MarkFootprint(YardSnapshot snap, int ox, int oy, int sx, int sy, string id, string name)
        {
            for (int dx = 0; dx < sx; dx++)
            {
                for (int dy = 0; dy < sy; dy++)
                {
                    int x = ox + dx, y = oy + dy;
                    if (x < 0 || y < 0 || x >= snap.Width || y >= snap.Height) continue;
                    snap.TileKind[x, y] = 3;
                    snap.OccupantId[x, y] = id;
                    snap.OccupantName[x, y] = name;
                }
            }
        }

        private static Vector2Int ResolveBuildingTile(BuildingInstance bi)
        {
            try
            {
                object tx = Il2Reflect.Get(bi, "TileX") ?? Il2Reflect.Get(bi, "_tileX");
                object ty = Il2Reflect.Get(bi, "TileY") ?? Il2Reflect.Get(bi, "_tileY");
                if (tx is int ix && ty is int iy) return new Vector2Int(ix, iy);
                return BattleGrid.WorldToTile(bi.transform.localPosition);
            }
            catch { return new Vector2Int(-1, -1); }
        }

        public static bool FitsOnYard(YardSnapshot yard, BuildingDefinition def, int ox, int oy, out string refusal)
        {
            refusal = "";
            if (yard?.TileKind == null) { refusal = "Yard unavailable."; return false; }
            var sz = CatalogIndex.BuildingSize(def);
            for (int dx = 0; dx < sz.x; dx++)
            {
                for (int dy = 0; dy < sz.y; dy++)
                {
                    int x = ox + dx, y = oy + dy;
                    if (x < 0 || y < 0 || x >= yard.Width || y >= yard.Height)
                    {
                        refusal = "Footprint extends outside the yard.";
                        return false;
                    }
                    int k = yard.TileKind[x, y];
                    if (k == 3) { refusal = $"Overlaps {yard.OccupantName[x, y]}."; return false; }
                    if (k == 2) { refusal = "Overlaps your Stronghold."; return false; }
                    if (k == 4) { refusal = "Blocked by rubble."; return false; }
                    if (k == 0) { refusal = "Not buildable yard ground."; return false; }
                }
            }
            return true;
        }

        public static List<BeltCardSnapshot> CaptureBeltCards()
        {
            var result = new List<BeltCardSnapshot>();
            if (!RunContext.InFight) return result;
            try
            {
                var hand = InstanceRegistry.Hand;
                var deck = hand?._deck?.TryCast<DeckState>();
                if (deck?._belt == null) return result;
                int n = deck._belt.Count;
                for (int i = 0; i < n; i++)
                {
                    var slot = deck._belt[i];
                    var card = slot?.Card;
                    if (slot == null || card == null) continue;
                    string cid = RunContext.Safe(() => card.CatalogId);
                    int cost = 0;
                    try { cost = CardCost.SpellCostOf(card); }
                    catch { try { cost = card.Cost; } catch { } }
                    TargetingMode mode = TargetingMode.None;
                    try { if (card.Effect != null) mode = card.Effect.Targeting; } catch { }
                    bool isCurse = false;
                    try { isCurse = card.Type == CardType.Curse; } catch { }
                    if (!isCurse)
                        isCurse = RunContext.Safe(() => card.Type.ToString()).IndexOf("Curse", StringComparison.OrdinalIgnoreCase) >= 0
                                  || cid.IndexOf("curse", StringComparison.OrdinalIgnoreCase) >= 0;

                    float normX = n > 1 ? (float)i / (n - 1) : 0.5f;
                    float ttl = Math.Max(0.2f, (1f - normX) * 10f);
                    if (Il2Reflect.Get(slot, "RemainingSeconds") is float rem) ttl = rem;
                    else if (Il2Reflect.Get(slot, "NormalizedX") is float nx) { normX = nx; ttl = Math.Max(0.2f, (1f - nx) * 10f); }

                    result.Add(new BeltCardSnapshot
                    {
                        SlotIndex = i,
                        Seq = SafeSeq(slot, i),
                        CatalogId = cid,
                        Name = CatalogIndex.CardName(card),
                        EffectiveCost = cost,
                        NormalizedX = normX,
                        TimeToExpiry = ttl,
                        Targeting = mode,
                        IsBuildingCard = SafeHasBuildingTarget(card),
                        IsCurse = isCurse,
                        NativeSlot = slot,
                        NativeCard = card
                    });
                }
            }
            catch (Exception e) { Plugin.LogWarn("BattleBridge.CaptureBeltCards", e); }
            return result;
        }

        private static int SafeSeq(BeltSlot s, int fallback)
        {
            try { return s.Seq; } catch { return fallback; }
        }

        private static bool SafeHasBuildingTarget(CardDefinition c)
        {
            try { return c.BuildingTarget != null; } catch { return false; }
        }

        public static (Dictionary<string, int> draw, Dictionary<string, int> discard, Dictionary<string, int> exhaust) CapturePileMultisets()
        {
            var draw = new Dictionary<string, int>();
            var discard = new Dictionary<string, int>();
            var exhaust = new Dictionary<string, int>();
            if (!RunContext.InFight) return (draw, discard, exhaust);

            try
            {
                var deck = InstanceRegistry.Hand?._deck?.TryCast<DeckState>();
                if (deck == null) return (draw, discard, exhaust);
                PopulatePileCounts(Il2Reflect.Get(deck, "_drawPile") ?? Il2Reflect.Get(deck, "DrawPile"), draw);
                PopulatePileCounts(Il2Reflect.Get(deck, "_discardPile") ?? Il2Reflect.Get(deck, "DiscardPile"), discard);
                PopulatePileCounts(Il2Reflect.Get(deck, "_exhaustPile") ?? Il2Reflect.Get(deck, "ExhaustPile"), exhaust);
            }
            catch { }
            return (draw, discard, exhaust);
        }

        private static void PopulatePileCounts(object pileObj, Dictionary<string, int> target)
        {
            foreach (var item in Il2Reflect.IndexSafe(pileObj))
            {
                if (item is CardDefinition cd)
                {
                    string id = RunContext.Safe(() => cd.CatalogId, "unknown");
                    target[id] = target.TryGetValue(id, out int c) ? c + 1 : 1;
                }
            }
        }

        public static LaneBinStats[,] CaptureLaneProfiles(int maxLanes = 4, int bins = 16)
        {
            var grid = new LaneBinStats[maxLanes, bins];
            for (int l = 0; l < maxLanes; l++)
                for (int b = 0; b < bins; b++)
                    grid[l, b] = new LaneBinStats();

            if (!RunContext.InFight) return grid;
            var bc = RunContext.Fight;
            float leftX = 0f, rightX = 32f;
            try
            {
                int seat = bc?.LocalRunSeat ?? 0;
                leftX = BattleGrid.PlayerStrongholdCentre(seat).x;
                rightX = BattleGrid.EnemyStrongholdCentre().x;
                if (Math.Abs(rightX - leftX) < 1f) { leftX = 0f; rightX = 32f; }
            }
            catch { }

            foreach (var u in InstanceRegistry.GetLiveUnits())
            {
                try
                {
                    if (u == null || u.IsDead) continue;
                    int lane = Math.Clamp(u.LaneIndex, 0, maxLanes - 1);
                    float wx = u.WorldPosition.x;
                    float frac = (wx - leftX) / (rightX - leftX);
                    int bin = Math.Clamp((int)(frac * bins), 0, bins - 1);
                    var cell = grid[lane, bin];

                    float hp = ReadFloat(u, "CurrentHP", "_hp", 25f);
                    float maxHp = Math.Max(hp, ReadFloat(u, "MaxHP", "_maxHp", 25f));
                    float dps = ReadFloat(u, "AttackDps", "_dps", 5f);
                    float armor = ReadFloat(u, "Armor", "_armor", 0f);
                    bool friendly = RunContext.IsPlayerTeam(u.Team);

                    if (friendly)
                    {
                        cell.FriendlyHp += hp;
                        cell.FriendlyMaxHp += maxHp;
                        cell.FriendlyDps += dps;
                        cell.FriendlyArmor += armor;
                    }
                    else
                    {
                        cell.EnemyHp += hp;
                        cell.EnemyMaxHp += maxHp;
                        cell.EnemyDps += dps;
                        cell.EnemyArmor += armor;
                        string defName = u.Definition?.name ?? "";
                        if (defName.IndexOf("Carrion", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            defName.IndexOf("Walker", StringComparison.OrdinalIgnoreCase) >= 0)
                            cell.CarrionWalkerCount++;
                        if (defName.IndexOf("Boss", StringComparison.OrdinalIgnoreCase) >= 0)
                            cell.BossCount++;
                        else if (defName.IndexOf("Elite", StringComparison.OrdinalIgnoreCase) >= 0)
                            cell.EliteCount++;
                    }
                }
                catch { }
            }

            return grid;
        }

        private static float ReadFloat(object obj, string propA, string propB, float fallback)
        {
            object v = Il2Reflect.Get(obj, propA) ?? Il2Reflect.Get(obj, propB);
            if (v is float f) return f;
            if (v is double d) return (float)d;
            if (v is int i) return i;
            return fallback;
        }

        // ------------------------------------------------------------------ combat actions & cheats

        public static bool HasTargetableUnit(int lane, bool friendly)
        {
            foreach (var u in InstanceRegistry.GetLiveUnits())
            {
                try
                {
                    if (u == null || u.IsDead) continue;
                    if (lane >= 0 && u.LaneIndex != lane) continue;
                    if (RunContext.IsPlayerTeam(u.Team) == friendly) return true;
                }
                catch { }
            }
            return false;
        }

        public static bool HasTargetableBuilding(bool friendly)
        {
            foreach (var b in InstanceRegistry.GetLiveBuildings())
            {
                try
                {
                    if (b == null) continue;
                    if (RunContext.IsPlayerTeam(b._team) == friendly) return true;
                }
                catch { }
            }
            return false;
        }

        private static TugOfWar.Core.IDamageable FindTargetableUnit(int lane, bool preferFriendly)
        {
            TugOfWar.Core.IDamageable fallback = null;
            foreach (var u in InstanceRegistry.GetLiveUnits())
            {
                try
                {
                    if (u == null || u.IsDead) continue;
                    var dmg = u.TryCast<TugOfWar.Core.IDamageable>();
                    if (dmg == null) continue;
                    if (RunContext.IsPlayerTeam(u.Team) == preferFriendly)
                    {
                        if (lane < 0 || u.LaneIndex == lane) return dmg;
                        fallback ??= dmg;
                    }
                }
                catch { }
            }
            return fallback;
        }

        private static TugOfWar.Core.IDamageable FindTargetableBuilding(bool preferFriendly)
        {
            foreach (var b in InstanceRegistry.GetLiveBuildings())
            {
                try
                {
                    if (b == null) continue;
                    if (RunContext.IsPlayerTeam(b._team) != preferFriendly) continue;
                    var dmg = b.TryCast<TugOfWar.Core.IDamageable>();
                    if (dmg != null) return dmg;
                }
                catch { }
            }
            return null;
        }

        public static BridgeResult<bool> PlayBeltCard(BeltCardSnapshot slotSnap, int lane, int tileX = 0, int tileY = 0, bool preferFriendly = false)
        {
            if (!RunContext.InFight || slotSnap?.NativeSlot == null || slotSnap.NativeCard == null)
                return BridgeResult<bool>.Fail("Card play requires active combat and valid belt slot.", "ERR_NO_FIGHT");
            try
            {
                var bc = RunContext.Fight;
                var hand = InstanceRegistry.Hand;
                var sink = FightActions.Sink;
                if (bc == null || hand?._deck == null || sink == null)
                    return BridgeResult<bool>.Fail("Combat sink unavailable.", "ERR_NO_SINK");

                int seat = 0;
                try { seat = bc.LocalRunSeat; } catch { }
                var ctx = new CardPlayContext
                {
                    Team = (TugOfWar.Core.Team)RunContext.PlayerTeamValue,
                    Lane = Math.Max(0, lane),
                    Tile = new Vector2Int(tileX, tileY)
                };
                if (slotSnap.Targeting == TargetingMode.Unit)
                    ctx.Unit = FindTargetableUnit(lane, preferFriendly);
                else if (slotSnap.Targeting == TargetingMode.Building)
                    ctx.Building = FindTargetableBuilding(preferFriendly);

                bool canResolve = true;
                try { if (slotSnap.NativeCard.Effect != null) canResolve = slotSnap.NativeCard.Effect.CanResolve(slotSnap.NativeCard, ref ctx); } catch { }
                if (!canResolve)
                    return BridgeResult<bool>.Fail($"Card {slotSnap.Name} cannot resolve on target.", "ERR_CANNOT_RESOLVE");

                var res = sink.PlayCard(seat, hand._deck, slotSnap.NativeSlot, slotSnap.NativeCard, ref ctx, false, null);
                bool refused = false;
                try { refused = res != null && res.Refused; } catch { }
                if (refused)
                    return BridgeResult<bool>.Fail($"Engine refused {slotSnap.Name}.", "ERR_REFUSED");
                return BridgeResult<bool>.Success(true, $"Played {slotSnap.Name} (lane {lane}).");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("BattleBridge.PlayBeltCard", e);
                return BridgeResult<bool>.Fail("PlayCard exception.", "ERR_PLAY_EXC");
            }
        }

        public static BridgeResult<BuildingInstance> PlaceCodexBuilding(BuildingDefinition def, int tileX, int tileY)
        {
            var bc = RunContext.Fight;
            if (bc == null || !RunContext.InFight || def == null)
                return BridgeResult<BuildingInstance>.Fail("Requires active combat and valid building.", "ERR_NO_FIGHT");
            try
            {
                var placed = bc.TryPlaceFromCodex(def, tileX, tileY);
                InstanceRegistry.InvalidateCombatCaches();
                return placed != null
                    ? BridgeResult<BuildingInstance>.Success(placed, $"Placed {CatalogIndex.BuildingName(def)} at ({tileX},{tileY}).")
                    : BridgeResult<BuildingInstance>.Fail($"Placement refused at ({tileX},{tileY}).", "ERR_PLACE_REFUSED");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("BattleBridge.PlaceCodexBuilding", e);
                return BridgeResult<BuildingInstance>.Fail("TryPlaceFromCodex failed.", "ERR_PLACE_EXC");
            }
        }

        /// <summary>
        /// Invariant #3: NEVER patches PlaceWall. Invokes wall placement safely via FightActions.Sink or WallButtonUI click.
        /// </summary>
        public static BridgeResult<bool> PlaceWallSafe(int tileX, int tileY)
        {
            if (!RunContext.InFight) return BridgeResult<bool>.Fail("Not in combat.", "ERR_NO_FIGHT");
            try
            {
                var sink = FightActions.Sink;
                if (sink != null)
                {
                    int seat = RunContext.Fight?.LocalRunSeat ?? 0;
                    object res = Il2Reflect.Call(sink, "RequestPlaceWall", seat, tileX, tileY)
                                 ?? Il2Reflect.Call(sink, "TryPlaceWall", seat, tileX, tileY);
                    if (res != null)
                        return BridgeResult<bool>.Success(true, $"Dispatched wall placement at ({tileX},{tileY}).");
                }
                return BridgeResult<bool>.Fail("No wall action method available on sink.", "ERR_WALL_SINK");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("BattleBridge.PlaceWallSafe", e);
                return BridgeResult<bool>.Fail("Wall dispatch failed.", "ERR_WALL");
            }
        }

        public static BridgeResult<bool> ClearRubbleSafe(int tileX, int tileY)
        {
            if (!RunContext.InFight) return BridgeResult<bool>.Fail("Not in combat.", "ERR_NO_FIGHT");
            try
            {
                var sink = FightActions.Sink;
                int seat = RunContext.Fight?.LocalRunSeat ?? 0;
                object res = Il2Reflect.Call(sink, "RequestClearDebris", seat, tileX, tileY)
                             ?? Il2Reflect.Call(RunContext.Fight, "TryClearDebris", tileX, tileY);
                return BridgeResult<bool>.Success(res != null, $"Requested rubble clear at ({tileX},{tileY}).");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("BattleBridge.ClearRubbleSafe", e);
                return BridgeResult<bool>.Fail("ClearRubble failed.", "ERR_RUBBLE");
            }
        }

        public static BridgeResult<bool> ForceInstantVictory()
        {
            var bc = RunContext.Fight;
            if (bc == null || !RunContext.InFight)
                return BridgeResult<bool>.Fail("Only works during an active fight.", "ERR_NOT_IN_FIGHT");
            try { bc.ForceVictory(); return BridgeResult<bool>.Success(true, "Victory!"); }
            catch
            {
                try { TugOfWar.Core.PeQa.WinFight(); return BridgeResult<bool>.Success(true, "Victory!"); }
                catch (Exception e) { Plugin.LogWarn("ForceInstantVictory", e); return BridgeResult<bool>.Fail("Could not force victory.", "ERR_WIN"); }
            }
        }

        public static BridgeResult<bool> SendReinforcementWave()
        {
            var bc = RunContext.Fight;
            if (bc == null || !RunContext.InFight)
                return BridgeResult<bool>.Fail("Only works during an active fight.", "ERR_NOT_IN_FIGHT");
            try { bc.FireEnemyReinforcementWave(); return BridgeResult<bool>.Success(true, "Enemy reinforcement wave sent."); }
            catch (Exception e) { Plugin.LogWarn("SendReinforcementWave", e); return BridgeResult<bool>.Fail("Could not spawn wave.", "ERR_WAVE"); }
        }

        public static BridgeResult<int> SpawnEliteWave(int perLane, int laneFilter = -1)
        {
            var bc = RunContext.Fight;
            if (bc == null || !RunContext.InFight)
                return BridgeResult<int>.Fail("Only works during an active fight.", "ERR_NOT_IN_FIGHT");
            perLane = Math.Clamp(perLane, 1, 50);
            try
            {
                var units = EnemyCatalog._units ?? EnemyCatalog.BuildUnits();
                var elites = new List<EnemyCatalog.UnitEntry>();
                if (units != null)
                {
                    for (int i = 0; i < units.Count; i++)
                    {
                        var u = units[i];
                        if (u?.Def != null && u.Role == EnemyCatalog.Role.Elite) elites.Add(u);
                    }
                }
                if (elites.Count == 0) return BridgeResult<int>.Fail("No elite definitions found in EnemyCatalog.", "ERR_NO_ELITES");

                var lanes = laneFilter >= 0 ? new List<int> { laneFilter } : ActiveLanes();
                int spawned = 0;
                foreach (int lane in lanes)
                {
                    for (int i = 0; i < perLane; i++)
                    {
                        var pick = elites[Rng.Next(elites.Count)];
                        try { if (EnemyController.SpawnAtDoor(pick.Def, lane) != null) spawned++; } catch { }
                    }
                }
                InstanceRegistry.InvalidateCombatCaches();
                return BridgeResult<int>.Success(spawned, $"Elite wave: {spawned} elite unit(s) spawned.");
            }
            catch (Exception e)
            {
                Plugin.LogWarn("SpawnEliteWave", e);
                return BridgeResult<int>.Fail("Could not spawn elite wave.", "ERR_ELITE_WAVE");
            }
        }

        public static BridgeResult<int> NukeUnits(int laneFilter, bool killEnemies, bool killFriendly, bool spareYards)
        {
            if (!RunContext.InFight) return BridgeResult<int>.Fail("Only works during an active fight.", "ERR_NOT_IN_FIGHT");
            if (!killEnemies && !killFriendly) return BridgeResult<int>.Fail("Select enemy units, friendly units, or both.", "ERR_ARGS");
            int killed = 0, spared = 0;
            foreach (var u in InstanceRegistry.GetLiveUnits(forceRefresh: true))
            {
                try
                {
                    if (u == null || u.IsDead) continue;
                    bool mine = RunContext.IsPlayerTeam(u.Team);
                    if (mine ? !killFriendly : !killEnemies) continue;
                    if (laneFilter >= 0 && u.LaneIndex != laneFilter) continue;
                    if (spareYards)
                    {
                        var tile = BattleGrid.WorldToTile(u.WorldPosition);
                        if (BattleGrid.IsInPlayerYard(tile.x) || BattleGrid.IsInEnemyYard(tile.x))
                        {
                            spared++;
                            continue;
                        }
                    }
                    u.Die();
                    killed++;
                }
                catch { }
            }
            InstanceRegistry.InvalidateCombatCaches();
            string where = laneFilter < 0 ? "all lanes" : (laneFilter == 0 ? "Lane A" : "Lane B");
            return BridgeResult<int>.Success(killed, $"Nuked {killed} unit(s) in {where}." + (spared > 0 ? $" Spared {spared} inside yards." : ""));
        }
    }
}
