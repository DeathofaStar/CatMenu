using System;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace TugOfWar.Core
{
    public enum Team { Player = 0, Enemy = 1, Neutral = 2 }
    public class IDamageable : Il2CppObjectBase { }
    public static class PlayerSeat { public static int Local => 0; }
    public static class PeQa { public static void WinFight() { } }
    public static class PeQaHotkeys { }
    public class AutoplayPolicy : Il2CppObjectBase { }
    public class PilotPolicy : Il2CppObjectBase { }
}

namespace TugOfWar.Map
{
    public enum NodeType
    {
        Skirmish = 0, Elite = 1, Boss = 2, Bazaar = 3, Anomaly = 4,
        Workshop = 5, Hearth = 6, RelicShrine = 7, BuildingReward = 8, Lattice = 9
    }

    public class MapNode : Il2CppObjectBase
    {
        public int Id { get; set; }
        public int Floor { get; set; }
        public int Column { get; set; }
        public NodeType Type { get; set; }
        public string BattleConditionId { get; set; }
        public int EliteVariant { get; set; }
        public Il2CppSystem.Collections.Generic.List<int> NextNodeIds { get; set; } = new Il2CppSystem.Collections.Generic.List<int>();
    }

    public class MapGraph : Il2CppObjectBase
    {
        public Il2CppSystem.Collections.Generic.List<MapNode> Nodes { get; set; } = new Il2CppSystem.Collections.Generic.List<MapNode>();
        public MapNode Get(int id)
        {
            for (int i = 0; i < Nodes.Count; i++) if (Nodes[i] != null && Nodes[i].Id == id) return Nodes[i];
            return null;
        }
    }

    public static class MapGenerator { public static int ElitePoolSize => 4; }
}

namespace TugOfWar.Cards.Catalog
{
    public class CardContentContext : Il2CppObjectBase { }
    public class CardBuilder : Il2CppObjectBase { }

    public static class CardCatalog
    {
        public static Il2CppSystem.Collections.Generic.List<CardBuilder> _all { get; set; } = new Il2CppSystem.Collections.Generic.List<CardBuilder>();
        public static void EnsureIndex() { }
        public static TugOfWar.Cards.CardDefinition Build(string id, CardContentContext ctx) => new TugOfWar.Cards.CardDefinition { CatalogId = id, DisplayName = id };
        public static TugOfWar.Cards.CardDefinition BuildTagged(CardBuilder b, CardContentContext ctx) => null;
    }

    public static class CardUpgrades
    {
        public static bool Has(string id) => true;
        public static bool Apply(TugOfWar.Cards.CardDefinition card) => true;
    }

    public class BlueprintEntry : Il2CppObjectBase
    {
        public string EffectId { get; set; }
        public string VariantId { get; set; }
        public string VariantName { get; set; }
        public TugOfWar.Buildings.BuildingRarity Rarity { get; set; }
    }

    public static class BlueprintRegistry
    {
        public static Il2CppSystem.Collections.Generic.Dictionary<string, Il2CppSystem.Collections.Generic.List<BlueprintEntry>> _byBuildingId { get; set; }
            = new Il2CppSystem.Collections.Generic.Dictionary<string, Il2CppSystem.Collections.Generic.List<BlueprintEntry>>();
        public static void EnsureSeeded() { }
    }

    public static class BlueprintUpgrades
    {
        public static int Count { get; set; }
        public static void RegisterAll() { }
        public static bool HasTier(string id) => true;
    }
}

namespace TugOfWar.Cards
{
    public enum TargetingMode
    {
        None = 0,
        Tile = 1,
        Building = 2,
        Lane = 3,
        Unit = 4
    }

    public enum CardTag
    {
        None = 0,
        Bloomwardens = 1,
        IronConcord = 2,
        HollowChoir = 3
    }

    public enum CardRarity
    {
        Common = 0,
        Uncommon = 1,
        Rare = 2,
        Epic = 3,
        Legendary = 4
    }

    public enum CardType { Spell = 0, Building = 1, Curse = 2 }

    public struct CardPlayContext
    {
        public TugOfWar.Core.Team Team { get; set; }
        public Vector2Int Tile { get; set; }
        public Vector2 Point { get; set; }
        public bool HasPoint { get; set; }
        public TugOfWar.Core.IDamageable Building { get; set; }
        public TugOfWar.Core.IDamageable Unit { get; set; }
        public int Lane { get; set; }
        public Vector2 PointOrTileCenter => HasPoint ? Point : new Vector2(Tile.x + 0.5f, Tile.y + 0.5f);
    }

    public class CardEffect : Il2CppObjectBase
    {
        public TargetingMode Targeting { get; set; }
        public bool CanResolve(CardDefinition card, ref CardPlayContext ctx) => true;
    }

    public class CardDefinition : Il2CppObjectBase
    {
        public string CatalogId { get; set; }
        public string DisplayName { get; set; }
        public CardType Type { get; set; }
        public CardRarity Rarity { get; set; }
        public int Cost { get; set; }
        public TugOfWar.Buildings.BuildingDefinition BuildingTarget { get; set; }
        public bool TemperUpgraded { get; set; }
        public CardTag ChromeRace { get; set; }
        public CardTag Pool { get; set; }
        public CardEffect Effect { get; set; } = new CardEffect();
    }

