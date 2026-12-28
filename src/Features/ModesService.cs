using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using CatMenu.Core;
using CatMenu.GameBridge;
using TugOfWar.Battle;
using TugOfWar.Bootstrap;
using TugOfWar.Map;
using TugOfWar.Run;
using BC = TugOfWar.Battle.Conditions.BattlefieldConditions;

namespace CatMenu.Features
{
    /// <summary>
    /// Stacked Battlefield Conditions (Invariant #7: capped at MaxConditions = 6 unless explicitly overridden
    /// inside an isolated SaveRealm.AiIsolated QA stress harness) and Random Cost Mode.
    /// Uses clean effective-config resolution with TrialsService (zero per-frame global setting mutation).
    /// </summary>
    public static class ModesService
    {
        public const int MaxConditions = 6;
        private static readonly System.Random Rng = new System.Random();

        public static int CondMode; // 0 off, 1 random, 2 picked list
        public static int RandMin = 1;
        public static int RandMax = 1;
        public static bool AllowDupes;
        public static bool IncludeBoss;
        public static readonly List<string> Picked = new List<string>();
        public static int QaIsolatedMaxConditionsOverride; // >6 allowed ONLY when SaveRealmManager.IsAiIsolated

        public static bool RandomCost;
        public static double CostMin = 0.5;
        public static double CostMax = 2.0;
        public static int CostEvery = 1;
        public static bool ShowMultBox = true;

        public static double CurrentMultiplier { get; private set; } = 1.0;
        public static int PlaysRemaining { get; set; } = 1;
        public static int ActiveFightNodeId { get; private set; } = int.MinValue;
        public static readonly List<string> ActiveFightConditions = new List<string>();

        private static ConfigEntry<int> _cMode, _cMin, _cMax, _cEvery;
        private static ConfigEntry<bool> _cDupes, _cBoss, _cCost, _cShowMult;
        private static ConfigEntry<string> _cPicked;
        private static ConfigEntry<float> _cCostMin, _cCostMax;
        private static bool _dirty;
        private static float _saveAt;

        private static readonly Dictionary<int, List<string>> NodeConditions = new Dictionary<int, List<string>>();
        private static readonly Dictionary<int, string> OriginalNodeCondition = new Dictionary<int, string>();
        private static string _assignKey = "";
        private static string _pendingHash = "";
        private static float _pendingAt;
        private static float _mapNextAt;
        private static bool _warmedMapDescs;

        private static readonly Dictionary<string, object> SavedStaticScalars = new Dictionary<string, object>();
        private static bool _staticsScaled;
        private static bool _sawFightWhileScaled;
        private static float _scaledAt;
        private static bool _applyingExtraConditions;
        private static bool _combiningText;
        private static bool _bonusTicksGuard;
        private static MethodInfo _bonusTicksMethod;

        [ThreadStatic] private static int _costCallDepth;
        private static int _playDepth;
        private static float _supplyBeforePlay;
        private static bool _playUsedCostGetter;

        public static int EffectiveConditionCap =>
            SaveRealmManager.IsAiIsolated && QaIsolatedMaxConditionsOverride > MaxConditions
                ? QaIsolatedMaxConditionsOverride
                : MaxConditions;

        public static bool EffectiveConditionsActive => CondMode != 0 || TrialsService.ActiveModdedLevel >= 13;
        public static bool EffectiveRandomCostActive => RandomCost || TrialsService.EffectiveRandomCost;
        public static double EffectiveCostLow => TrialsService.EffectiveRandomCost ? 0.5 : Math.Min(CostMin, CostMax);
        public static double EffectiveCostHigh => TrialsService.EffectiveRandomCost ? 2.0 : Math.Max(CostMin, CostMax);
        public static int EffectiveCostEvery => TrialsService.EffectiveRandomCost ? 3 : Math.Max(1, CostEvery);
        private static bool IsMultiplierNonIdentity => EffectiveRandomCostActive && Math.Abs(CurrentMultiplier - 1.0) > 0.0001;

