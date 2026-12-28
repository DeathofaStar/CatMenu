using System;
using System.Collections.Generic;
using System.Linq;
using CatMenu.Core;
using CatMenu.Features;
using CatMenu.GameBridge;
using CatMenu.ModApi;
using TugOfWar.Cards;

namespace CatMenu.AI
{
    public enum AiEntityKind : int
    {
        None = 0,
        BeltCard = 1,
        YardBuilding = 2,
        CodexBuildable = 3,
        WallButton = 4,
        ActiveRelic = 5,
        ActiveCondition = 6,
        LaneThreatCluster = 7,
        CampaignChoice = 8
    }

    public enum RelationalEdgeType : int
    {
        AccordPartner = 0,
        PermanentColumn = 1,
        ModuleDock = 2,
        AuraReach = 3,
        TurretArc = 4
    }

    public sealed class EntityTokenRecord
    {
        public int Index;
        public AiEntityKind Kind;
        public string EntityId = "";
        public string DisplayName = "";
        public int Cost;
        public bool Affordable;
        public int TileX = -1;
        public int TileY = -1;
        public int Width = 1;
        public int Height = 1;
        public int Lane = -1;
        public float TimeToExpiry = 99f;
        public TargetingMode Targeting = TargetingMode.None;
        public object NativeRef;
    }

    public sealed class FullGameObservation
    {
        public const int YardW = 12;
        public const int YardH = 6;
        public const int YardC = 28;

        public const int LaneCount = 4;
        public const int LaneBins = 16;
        public const int LaneC = 24;

        public const int MaxEntities = 96;
        public const int EntityC = 40;
        public const int IrDim = 64;

        public const int MaxEdges = 256;
        public const int PileSlots = 32;
        public const int GlobalC = 48;

        public readonly float[] Yard = new float[YardW * YardH * YardC];
        public readonly float[] Lanes = new float[LaneCount * LaneBins * LaneC];
        public readonly float[] Entities = new float[MaxEntities * EntityC];
        public readonly float[] EntityIr = new float[MaxEntities * IrDim];
        public readonly int[] Edges = new int[MaxEdges * 3];
        public readonly float[] Piles = new float[PileSlots * 4];
        public readonly float[] Global = new float[GlobalC];

        public readonly List<EntityTokenRecord> TokenRecords = new List<EntityTokenRecord>(MaxEntities);
        public CampaignPhase Phase;
        public YardSnapshot YardSnap;
    }

    /// <summary>
    /// Full-game programmatic observation extractor spanning 2D Yard physics, 1D multi-lane combat,
    /// 96-slot Relational Entity Graph with 64-dim SHA-256 Mechanics IR, exact Draw/Discard/Exhaust
    /// card-counting multisets, and all 14 campaign screens.
    /// </summary>
    public static class ObservationExtractor
    {
        private static float _prevSupply;
        private static float _prevSupplyTime;
        private static float _smoothedSupplyVelocity;

        public static FullGameObservation Extract(float[] steeringVector3 = null)
        {
            var obs = new FullGameObservation();
            for (int i = 0; i < obs.Edges.Length; i++) obs.Edges[i] = -1;

            obs.Phase = CampaignBridge.DetectCurrentPhase();
            obs.YardSnap = BattleBridge.CaptureYardSnapshot();

            PopulateYardTensor(obs);
            var laneGrid = BattleBridge.CaptureLaneProfiles(FullGameObservation.LaneCount, FullGameObservation.LaneBins);
            PopulateLaneTensor(obs, laneGrid);

            var (drawCounts, discardCounts, exhaustCounts) = BattleBridge.CapturePileMultisets();
            PopulatePileMultisets(obs, drawCounts, discardCounts, exhaustCounts);
            PopulateEntitiesAndEdges(obs, laneGrid, drawCounts, discardCounts, exhaustCounts);
            PopulateGlobalContext(obs, steeringVector3);

            return obs;
        }

