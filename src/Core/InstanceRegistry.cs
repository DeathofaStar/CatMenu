using System;
using System.Collections.Generic;
using System.Diagnostics;
using CatMenu.Diagnostics;
using TugOfWar.Battle;
using TugOfWar.Bootstrap;
using TugOfWar.Buildings;
using TugOfWar.UI;
using TugOfWar.Units;

namespace CatMenu.Core
{
    /// <summary>
    /// Lifecycle-cached references to active screens, controllers, and battlefield actors,
    /// eliminating expensive per-frame FindObjectsOfType scans in hot loops.
    /// </summary>
    public static class InstanceRegistry
    {
        private static readonly Stopwatch ClockWatch = Stopwatch.StartNew();
        public static float Clock => (float)ClockWatch.Elapsed.TotalSeconds;

        private static AnomalyScreen _anomalyScreen;
        private static float _anomalyCheckedAt = -10f;

        private static bool _codexOpen;
        private static float _codexCheckedAt = -10f;

        private static List<UnitInstance> _unitsCache = new List<UnitInstance>();
        private static float _unitsCachedAt = -10f;

        private static List<BuildingInstance> _buildingsCache = new List<BuildingInstance>();
        private static float _buildingsCachedAt = -10f;

        public static LatticeScreen ActiveLatticeScreen { get; internal set; }
        public static RunHistoryScreen ActiveChronicleScreen { get; internal set; }
        public static RaceSelectController ActiveRaceSelect { get; internal set; }

        public static GameDirector Director
        {
            get
            {
                try { return GameDirector.Instance; }
                catch { return null; }
            }
        }

        public static BattleController Battle
        {
            get
            {
                try { return BattleController.Instance; }
                catch { return null; }
            }
        }

        public static HandUI Hand
        {
            get
            {
                try { return HandUI.Active; }
                catch { return null; }
            }
        }

        public static string ActiveScreenName
        {
            get
            {
                try { return Director?.ActiveScreen?.name ?? ""; }
                catch { return ""; }
            }
        }

        public static AnomalyScreen ActiveAnomalyScreen
        {
            get
            {
                try
                {
                    if (_anomalyScreen != null && _anomalyScreen._activeEvent != null)
                        return _anomalyScreen;
                }
                catch { _anomalyScreen = null; }

                if (Clock - _anomalyCheckedAt < 0.25f)
                    return _anomalyScreen;
                _anomalyCheckedAt = Clock;

                try
                {
                    var all = Il2Reflect.FindAll<AnomalyScreen>();
                    for (int i = 0; i < all.Count; i++)
                    {
                        var sc = all[i];
                        if (sc != null && sc._activeEvent != null)
                        {
                            _anomalyScreen = sc;
                            return sc;
                        }
                    }
                }
                catch { }
                _anomalyScreen = null;
                return null;
            }
            internal set => _anomalyScreen = value;
        }

        public static bool IsCodexScreenOpen
        {
            get
            {
                if (!_codexOpen) return false;
                if (Clock - _codexCheckedAt < 0.5f) return _codexOpen;
                _codexCheckedAt = Clock;
                try
                {
                    if (Il2Reflect.FindObject("TugOfWar.Bootstrap.CodexBrowserScreen") == null)
                        _codexOpen = false;
                }
                catch { _codexOpen = false; }
                return _codexOpen;
            }
            internal set
            {
                _codexOpen = value;
                _codexCheckedAt = Clock;
            }
        }

        public static IReadOnlyList<UnitInstance> GetLiveUnits(bool forceRefresh = false)
        {
            if (!forceRefresh && Clock - _unitsCachedAt < 0.08f)
                return _unitsCache;
            _unitsCachedAt = Clock;
            _unitsCache = Il2Reflect.FindAll<UnitInstance>();
            return _unitsCache;
        }

        public static IReadOnlyList<BuildingInstance> GetLiveBuildings(bool forceRefresh = false)
        {
            if (!forceRefresh && Clock - _buildingsCachedAt < 0.12f)
                return _buildingsCache;
            _buildingsCachedAt = Clock;
            _buildingsCache = Il2Reflect.FindAll<BuildingInstance>();
            return _buildingsCache;
        }

        public static void InvalidateCombatCaches()
        {
            _unitsCachedAt = -10f;
            _buildingsCachedAt = -10f;
        }
    }
}