    public class BeltSlot : Il2CppObjectBase
    {
        public int Seq { get; set; }
        public CardDefinition Card { get; set; }
    }

    public class DeckState : Il2CppSystem.Object
    {
        public Il2CppSystem.Collections.Generic.List<BeltSlot> _belt { get; set; } = new Il2CppSystem.Collections.Generic.List<BeltSlot>();
        public int HauntingCurseCount { get; set; }
        public bool CurseRiding() => HauntingCurseCount > 0;
        public void Tick(float dt) { }
    }

    public static class CardCost
    {
        public static int SpellCostOf(CardDefinition card) => card?.Cost ?? 0;
        public static int ListedSpellCostOf(CardDefinition card) => card?.Cost ?? 0;
        public static int DiscountedSpellCostOf(CardDefinition card, float costMultiplier) => (int)Math.Round((card?.Cost ?? 0) * costMultiplier);
        public static bool IsSpellAffordable(CardDefinition card) => true;
        public static bool TryPaySpellCost(CardDefinition card) => true;
        public static bool TryPaySpellCost(CardDefinition card, object pool, out int paidFromPool) { paidFromPool = 0; return true; }
        public static float BuildResourceCostOf(TugOfWar.Buildings.BuildingDefinition b) => 0f;
        public static bool IsBuildAffordable(TugOfWar.Buildings.BuildingDefinition b) => true;
    }
}

namespace TugOfWar.Buildings.Blueprints
{
    public static class BlueprintRoster { public static void SeedAll() { } }
}

namespace TugOfWar.Buildings.Accords
{
    public class AccordBoard : Il2CppObjectBase
    {
        public bool PartnerAccordsOpen => false;
        public bool MixedSeatFits() => false;
        public bool PartnerSeatsFit() => false;
        public bool SeatsJoin() => false;
    }

    public static class AccordSeats
    {
        public static bool Mixed() => false;
        public static bool AnyMixed => false;
        public static int SeatOfRace(string race) => 0;
        public static int SeatFightingAs(int seat) => seat;
    }

    public static class AccordDiscovery { public static bool IsRevealed(string id) => false; }
    public class AccordRuntime : Il2CppObjectBase { }
}

namespace TugOfWar.Buildings
{
    public enum BuildingRarity
    {
        Common = 0,
        Uncommon = 1,
        Rare = 2,
        Epic = 3,
        Legendary = 4
    }

    public class BuildingDefinition : UnityEngine.Object
    {
        public string CatalogId { get; set; }
        public string _catalogId { get; set; }
        public string DisplayName { get; set; }
        public string TextKey { get; set; }
        public BuildingRarity Rarity { get; set; }
        public Vector2Int Size { get; set; } = Vector2Int.one;
    }

    public class BuildingInstance : MonoBehaviour
    {
        public TugOfWar.Core.Team _team { get; set; }
        public BuildingDefinition _def { get; set; }
        public static float OverhaulUplift { get; set; } = 1f;
        public float ApplyDamage(float dmg) => dmg;
        public bool TryApplyRefit() => true;
    }

    public static class BuildingCatalogs
    {
        public class BuildingSet : Il2CppObjectBase
        {
            public string RaceId { get; set; }
            public Il2CppSystem.Collections.Generic.List<BuildingDefinition> All { get; set; } = new Il2CppSystem.Collections.Generic.List<BuildingDefinition>();
        }
        public static BuildingSet CreateBloomwarden() => new BuildingSet { RaceId = "Bloomwarden" };
        public static BuildingSet CreateIronConcord() => new BuildingSet { RaceId = "IronConcord" };
        public static BuildingSet CreateHollowChoir() => new BuildingSet { RaceId = "HollowChoir" };
    }

    public static class BuildingUpgrades
    {
        public static int Count { get; set; }
        public static void RegisterAll() { }
        public static bool Has(string id) => true;
    }
}

namespace TugOfWar.Races
{
    public class RaceDefinition : Il2CppObjectBase
    {
        public string RaceId { get; set; } = "Bloomwarden";
        public Il2CppReferenceArray<string> ContentRaceIds { get; set; } = new Il2CppReferenceArray<string>(0);
        public TugOfWar.Cards.Catalog.CardContentContext CardContext { get; set; } = new TugOfWar.Cards.Catalog.CardContentContext();
        public Il2CppSystem.Collections.Generic.List<TugOfWar.Buildings.BuildingDefinition> Buildings { get; set; }
            = new Il2CppSystem.Collections.Generic.List<TugOfWar.Buildings.BuildingDefinition>();
    }
}

namespace TugOfWar.Relics
{
    public enum RelicRarity
    {
        Common = 0,
        Uncommon = 1,
        Rare = 2,
        Boss = 3,
        Event = 4
    }