        public static void Load(ConfigFile cfg)
        {
            _cMode = cfg.Bind("Conditions", "Mode", 0, "0 = off, 1 = random per fight, 2 = picked list.");
            _cMin = cfg.Bind("Conditions", "RandomMin", 1, "Minimum random conditions per fight.");
            _cMax = cfg.Bind("Conditions", "RandomMax", 1, "Maximum random conditions per fight.");
            _cDupes = cfg.Bind("Conditions", "AllowDuplicates", false, "Allow duplicate conditions whose magnitudes stack.");
            _cBoss = cfg.Bind("Conditions", "IncludeBossFights", false, "Apply stacked conditions to boss fights too.");
            _cPicked = cfg.Bind("Conditions", "PickedList", "", "Comma-separated condition IDs for mode 2.");
            _cCost = cfg.Bind("RandomCost", "Enabled", false, "Random cost mode.");
            _cCostMin = cfg.Bind("RandomCost", "Lowest", 0.5f, "Lowest cost multiplier.");
            _cCostMax = cfg.Bind("RandomCost", "Highest", 2.0f, "Highest cost multiplier.");
            _cEvery = cfg.Bind("RandomCost", "EveryPlays", 1, "Reroll multiplier every N plays.");
            _cShowMult = cfg.Bind("RandomCost", "ShowMultiplierBox", true, "Show active multiplier HUD widget in fights.");

            CondMode = Math.Clamp(_cMode.Value, 0, 2);
            RandMin = Math.Max(0, _cMin.Value);
            RandMax = Math.Max(RandMin, _cMax.Value);
            AllowDupes = _cDupes.Value;
            IncludeBoss = _cBoss.Value;
            Picked.Clear();
            Picked.AddRange((_cPicked.Value ?? "").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0));
            RandomCost = _cCost.Value;
            CostMin = Math.Max(0.0, _cCostMin.Value);
            CostMax = Math.Max(CostMin, _cCostMax.Value);
            CostEvery = Math.Max(1, _cEvery.Value);
            ShowMultBox = _cShowMult.Value;
            RerollMultiplier(announce: false);
        }

        public static void SetShowMultiplierBox(bool v)
        {
            ShowMultBox = v;
            if (_cShowMult != null) _cShowMult.Value = v;
        }

        public static void MarkChanged()
        {
            _dirty = true;
            _saveAt = InstanceRegistry.Clock + 1.2f;
        }

        public static void NotifyTrialChanged()
        {
            RerollMultiplier(announce: false);
            _assignKey = "";
        }

        public static void Tick()
        {
            _playDepth = 0;
            if (_dirty && InstanceRegistry.Clock > _saveAt)
            {
                _dirty = false;
                try
                {
                    _cMode.Value = CondMode; _cMin.Value = RandMin; _cMax.Value = RandMax;
                    _cDupes.Value = AllowDupes; _cBoss.Value = IncludeBoss; _cPicked.Value = string.Join(",", Picked);
                    _cCost.Value = RandomCost; _cCostMin.Value = (float)CostMin; _cCostMax.Value = (float)CostMax; _cEvery.Value = CostEvery;
                }
                catch { }
            }
            TickStaticRestore();
            TickMapConditions();
        }

        public static string DescribeConditionSet(IEnumerable<string> ids)
        {
            if (ids == null) return "none";
            var groups = ids.GroupBy(x => x).Select(g => CatalogIndex.ConditionNameSafe(g.Key) + (g.Count() > 1 ? " x" + g.Count() : ""));
            string s = string.Join(", ", groups);
            return s.Length == 0 ? "none" : s;
        }

        public static List<string> ConditionsForNode(MapNode node)
        {
            if (node == null) return null;
            int id;
            try { id = node.Id; } catch { return null; }
            if (id == ActiveFightNodeId && ActiveFightConditions.Count > 0) return ActiveFightConditions;
            return NodeConditions.TryGetValue(id, out var list) ? list : null;
        }

