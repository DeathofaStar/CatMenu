using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using CatMenu.Core;
using CatMenu.Diagnostics;
using CatMenu.Features;
using TugOfWar.Battle.Conditions;
using TugOfWar.Bootstrap;
using TugOfWar.Buildings;
using TugOfWar.Buildings.Blueprints;
using TugOfWar.Cards;
using TugOfWar.Cards.Catalog;
using TugOfWar.Relics;
using TugOfWar.Run;
using TugOfWar.Run.Custom;

namespace CatMenu.GameBridge
{
    /// <summary>
    /// Indexed catalog service for cards, buildings, blueprints, overhauls, relics, events, and battlefield conditions.
    /// Enforces Invariant #5 (Count/Length + get_Item(i) only) and Invariant #6 (never querying
    /// BattlefieldConditions.DisplayName or Description during fight startup).
    /// </summary>
    public static class CatalogIndex
    {
        private static List<CatalogEntry> _cardCatalog;
        private static List<CatalogEntry> _relicCatalog;
        private static bool _relicCatalogAllRaces;
        private static List<CatalogEntry> _buildingCatalog;
        private static List<CatalogEntry> _conditionCatalog;
        private static List<BuildingCatalogs.BuildingSet> _buildingSets;
        private static bool _blueprintsSeeded;
        private static string _mixedBloodRunId = "";
        private static readonly Dictionary<string, string> BlueprintKeyCache = new Dictionary<string, string>();
        private static Dictionary<string, string> _conditionPropertyNames;
        private static readonly Dictionary<string, string> ConditionDescriptions = new Dictionary<string, string>();
        private static HashSet<string> _ownedBuildingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static float _ownedNextAt;

        public static void InvalidateRunCaches()
        {
            _cardCatalog = null;
            _relicCatalog = null;
            _buildingCatalog = null;
        }

        public static string NormalizeKey(string s) =>
            new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

        // ------------------------------------------------------------------ races & Mixed Blood

        private static List<BuildingCatalogs.BuildingSet> GetBuildingSets()
        {
            if (_buildingSets != null) return _buildingSets;
            _buildingSets = new List<BuildingCatalogs.BuildingSet>();
            try { _buildingSets.Add(BuildingCatalogs.CreateBloomwarden()); } catch (Exception e) { Plugin.LogWarn("CreateBloomwarden", e); }
            try { _buildingSets.Add(BuildingCatalogs.CreateIronConcord()); } catch (Exception e) { Plugin.LogWarn("CreateIronConcord", e); }
            try { _buildingSets.Add(BuildingCatalogs.CreateHollowChoir()); } catch (Exception e) { Plugin.LogWarn("CreateHollowChoir", e); }
            return _buildingSets;
        }

        public static List<string> AllRaceIds()
        {
            var ids = new List<string>();
            foreach (var set in GetBuildingSets())
            {
                string id = RunContext.Safe(() => set.RaceId);
                if (id.Length > 0 && !ids.Contains(id)) ids.Add(id);
            }
            if (ids.Count == 0)
            {
                foreach (RaceChoice rc in Enum.GetValues(typeof(RaceChoice)))
                {
                    string id = RunContext.Safe(() => RaceChoices.IdOf(rc));
                    if (id.Length > 0 && !ids.Contains(id)) ids.Add(id);
                }
            }
            return ids;
        }

        public static HashSet<string> ActiveContentRaces(RunState r)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (r == null) return set;
            string own = RunContext.Safe(() => r.Race.RaceId);
            if (own.Length > 0) set.Add(own);
            try
            {
                var arr = r.Race.ContentRaceIds;
                if (arr != null)
                    for (int i = 0; i < arr.Length; i++)
                        if (!string.IsNullOrEmpty(arr[i])) set.Add(arr[i]);
            }
            catch { }
            return set;
        }

        public static bool ShouldShowRace(string race)
        {
            if (CheatsService.OtherRaces || string.IsNullOrEmpty(race)) return true;
            string own = NormalizeKey(RunContext.OwnRaceId);
            if (own.Length == 0) return true;
            var known = AllRaceIds();
            if (!known.Any(x => NormalizeKey(x) == own)) return true;
            return NormalizeKey(race) == own;
        }

        public static bool EnsureMixedBlood(RunState r, out string note)
        {
            note = "";
            if (r == null) return false;
            try { if (_mixedBloodRunId == RunContext.CurrentRunId && RunRules.Blends(r)) return true; } catch { }
            try
            {
                var setup = r.Setup;
                if (setup == null)
                {
                    setup = (RunSetup)Activator.CreateInstance(typeof(RunSetup));
                    r.Setup = setup;
                }
                if (setup.Rules == null) setup.Rules = new Il2CppSystem.Collections.Generic.List<string>();
                if (setup.MixedRaces == null) setup.MixedRaces = new Il2CppSystem.Collections.Generic.List<string>();
                string mb = RunRules.MixedBlood;
                if (!setup.Rules.Contains(mb)) setup.Rules.Add(mb);
                foreach (string rid in AllRaceIds())
                    if (!setup.MixedRaces.Contains(rid)) setup.MixedRaces.Add(rid);

                RunRules.WidenRace(r);
                if (!RunRules.Blends(r))
                {
                    try { setup.Mode = RunSetup.CustomMode; } catch { }
                    RunRules.WidenRace(r);
                }
                InvalidateRunCaches();
                bool ok = RunRules.Blends(r);
                if (ok) _mixedBloodRunId = RunContext.CurrentRunId;
                note = ok ? " Mixed Blood enabled so foreign items persist." : "";
                return ok;
            }
            catch (Exception e)
            {
                Plugin.LogWarn("CatalogIndex.EnsureMixedBlood", e);
                return false;
            }
        }

