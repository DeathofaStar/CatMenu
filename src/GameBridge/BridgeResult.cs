using System.Collections.Generic;
using TugOfWar.Buildings;
using TugOfWar.Map;
using TugOfWar.Run;
using UnityEngine;

namespace CatMenu.GameBridge
{
    public readonly struct BridgeResult<T>
    {
        public readonly bool Ok;
        public readonly T Value;
        public readonly string Message;
        public readonly string ErrorCode;

        private BridgeResult(bool ok, T value, string message, string errorCode)
        {
            Ok = ok;
            Value = value;
            Message = message ?? "";
            ErrorCode = errorCode ?? "";
        }

        public static BridgeResult<T> Success(T value, string message = "") =>
            new BridgeResult<T>(true, value, message, "");

        public static BridgeResult<T> Fail(string message, string errorCode = "ERR_BRIDGE", T fallback = default) =>
            new BridgeResult<T>(false, fallback, message, errorCode);
    }

    public sealed class CatalogEntry
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Detail { get; set; } = "";
        public string Description { get; set; } = "";
        public string Race { get; set; } = "";
        public string Rarity { get; set; } = "";
        public int BaseCost { get; set; }
        public Vector2Int Footprint { get; set; } = Vector2Int.one;
        public bool Owned { get; set; }
        public bool Upgraded { get; set; }
        public bool CanUpgrade { get; set; }
        public bool Foreign { get; set; }
        public object NativeObject { get; set; }
    }

    public sealed class MapNodeSnapshot
    {
        public MapNode Node { get; set; }
        public int Id { get; set; }
        public int Floor { get; set; }
        public int Column { get; set; }
        public string TypeLabel { get; set; } = "";
        public string ConditionId { get; set; } = "";
        public bool IsCurrent { get; set; }
        public bool IsVisited { get; set; }
        public bool IsReachableNext { get; set; }
    }

    public sealed class EtchEntry
    {
        public EtchedBuilding Etch { get; set; }
        public BuildingDefinition Definition { get; set; }
        public string Name { get; set; } = "";
        public string Detail { get; set; } = "";
        public int TileX { get; set; }
        public int TileY { get; set; }
        public int PaidGold { get; set; }
    }

    public sealed class YardSnapshot
    {
        public int Width { get; set; } = 12;
        public int Height { get; set; } = 6;
        // 0 = lane/non-yard, 1 = open yard, 2 = stronghold, 3 = etched/occupied, 4 = rubble
        public int[,] TileKind { get; set; }
        public string[,] OccupantId { get; set; }
        public string[,] OccupantName { get; set; }
        public bool[,] PermanentHasteColumn { get; set; }
        public bool[,] AccordActive { get; set; }
        public float[,] RubbleClearCost { get; set; }
        public string Error { get; set; }
    }

    public sealed class EventChoiceSnapshot
    {
        public int Index { get; set; }
        public string Label { get; set; } = "";
        public string RuleDescription { get; set; } = "";
        public string BlockedReason { get; set; } = "";
        public string LastOutcome { get; set; } = "";
        public string PreviewText { get; set; } = "";
        public string PreviewDelta { get; set; } = "";
        public bool PreviewDeterministic { get; set; }
        public object NativeChoice { get; set; }
    }

    public sealed class EventSnapshot
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string Body { get; set; } = "";
        public List<EventChoiceSnapshot> Choices { get; } = new List<EventChoiceSnapshot>();
    }

    public enum CampaignPhase
    {
        MainMenu = 0,
        RaceSelect = 1,
        CustomRunSetup = 2,
        Map = 3,
        Combat = 4,
        PostFightReward = 5,
        BuildingReward = 6,
        Bazaar = 7,
        Workshop = 8,
        Hearth = 9,
        Anomaly = 10,
        RelicShrine = 11,
        Lattice = 12,
        Chronicle = 13,
        EndOfRun = 14
    }
}