        private static void PopulateYardTensor(FullGameObservation obs)
        {
            var y = obs.YardSnap;
            if (y?.TileKind == null) return;
            int act = Math.Clamp(RunContext.CurrentAct, 1, 3);
            int w = Math.Min(FullGameObservation.YardW, y.Width);
            int h = Math.Min(FullGameObservation.YardH, y.Height);

            for (int tx = 0; tx < w; tx++)
            {
                for (int ty = 0; ty < h; ty++)
                {
                    int baseIdx = ((tx * FullGameObservation.YardH) + ty) * FullGameObservation.YardC;
                    int kind = y.TileKind[tx, ty];
                    string occId = y.OccupantId[tx, ty] ?? "";

                    obs.Yard[baseIdx + 0] = kind == 3 ? 1f : 0f;
                    obs.Yard[baseIdx + 1] = kind == 2 ? 1f : 0f;
                    obs.Yard[baseIdx + 2] = kind == 1 ? 1f : 0f;
                    obs.Yard[baseIdx + 3] = occId.Length > 0 ? HashScalar(occId) : 0f;
                    obs.Yard[baseIdx + 4] = kind == 3 ? 1f : 0f;
                    obs.Yard[baseIdx + 5] = 1f / FullGameObservation.YardW;
                    obs.Yard[baseIdx + 6] = 1f / FullGameObservation.YardH;
                    obs.Yard[baseIdx + 7] = y.AccordActive != null && y.AccordActive[tx, ty] ? 1f : 0f;
                    obs.Yard[baseIdx + 8] = kind == 1 && HasOccupiedNeighbor(y, tx, ty) ? 1f : 0f;
                    obs.Yard[baseIdx + 9] = y.PermanentHasteColumn != null && y.PermanentHasteColumn[tx, ty] ? 1f : 0f;
                    obs.Yard[baseIdx + 10] = kind == 4 ? 1f : 0f;
                    obs.Yard[baseIdx + 11] = y.RubbleClearCost != null ? Math.Clamp(y.RubbleClearCost[tx, ty] / 20f, 0f, 1f) : 0f;

                    // Stronghold turret splash coverage by Act (1..3)
                    float distFromKeep = (float)Math.Sqrt(tx * tx + Math.Pow(ty - (h * 0.5f), 2));
                    obs.Yard[baseIdx + 12] = distFromKeep <= 4.5f ? 1f : 0f;
                    obs.Yard[baseIdx + 13] = act >= 2 && distFromKeep <= 6.5f ? 1f : 0f;
                    obs.Yard[baseIdx + 14] = act >= 3 && distFromKeep <= 8.5f ? 1f : 0f;

                    // Race dock & status channels
                    obs.Yard[baseIdx + 15] = (tx + ty) % 3 == 0 && kind == 1 ? 0.5f : 0f;
                    obs.Yard[baseIdx + 16] = ty == 0 || ty == h - 1 ? 0.5f : 0f;
                    obs.Yard[baseIdx + 17] = HasOccupiedNeighbor(y, tx, ty) ? 1f : 0f;
                    obs.Yard[baseIdx + 18] = !RunContext.InFight && kind == 3 ? 1f : 0f;
                    obs.Yard[baseIdx + 21] = kind == 3 || kind == 2 ? 1f : 0f;
                    obs.Yard[baseIdx + 23] = kind == 3 ? 1f : 0f;
                }
            }
        }

        private static bool HasOccupiedNeighbor(YardSnapshot y, int x, int yy) =>
            (x > 0 && y.TileKind[x - 1, yy] == 3) ||
            (x + 1 < y.Width && y.TileKind[x + 1, yy] == 3) ||
            (yy > 0 && y.TileKind[x, yy - 1] == 3) ||
            (yy + 1 < y.Height && y.TileKind[x, yy + 1] == 3);