    public class RelicDefinition : Il2CppObjectBase
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public RelicRarity Rarity { get; set; }
        public string RaceId { get; set; } = "";
        public void OnAcquired(TugOfWar.Run.RunState run) { }
    }

    public class RelicStack : Il2CppObjectBase
    {
        public Il2CppSystem.Collections.Generic.List<RelicDefinition> _relics { get; set; } = new Il2CppSystem.Collections.Generic.List<RelicDefinition>();
        public int Count => _relics.Count;
        public void Add(RelicDefinition def) => _relics.Add(def);
        public void Remove(RelicDefinition def) => _relics.Remove(def);
        public void Recompute() { }
    }

    public static class RelicCatalog
    {
        public static RelicDefinition Build(string raceId, string id) => new RelicDefinition { Id = id, DisplayName = id, RaceId = raceId };
        public static RelicDefinition BuildFor(TugOfWar.Races.RaceDefinition race, string id) => new RelicDefinition { Id = id, DisplayName = id };
        public static Il2CppSystem.Collections.Generic.List<RelicDefinition> BuildAllFor(TugOfWar.Races.RaceDefinition race) => new Il2CppSystem.Collections.Generic.List<RelicDefinition>();
        public static Il2CppSystem.Collections.Generic.List<RelicDefinition> BuildAllForRace(string raceId) => new Il2CppSystem.Collections.Generic.List<RelicDefinition>();
    }
}

namespace TugOfWar.Units
{
    public class UnitDefinition : UnityEngine.Object { }

    public class UnitInstance : MonoBehaviour
    {
        public TugOfWar.Core.Team Team { get; set; }
        public TugOfWar.Core.Team _team { get => Team; set => Team = value; }
        public UnitDefinition Definition { get; set; }
        public bool IsDead { get; set; }
        public int LaneIndex { get; set; }
        public Vector3 WorldPosition { get; set; }
        public float ApplyDamage(float dmg) => dmg;
        public void Die() { IsDead = true; }
    }
}

namespace TugOfWar.Enemies
{
    public static class EnemyCatalog
    {
        public enum Role { Normal = 0, Elite = 1, Boss = 2 }
        public class UnitEntry : Il2CppObjectBase
        {
            public TugOfWar.Units.UnitDefinition Def { get; set; }
            public Role Role { get; set; }
            public int Faction { get; set; }
        }
        public static Il2CppSystem.Collections.Generic.List<UnitEntry> _units { get; set; }
        public static Il2CppSystem.Collections.Generic.List<UnitEntry> BuildUnits() => new Il2CppSystem.Collections.Generic.List<UnitEntry>();
    }

    public static class EnemyController
    {
        public static TugOfWar.Units.UnitInstance SpawnAtDoor(TugOfWar.Units.UnitDefinition def, int lane) => new TugOfWar.Units.UnitInstance { Definition = def, LaneIndex = lane };
    }
}

namespace TugOfWar.Battle.Conditions
{
    public static class BattlefieldConditions
    {
        public class Condition : Il2CppObjectBase
        {
            public string Id { get; set; }
            public string DisplayName => Id;
            public string Description => Id;
        }

        public static Il2CppReferenceArray<string> AllIds { get; set; } = new Il2CppReferenceArray<string>(new[]
        {
            "cold_muster", "last_brood", "blood_moon", "early_escalation", "short_supply", "buried_yard", "night_revel"
        });

        public static string ColdMuster => "cold_muster";
        public static string LastBrood => "last_brood";
        public static string BloodMoon => "blood_moon";
        public static string EarlyEscalation => "early_escalation";
        public static string ShortSupply => "short_supply";
        public static string BuriedYard => "buried_yard";

        public static float ColdMusterSpawnDamageActOne { get; set; } = 5f;
        public static float ColdMusterSpawnDamageActTwo { get; set; } = 10f;
        public static float ColdMusterSpawnDamageActThree { get; set; } = 15f;
        public static int LastBroodBurstCountActOne { get; set; } = 1;
        public static int LastBroodBurstCountActTwo { get; set; } = 2;
        public static int LastBroodBurstCountActThree { get; set; } = 3;
        public static float BloodMoonDeathDamageActOne { get; set; } = 8f;
        public static float BloodMoonDeathDamageActTwo { get; set; } = 14f;
        public static float BloodMoonDeathDamageActThree { get; set; } = 20f;
        public static int EarlyEscalationStacks { get; set; } = 2;
        public static float ShortSupplyKeptFraction { get; set; } = 0.75f;
        public static int ShortSupplyCutPercent { get; set; } = 25;

        public static string DisplayName(string id) => id ?? "";
        public static string Description(string id) => id ?? "";
    }
}

namespace TugOfWar.Battle
{
    public class EscalationSystem : Il2CppObjectBase { public int Stacks { get; set; } }

    public class ResourcePool : Il2CppObjectBase
    {
        public float _amount { get; set; }
        public float Amount => _amount;
        public float Capacity { get; set; } = 100f;
        public string DisplayName => "Supply";
        public void RaiseCapacity(float delta) { Capacity += delta; }
        public void Add(float delta) { _amount = Math.Min(Capacity, _amount + delta); }
    }

    public class Stronghold : MonoBehaviour
    {
        public float ApplyDamage(float dmg) => dmg;
    }

    public class SeatRow : Il2CppObjectBase { public float DrawTimer { get; set; } }

    public class BattleController : MonoBehaviour
    {
        public static BattleController Instance { get; set; }
        public bool IsFightActive { get; set; }
        public bool IsPaused { get; set; }
        public double BattleSpeed { get; set; } = 1.0;
        public int LocalRunSeat { get; set; }
        public string BattleConditionId { get; set; }
        public bool BloodMoonEnemyDeathAoe { get; set; }
        public bool BuriedYardDebris { get; set; }
        public bool ColdMusterHurtsPlayerSpawns { get; set; }
        public bool LastBroodEnemySpawnersBurst { get; set; }
        public bool NightRevelLightShow { get; set; }
        public Stronghold EnemyStronghold { get; set; }
        public ResourcePool PlayerResource { get; set; } = new ResourcePool();
        public EscalationSystem Escalation { get; set; } = new EscalationSystem();
        public Il2CppReferenceArray<SeatRow> _seatRows { get; set; } = new Il2CppReferenceArray<SeatRow>(0);

