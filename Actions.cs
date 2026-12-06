using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace ProcessionDevMenu
{
    public class ActionDef
    {
        public string Id, Label, DefaultText;
        public bool IgnoreMods;          // true = Shift/Alt are step multipliers, not part of the binding
        public Action<int> Run;          // int = step (1 / 5 / 10)
        public ConfigEntry<string> Cfg;
        public KeyCode Key;
        public bool Ctrl, Alt, Shift;

        public string BindingText
        {
            get
            {
                if (Key == KeyCode.None) return "(none)";
                string s = "";
                if (Ctrl) s += "Ctrl+";
                if (Alt) s += "Alt+";
                if (Shift) s += "Shift+";
                return s + Key;
            }
        }

        public bool Matches(Event e) =>
            Key != KeyCode.None && e.keyCode == Key &&
            (IgnoreMods || (e.control == Ctrl && e.alt == Alt && e.shift == Shift));

        public void SetBinding(KeyCode k, bool ctrl, bool alt, bool shift)
        {
            Key = k; Ctrl = ctrl; Alt = alt; Shift = shift;
            Cfg.Value = Key == KeyCode.None ? "None" : BindingText;
        }

        public void ResetToDefault() { LoadFrom(DefaultText); Cfg.Value = DefaultText; }

        public void LoadFrom(string text)
        {
            Key = KeyCode.None; Ctrl = Alt = Shift = false;
            if (string.IsNullOrWhiteSpace(text) || text == "None") return;
            foreach (var part in text.Split('+'))
            {
                var p = part.Trim();
                if (p.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) Ctrl = true;
                else if (p.Equals("Alt", StringComparison.OrdinalIgnoreCase)) Alt = true;
                else if (p.Equals("Shift", StringComparison.OrdinalIgnoreCase)) Shift = true;
                else if (Enum.TryParse<KeyCode>(p, true, out var k)) Key = k;
            }
        }
    }

    public static class Actions
    {
        public static readonly List<ActionDef> All = new List<ActionDef>();
        public static ActionDef ToggleMenu;

        /// <summary>Alt = 10, Shift = 5, otherwise 1.</summary>
        public static int StepFrom(Event e) => e.alt ? 10 : e.shift ? 5 : 1;

        static ActionDef Add(ConfigFile cfg, string id, string label, string def, Action<int> run, bool ignoreMods = false)
        {
            var a = new ActionDef { Id = id, Label = label, Run = run, IgnoreMods = ignoreMods, DefaultText = def };
            a.Cfg = cfg.Bind("Hotkeys", id, def, label);
            a.LoadFrom(a.Cfg.Value);
            All.Add(a);
            return a;
        }

        static void Flip(string name, bool now) => DevMenu.Toast(name + (now ? " ON" : " OFF"));

        public static void Init(ConfigFile cfg)
        {
            ToggleMenu = Add(cfg, "ToggleMenu", "Open / close this menu", "F1", _ => DevMenu.Open = !DevMenu.Open);
            Add(cfg, "GodMode", "God Mode on/off", "F2", _ => { Cheats.God = !Cheats.God; Flip("God Mode", Cheats.God); });
            Add(cfg, "FreeEverything", "Everything Free (gold) on/off", "F3", _ => { Cheats.FreeEverything = !Cheats.FreeEverything; Flip("Everything Free", Cheats.FreeEverything); });
            Add(cfg, "FreePlay", "Free Play (cards & buildings) on/off", "F4", _ => { Cheats.FreePlay = !Cheats.FreePlay; Flip("Free Play", Cheats.FreePlay); });
            Add(cfg, "Coop", "Co-Op synergies on/off", "F5", _ => Cheats.SetCoop(!Cheats.CoopSynergies));
            Add(cfg, "EscUp", "Escalation up (+1, Shift +5, Alt +10)", "PageUp", s => DevMenu.Toast(Game.AddEscalation(s)), true);
            Add(cfg, "EscDown", "Escalation down (-1, Shift -5, Alt -10)", "PageDown", s => DevMenu.Toast(Game.AddEscalation(-s)), true);
            Add(cfg, "Gold", "Add 1000 gold", "None", _ => DevMenu.Toast(Game.AddGold(1000)));
            Add(cfg, "SupplyUp", "Supply +100 (Shift +500, Alt +1000)", "None", s => DevMenu.Toast(Game.AddSupply(s == 10 ? 1000 : s == 5 ? 500 : 100)), true);
            Add(cfg, "SupplyDown", "Supply -100 (Shift -500, Alt -1000)", "None", s => DevMenu.Toast(Game.AddSupply(s == 10 ? -1000 : s == 5 ? -500 : -100)), true);
            Add(cfg, "BeltUp", "Belt faster +0.1x (Shift +0.5x, Alt +1.0x)", "None", s => DevMenu.Toast(Game.AddBeltSpeed(s)), true);
            Add(cfg, "BeltDown", "Belt slower -0.1x (Shift -0.5x, Alt -1.0x)", "None", s => DevMenu.Toast(Game.AddBeltSpeed(-s)), true);
            Add(cfg, "InstantWin", "Instant win (fight)", "None", _ => DevMenu.Toast(Game.InstantWin()));
            Add(cfg, "NukeEnemies", "Nuke enemy units, both lanes", "None", _ => DevMenu.Toast(Game.Nuke(-1, true, false)));
            Add(cfg, "EnemyWave", "Send an enemy reinforcement wave", "None", _ => DevMenu.Toast(Game.SpawnEnemyWave()));
            Add(cfg, "EliteWave", "Send an elite wave (both lanes)", "None", _ => DevMenu.Toast(Game.SpawnEliteWave(Cheats.EliteCount, -1)));
            Add(cfg, "UndoEvent", "Undo this shop / event tile (back to arrival)", "None", _ => DevMenu.Toast(Game.UndoEvent()));
            Add(cfg, "TimeRush", "Time Rush on/off", "None", _ => DevMenu.Toast(TimeRush.SetEnabled(!TimeRush.Enabled)));
            Add(cfg, "Autoplay", "Autoplay cards on/off", "None", _ => { Cheats.Autoplay = !Cheats.Autoplay; Flip("Autoplay", Cheats.Autoplay); });
        }
    }
}