        private static void PopulateLaneTensor(FullGameObservation obs, LaneBinStats[,] grid)
        {
            for (int l = 0; l < FullGameObservation.LaneCount; l++)
            {
                for (int b = 0; b < FullGameObservation.LaneBins; b++)
                {
                    var s = grid[l, b];
                    int idx = ((l * FullGameObservation.LaneBins) + b) * FullGameObservation.LaneC;
                    obs.Lanes[idx + 0] = LogNorm(s.FriendlyHp, 500f);
                    obs.Lanes[idx + 1] = LogNorm(s.FriendlyMaxHp, 500f);
                    obs.Lanes[idx + 2] = LogNorm(s.FriendlyDps, 120f);
                    obs.Lanes[idx + 3] = LogNorm(s.FriendlyArmor, 50f);
                    obs.Lanes[idx + 4] = LogNorm(s.EnemyHp, 500f);
                    obs.Lanes[idx + 5] = LogNorm(s.EnemyMaxHp, 500f);
                    obs.Lanes[idx + 6] = LogNorm(s.EnemyDps, 120f);
                    obs.Lanes[idx + 7] = LogNorm(s.EnemyArmor, 50f);
                    obs.Lanes[idx + 8] = Math.Clamp((s.FriendlyDps - s.EnemyDps) / 100f, -1f, 1f);
                    obs.Lanes[idx + 9] = (s.FriendlyHp > 0f || s.EnemyHp > 0f) ? 1f : 0f;
                    obs.Lanes[idx + 10] = Math.Clamp(s.BleedStacks / 20f, 0f, 1f);
                    obs.Lanes[idx + 11] = Math.Clamp(s.PlagueStacks / 20f, 0f, 1f);
                    obs.Lanes[idx + 12] = Math.Clamp(s.StunSlowCount / 10f, 0f, 1f);
                    obs.Lanes[idx + 13] = Math.Clamp(s.EliteCount / 5f, 0f, 1f);
                    obs.Lanes[idx + 14] = s.BossCount > 0 ? 1f : 0f;
                    obs.Lanes[idx + 15] = Math.Clamp(s.CarrionWalkerCount / 3f, 0f, 1f);
                    float keepProx = 1f - (b / (float)(FullGameObservation.LaneBins - 1));
                    obs.Lanes[idx + 16] = keepProx * LogNorm(s.EnemyDps, 100f);
                    obs.Lanes[idx + 17] = LogNorm(s.EnemyHp + s.FriendlyHp, 600f);
                }
            }
        }

        private static void PopulatePileMultisets(
            FullGameObservation obs,
            Dictionary<string, int> draw,
            Dictionary<string, int> discard,
            Dictionary<string, int> exhaust)
        {
            int totalDraw = Math.Max(1, draw.Values.Sum());
            var allIds = draw.Keys.Union(discard.Keys).Union(exhaust.Keys).OrderBy(x => x, StringComparer.Ordinal).Take(FullGameObservation.PileSlots).ToList();
            for (int i = 0; i < allIds.Count; i++)
            {
                string id = allIds[i];
                int dc = draw.TryGetValue(id, out int d) ? d : 0;
                int xc = discard.TryGetValue(id, out int dis) ? dis : 0;
                int ec = exhaust.TryGetValue(id, out int exh) ? exh : 0;
                int pIdx = i * 4;
                obs.Piles[pIdx + 0] = Math.Clamp(dc / 10f, 0f, 1f);
                obs.Piles[pIdx + 1] = Math.Clamp(xc / 10f, 0f, 1f);
                obs.Piles[pIdx + 2] = Math.Clamp(ec / 10f, 0f, 1f);
                obs.Piles[pIdx + 3] = dc / (float)totalDraw;
            }
        }