        public float EffectiveBuildingCost(TugOfWar.Buildings.BuildingDefinition b) => 0f;
        public float EffectiveBuildingCostOnceLanded(TugOfWar.Buildings.BuildingDefinition b) => 0f;
        public float BuildingCostWith(TugOfWar.Buildings.BuildingDefinition b) => 0f;
        public float WorldseedPriceAtTile(int x, int y) => 0f;
        public float CheapestWorldseedPrice() => 0f;
        public TugOfWar.Buildings.BuildingInstance TryPlaceFromCodex(TugOfWar.Buildings.BuildingDefinition b, int x, int y) => null;
        public void ApplyBattlefieldCondition() { }
        public void ForceVictory() { }
        public void FireEnemyReinforcementWave() { }
    }

    public static class BattleGrid
    {
        public static Vector2Int WorldToTile(Vector3 pos) => new Vector2Int((int)pos.x, (int)pos.y);
        public static bool IsInPlayerYard(int x) => x >= 0 && x < 12;
        public static bool IsInEnemyYard(int x) => x >= 28;
        public static Vector3 PlayerStrongholdCentre(int seat) => new Vector3(0f, 0f, 0f);
        public static Vector3 EnemyStrongholdCentre() => new Vector3(32f, 0f, 0f);
        public static bool IsLane(int lane) => lane >= 0 && lane < 2;
    }

    public static class BattleFront
    {
        public static float FriendlyFrontX(BattleController bc, int lane) => 0f;
    }

    public static class SimPlace { }
    public static class RacePlacement { }
}

namespace TugOfWar.Run.Custom
{
    public class RunSetup : Il2CppObjectBase
    {
        public static string CustomMode => "Custom";
        public string Mode { get; set; } = "Standard";
        public Il2CppSystem.Collections.Generic.List<string> Rules { get; set; } = new Il2CppSystem.Collections.Generic.List<string>();
        public Il2CppSystem.Collections.Generic.List<string> MixedRaces { get; set; } = new Il2CppSystem.Collections.Generic.List<string>();
    }

    public static class RunRules
    {
        public static string MixedBlood => "mixed_blood";
        public static bool Blends(RunState r) => r?.Setup?.Rules != null && r.Setup.Rules.Contains(MixedBlood);
        public static void WidenRace(RunState r) { }
        public static TugOfWar.Map.MapGraph GenerateMap(RunState r) => new TugOfWar.Map.MapGraph();
    }
}

namespace TugOfWar.Run
{
    public class Codex : Il2CppObjectBase
    {
        public static string UpgradedTierSuffix => "+";
        public Il2CppSystem.Collections.Generic.HashSet<TugOfWar.Buildings.BuildingDefinition> _unlocked { get; set; }
            = new Il2CppSystem.Collections.Generic.HashSet<TugOfWar.Buildings.BuildingDefinition>();
        public Il2CppSystem.Collections.Generic.List<TugOfWar.Buildings.BuildingDefinition> _unlockedInIdOrder { get; set; }
            = new Il2CppSystem.Collections.Generic.List<TugOfWar.Buildings.BuildingDefinition>();
        public int _unlockedInIdOrderRevision { get; set; }
        public Il2CppSystem.Collections.Generic.Dictionary<TugOfWar.Buildings.BuildingDefinition, Il2CppSystem.Collections.Generic.HashSet<string>> _appliedBlueprints { get; set; }
            = new Il2CppSystem.Collections.Generic.Dictionary<TugOfWar.Buildings.BuildingDefinition, Il2CppSystem.Collections.Generic.HashSet<string>>();

        public bool UnlockWithoutDiscovery(TugOfWar.Buildings.BuildingDefinition d) { if (_unlocked.Contains(d)) return false; _unlocked.Add(d); _unlockedInIdOrder.Add(d); return true; }
        public void Changed() { }
        public static bool IsRefitEffectId(string id) => id != null && id.StartsWith("refit:");
        public static bool IsUpgradedTierEffectId(string id) => id != null && id.EndsWith("+");
        public static string BaseEffectIdOf(string id) => id != null && id.EndsWith("+") ? id.Substring(0, id.Length - 1) : id;
        public bool ApplyBlueprint(TugOfWar.Buildings.BuildingDefinition def, string id, bool flag) => true;
        public static string RefitEffectIdOf(TugOfWar.Buildings.BuildingDefinition def) => "refit:" + (def?.CatalogId ?? "");
        public bool IsRefit(TugOfWar.Buildings.BuildingDefinition def) => false;
        public bool ApplyRefit(TugOfWar.Buildings.BuildingDefinition def) => true;
    }