        // ------------------------------------------------------------------ cards

        public static string CardName(CardDefinition c) =>
            RunContext.Safe(() => c.DisplayName, RunContext.Safe(() => c.CatalogId, "?"));

        public static bool IsCardUpgraded(RunState r, CardDefinition c)
        {
            try { if (c != null && c.TemperUpgraded) return true; } catch { }
            try { return r != null && c != null && r.IsCardUpgraded(c); } catch { return false; }
        }

        public static CardDefinition BuildCard(string catalogId)
        {
            var r = RunContext.Run;
            if (r == null || string.IsNullOrEmpty(catalogId)) return null;
            try { return CardCatalog.Build(catalogId, r.Race?.CardContext); }
            catch (Exception e) { Plugin.LogWarn("CardCatalog.Build " + catalogId, e); return null; }
        }

        private static string DetectCardRace(CardDefinition c)
        {
            string a = RunContext.Safe(() => c.ChromeRace.ToString());
            string b = RunContext.Safe(() => c.Pool.ToString());
            var races = AllRaceIds();
            foreach (string raw in new[] { a, b })
            {
                string nt = NormalizeKey(raw);
                if (nt.Length < 3) continue;
                foreach (string rid in races)
                {
                    string nr = NormalizeKey(rid);
                    if (nr.Length >= 3 && (nt == nr || nt.Contains(nr) || (nt.Length >= 4 && nr.Contains(nt))))
                        return rid;
                }
            }
            return "";
        }

        public static List<CatalogEntry> GetDeckCards()
        {
            var outList = new List<CatalogEntry>();
            var r = RunContext.Run;
            if (r?.Deck == null) return outList;
            try
            {
                int n = r.Deck.Count;
                for (int i = 0; i < n; i++)
                {
                    var c = r.Deck[i];
                    if (c == null) continue;
                    string id = RunContext.Safe(() => c.CatalogId);
                    bool canUp = false;
                    try { canUp = CardUpgrades.Has(id); } catch { }
                    int cost = 0;
                    try { cost = c.Cost; } catch { }
                    string rarity = RunContext.Safe(() => c.Rarity.ToString());
                    string type = RunContext.Safe(() => c.Type.ToString());
                    outList.Add(new CatalogEntry
                    {
                        Id = id,
                        Name = CardName(c),
                        Rarity = rarity,
                        BaseCost = cost,
                        Detail = $"{type}  {rarity}  cost {cost}",
                        Upgraded = IsCardUpgraded(r, c),
                        CanUpgrade = canUp,
                        NativeObject = c
                    });
                }
            }
            catch (Exception e) { Plugin.LogWarn("CatalogIndex.GetDeckCards", e); }
            return outList;
        }

        public static List<CatalogEntry> GetCardCatalog(bool forceRefresh = false)
        {
            if (_cardCatalog != null && !forceRefresh) return _cardCatalog;
            var list = new List<CatalogEntry>();
            var r = RunContext.Run;
            if (r == null) return list;
            try { CardCatalog.EnsureIndex(); } catch { }
            var ctx = r.Race?.CardContext;
            bool mixed = false;
            try { mixed = RunRules.Blends(r); } catch { }
            var seen = new HashSet<string>();

            try
            {
                var all = CardCatalog._all;
                if (all != null)
                {
                    int n = all.Count;
                    for (int i = 0; i < n; i++)
                    {
                        var builder = all[i];
                        if (builder == null) continue;
                        CardDefinition c = null;
                        try { c = CardCatalog.BuildTagged(builder, ctx); } catch { }
                        if (c == null) continue;
                        string id = RunContext.Safe(() => c.CatalogId);
                        if (id.Length == 0 || !seen.Add(id)) continue;
                        bool canUp = false, foreign = false;
                        try { canUp = CardUpgrades.Has(id); } catch { }
                        try { foreign = !mixed && RunSave.IsForeignRaceCard(c, r.Race); } catch { }
                        string race = DetectCardRace(c);
                        int cost = 0;
                        try { cost = c.Cost; } catch { }
                        string rarity = RunContext.Safe(() => c.Rarity.ToString());
                        list.Add(new CatalogEntry
                        {
                            Id = id,
                            Name = CardName(c),
                            Race = race,
                            Rarity = rarity,
                            BaseCost = cost,
                            CanUpgrade = canUp,
                            Foreign = foreign,
                            Detail = $"{RunContext.Safe(() => c.Type.ToString())}  {rarity}  cost {cost}"
                                     + (race.Length > 0 ? $"  {race}" : "") + (foreign ? "  other race" : "")
                        });
                    }
                }
            }
            catch (Exception e) { Plugin.LogWarn("CatalogIndex.GetCardCatalog", e); }

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            _cardCatalog = list;
            return list;
        }