        private static bool IsNodeEligible(MapNode node)
        {
            try
            {
                var t = node.Type;
                return t == NodeType.Skirmish || t == NodeType.Elite || ((IncludeBoss || TrialsService.ActiveModdedLevel >= 13) && t == NodeType.Boss);
            }
            catch { return false; }
        }

        private static List<string> RollConditions(MapNode node)
        {
            var all = CatalogIndex.AllConditionIds();
            var list = new List<string>();
            if (all.Count == 0) return list;
            int cap = EffectiveConditionCap;

            if (TrialsService.ActiveModdedLevel >= 13 && node != null)
            {
                bool elite = false;
                try { elite = node.Type == NodeType.Elite || TrialsService.IsHiddenElite(node); } catch { }
                int want = Math.Min(Math.Min(cap, all.Count), TrialsService.RollTrial13ConditionCount(elite, RunContext.CurrentAct, Rng));
                var pool13 = new List<string>(all);
                for (int i = 0; i < want; i++) { int k = Rng.Next(pool13.Count); list.Add(pool13[k]); pool13.RemoveAt(k); }
                return list;
            }

            if (CondMode == 2)
            {
                foreach (string id in Picked)
                    if (all.Contains(id) && (AllowDupes || !list.Contains(id)) && list.Count < cap)
                        list.Add(id);
                return list;
            }

            int lo = Math.Max(0, Math.Min(RandMin, RandMax));
            int hi = Math.Max(RandMin, RandMax);
            int count = Math.Min(cap, Rng.Next(lo, hi + 1));
            if (!AllowDupes) count = Math.Min(count, all.Count);
            var pool = new List<string>(all);
            for (int i = 0; i < count; i++)
            {
                if (AllowDupes) list.Add(all[Rng.Next(all.Count)]);
                else { int k = Rng.Next(pool.Count); list.Add(pool[k]); pool.RemoveAt(k); }
            }
            return list;
        }

        public static void BeforeStartBattle(MapNode node)
        {
            try { TrialsService.RevealHiddenEliteIfNeeded(node); } catch { }
            if (!EffectiveConditionsActive || node == null || !IsNodeEligible(node)) return;
            try
            {
                RestoreStaticConditionNumbers();
                ActiveFightConditions.Clear();
                if (NodeConditions.TryGetValue(node.Id, out var pre)) ActiveFightConditions.AddRange(pre);
                else ActiveFightConditions.AddRange(RollConditions(node));

                int cap = EffectiveConditionCap;
                if (ActiveFightConditions.Count > cap)
                    ActiveFightConditions.RemoveRange(cap, ActiveFightConditions.Count - cap);

                ActiveFightNodeId = node.Id;
                node.BattleConditionId = ActiveFightConditions.Count > 0 ? ActiveFightConditions[0] : null;
                ScaleDuplicateConditionNumbers();
                ToastBus.Push("Battlefield conditions: " + DescribeConditionSet(ActiveFightConditions));
            }
            catch (Exception e) { Plugin.LogWarn("ModesService.BeforeStartBattle", e); }
        }