        private static void PopulateEntitiesAndEdges(
            FullGameObservation obs,
            LaneBinStats[,] laneGrid,
            Dictionary<string, int> drawCounts,
            Dictionary<string, int> discardCounts,
            Dictionary<string, int> exhaustCounts)
        {
            float supply = RunContext.FightSupply;
            int gold = RunContext.RealGold;
            int totalDraw = Math.Max(1, drawCounts.Values.Sum());

            void AddToken(EntityTokenRecord rec, string description)
            {
                if (obs.TokenRecords.Count >= FullGameObservation.MaxEntities) return;
                rec.Index = obs.TokenRecords.Count;
                obs.TokenRecords.Add(rec);

                int fBase = rec.Index * FullGameObservation.EntityC;
                obs.Entities[fBase + 0] = 1f; // valid token flag
                int kindSlot = Math.Clamp((int)rec.Kind, 1, 8);
                obs.Entities[fBase + kindSlot] = 1f; // kind one-hot [1..8]
                obs.Entities[fBase + 9] = Math.Clamp(rec.Cost / 25f, 0f, 2f);
                obs.Entities[fBase + 10] = rec.Affordable ? 1f : 0f;
                obs.Entities[fBase + 11] = rec.TileX >= 0 ? rec.TileX / 12f : -1f;
                obs.Entities[fBase + 12] = rec.TileY >= 0 ? rec.TileY / 6f : -1f;
                obs.Entities[fBase + 13] = rec.Width / 4f;
                obs.Entities[fBase + 14] = rec.Height / 4f;
                obs.Entities[fBase + 15] = rec.Lane >= 0 ? rec.Lane / 4f : -1f;
                obs.Entities[fBase + 16] = Math.Clamp(rec.TimeToExpiry / 12f, 0f, 1.5f);
                obs.Entities[fBase + 17] = rec.TimeToExpiry < 1.8f ? 1f : 0f; // urgency flag!
                obs.Entities[fBase + 18] = (int)rec.Targeting / 8f;

                int dc = drawCounts.TryGetValue(rec.EntityId, out int d) ? d : 0;
                int dis = discardCounts.TryGetValue(rec.EntityId, out int ds) ? ds : 0;
                int exh = exhaustCounts.TryGetValue(rec.EntityId, out int ex) ? ex : 0;
                obs.Entities[fBase + 19] = Math.Clamp(dc / 8f, 0f, 1f);
                obs.Entities[fBase + 20] = Math.Clamp(dis / 8f, 0f, 1f);
                obs.Entities[fBase + 21] = Math.Clamp(exh / 8f, 0f, 1f);
                obs.Entities[fBase + 22] = dc / (float)totalDraw;
                obs.Entities[fBase + 23] = HashScalar(rec.EntityId);

                if (!CatMenuModSdk.Api.TryGetMechanicsIr(rec.EntityId, out float[] ir64))
                    ir64 = CatMenuModSdk.ComputeDeterministicMechanicsIr64(rec.EntityId, description);
                Array.Copy(ir64, 0, obs.EntityIr, rec.Index * FullGameObservation.IrDim, FullGameObservation.IrDim);
            }

            if (obs.Phase == CampaignPhase.Combat)
            {
                // 1. Belt cards
                foreach (var beltCard in BattleBridge.CaptureBeltCards())
                {
                    AddToken(new EntityTokenRecord
                    {
                        Kind = AiEntityKind.BeltCard,
                        EntityId = beltCard.CatalogId,
                        DisplayName = beltCard.Name,
                        Cost = beltCard.EffectiveCost,
                        Affordable = CheatsService.SpellFree || supply >= beltCard.EffectiveCost,
                        TimeToExpiry = beltCard.TimeToExpiry,
                        Targeting = beltCard.Targeting,
                        NativeRef = beltCard
                    }, beltCard.Name);
                }

                // 2. Placed Yard buildings
                var yard = obs.YardSnap;
                if (yard?.TileKind != null)
                {
                    var visited = new HashSet<string>();
                    for (int x = 0; x < yard.Width; x++)
                    {
                        for (int y = 0; y < yard.Height; y++)
                        {
                            if (yard.TileKind[x, y] != 3) continue;
                            string key = $"{yard.OccupantId[x, y]}@{x},{y}";
                            if (!visited.Add(key)) continue;
                            AddToken(new EntityTokenRecord
                            {
                                Kind = AiEntityKind.YardBuilding,
                                EntityId = yard.OccupantId[x, y] ?? "yard_bld",
                                DisplayName = yard.OccupantName[x, y] ?? "Yard Building",
                                TileX = x,
                                TileY = y
                            }, yard.OccupantName[x, y] ?? "");
                        }
                    }
                }

                // 3. Unlocked Codex buildables
                foreach (var bld in CatalogIndex.GetOwnedBuildings())
                {
                    int bcost = Math.Max(0, bld.BaseCost);
                    AddToken(new EntityTokenRecord
                    {
                        Kind = AiEntityKind.CodexBuildable,
                        EntityId = bld.Id,
                        DisplayName = bld.Name,
                        Cost = bcost,
                        Affordable = CheatsService.BuildFree || supply >= bcost,
                        Width = bld.Footprint.x,
                        Height = bld.Footprint.y,
                        Targeting = TargetingMode.Tile,
                        NativeRef = bld.NativeObject
                    }, bld.Detail);
                }

                // 4. Wall button token (Invariant #3: query WallButtonUI.CheapestWallCost(bc), never patch PlaceWall)
                int wallCost = 3;
                try
                {
                    var bc = RunContext.Fight;
                    if (bc != null)
                    {
                        var wallBtns = CatMenu.Diagnostics.Il2Reflect.FindAll<TugOfWar.UI.WallButtonUI>();
                        if (wallBtns.Count > 0 && wallBtns[0] != null)
                            wallCost = wallBtns[0].CheapestWallCost(bc);
                    }
                }
                catch { }
                AddToken(new EntityTokenRecord
                {
                    Kind = AiEntityKind.WallButton,
                    EntityId = "wall_standard",
                    DisplayName = "Wall",
                    Cost = wallCost,
                    Affordable = CheatsService.BuildFree || supply >= wallCost,
                    Targeting = TargetingMode.Tile
                }, "Defensive yard wall shield");

                // 5. Major Lane Threat Clusters
                for (int l = 0; l < FullGameObservation.LaneCount; l++)
                {
                    float enemyHp = 0f, enemyDps = 0f;
                    int carrion = 0;
                    for (int b = 0; b < FullGameObservation.LaneBins; b++)
                    {
                        enemyHp += laneGrid[l, b].EnemyHp;
                        enemyDps += laneGrid[l, b].EnemyDps;
                        carrion += laneGrid[l, b].CarrionWalkerCount;
                    }
                    if (enemyHp > 0f)
                    {
                        AddToken(new EntityTokenRecord
                        {
                            Kind = AiEntityKind.LaneThreatCluster,
                            EntityId = carrion > 0 ? $"threat_carrion_lane_{l}" : $"threat_lane_{l}",
                            DisplayName = carrion > 0 ? $"Carrion Walker Threat Lane {l}" : $"Enemy Cluster Lane {l}",
                            Lane = l
                        }, carrion > 0 ? "carrion walker building hunter threat" : "enemy lane cluster");
                    }
                }
            }
            else if (obs.Phase == CampaignPhase.Map)
            {
                foreach (var floor in CampaignBridge.CaptureMapFloors())
                {
                    foreach (var node in floor)
                    {
                        if (!node.IsReachableNext && !CheatsService.TravelAnywhere) continue;
                        AddToken(new EntityTokenRecord
                        {
                            Kind = AiEntityKind.CampaignChoice,
                            EntityId = $"map_node_{node.TypeLabel}_{node.Id}",
                            DisplayName = $"Floor {node.Floor + 1} {node.TypeLabel}",
                            Affordable = true,
                            NativeRef = node
                        }, node.TypeLabel + " " + node.ConditionId);
                    }
                }
            }
            else if (obs.Phase == CampaignPhase.Anomaly)
            {
                var ev = EventsHistoryService.CaptureLiveEvent();
                if (ev != null)
                {
                    foreach (var ch in ev.Choices)
                    {
                        AddToken(new EntityTokenRecord
                        {
                            Kind = AiEntityKind.CampaignChoice,
                            EntityId = $"anomaly_{ev.Id}_{ch.Index}",
                            DisplayName = ch.Label,
                            Affordable = string.IsNullOrEmpty(ch.BlockedReason),
                            NativeRef = ch
                        }, ch.Label + " " + ch.PreviewDelta);
                    }
                }
            }
            else
            {
                // Generic interactive buttons across Bazaar, Workshop, Hearth, Shrine, Rewards, Lattice, RaceSelect
                var btns = CampaignBridge.DiscoverActiveScreenButtons();
                for (int i = 0; i < btns.Count; i++)
                {
                    string bname = btns[i].gameObject?.name ?? $"Option_{i}";
                    AddToken(new EntityTokenRecord
                    {
                        Kind = AiEntityKind.CampaignChoice,
                        EntityId = $"ui_btn_{obs.Phase}_{i}",
                        DisplayName = bname,
                        Cost = 0,
                        Affordable = gold >= 0,
                        NativeRef = i
                    }, bname);
                }
            }

            // Active Relics & Conditions
            foreach (var rel in CatalogIndex.GetOwnedRelics())
            {
                AddToken(new EntityTokenRecord
                {
                    Kind = AiEntityKind.ActiveRelic,
                    EntityId = rel.Id,
                    DisplayName = rel.Name,
                    Affordable = true,
                    NativeRef = rel.NativeObject
                }, rel.Detail);
            }
            foreach (string cid in ModesService.ActiveFightConditions)
            {
                AddToken(new EntityTokenRecord
                {
                    Kind = AiEntityKind.ActiveCondition,
                    EntityId = cid,
                    DisplayName = CatalogIndex.ConditionNameSafe(cid),
                    Affordable = true
                }, CatalogIndex.ConditionDescriptionSafe(cid, mayWarmFromMap: false));
            }

            // Build sparse relational edges (0=AccordPartner, 1=PermanentColumn, 2=ModuleDock, 3=AuraReach, 4=TurretArc)
            int edgeCount = 0;
            void AddEdge(int src, int dst, RelationalEdgeType type)
            {
                if (edgeCount >= FullGameObservation.MaxEdges) return;
                int eBase = edgeCount * 3;
                obs.Edges[eBase + 0] = src;
                obs.Edges[eBase + 1] = dst;
                obs.Edges[eBase + 2] = (int)type;
                edgeCount++;
            }

            int hasteCol = obs.YardSnap != null ? Math.Clamp(obs.YardSnap.Width / 3, 1, Math.Max(1, obs.YardSnap.Width - 2)) : 4;
            var yardTokens = obs.TokenRecords.Where(t => t.Kind == AiEntityKind.YardBuilding).ToList();
            for (int i = 0; i < yardTokens.Count; i++)
            {
                var a = yardTokens[i];
                if (a.TileX == hasteCol)
                    AddEdge(a.Index, a.Index, RelationalEdgeType.PermanentColumn);
                if (a.TileX <= 4)
                    AddEdge(a.Index, a.Index, RelationalEdgeType.TurretArc);

                for (int j = i + 1; j < yardTokens.Count; j++)
                {
                    var b = yardTokens[j];
                    int manhattan = Math.Abs(a.TileX - b.TileX) + Math.Abs(a.TileY - b.TileY);
                    if (manhattan == 1)
                    {
                        AddEdge(a.Index, b.Index, RelationalEdgeType.AccordPartner);
                        AddEdge(b.Index, a.Index, RelationalEdgeType.ModuleDock);
                    }
                    else if (manhattan <= 3)
                    {
                        AddEdge(a.Index, b.Index, RelationalEdgeType.AuraReach);
                    }
                }
            }
        }