        public static BridgeResult<CardDefinition> AddCardToDeck(string catalogId, bool upgraded)
        {
            var r = RunContext.Run;
            if (r == null) return BridgeResult<CardDefinition>.Fail(RunContext.NoRunMsg, "ERR_NO_RUN");
            var card = BuildCard(catalogId);
            if (card == null) return BridgeResult<CardDefinition>.Fail($"Could not build card '{catalogId}'.", "ERR_CARD_BUILD");
            string note = "";
            bool foreign = false;
            try { foreign = RunSave.IsForeignRaceCard(card, r.Race); } catch { }
            if (foreign)
            {
                EnsureMixedBlood(r, out note);
                card = BuildCard(catalogId) ?? card;
            }
            try { r.Deck.Add(card); }
            catch (Exception e) { Plugin.LogWarn("Deck.Add", e); return BridgeResult<CardDefinition>.Fail("Deck.Add failed.", "ERR_DECK_ADD"); }

            string upTag = "";
            if (upgraded)
                upTag = UpgradeCardCore(r, card) ? " (+)" : " (no upgrade exists)";
            return BridgeResult<CardDefinition>.Success(card, $"Added {CardName(card)}{upTag} to deck.{note}");
        }

        private static bool UpgradeCardCore(RunState r, CardDefinition c)
        {
            if (IsCardUpgraded(r, c)) return true;
            try { if (r.TemperCard(c)) return true; } catch { }
            try
            {
                if (CardUpgrades.Apply(c))
                {
                    try { r.UpgradedCards.Add(c); } catch { }
                    try { c.TemperUpgraded = true; } catch { }
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static BridgeResult<bool> UpgradeDeckCard(CatalogEntry entry)
        {
            var r = RunContext.Run;
            if (r == null) return BridgeResult<bool>.Fail(RunContext.NoRunMsg, "ERR_NO_RUN");
            if (!(entry?.NativeObject is CardDefinition c)) return BridgeResult<bool>.Fail("Card reference stale; refresh deck.", "ERR_STALE");
            bool ok = UpgradeCardCore(r, c);
            return ok ? BridgeResult<bool>.Success(true, $"Upgraded {entry.Name}.") : BridgeResult<bool>.Fail($"{entry.Name} has no upgrade.", "ERR_NO_UPGRADE");
        }

        public static BridgeResult<bool> DowngradeDeckCard(CatalogEntry entry)
        {
            var r = RunContext.Run;
            if (r == null) return BridgeResult<bool>.Fail(RunContext.NoRunMsg, "ERR_NO_RUN");
            if (!(entry?.NativeObject is CardDefinition c)) return BridgeResult<bool>.Fail("Card reference stale; refresh deck.", "ERR_STALE");
            var fresh = BuildCard(entry.Id);
            if (fresh == null) return BridgeResult<bool>.Fail("Could not build base card copy.", "ERR_CARD_BUILD");
            try
            {
                int idx = r.Deck.IndexOf(c);
                if (idx < 0) return BridgeResult<bool>.Fail("Card no longer in deck.", "ERR_NOT_FOUND");
                r.Deck[idx] = fresh;
                try { r.UpgradedCards.Remove(c); } catch { }
                return BridgeResult<bool>.Success(true, $"{entry.Name} reverted to base version.");
            }
            catch (Exception e) { Plugin.LogWarn("DowngradeDeckCard", e); return BridgeResult<bool>.Fail("Downgrade failed.", "ERR_DOWNGRADE"); }
        }

        public static BridgeResult<bool> RemoveDeckCard(CatalogEntry entry)
        {
            var r = RunContext.Run;
            if (r == null) return BridgeResult<bool>.Fail(RunContext.NoRunMsg, "ERR_NO_RUN");
            if (!(entry?.NativeObject is CardDefinition c)) return BridgeResult<bool>.Fail("Card reference stale; refresh deck.", "ERR_STALE");
            try
            {
                bool ok = r.Deck.Remove(c);
                try { r.UpgradedCards.Remove(c); } catch { }
                return ok ? BridgeResult<bool>.Success(true, $"Removed {entry.Name} from deck.") : BridgeResult<bool>.Fail("Card already removed.", "ERR_NOT_FOUND");
            }
            catch (Exception e) { Plugin.LogWarn("RemoveDeckCard", e); return BridgeResult<bool>.Fail("Remove failed.", "ERR_REMOVE"); }
        }

        // ------------------------------------------------------------------ relics

        public static string RelicName(RelicDefinition d) =>
            RunContext.Safe(() => d.DisplayName, RunContext.Safe(() => d.Id, "?"));

        public static List<CatalogEntry> GetOwnedRelics()
        {
            var list = new List<CatalogEntry>();
            var r = RunContext.Run;
            if (r?.Relics?._relics == null) return list;
            try
            {
                var rels = r.Relics._relics;
                for (int i = 0; i < rels.Count; i++)
                {
                    var d = rels[i];
                    if (d == null) continue;
                    string race = RunContext.Safe(() => d.RaceId, "neutral");
                    string rarity = RunContext.Safe(() => d.Rarity.ToString());
                    list.Add(new CatalogEntry
                    {
                        Id = RunContext.Safe(() => d.Id),
                        Name = RelicName(d),
                        Race = race,
                        Rarity = rarity,
                        Detail = $"{rarity}  {race}",
                        Owned = true,
                        NativeObject = d
                    });
                }
            }
            catch (Exception e) { Plugin.LogWarn("CatalogIndex.GetOwnedRelics", e); }
            return list;
        }

        public static List<CatalogEntry> GetRelicCatalog(bool includeAllRaces, bool forceRefresh = false)
        {
            if (_relicCatalog != null && !forceRefresh && _relicCatalogAllRaces == includeAllRaces)
                return _relicCatalog;
            var list = new List<CatalogEntry>();
            var r = RunContext.Run;
            if (r == null) return list;
            var contentRaces = ActiveContentRaces(r);
            var seen = new HashSet<string>();

            void AppendFrom(Il2CppSystem.Collections.Generic.List<RelicDefinition> src)
            {
                if (src == null) return;
                for (int i = 0; i < src.Count; i++)
                {
                    var d = src[i];
                    if (d == null) continue;
                    string id = RunContext.Safe(() => d.Id);
                    if (id.Length == 0 || !seen.Add(id)) continue;
                    string race = RunContext.Safe(() => d.RaceId);
                    bool foreign = race.Length > 0 && !contentRaces.Contains(race);
                    string rarity = RunContext.Safe(() => d.Rarity.ToString());
                    list.Add(new CatalogEntry
                    {
                        Id = id,
                        Name = RelicName(d),
                        Race = race,
                        Rarity = rarity,
                        Foreign = foreign,
                        Detail = $"{rarity}  {(race.Length > 0 ? race : "neutral")}" + (foreign ? "  other race" : ""),
                        NativeObject = d
                    });
                }
            }

            try { AppendFrom(RelicCatalog.BuildAllFor(r.Race)); } catch (Exception e) { Plugin.LogWarn("RelicCatalog.BuildAllFor", e); }
            if (includeAllRaces)
            {
                foreach (string rid in AllRaceIds())
                {
                    try { AppendFrom(RelicCatalog.BuildAllForRace(rid)); } catch { }
                }
            }

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            _relicCatalog = list;
            _relicCatalogAllRaces = includeAllRaces;
            return list;
        }

        public static RelicDefinition InstantiateRelic(CatalogEntry entry)
        {
            var r = RunContext.Run;
            if (r == null || entry == null) return null;
            var src = entry.NativeObject as RelicDefinition;
            RelicDefinition def = null;
            try { def = RelicCatalog.Build(RunContext.Safe(() => src?.RaceId), entry.Id); } catch { }
            if (def == null) try { def = RelicCatalog.BuildFor(r.Race, entry.Id); } catch { }
            def ??= src;
            string race = RunContext.Safe(() => def?.RaceId);
            if (race.Length > 0 && !ActiveContentRaces(r).Contains(race))
            {
                EnsureMixedBlood(r, out _);
                try { def = RelicCatalog.BuildFor(r.Race, entry.Id) ?? def; } catch { }
            }
            return def;
        }

        public static BridgeResult<RelicDefinition> AddRelic(CatalogEntry entry)
        {
            var r = RunContext.Run;
            if (r == null) return BridgeResult<RelicDefinition>.Fail(RunContext.NoRunMsg, "ERR_NO_RUN");
            var def = InstantiateRelic(entry);
            if (def == null) return BridgeResult<RelicDefinition>.Fail("Could not instantiate relic.", "ERR_RELIC");
            try
            {
                r.Relics.Add(def);
                if (CheatsService.RelicPickupEffect)
                {
                    try { def.OnAcquired(r); } catch (Exception ex) { Plugin.LogWarn("Relic.OnAcquired", ex); }
                }
                try { r.Relics.Recompute(); } catch { }
                return BridgeResult<RelicDefinition>.Success(def, $"Added relic {entry.Name}.");
            }
            catch (Exception e) { Plugin.LogWarn("AddRelic", e); return BridgeResult<RelicDefinition>.Fail("Could not add relic.", "ERR_RELIC_ADD"); }
        }

        public static BridgeResult<bool> RemoveRelic(CatalogEntry entry)
        {
            var r = RunContext.Run;
            if (r == null) return BridgeResult<bool>.Fail(RunContext.NoRunMsg, "ERR_NO_RUN");
            if (!(entry?.NativeObject is RelicDefinition d)) return BridgeResult<bool>.Fail("Relic reference stale; refresh list.", "ERR_STALE");
            try
            {
                int before = r.Relics.Count;
                r.Relics.Remove(d);
                try { r.Relics.Recompute(); } catch { }
                bool ok = r.Relics.Count < before;
                return ok ? BridgeResult<bool>.Success(true, $"Removed relic {entry.Name}.") : BridgeResult<bool>.Fail("Relic already removed.", "ERR_NOT_FOUND");
            }
            catch (Exception e) { Plugin.LogWarn("RemoveRelic", e); return BridgeResult<bool>.Fail("Remove failed.", "ERR_RELIC_REMOVE"); }
        }

        // ------------------------------------------------------------------ buildings, blueprints & overhauls

        public static string BuildingName(BuildingDefinition d) =>
            RunContext.Safe(() => d.DisplayName, RunContext.Safe(() => d.CatalogId, "?"));

        public static UnityEngine.Vector2Int BuildingSize(BuildingDefinition d)
        {
            try { var s = d.Size; return new UnityEngine.Vector2Int(Math.Max(1, s.x), Math.Max(1, s.y)); }
            catch { return UnityEngine.Vector2Int.one; }
        }

        public static List<string> BuildingCandidateKeys(BuildingDefinition d)
        {
            var list = new List<string>();
            if (d == null) return list;
            void Add(Func<string> fn)
            {
                string v = RunContext.Safe(fn);
                if (v.Length > 0 && !list.Contains(v)) list.Add(v);
            }
            Add(() => d.CatalogId);
            Add(() => d._catalogId);
            Add(() => d.name);
            Add(() => d.DisplayName);
            Add(() => d.TextKey);
            return list;
        }

        public static bool SameBuilding(BuildingDefinition a, BuildingDefinition b)
        {
            if (a == null || b == null) return false;
            try { if (a.Pointer == b.Pointer) return true; } catch { }
            var na = BuildingCandidateKeys(a).Select(NormalizeKey).Where(x => x.Length > 0).ToList();
            return BuildingCandidateKeys(b).Select(NormalizeKey).Any(x => x.Length > 0 && na.Contains(x));
        }

        private static List<BuildingDefinition> CollectUnlockedBuildings(RunState r)
        {
            var result = new List<BuildingDefinition>();
            var unlocked = r?.Codex?._unlocked;
            if (unlocked == null) return result;

            var seenPtrs = new HashSet<IntPtr>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void ProbeList(Il2CppSystem.Collections.Generic.List<BuildingDefinition> list)
            {
                if (list == null) return;
                int count = list.Count;
                for (int i = 0; i < count; i++)
                {
                    var d = list[i];
                    if (d == null) continue;
                    bool isUnlocked = false;
                    try { isUnlocked = unlocked.Contains(d); } catch { }
                    if (!isUnlocked) continue;
                    string cid = RunContext.Safe(() => d.CatalogId);
                    if (!seenPtrs.Add(d.Pointer)) continue;
                    if (cid.Length > 0 && !seenIds.Add(cid)) continue;
                    result.Add(d);
                }
            }

            try { ProbeList(r.Codex._unlockedInIdOrder); } catch { }
            try { ProbeList(r.Race?.Buildings); } catch { }
            foreach (var bset in GetBuildingSets())
            {
                try { ProbeList(bset?.All); } catch { }
            }
            return result;
        }

        public static void RefreshOwnedBuildingCache()
        {
            var r = RunContext.Run;
            if (r == null || InstanceRegistry.Clock < _ownedNextAt) return;
            _ownedNextAt = InstanceRegistry.Clock + 0.8f;
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var d in CollectUnlockedBuildings(r))
                    foreach (string k in BuildingCandidateKeys(d)) set.Add(k);
            }
            catch { }
            _ownedBuildingIds = set;
        }

        public static bool OwnsBuildingById(string catalogId)
        {
            RefreshOwnedBuildingCache();
            return !string.IsNullOrEmpty(catalogId) && _ownedBuildingIds.Contains(catalogId);
        }

        public static List<CatalogEntry> GetOwnedBuildings()
        {
            var list = new List<CatalogEntry>();
            var r = RunContext.Run;
            if (r?.Codex?._unlocked == null) return list;
            try
            {
                foreach (var d in CollectUnlockedBuildings(r))
                {
                    int tier = GetOverhaulTier(d);
                    int bps = 0;
                    try { if (r.Codex._appliedBlueprints.TryGetValue(d, out var set)) bps = Math.Max(0, set.Count - (tier > 0 ? 1 : 0)); } catch { }
                    string det = RunContext.Safe(() => d.Rarity.ToString());
                    if (bps > 0) det += $"  {bps} blueprint{(bps == 1 ? "" : "s")}";
                    if (tier > 0) det += $"  overhaul {tier}";
                    list.Add(new CatalogEntry
                    {
                        Id = RunContext.Safe(() => d.CatalogId),
                        Name = BuildingName(d),
                        Detail = det,
                        Footprint = BuildingSize(d),
                        Owned = true,
                        NativeObject = d
                    });
                }
            }
            catch (Exception e) { Plugin.LogWarn("CatalogIndex.GetOwnedBuildings", e); }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        private static BuildingDefinition FindRaceBuilding(RunState r, string catalogId)
        {
            try
            {
                var blds = r?.Race?.Buildings;
                if (blds == null) return null;
                for (int i = 0; i < blds.Count; i++)
                {
                    var d = blds[i];
                    if (d != null && RunContext.Safe(() => d.CatalogId) == catalogId) return d;
                }
            }
            catch { }
            return null;
        }

        public static List<CatalogEntry> GetBuildingCatalog(bool forceRefresh = false)
        {
            var r = RunContext.Run;
            if (r == null) return new List<CatalogEntry>();
            if (_buildingCatalog == null || forceRefresh)
            {
                var list = new List<CatalogEntry>();
                var seen = new HashSet<string>();
                var dir = RunContext.Director;
                foreach (var set in GetBuildingSets())
                {
                    string race = RunContext.Safe(() => set.RaceId);
                    try
                    {
                        var all = set.All;
                        if (all == null) continue;
                        for (int i = 0; i < all.Count; i++)
                        {
                            var d = all[i];
                            if (d == null) continue;
                            string id = RunContext.Safe(() => d.CatalogId);
                            if (id.Length == 0 || !seen.Add(id)) continue;
                            var live = FindRaceBuilding(r, id);
                            if (live == null && dir != null) try { live = dir.FindBuildingDef(id); } catch { }
                            var use = live ?? d;
                            bool foreign = FindRaceBuilding(r, id) == null;
                            string rarity = RunContext.Safe(() => d.Rarity.ToString());
                            list.Add(new CatalogEntry
                            {
                                Id = id,
                                Name = BuildingName(use),
                                Race = race,
                                Rarity = rarity,
                                Footprint = BuildingSize(use),
                                Foreign = foreign,
                                Detail = $"{race}  {rarity}" + (foreign ? "  other race" : ""),
                                NativeObject = use
                            });
                        }
                    }
                    catch (Exception e) { Plugin.LogWarn("BuildingCatalog " + race, e); }
                }
                list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                _buildingCatalog = list;
            }
            var owned = new HashSet<string>(GetOwnedBuildings().Select(x => x.Id));
            foreach (var item in _buildingCatalog) item.Owned = owned.Contains(item.Id);
            return _buildingCatalog;
        }

        public static BridgeResult<BuildingDefinition> AddBuildingToCodex(CatalogEntry entry)
        {
            var r = RunContext.Run;
            if (r == null) return BridgeResult<BuildingDefinition>.Fail(RunContext.NoRunMsg, "ERR_NO_RUN");
            if (!(entry?.NativeObject is BuildingDefinition d))
                return BridgeResult<BuildingDefinition>.Fail("Building reference stale; refresh catalog.", "ERR_STALE");
            string note = "";
            if (FindRaceBuilding(r, entry.Id) == null)
            {
                EnsureMixedBlood(r, out note);
                d = FindRaceBuilding(r, entry.Id) ?? d;
            }
            try
            {
                bool ok = r.Codex.UnlockWithoutDiscovery(d);
                _buildingCatalog = null;
                _ownedNextAt = 0f;
                return ok
                    ? BridgeResult<BuildingDefinition>.Success(d, $"Added building {entry.Name}.{note}")
                    : BridgeResult<BuildingDefinition>.Fail($"You already own {entry.Name}.", "ERR_DUPLICATE");
            }
            catch (Exception e) { Plugin.LogWarn("AddBuildingToCodex", e); return BridgeResult<BuildingDefinition>.Fail("AddBuilding failed.", "ERR_ADD_BLD"); }
        }

        public static BridgeResult<bool> RemoveBuildingFromCodex(CatalogEntry entry)
        {
            var r = RunContext.Run;
            if (r == null) return BridgeResult<bool>.Fail(RunContext.NoRunMsg, "ERR_NO_RUN");
            if (!(entry?.NativeObject is BuildingDefinition d))
                return BridgeResult<bool>.Fail("Building reference stale; refresh list.", "ERR_STALE");
            try
            {
                var c = r.Codex;
                bool ok = c._unlocked.Remove(d);
                try { c._unlockedInIdOrder.Remove(d); c._unlockedInIdOrderRevision = -1; c.Changed(); } catch { }
                _ownedNextAt = 0f;
                return ok ? BridgeResult<bool>.Success(true, $"Removed building {entry.Name}.") : BridgeResult<bool>.Fail("Building already removed.", "ERR_NOT_FOUND");
            }
            catch (Exception e) { Plugin.LogWarn("RemoveBuildingFromCodex", e); return BridgeResult<bool>.Fail("RemoveBuilding failed.", "ERR_REM_BLD"); }
        }

        public static void EnsureBlueprintsSeeded()
        {
            if (_blueprintsSeeded) return;
            _blueprintsSeeded = true;
            try { BlueprintRoster.SeedAll(); } catch { }
            try { BlueprintRegistry.EnsureSeeded(); } catch { }
            try { if (BuildingUpgrades.Count == 0) BuildingUpgrades.RegisterAll(); } catch { }
            try { if (BlueprintUpgrades.Count == 0) BlueprintUpgrades.RegisterAll(); } catch { }
        }

        public static string ResolveBlueprintKey(BuildingDefinition def)
        {
            if (def == null) return null;
            EnsureBlueprintsSeeded();
            var names = BuildingCandidateKeys(def);
            string ck = names.Count > 0 ? names[0] : "";
            if (BlueprintKeyCache.TryGetValue(ck, out string cached)) return cached;
            string found = null;
            try
            {
                var dict = BlueprintRegistry._byBuildingId;
                foreach (string n in names) if (dict.ContainsKey(n)) { found = n; break; }
            }
            catch { }
            BlueprintKeyCache[ck] = found;
            return found;
        }

        public static List<CatalogEntry> GetBlueprintCatalog(BuildingDefinition def)
        {
            var list = new List<CatalogEntry>();
            string bid = ResolveBlueprintKey(def);
            if (bid == null) return list;
            try
            {
                if (BlueprintRegistry._byBuildingId.TryGetValue(bid, out var entries) && entries != null)
                {
                    for (int i = 0; i < entries.Count; i++)
                    {
                        var en = entries[i];
                        string id = RunContext.Safe(() => en.EffectId);
                        if (id.Length == 0) continue;
                        bool canUp = false;
                        try { canUp = BlueprintUpgrades.HasTier(id); } catch { }
                        list.Add(new CatalogEntry
                        {
                            Id = id,
                            Name = RunContext.Safe(() => en.VariantName, RunContext.Safe(() => en.VariantId, id)),
                            Detail = RunContext.Safe(() => en.Rarity.ToString()) + (canUp ? "  upgradable" : ""),
                            CanUpgrade = canUp
                        });
                    }
                }
            }
            catch (Exception e) { Plugin.LogWarn("GetBlueprintCatalog", e); }
            return list;
        }

        public static List<CatalogEntry> GetAppliedBlueprints(BuildingDefinition def)
        {
            var list = new List<CatalogEntry>();
            var r = RunContext.Run;
            if (r == null || def == null) return list;
            try
            {
                if (!r.Codex._appliedBlueprints.TryGetValue(def, out var set) || set == null) return list;
                string suffix = RunContext.Safe(() => Codex.UpgradedTierSuffix, "+");
                var catalog = GetBlueprintCatalog(def);
                for (int i = 0; i < catalog.Count; i++)
                {
                    string baseId = catalog[i].Id;
                    if (string.IsNullOrEmpty(baseId)) continue;
                    string upId = baseId + suffix;
                    bool hasUp = false, hasBase = false;
                    try { hasUp = set.Contains(upId); } catch { }
                    if (!hasUp) try { hasBase = set.Contains(baseId); } catch { }
                    if (!hasUp && !hasBase) continue;

                    string appliedId = hasUp ? upId : baseId;
                    bool canUp = !hasUp && SafeHasBpTier(baseId);
                    list.Add(new CatalogEntry
                    {
                        Id = appliedId,
                        Name = baseId + (hasUp ? " (+)" : ""),
                        Detail = hasUp ? "upgraded" : (canUp ? "can upgrade" : ""),
                        Upgraded = hasUp,
                        CanUpgrade = canUp,
                        NativeObject = baseId
                    });
                }
            }
            catch (Exception e) { Plugin.LogWarn("GetAppliedBlueprints", e); }
            return list;
        }

        private static bool SafeHasBpTier(string id)
        {
            try { return BlueprintUpgrades.HasTier(id); }
            catch { return false; }
        }

        public static int GetOverhaulTier(BuildingDefinition def)
        {
            var r = RunContext.Run;
            if (r == null || def == null) return 0;
            bool on = false;
            try { on = r.Codex.IsRefit(def); } catch { }
            if (!on) return 0;
            string key = RunContext.CurrentRunId + "|" + RunContext.Safe(() => def.CatalogId);
            return StateStore.State.OverhaulTiers.TryGetValue(key, out int t) && t > 0 ? t : 1;
        }

        public static int GetLiveOverhaulTier(string catalogId)
        {
            string key = RunContext.CurrentRunId + "|" + (catalogId ?? "");
            return StateStore.State.OverhaulTiers.TryGetValue(key, out int t) ? t : -1;
        }

        public static BridgeResult<int> SetOverhaulTier(BuildingDefinition def, long tierIn)
        {
            var r = RunContext.Run;
            if (r == null) return BridgeResult<int>.Fail(RunContext.NoRunMsg, "ERR_NO_RUN");
            if (def == null) return BridgeResult<int>.Fail("Select a building first.", "ERR_NO_BLD");
            EnsureBlueprintsSeeded();
            int tier = (int)Math.Clamp(tierIn, 0, 999);
            try
            {
                var c = r.Codex;
                string refitId = Codex.RefitEffectIdOf(def);
                if (tier == 0)
                {
                    if (!string.IsNullOrEmpty(refitId) && c._appliedBlueprints.TryGetValue(def, out var set))
                        set.Remove(refitId);
                }
                else if (!c.IsRefit(def))
                {
                    bool ok = false;
                    try { ok = c.ApplyRefit(def); } catch { }
                    if (!ok && !string.IsNullOrEmpty(refitId))
                    {
                        if (!c._appliedBlueprints.TryGetValue(def, out var set))
                        {
                            set = new Il2CppSystem.Collections.Generic.HashSet<string>();
                            c._appliedBlueprints.Add(def, set);
                        }
                        set.Add(refitId);
                    }
                }
                try { c.Changed(); } catch { }
                string key = RunContext.CurrentRunId + "|" + RunContext.Safe(() => def.CatalogId);
                StateStore.State.OverhaulTiers[key] = tier;
                StateStore.SaveState();
                CampaignBridge.SyncEtchEffects(r, def, tier == 0 ? new[] { refitId } : null, tier == 0 ? null : refitId);
                return BridgeResult<int>.Success(tier, tier == 0 ? $"Removed overhaul from {BuildingName(def)}." : $"{BuildingName(def)} overhaul set to tier {tier}.");
            }
            catch (Exception e) { Plugin.LogWarn("SetOverhaulTier", e); return BridgeResult<int>.Fail("Could not set overhaul.", "ERR_OVERHAUL"); }
        }

        public static BridgeResult<bool> ApplyOrRemoveBlueprint(BuildingDefinition def, string baseId, bool add, bool upgraded)
        {
            var r = RunContext.Run;
            if (r == null) return BridgeResult<bool>.Fail(RunContext.NoRunMsg, "ERR_NO_RUN");
            if (def == null || string.IsNullOrEmpty(baseId)) return BridgeResult<bool>.Fail("Select building and blueprint.", "ERR_ARGS");
            string suffix = RunContext.Safe(() => Codex.UpgradedTierSuffix, "+");
            string upId = baseId + suffix;
            try
            {
                var c = r.Codex;
                if (!add)
                {
                    if (c._appliedBlueprints.TryGetValue(def, out var set))
                    {
                        set.Remove(baseId);
                        set.Remove(upId);
                    }
                    try { c.Changed(); } catch { }
                    CampaignBridge.SyncEtchEffects(r, def, new[] { baseId, upId }, null);
                    return BridgeResult<bool>.Success(true, $"Removed blueprint {baseId} from {BuildingName(def)}.");
                }

                string want = upgraded ? upId : baseId;
                string other = upgraded ? baseId : upId;
                if (c._appliedBlueprints.TryGetValue(def, out var existing)) existing.Remove(other);
                bool ok = false;
                try { ok = c.ApplyBlueprint(def, want, false); } catch { }
                if (!ok)
                {
                    if (!c._appliedBlueprints.TryGetValue(def, out var set))
                    {
                        set = new Il2CppSystem.Collections.Generic.HashSet<string>();
                        c._appliedBlueprints.Add(def, set);
                    }
                    ok = set.Add(want);
                }
                try { c.Changed(); } catch { }
                CampaignBridge.SyncEtchEffects(r, def, new[] { other }, want);
                return BridgeResult<bool>.Success(ok, $"Applied blueprint {want} to {BuildingName(def)}.");
            }
            catch (Exception e) { Plugin.LogWarn("ApplyOrRemoveBlueprint", e); return BridgeResult<bool>.Fail("Blueprint update failed.", "ERR_BP"); }
        }

        // ------------------------------------------------------------------ battlefield conditions (Invariant #6 safe!)

        public static List<string> AllConditionIds()
        {
            var list = new List<string>();
            try
            {
                var arr = BattlefieldConditions.AllIds;
                if (arr != null)
                    for (int i = 0; i < arr.Length; i++)
                        if (!string.IsNullOrEmpty(arr[i])) list.Add(arr[i]);
            }
            catch { }
            return list;
        }

        public static string ConditionNameSafe(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            if (_conditionPropertyNames == null)
            {
                _conditionPropertyNames = new Dictionary<string, string>();
                try
                {
                    foreach (var p in typeof(BattlefieldConditions).GetProperties(BindingFlags.Public | BindingFlags.Static))
                    {
                        if (p.PropertyType != typeof(string) || p.Name == "AllIds") continue;
                        string val = null;
                        try { val = p.GetValue(null) as string; } catch { }
                        if (!string.IsNullOrEmpty(val) && !_conditionPropertyNames.ContainsKey(val))
                            _conditionPropertyNames[val] = Regex.Replace(p.Name, "(?<=[a-z])(?=[A-Z])", " ");
                    }
                }
                catch { }
            }
            return _conditionPropertyNames.TryGetValue(id, out string name) ? name : id;
        }

        public static void RememberConditionDescription(string id, string desc, bool fromCombinedHook = false)
        {
            if (fromCombinedHook || string.IsNullOrEmpty(id) || string.IsNullOrEmpty(desc) || ConditionDescriptions.ContainsKey(id))
                return;
            ConditionDescriptions[id] = desc;
        }

        /// <summary>
        /// Invariant #6: NEVER calls BattlefieldConditions.Description or DisplayName during fight startup or combat.
        /// Queries the engine ONLY when safely on the campaign map (InFight == false &amp;&amp; Fight == null &amp;&amp; Run != null).
        /// </summary>
        public static string ConditionDescriptionSafe(string id, bool mayWarmFromMap)
        {
            if (string.IsNullOrEmpty(id)) return "";
            if (ConditionDescriptions.TryGetValue(id, out string cached)) return cached;
            if (!mayWarmFromMap || RunContext.InFight || RunContext.Fight != null || RunContext.Run == null)
                return "";
            string desc = "";
            try { desc = BattlefieldConditions.Description(id) ?? ""; } catch { }
            if (ConditionDescriptions.TryGetValue(id, out string hookCaptured)) return hookCaptured;
            if (desc.Length > 0) ConditionDescriptions[id] = desc;
            return desc;
        }

        public static void WarmConditionsOnCampaignMap()
        {
            if (RunContext.InFight || RunContext.Fight != null || RunContext.Run == null) return;
            foreach (string id in AllConditionIds())
                ConditionDescriptionSafe(id, mayWarmFromMap: true);
        }

        public static List<CatalogEntry> GetConditionCatalog(bool forceRefresh = false)
        {
            if (_conditionCatalog != null && !forceRefresh) return _conditionCatalog;
            var list = new List<CatalogEntry>();
            foreach (string id in AllConditionIds())
            {
                string nm = ConditionNameSafe(id);
                string desc = ConditionDescriptionSafe(id, mayWarmFromMap: true);
                list.Add(new CatalogEntry
                {
                    Id = id,
                    Name = string.IsNullOrEmpty(nm) ? id : nm,
                    Description = desc,
                    Detail = string.IsNullOrEmpty(desc) ? id : desc
                });
            }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            _conditionCatalog = list;
            return list;
        }
    }
}