        public static void AfterApplyBattlefieldCondition(BattleController bc)
        {
            if (_applyingExtraConditions || !EffectiveConditionsActive || ActiveFightConditions.Count < 2 || bc == null)
                return;
            string primary = null;
            try { primary = bc.BattleConditionId; } catch { }
            if (primary != ActiveFightConditions[0]) return;

            _applyingExtraConditions = true;
            bool blood = false, buried = false, cold = false, brood = false, revel = false;
            void CaptureFlags()
            {
                try { blood |= bc.BloodMoonEnemyDeathAoe; } catch { }
                try { buried |= bc.BuriedYardDebris; } catch { }
                try { cold |= bc.ColdMusterHurtsPlayerSpawns; } catch { }
                try { brood |= bc.LastBroodEnemySpawnersBurst; } catch { }
                try { revel |= bc.NightRevelLightShow; } catch { }
            }

            try
            {
                CaptureFlags();
                foreach (string id in ActiveFightConditions.Skip(1).Distinct())
                {
                    if (id == primary) continue;
                    try { bc.BattleConditionId = id; bc.ApplyBattlefieldCondition(); } catch { }
                    CaptureFlags();
                }
            }
            finally
            {
                try { bc.BattleConditionId = primary; } catch { }
                try { bc.BloodMoonEnemyDeathAoe = blood; } catch { }
                try { bc.BuriedYardDebris = buried; } catch { }
                try { bc.ColdMusterHurtsPlayerSpawns = cold; } catch { }
                try { bc.LastBroodEnemySpawnersBurst = brood; } catch { }
                try { bc.NightRevelLightShow = revel; } catch { }
                _applyingExtraConditions = false;
            }
        }

        private static void ScaleDuplicateConditionNumbers()
        {
            var counts = ActiveFightConditions.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
            int CountOf(Func<string> idFn)
            {
                string id = RunContext.Safe(idFn);
                return id.Length > 0 && counts.TryGetValue(id, out int c) ? c : 0;
            }

            int cold = CountOf(() => BC.ColdMuster);
            int brood = CountOf(() => BC.LastBrood);
            int blood = CountOf(() => BC.BloodMoon);
            int early = CountOf(() => BC.EarlyEscalation);
            int shortS = CountOf(() => BC.ShortSupply);
            int buried = CountOf(() => BC.BuriedYard);
            if (cold < 2 && brood < 2 && blood < 2 && early < 2 && shortS < 2 && buried < 2) return;

            try
            {
                void Remember(string k, object v) { if (!SavedStaticScalars.ContainsKey(k)) SavedStaticScalars[k] = v; }
                Remember("cm1", BC.ColdMusterSpawnDamageActOne); Remember("cm2", BC.ColdMusterSpawnDamageActTwo); Remember("cm3", BC.ColdMusterSpawnDamageActThree);
                Remember("lb1", BC.LastBroodBurstCountActOne); Remember("lb2", BC.LastBroodBurstCountActTwo); Remember("lb3", BC.LastBroodBurstCountActThree);
                Remember("bm1", BC.BloodMoonDeathDamageActOne); Remember("bm2", BC.BloodMoonDeathDamageActTwo); Remember("bm3", BC.BloodMoonDeathDamageActThree);
                Remember("ee", BC.EarlyEscalationStacks); Remember("ssk", BC.ShortSupplyKeptFraction); Remember("ssc", BC.ShortSupplyCutPercent);
                Remember("deb", Tuning.Debris.ConditionCountMultiplier);

                if (cold > 1) { BC.ColdMusterSpawnDamageActOne *= cold; BC.ColdMusterSpawnDamageActTwo *= cold; BC.ColdMusterSpawnDamageActThree *= cold; }
                if (brood > 1) { BC.LastBroodBurstCountActOne *= brood; BC.LastBroodBurstCountActTwo *= brood; BC.LastBroodBurstCountActThree *= brood; }
                if (blood > 1) { BC.BloodMoonDeathDamageActOne *= blood; BC.BloodMoonDeathDamageActTwo *= blood; BC.BloodMoonDeathDamageActThree *= blood; }
                if (early > 1) BC.EarlyEscalationStacks *= early;
                if (shortS > 1)
                {
                    float kept = (float)Math.Pow(BC.ShortSupplyKeptFraction, shortS);
                    BC.ShortSupplyKeptFraction = kept;
                    BC.ShortSupplyCutPercent = (int)Math.Round(100 * (1 - kept));
                }
                if (buried > 1) Tuning.Debris.ConditionCountMultiplier *= buried;
                _staticsScaled = true;
                _sawFightWhileScaled = false;
                _scaledAt = InstanceRegistry.Clock;
            }
            catch { RestoreStaticConditionNumbers(); }
        }