    public class EtchedBuilding : Il2CppObjectBase
    {
        public string BuildingName { get; set; }
        public Il2CppSystem.Collections.Generic.List<string> EffectIds { get; set; } = new Il2CppSystem.Collections.Generic.List<string>();
        public Il2CppSystem.Collections.Generic.List<string> AttachedImbues { get; set; } = new Il2CppSystem.Collections.Generic.List<string>();
        public int TileX { get; set; }
        public int TileY { get; set; }
        public int PaidGold { get; set; }
    }

    public static class RunYard
    {
        public static TugOfWar.Buildings.BuildingDefinition RosterBuilding(RunState r, string name) => null;
    }

    public static class Tuning
    {
        public static class Debris { public static int ConditionCountMultiplier { get; set; } = 1; }
    }

    public class LatticeState : Il2CppObjectBase
    {
        public int LevelOf(string id) => 0;
        public int TicksOf(string id) => 0;
        public bool Owns(string id) => false;
    }

    public class LatticeTick : Il2CppObjectBase { }

    public class LatticeInvestment : Il2CppObjectBase
    {
        public LatticeInvestment() { }
        public LatticeInvestment(IntPtr ptr) : base(ptr) { }
        public string Id { get; set; }
        public int MaxLevel { get; set; }
        public Il2CppStructArray<int> CostByLevel { get; set; }
        public int UnlockTrial { get; set; }
        public Il2CppSystem.Func<RunState, bool> Available { get; set; }
        public Il2CppSystem.Func<LatticeState, int, string> Status { get; set; }
        public Il2CppSystem.Func<Il2CppReferenceArray<Il2CppSystem.Object>> DescriptionArgs { get; set; }
        public LatticeTick OnNodeTick { get; set; }
        public string DisplayName => Id;
        public string Description => Id;
        public string DescriptionRaw => Id;
    }

    public static class LatticeContent
    {
        public static Il2CppSystem.Collections.Generic.List<LatticeInvestment> _all { get; set; } = new Il2CppSystem.Collections.Generic.List<LatticeInvestment>();
        public static Il2CppSystem.Collections.Generic.IReadOnlyList<LatticeInvestment> All => new Il2CppSystem.Collections.Generic.IReadOnlyList<LatticeInvestment>();
        public static string Cartographer => "cartographer";
        public static string OpenBidding => "open_bidding";
        public static string BeltGearing => "belt_gearing";
        public static bool IsUnlocked(LatticeInvestment inv) => true;
        public static bool IsOffered(LatticeInvestment inv) => true;
        public static string LockedDescription(LatticeInvestment inv) => "";
    }

    public class RunState : Il2CppObjectBase
    {
        public static int ActCount => 3;
        public string RunId { get; set; } = "run_001";
        public int Gold { get; set; } = 100;
        public int CurrentAct { get; set; } = 1;
        public int CurrentFloor { get; set; } = 1;
        public int CurrentNodeId { get; set; }
        public int MapSeed { get; set; } = 42;
        public int TrialLevel { get; set; } = 1;
        public float StrongholdHP { get; set; } = 100f;
        public float StrongholdMaxHP { get; set; } = 100f;
        public int PendingEscalationStacks { get; set; }
        public float BonusStartingResource { get; set; }
        public int PendingRewardNodeId { get; set; } = -1;
        public int PendingEventFightNodeId { get; set; } = -1;
        public bool PendingBossBoard { get; set; }
        public TugOfWar.Races.RaceDefinition Race { get; set; } = new TugOfWar.Races.RaceDefinition();
        public Il2CppSystem.Collections.Generic.List<TugOfWar.Cards.CardDefinition> Deck { get; set; }
            = new Il2CppSystem.Collections.Generic.List<TugOfWar.Cards.CardDefinition>();
        public Il2CppSystem.Collections.Generic.List<TugOfWar.Cards.CardDefinition> UpgradedCards { get; set; }
            = new Il2CppSystem.Collections.Generic.List<TugOfWar.Cards.CardDefinition>();
        public TugOfWar.Relics.RelicStack Relics { get; set; } = new TugOfWar.Relics.RelicStack();
        public Codex Codex { get; set; } = new Codex();
        public TugOfWar.Map.MapGraph Map { get; set; } = new TugOfWar.Map.MapGraph();
        public Il2CppSystem.Collections.Generic.HashSet<int> VisitedNodeIds { get; set; } = new Il2CppSystem.Collections.Generic.HashSet<int>();
        public Il2CppSystem.Collections.Generic.HashSet<int> ResolvedNodeIds { get; set; } = new Il2CppSystem.Collections.Generic.HashSet<int>();
        public Il2CppSystem.Collections.Generic.List<EtchedBuilding> EtchedBuildings { get; set; }
            = new Il2CppSystem.Collections.Generic.List<EtchedBuilding>();
        public Custom.RunSetup Setup { get; set; } = new Custom.RunSetup();

        public static float FightStartSupply(RunState r, string cond) => 10f + (r?.BonusStartingResource ?? 0f);
        public bool IsCardUpgraded(TugOfWar.Cards.CardDefinition c) => c?.TemperUpgraded ?? false;
        public bool TemperCard(TugOfWar.Cards.CardDefinition c) { if (c == null) return false; c.TemperUpgraded = true; return true; }
    }

