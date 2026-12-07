using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace ProcessionDevMenu
{
    [BepInPlugin(Guid, "Cat Menu by Tiamavri (co-op test)", Version)]
    public class Plugin : BasePlugin
    {
        public const string Version = "0.10.6.2";
        public const string Guid = "CatMenu";   // config file: BepInEx/config/CatMenu.cfg

        /// <summary>
        /// Older versions wrote their files as ProcessionDevMenu_* and dev.local.procession.devmenu.cfg. They are renamed to
        /// CatMenu_* / CatMenu.cfg once, before anything opens them, so all settings and records carry over.
        /// </summary>
        static Plugin()
        {
            try
            {
                string cfg = BepInEx.Paths.ConfigPath;
                void Move(string from, string to)
                {
                    try
                    {
                        if (System.IO.File.Exists(from) && !System.IO.File.Exists(to)) System.IO.File.Move(from, to);
                        else if (System.IO.Directory.Exists(from) && !System.IO.Directory.Exists(to)) System.IO.Directory.Move(from, to);
                    }
                    catch { }
                }
                Move(System.IO.Path.Combine(cfg, "dev.local.procession.devmenu.cfg"), System.IO.Path.Combine(cfg, "CatMenu.cfg"));
                foreach (var f in System.IO.Directory.GetFiles(cfg, "ProcessionDevMenu_*"))
                    Move(f, System.IO.Path.Combine(cfg, "CatMenu_" + System.IO.Path.GetFileName(f).Substring("ProcessionDevMenu_".Length)));
                Move(System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ProcessionDevMenu_dump"), System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "CatMenu_dump"));
            }
            catch { }
        }
        public static ManualLogSource Logger;
        public static ConfigFile Cfg;

        public override void Load()
        {
            Logger = Log;
            Cfg = Config;

            Settings.Init();
            Actions.Init(Config);
            Overhauls.Load();

            // First run: write the class dumps used to wire things up (only if the files don't exist yet).
            var dumpOnStart = Config.Bind("Dump", "DumpOnStartup", true, "Write the class dump files on startup if they do not exist yet.");
            if (dumpOnStart.Value)
            {
                if (!System.IO.File.Exists(Dumper.KeyFile)) Dumper.DumpKeyClasses();
                if (!System.IO.File.Exists(Dumper.KeyFile2)) Dumper.DumpKeyClasses2();
                if (!System.IO.File.Exists(Dumper.KeyFile3)) Dumper.DumpKeyClasses3();
                if (!System.IO.File.Exists(Dumper.KeyFile4)) Dumper.DumpKeyClasses4();
                if (!System.IO.File.Exists(Dumper.KeyFile5)) Dumper.DumpKeyClasses5();
                if (!System.IO.File.Exists(Dumper.KeyFile6)) Dumper.DumpKeyClasses6();
            }
            Cheats.LoadSettings(Config);
            Modes.Load(Config);
            TimeRush.Load(Config);
            Trials.Load(Config);
            Coop.Load(Config);
            Settings.Load(Config);

            ClassInjector.RegisterTypeInIl2Cpp<DevMenu>();
            var go = new GameObject("ProcessionDevMenu");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<DevMenu>();

            Patches.Apply(new Harmony(Guid));
            Logger.LogInfo("Cat Menu by Tiamavri loaded. Press F1 in game to open the menu.");
        }
    }

    /// <summary>Cheat switches. Read by the Harmony patches every time the game asks for a price / damage.</summary>
    public static class Cheats
    {
        // God Mode parts
        public static bool NoBuildingDamage, NoUnitDamage, FreeBuild, FreeShopBuy, TravelAnywhere;

        public static bool FreeEverything;   // all gold costs -> 0 (shops, lattice, etching, workshop)
        public static bool FreePlay;         // placing buildings and playing cards costs nothing
        public static bool CoopSynergies;    // partner accords between races in single player
        public static bool CoopUi;           // also show partner accords in the game's menus like co-op does (experimental)
        public static bool RelicPickupEffect; // also run the relic's one-time "on pickup" effect when adding
        public static float BeltSpeed = 1f;   // card belt speed multiplier (1 = normal)
        public static bool OtherRaces;        // list other races' cards/relics/buildings in the menu
        public static bool Autoplay;          // play belt cards automatically in fights
        public static int AutoplayLaneMode;   // 0 random, 1 lane pushed toward you, 2 lane pushed toward the enemy
        public static bool NukeSparesYards = true;
        public static int EliteCount = 3;

        static ConfigEntry<bool> _otherRacesCfg;
        static ConfigEntry<int> _laneModeCfg;

        public static void LoadSettings(ConfigFile cfg)
        {
            _otherRacesCfg = cfg.Bind("Menu", "EnableOtherRaces", false, "List other races' cards, relics and buildings (also switches on Co-Op synergies).");
            _laneModeCfg = cfg.Bind("Autoplay", "LaneMode", 0, "0 = random lane, 1 = lane pushed furthest toward you, 2 = lane pushed furthest toward the enemy.");
            OtherRaces = _otherRacesCfg.Value;
            if (OtherRaces) CoopSynergies = true;
            AutoplayLaneMode = System.Math.Clamp(_laneModeCfg.Value, 0, 2);
        }

        public static void SaveOtherRaces() { if (_otherRacesCfg != null) _otherRacesCfg.Value = OtherRaces; }
        public static void SaveLaneMode() { if (_laneModeCfg != null) _laneModeCfg.Value = AutoplayLaneMode; }

        public static bool God
        {
            get => NoBuildingDamage && NoUnitDamage && FreeBuild && FreeShopBuy && TravelAnywhere;
            set => NoBuildingDamage = NoUnitDamage = FreeBuild = FreeShopBuy = TravelAnywhere = value;
        }

        public static bool GoldFree => FreeEverything || FreeShopBuy;
        public static bool SpellFree => FreePlay;
        public static bool BuildFree => FreePlay || FreeBuild;

        public static void SetCoop(bool v)
        {
            CoopSynergies = v;
            DevMenu.Toast(Game.SetCoopSynergies(v));
        }
    }
}