        private static void RestoreStaticConditionNumbers()
        {
            if (SavedStaticScalars.Count == 0) { _staticsScaled = false; return; }
            try
            {
                if (SavedStaticScalars.TryGetValue("cm1", out var v)) BC.ColdMusterSpawnDamageActOne = (float)v;
                if (SavedStaticScalars.TryGetValue("cm2", out v)) BC.ColdMusterSpawnDamageActTwo = (float)v;
                if (SavedStaticScalars.TryGetValue("cm3", out v)) BC.ColdMusterSpawnDamageActThree = (float)v;
                if (SavedStaticScalars.TryGetValue("lb1", out v)) BC.LastBroodBurstCountActOne = (int)v;
                if (SavedStaticScalars.TryGetValue("lb2", out v)) BC.LastBroodBurstCountActTwo = (int)v;
                if (SavedStaticScalars.TryGetValue("lb3", out v)) BC.LastBroodBurstCountActThree = (int)v;
                if (SavedStaticScalars.TryGetValue("bm1", out v)) BC.BloodMoonDeathDamageActOne = (float)v;
                if (SavedStaticScalars.TryGetValue("bm2", out v)) BC.BloodMoonDeathDamageActTwo = (float)v;
                if (SavedStaticScalars.TryGetValue("bm3", out v)) BC.BloodMoonDeathDamageActThree = (float)v;
                if (SavedStaticScalars.TryGetValue("ee", out v)) BC.EarlyEscalationStacks = (int)v;
                if (SavedStaticScalars.TryGetValue("ssk", out v)) BC.ShortSupplyKeptFraction = (float)v;
                if (SavedStaticScalars.TryGetValue("ssc", out v)) BC.ShortSupplyCutPercent = (int)v;
                if (SavedStaticScalars.TryGetValue("deb", out v)) Tuning.Debris.ConditionCountMultiplier = (int)v;
            }
            catch { }
            SavedStaticScalars.Clear();
            _staticsScaled = false;
        }

        private static void TickStaticRestore()
        {
            if (!_staticsScaled) return;
            if (RunContext.InFight) _sawFightWhileScaled = true;
            else if (_sawFightWhileScaled || InstanceRegistry.Clock - _scaledAt > 120f)
                RestoreStaticConditionNumbers();
        }

        private static void TickMapConditions()
        {
            if (InstanceRegistry.Clock < _mapNextAt) return;
            _mapNextAt = InstanceRegistry.Clock + 1f;
            var r = RunContext.Run;
            if (r == null || RunContext.InFight || EventsHistoryService.IsPreviewActive) return;

            if (!EffectiveConditionsActive)
            {
                if (OriginalNodeCondition.Count > 0 || NodeConditions.Count > 0)
                {
                    try
                    {
                        var nodes = r.Map?.Nodes;
                        if (nodes != null)
                            for (int i = 0; i < nodes.Count; i++)
                                if (nodes[i] != null && OriginalNodeCondition.TryGetValue(nodes[i].Id, out string orig))
                                    nodes[i].BattleConditionId = orig;
                    }
                    catch { }
                    OriginalNodeCondition.Clear();
                    NodeConditions.Clear();
                    _assignKey = "";
                }
                return;
            }

            if (TrialsService.ActiveModdedLevel >= 13) TrialsService.PlaceHiddenElites(r);
            if (!_warmedMapDescs && RunContext.Fight == null)
            {
                _warmedMapDescs = true;
                CatalogIndex.WarmConditionsOnCampaignMap();
            }

            string hash = $"T{TrialsService.ActiveModdedLevel}|{CondMode}|{RandMin}|{RandMax}|{AllowDupes}|{IncludeBoss}|{string.Join(",", Picked)}";
            if (hash != _pendingHash) { _pendingHash = hash; _pendingAt = InstanceRegistry.Clock + 1.2f; return; }
            if (InstanceRegistry.Clock < _pendingAt) return;

            string mapKey = $"{RunContext.CurrentRunId}|{r.MapSeed}|{r.CurrentAct}#{hash}";
            if (mapKey == _assignKey) return;

            if (!TryLoadAssignedFromStore(r, mapKey))
            {
                NodeConditions.Clear();
                var nodes = r.Map?.Nodes;
                if (nodes != null)
                {
                    for (int i = 0; i < nodes.Count; i++)
                    {
                        var n = nodes[i];
                        if (n == null || n.Id == r.CurrentNodeId || (r.VisitedNodeIds != null && r.VisitedNodeIds.Contains(n.Id)) || !IsNodeEligible(n))
                            continue;
                        if (!OriginalNodeCondition.ContainsKey(n.Id)) OriginalNodeCondition[n.Id] = n.BattleConditionId;
                        var rolled = RollConditions(n);
                        NodeConditions[n.Id] = rolled;
                        n.BattleConditionId = rolled.Count > 0 ? rolled[0] : null;
                    }
                }
                SaveAssignedToStore(mapKey);
            }
            _assignKey = mapKey;
        }