    public static class RunSave
    {
        public static string PlayerSlot { get; set; } = "default";
        public static string Slot => PlayerSlot;
        public static string SlotPath => "";
        public static bool Has() => false;
        public static bool SlotOfferable() => false;
        public static object PeekSummary() => null;
        public static string PeekRunId() => "";
        public static string PeekRaw() => "";
        public static void RestoreRaw(string rawJson) { }
        public static void Clear() { }
        public static void ClearSlot() { }
        public static string ReadSlot(string slot) => "";
        public static void WriteSlot(string slot, string json) { }
        public static void DeleteSlot(string slot) { }
        public static void Save(RunState run, bool allowPendingReward = false) { }
        public static RunState Load() => null;
        public static string ToJson(RunState run) => run == null ? "{}" : $"{{\"RunId\":\"{run.RunId}\",\"Gold\":{run.Gold},\"CurrentAct\":{run.CurrentAct},\"CurrentFloor\":{run.CurrentFloor},\"TrialLevel\":{run.TrialLevel}}}";
        public static string ToFightJson(RunState run) => ToJson(run);
        public static RunState FromJson(string json, bool slotBacked) => new RunState();
        public static RunState FromSlotJson(string json) => new RunState();
        public static RunState FromFightKitJson(string json) => new RunState();
        public static void ShareLive(RunState run) { }
        public static bool IsForeignRaceCard(TugOfWar.Cards.CardDefinition c, TugOfWar.Races.RaceDefinition race) => false;
    }

    public static class RunTelemetry
    {
        public class Record : Il2CppObjectBase
        {
            public string RunId { get; set; }
            public bool Victory { get; set; }
        }
        public static bool ThisBuildIsDemo => false;
        public static void LogRunEnd(RunState run) { }
        public static Il2CppSystem.Collections.Generic.List<string> ReadLogRows() => new Il2CppSystem.Collections.Generic.List<string>();
        public static bool IsRowOf(string line, string runId) => line != null && runId != null && line.Contains(runId);
        public static void DropRunRow(RunState run) { }
        public static Il2CppSystem.Collections.Generic.List<Record> RecordsOf(Il2CppSystem.Collections.Generic.IEnumerable<string> rows, bool demo)
            => new Il2CppSystem.Collections.Generic.List<Record>();
    }

    public static class ChronicleCloud
    {
        public static Il2CppSystem.Collections.Generic.List<string> ReadAllDevices() => new Il2CppSystem.Collections.Generic.List<string>();
        public static void DropRun(string runId) { }
    }

    public static class TrialLadderInfo
    {
        public static string Name(int level) => "Trial " + level;
        public static string Effect(int level) => "";
        public static string StackedRungs(int level) => "";
    }

    public static class MetaProgress
    {
        public static int HighestTrialBeaten(string raceId) => 10;
        public static void MarkTrialBeaten(string raceId, int level) { }
        public static void MarkCoopTrialBeaten(int level) { }
        public static bool HasSeenBuilding(string id) => true;
        public static bool HasSeenCard(string id) => true;
        public static bool HasSeenEnemyBuilding(string id) => true;
        public static bool HasSeenRelic(string id) => true;
        public static bool HasSeenUnit(string id) => true;
        public static bool HasDiscoveredAccord(string id) => true;
        public static bool HasDiscoveredFusion(string id) => true;
        public static bool HasDiscoveredImbue(string id) => true;
        public static bool HasRaceLevelSeen(string id) => true;
        public static bool IsBuildingUnlocked(string id) => true;
        public static bool IsCardUnlocked(string id) => true;
        public static bool IsRelicUnlocked(string id) => true;
        public static bool IsPassiveUnlocked(string id) => true;
        public static bool IsWallUnlocked(string id) => true;
        public static bool IsRaceUnlocked(string id) => true;
        public static void MarkAccordDiscovered(string id) { }
        public static void MarkFusionDiscovered(string id) { }
        public static void MarkImbueDiscovered(string id) { }
        public static void MarkRaceUnlocked(string id) { }
        public static void MarkMember(string id) { }
        public static void TryUnlockRaceFromLifetimeProgress() { }
        public static void BookCredit(int amount) { }
    }

    public static class UnlockTable
    {
        public static bool HasSeenBuilding(string id) => true;
        public static bool IsBuildingUnlocked(string id) => true;
        public static bool IsCardUnlocked(string id) => true;
        public static bool IsRelicUnlocked(string id) => true;
        public static void MarkMember(string id) { }
    }
}

namespace TugOfWar.Bootstrap.Coop
{
    public class CoopLobbyHandle : Il2CppObjectBase { public ulong LobbyId { get; set; } }

    public static class CoopLobbyContext
    {
        public static bool Active { get; set; }
        public static bool AsHost { get; set; }
        public static CoopLobbyHandle Lobby { get; set; }
        public static int TrialCap() => 10;
        public static int LocalTrialBest() => 10;
    }
}

namespace TugOfWar.Bootstrap
{
    public enum RaceChoice { Bloomwardens = 0, IronConcord = 1, HollowChoir = 2 }

    public static class RaceChoices { public static string IdOf(RaceChoice rc) => rc.ToString(); }