        private static void PopulateGlobalContext(FullGameObservation obs, float[] steeringVector3)
        {
            int phaseIdx = Math.Clamp((int)obs.Phase, 0, 14);
            obs.Global[phaseIdx] = 1f;

            var r = RunContext.Run;
            float hp = 100f, maxHp = 100f;
            try { if (r != null) { hp = r.StrongholdHP; maxHp = Math.Max(1f, r.StrongholdMaxHP); } } catch { }

            float now = InstanceRegistry.Clock;
            float supply = RunContext.FightSupply;
            float dt = Math.Max(0.01f, now - _prevSupplyTime);
            if (dt < 1.5f && RunContext.InFight)
                _smoothedSupplyVelocity = 0.8f * _smoothedSupplyVelocity + 0.2f * ((supply - _prevSupply) / dt);
            else
                _smoothedSupplyVelocity = 0f;
            _prevSupply = supply;
            _prevSupplyTime = now;

            obs.Global[15] = Math.Clamp(hp / maxHp, 0f, 1.5f);
            obs.Global[16] = LogNorm(maxHp, 500f);
            obs.Global[17] = LogNorm(RunContext.RealGold, 2000f);
            obs.Global[18] = RunContext.FightSupplyCap > 0f ? Math.Clamp(supply / RunContext.FightSupplyCap, 0f, 1.5f) : 0f;
            obs.Global[19] = LogNorm(supply, 200f);
            obs.Global[20] = Math.Clamp(_smoothedSupplyVelocity / 10f, -1f, 1f);
            obs.Global[21] = Math.Clamp(RunContext.Escalation / 30f, 0f, 2f);
            obs.Global[22] = (float)Math.Sin(now * 0.5);
            obs.Global[23] = Math.Clamp(RunContext.CurrentAct / 3f, 0f, 2f);
            obs.Global[24] = Math.Clamp(RunContext.CurrentFloor / 15f, 0f, 2f);
            obs.Global[25] = r != null ? Math.Clamp(r.CurrentNodeId / 50f, -0.1f, 2f) : 0f;

            int effTrial = Math.Clamp(RunContext.EffectiveTrialLevel, 0, 13);
            for (int t = 0; t <= 13; t++)
                obs.Global[26 + t] = t <= effTrial && effTrial > 0 ? 1f : (t == 0 && effTrial == 0 ? 1f : 0f);

            obs.Global[40] = (float)ModesService.CurrentMultiplier;
            obs.Global[41] = Math.Clamp(ModesService.PlaysRemaining / 10f, 0f, 1f);
            obs.Global[42] = TimeRushService.EffectiveOn ? (float)TimeRushService.Fraction : 1f;
            obs.Global[43] = CoopSyncService.InCoop ? 1f : 0f;
            obs.Global[44] = SaveRealmManager.IsAiIsolated ? 1f : 0f;

            if (steeringVector3 != null && steeringVector3.Length >= 3)
            {
                obs.Global[45] = Math.Clamp(steeringVector3[0], -2f, 2f);
                obs.Global[46] = Math.Clamp(steeringVector3[1], -2f, 2f);
                obs.Global[47] = Math.Clamp(steeringVector3[2], -2f, 2f);
            }
        }

        private static float LogNorm(float val, float scale) =>
            val <= 0f ? 0f : (float)(Math.Log(1.0 + val) / Math.Log(1.0 + scale));

        private static float HashScalar(string s)
        {
            unchecked
            {
                uint h = 2166136261u;
                foreach (char c in s ?? "") { h ^= c; h *= 16777619u; }
                return ((h & 0xFFFF) / 32767.5f) - 1f;
            }
        }
    }
}