        private static bool TryLoadAssignedFromStore(RunState r, string mapKey)
        {
            if (!StateStore.State.MapConditions.TryGetValue(mapKey, out var stored) || stored.Count == 0)
                return false;
            NodeConditions.Clear();
            foreach (var kv in stored)
            {
                NodeConditions[kv.Key] = new List<string>(kv.Value.Conditions);
                if (!OriginalNodeCondition.ContainsKey(kv.Key))
                    OriginalNodeCondition[kv.Key] = kv.Value.OriginalConditionId;
            }
            var nodes = r.Map?.Nodes;
            if (nodes != null)
            {
                for (int i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    if (n != null && NodeConditions.TryGetValue(n.Id, out var l))
                        n.BattleConditionId = l.Count > 0 ? l[0] : null;
                }
            }
            return true;
        }

        private static void SaveAssignedToStore(string mapKey)
        {
            var dict = new Dictionary<int, AssignedNodeConditions>();
            foreach (var kv in NodeConditions)
            {
                dict[kv.Key] = new AssignedNodeConditions
                {
                    Conditions = new List<string>(kv.Value),
                    OriginalConditionId = OriginalNodeCondition.TryGetValue(kv.Key, out string o) ? o : null
                };
            }
            StateStore.State.MapConditions[mapKey] = dict;
            StateStore.SaveState();
        }

        public static void AdjustBonusLatticeTicks(RunState run, MapNode node, ref int ticks, ref string source)
        {
            if (_bonusTicksGuard || !EffectiveConditionsActive) return;
            var list = ConditionsForNode(node);
            if (list == null || list.Count < 2) return;
            _bonusTicksGuard = true;
            string old = null;
            try
            {
                old = node.BattleConditionId;
                _bonusTicksMethod ??= typeof(GameDirector).GetMethods().FirstOrDefault(m => m.Name == "ComputeBonusTicks" && m.IsStatic && m.GetParameters().Length == 3);
                if (_bonusTicksMethod == null) return;
                node.BattleConditionId = null;
                var args = new object[] { run, node, null };
                int without = Convert.ToInt32(_bonusTicksMethod.Invoke(null, args));
                int per = ticks - without;
                if (per > 0)
                {
                    ticks += per * (list.Count - 1);
                    source = (source ?? "") + $" + {list.Count - 1} extra condition{(list.Count == 2 ? "" : "s")}";
                }
            }
            catch { }
            finally
            {
                try { node.BattleConditionId = old; } catch { }
                _bonusTicksGuard = false;
            }
        }