    public class GameDirector : MonoBehaviour
    {
        public static GameDirector Instance { get; set; }
        public TugOfWar.Run.RunState Run { get; set; }
        public GameObject ActiveScreen { get; set; }
        public static int NewMapSeed() => 12345;
        public TugOfWar.Buildings.BuildingDefinition FindBuildingDef(string id) => null;
        public void StartBattle(TugOfWar.Map.MapNode node) { }
        public void OpenBattleScreen() { }
        public void EnterNode(TugOfWar.Map.MapNode node) { }
        public void EnterNodeScreenOnly(TugOfWar.Map.MapNode node) { }
        public void ShowMap() { }
        public void ShowCurrentNodeScreen() { }
        public void ShowPendingReward() { }
        public void ShowEtchService() { }
        public void ShowBossBoard() { }
        public void ShowLattice() { }
        public void ShowCodexBrowser() { }
        public void ShowMainMenu() { }
        public void ContinueRun() { }
        public void AbandonRun() { }
        public void EndRun(bool victory) { }
        public void StartNewRun(RaceChoice choice, int trialLevel, bool tutorial, string passive, string wall) { }
        public void StartCustomRun() { }
        public void FillRunState(TugOfWar.Run.RunState run, int trialLevel) { }
        public void CommitBattleVictory(TugOfWar.Map.MapNode node) { }
        public void EmitActStart() { }
        public static int ComputeBonusTicks(TugOfWar.Run.RunState run, TugOfWar.Map.MapNode node, out string source) { source = ""; return 0; }
    }

    public class LatticeWebNode : Il2CppObjectBase
    {
        public TugOfWar.Run.LatticeInvestment Inv { get; set; }
        public GameObject Go { get; set; }
        public UnityEngine.UI.Image Icon { get; set; }
        public TMPro.TMP_Text Label { get; set; }
    }

    public class LatticeScreen : MonoBehaviour
    {
        public Il2CppSystem.Collections.Generic.List<LatticeWebNode> _webNodes { get; set; } = new Il2CppSystem.Collections.Generic.List<LatticeWebNode>();
        public void Enter() { }
        public void OnDestroy() { }
        public void LeaveForMap() { }
        public void RefreshWeb() { }
        public void BuildWebUI() { }
        public void TryBuy(TugOfWar.Run.LatticeInvestment inv) { }
        public void BuyWithMoment(TugOfWar.Run.LatticeInvestment inv) { }
        public void SelectWebNode(TugOfWar.Run.LatticeInvestment inv) { }
        public static string IconPath(TugOfWar.Run.LatticeInvestment inv) => "";
    }

    public class WorkshopScreen : MonoBehaviour
    {
        public static TugOfWar.Buildings.BuildingDefinition FindBuildingDef(TugOfWar.Run.RunState r, string name) => null;
        public static bool ResolveEtchOrigin(TugOfWar.Run.RunState r, TugOfWar.Buildings.BuildingDefinition def, int x, int y, out int ox, out int oy)
        {
            ox = x; oy = y; return true;
        }
        public static int EtchPlatePrice(TugOfWar.Run.RunState r, TugOfWar.Buildings.BuildingDefinition def) => 50;
    }

    public class AnomalyScreen : MonoBehaviour
    {
        public class Line : Il2CppObjectBase { }

        public class EventChoice : Il2CppObjectBase
        {
            public string Label { get; set; }
            public Il2CppSystem.Func<string> LabelText { get; set; }
            public Il2CppSystem.Func<TugOfWar.Run.RunState, string> Blocked { get; set; }
            public Il2CppSystem.Func<string> LastResult { get; set; }
            public Il2CppSystem.Action<AnomalyScreen, Il2CppSystem.Action<Line>, Il2CppSystem.Action> Resolve { get; set; }
        }

        public class ActiveEventData : Il2CppObjectBase
        {
            public string Id { get; set; }
            public string Key { get; set; }
            public string Title { get; set; }
            public string Body { get; set; }
            public Il2CppReferenceArray<EventChoice> Choices { get; set; } = new Il2CppReferenceArray<EventChoice>(0);
        }

        public ActiveEventData _activeEvent { get; set; }
        public static double HeistCleanChance { get; set; } = 0.5;
        public static object DescribeAllChoiceRules() => null;
        public void RebuildChoicesInPlace() { }
        public TugOfWar.Relics.RelicDefinition RollUnownedRelic() => null;
        public Il2CppSystem.Collections.Generic.List<TugOfWar.Cards.CardDefinition> RollCards() => new Il2CppSystem.Collections.Generic.List<TugOfWar.Cards.CardDefinition>();
        public Il2CppSystem.Collections.Generic.List<TugOfWar.Cards.CardDefinition> RollCardsOfRarity() => new Il2CppSystem.Collections.Generic.List<TugOfWar.Cards.CardDefinition>();
        public TugOfWar.Cards.CardDefinition RandomDeckCard() => null;
        public TugOfWar.Cards.CardDefinition RandomTradableCard() => null;
        public bool PressureTestSealsFail() => false;
        public void EmitGamble(string eventId, string choice, double odds, bool won) { }
        public void OweFight() { }
        public void EmitCardOffer() { }
        public void EmitCardPick() { }
        public void EmitCardGrant() { }
        public GameObject ShowPicker(Il2CppSystem.Collections.Generic.IList<TugOfWar.Cards.CardDefinition> cards, Il2CppSystem.Action<TugOfWar.Cards.CardDefinition> onPick) => null;
    }

    public class RunHistoryScreen : MonoBehaviour
    {
        public Il2CppSystem.Collections.Generic.List<TugOfWar.Run.RunTelemetry.Record> _records { get; set; }
            = new Il2CppSystem.Collections.Generic.List<TugOfWar.Run.RunTelemetry.Record>();
        public GameObject _uiRoot { get; set; }
        public Canvas _canvas { get; set; }
        public RectTransform _listContent { get; set; }
        public RectTransform _detailChips { get; set; }
        public TMPro.TMP_Text _detailTitle { get; set; }
        public RectTransform _detailContent { get; set; }
        public Il2CppSystem.Collections.Generic.List<Il2CppSystem.ValueTuple<TMPro.TMP_Text, UnityEngine.UI.Image, Il2CppSystem.Func<bool>>> _filterLabels { get; set; }
            = new Il2CppSystem.Collections.Generic.List<Il2CppSystem.ValueTuple<TMPro.TMP_Text, UnityEngine.UI.Image, Il2CppSystem.Func<bool>>>();

        public void Enter() { }
        public void BuildTopBar() { }
        public void RebuildList() { }
        public void RefreshStatsBand() { }
        public void RefreshFilterLabels() { }
        public void AddRow(TugOfWar.Run.RunTelemetry.Record rec) { }
        public void SetDetail(TugOfWar.Run.RunTelemetry.Record rec) { }
        public void FilterPill(RectTransform bar, string name, string label, float x, Il2CppSystem.Func<bool> isActive, Il2CppSystem.Action onClick) { }
    }

    public class MapScreen : MonoBehaviour { }
    public class BazaarScreen : MonoBehaviour { }
    public class RelicShrineScreen : MonoBehaviour { }
    public class HearthScreen : MonoBehaviour { }
    public class PostFightRewardScreen : MonoBehaviour { }
    public class EndOfRunScreen : MonoBehaviour { }
    public class RaceSelectScreen : MonoBehaviour { }
    public class CustomRunSetupScreen : MonoBehaviour { }
    public class CodexBrowserScreen : MonoBehaviour { }
}

namespace TugOfWar.UI.Accords
{
    public static class PartnerAccordTeam
    {
        public static bool HasPartner => false;
        public static string LocalRace => "Bloomwarden";
        public static bool IsPartnerRace(string race) => false;
        public static bool PartnerOwns(string catalogId) => false;
        public static bool PartnerStands(string catalogId) => false;
    }

    public static class PartnerAccordView
    {
        public static bool Available => false;
        public static bool CatalogAvailable => false;
    }
}

namespace TugOfWar.UI.FightHud
{
    public class PlayCardResult : Il2CppObjectBase
    {
        public bool Refused { get; set; }
        public object Refusal { get; set; }
    }

    public class LocalFightActionSink : Il2CppObjectBase
    {
        public void RequestSurrender(int seat) { }
        public PlayCardResult PlayCard(int seat, Il2CppSystem.Object view, TugOfWar.Cards.BeltSlot slot, TugOfWar.Cards.CardDefinition card, ref TugOfWar.Cards.CardPlayContext ctx, bool flag, Il2CppSystem.Object extra)
            => new PlayCardResult();
    }

    public static class FightActions
    {
        public static LocalFightActionSink Sink { get; set; } = new LocalFightActionSink();
    }
}

namespace TugOfWar.UI
{
    public static class YardGridLayout
    {
        public static int Height => 6;
        public static int WidthFor(TugOfWar.Run.RunState r) => 12;
        public static bool IsStronghold(int x, int y) => false;
    }

    public class YardGridShape : Il2CppObjectBase
    {
        public int Width { get; set; } = 12;
        public int Height { get; set; } = 6;
        public RectInt OwnStronghold { get; set; } = new RectInt(0, 2, 2, 2);
        public static YardGridShape Solo(int w) => new YardGridShape { Width = w };
        public bool IsYard(int x, int y) => true;
    }

    public class HandUI : MonoBehaviour
    {
        public static HandUI Active { get; set; }
        public Il2CppSystem.Object _deck { get; set; }
    }

    public class WallButtonUI : MonoBehaviour
    {
        public int CheapestWallCost(TugOfWar.Battle.BattleController bc) => 3;
        public static int CheapestWallPrice(TugOfWar.Cards.CardDefinition card, TugOfWar.Battle.BattleController bc) => 3;
    }

    public class RaceSelectController : MonoBehaviour
    {
        public int _selectedTrial { get; set; } = 10;
        public UnityEngine.UI.Button _trialUpBtn { get; set; }
        public UnityEngine.UI.Button _trialDownBtn { get; set; }
        public TMPro.TMP_Text _trialLabel { get; set; }
        public TMPro.TMP_Text _trialChallenge { get; set; }
        public TMPro.TMP_Text _trialBest { get; set; }
        public static int TrialBest(string raceId) => 10;
        public static string RaceIdFor(TugOfWar.Bootstrap.RaceChoice choice) => choice.ToString();
        public void RefreshTrialUI() { }
        public void SetTrial(int level) { _selectedTrial = level; }
        public void Select(TugOfWar.Bootstrap.RaceChoice choice) { }
    }

    public class YardPlan : Il2CppObjectBase { }
}

namespace TugOfWar.Steam
{
    public static class AchievementHub { public static void UnlockAchievement(string id) { } }
}

namespace TugOfWar.Ghosts
{
    public class GhostRecorder : Il2CppObjectBase { }
    public class GhostRepository : Il2CppObjectBase { }
}