        public static void CombineTooltipName(string id, ref string result)
        {
            if (_combiningText || _applyingExtraConditions || !EffectiveConditionsActive || RunContext.InFight || ActiveFightConditions.Count < 2 || id != ActiveFightConditions[0])
                return;
            _combiningText = true;
            try { result = DescribeConditionSet(ActiveFightConditions); }
            finally { _combiningText = false; }
        }

        public static void CombineTooltipDescription(string id, ref string result)
        {
            CatalogIndex.RememberConditionDescription(id, result, fromCombinedHook: _combiningText || (ActiveFightConditions.Count > 1 && id == ActiveFightConditions[0] && (result ?? "").Contains("\n")));
            if (_combiningText || _applyingExtraConditions || !EffectiveConditionsActive || RunContext.InFight || ActiveFightConditions.Count < 2 || id != ActiveFightConditions[0])
                return;
            _combiningText = true;
            try
            {
                var lines = ActiveFightConditions.GroupBy(x => x)
                    .Select(g => $"{CatalogIndex.ConditionNameSafe(g.Key)}{(g.Count() > 1 ? " x" + g.Count() : "")}: {CatalogIndex.ConditionDescriptionSafe(g.Key, mayWarmFromMap: false)}");
                result = string.Join("\n", lines);
            }
            finally { _combiningText = false; }
        }

        // ------------------------------------------------------------------ Random Cost Mode

        public static void RerollMultiplier(bool announce)
        {
            double lo = EffectiveCostLow, hi = EffectiveCostHigh;
            CurrentMultiplier = Math.Round(lo + Rng.NextDouble() * (hi - lo), 2);
            PlaysRemaining = EffectiveCostEvery;
            if (announce) ToastBus.Push($"Random cost: prices now x{CurrentMultiplier:0.00}");
        }

        public static void EnterCostGetter() => _costCallDepth++;

        public static void ExitCostGetterInt(ref int value)
        {
            if (--_costCallDepth > 0) return;
            if (_costCallDepth < 0) _costCallDepth = 0;
            if (!IsMultiplierNonIdentity || value <= 0) return;
            value = (int)Math.Max(0, Math.Round(value * CurrentMultiplier, MidpointRounding.AwayFromZero));
            if (_playDepth > 0) _playUsedCostGetter = true;
        }

        public static void ExitCostGetterFloat(ref float value)
        {
            if (--_costCallDepth > 0) return;
            if (_costCallDepth < 0) _costCallDepth = 0;
            if (!IsMultiplierNonIdentity || value <= 0f) return;
            value = (float)Math.Max(0.0, Math.Round(value * CurrentMultiplier, 2));
            if (_playDepth > 0) _playUsedCostGetter = true;
        }

        public static void BeginTrackedPlay()
        {
            if (_playDepth++ != 0) return;
            _supplyBeforePlay = RunContext.FightSupply;
            _playUsedCostGetter = false;
        }

        public static void EndTrackedPlay(bool succeeded, bool wasFree)
        {
            if (--_playDepth != 0) { if (_playDepth < 0) _playDepth = 0; return; }
            if (!succeeded || !EffectiveRandomCostActive || !RunContext.InFight) return;
            try
            {
                var pool = RunContext.Fight?.PlayerResource;
                if (pool != null && !wasFree && !_playUsedCostGetter && IsMultiplierNonIdentity)
                {
                    float after = pool.Amount;
                    float spent = _supplyBeforePlay - after;
                    if (spent > 0.0001f)
                    {
                        if (CurrentMultiplier > 1.0)
                            pool._amount = (float)Math.Max(0.0, after - spent * (CurrentMultiplier - 1.0));
                        else
                            pool._amount = (float)Math.Min(Math.Max(pool.Capacity, after), after + spent * (1.0 - CurrentMultiplier));
                    }
                }
            }
            catch { }
            if (--PlaysRemaining <= 0) RerollMultiplier(announce: true);
        }
    }
}
