# Cat Menu by Tiamavri =^･^=

A cheat / dev menu for Procession Engine (BepInEx 6 IL2CPP, works under Proton on Linux).

## Install / update (Arch + Proton)

1. Put every file from this zip into your project folder (`~/Downloads/BepinEX/ProcEngine/files/`),
   replacing the old ones. `GameExtras.cs` is new in v0.5.
2. In that folder run:
   ```
   dotnet build -c Release
   ```
3. Copy the result into the game:
   ```
   cp bin/Release/net6.0/CatMenu.dll "/home/kuro/.local/share/Steam/steamapps/common/Procession Engine/BepInEx/plugins/"
   ```
4. Start the game and press **F1**.

Steam launch option needed for BepInEx under Proton: `WINEDLLOVERRIDES="winhttp=n,b" %command%`

## The menu

Drag the blue title bar to move it. Mouse wheel scrolls any list. Click a search box and type to filter.

| Tab | What it does |
|---|---|
| Cheats | God Mode and its 5 parts, Everything Free, Free Play, Co-Op synergies (+ optional in-menu display), gold, starting supply (both with Reset) |
| Fight | Escalation, this fight's supply, belt & draw speed (all with Reset), Instant Win, reinforcement wave, elite wave, Nuke (spares yards if ticked), Autoplay |
| Cards | Your deck (Upgrade / Un-upgrade / Remove) and every card of your race (Add, optionally upgraded). "Enable other races" shows the rest |
| Relics | Your relics (Remove) and every relic (Add). "Enable other races" shows the rest |
| Buildings | Your buildings, add any building, and for the selected one: overhaul tier and blueprints (also applied to its etches) |
| Etches | Your etches: remove, edit blueprints/overhaul (applies to the building and all its etches), and "+ New etch" on a yard grid |
| Map | Act switcher (any act, including past the last), jump to any node, put a battlefield condition on any Skirmish/Elite tile |
| Events | The event on screen with what every choice gives, "Unblock greyed-out choices", force random event rewards (relic, cards, which deck card, gambles), and a searchable list of every event |
| Modes | Battlefield conditions on every fight (random count in a range, or your own list; several at once; duplicates stack) and Random cost mode |
| Time | Time Rush: a run countdown (lose at 0:00), hardcore option, bonus time rules for wins / conditions, resets per act / floor, "only if under X" |
| Presets | Save / load all run settings; choose whether settings clear when a run ends |
| Hotkeys | Rebind any hotkey. Click the key, press the new one. Esc cancels, Backspace clears |
| Tools | Which hooks worked, menu size, which team God Mode protects, class dumps |

Every number has a **slider** (drag; dashed marks at handy values), a **number box** (click, type, press Enter)
and **step buttons**. Only the slider has limits; the box and buttons don't.

Default hotkeys: F1 menu, F2 God Mode, F3 Everything Free, F4 Free Play, F5 Co-Op synergies,
PageUp / PageDown escalation (hold Shift = 5, Alt = 10). Supply and belt-speed hotkeys exist but start
unbound; set them in the Hotkeys tab. The overhaul and escalation buttons in the menu
have -10 / -5 / -1 / +1 / +5 / +10.

## Good to know

- **Everything Free / Free shopping** no longer fakes prices (that broke the shop). Prices show normally, but
  while it's on you hold 99,999 gold and anything you spend is put straight back. Your real gold (plus anything
  you earn) is kept aside and given back when you switch it off. Turn it off before quitting, or the save keeps 99,999.
- **Free Build** zeroes building prices in fights and refunds the supply when you place one.
  **Free Play** also refunds any supply you spend, so cards are free too.
- **Supply** buttons (-1000 ... +1000) work during a fight. Adding more than the cap raises the cap.
- **Belt & draw speed** speeds up both the belt and how fast new cards arrive. 1 = normal. Slider goes to 100x;
  the number box has no limit.
- **Starting supply** (Cheats tab) changes every fight's opening supply and is saved with the run.
  The supply control on the Fight tab only changes the fight you're in.
- **Other races' cards, relics and buildings**: adding one switches on the game's own **Mixed Blood** rule for
  that run (the custom-run option for mixed races, with all races). That's what stops the game deleting them at
  the next fight or when the save loads. It also means rewards can come from every race in that run.
  Things the game already deleted before this version need to be added again.
- **Co-Op synergies** (experimental): lets buildings of different races form partner accords in single player.
  It also switches on Mixed Blood so you can own other races' buildings. Put matching buildings next to each other.
- **Blueprints and overhauls take effect from the next fight.** In the Buildings tab, click one of your buildings;
  each blueprint has "Add" and "Add upgraded" buttons, and ones already on it can be upgraded, un-upgraded or removed.
- **Reset** buttons put a value back to what it was before the menu first changed it (per run; supply and
  escalation per fight). Belt speed resets to 1x.
- **Enable other races** (Cards, Relics, Buildings) is one shared switch. Off = only your race and neutral things
  are listed. On = everything, and it also switches on Co-Op synergies and Mixed Blood.
- **Etches and blueprints:** blueprints and overhauls belong to the building. Changing them on an etch changes the
  building itself and every etch of that building (and the other way round). "Copy this etch's blueprints..."
  pulls an older etch's own blueprints onto the building.
- **New etch** (Etches tab, on the campaign map): pick a building, then click a green yard tile for its corner.
  Costs the normal etch price unless Everything Free or Free shopping (God Mode) is on.
- **Autoplay** checks the belt every frame and plays every ready card (up to 12 per frame), so it keeps up at 100x. It plays cards that need no target or just a lane (lane picked randomly, or the lane pushed furthest
  toward you / the enemy). Cards needing a spot, building or unit are never auto-played. The game still checks
  each play; Free Play makes them free.
- **Elite wave** sends N elites per lane from the enemy faction you're fighting.
- **Act switcher** (Map tab) gives you a freshly generated map for that act. The number is the game's own act
  number (the same one in the status bar).
- **Battlefield conditions** (Map tab): choose "Set battlefield condition", pick one on the right, click tiles.
  The list is read from the game; if it's empty, open the map and press Refresh.
- **Events tab reward preview:** the game only decides a reward when you click. The menu tries every choice on a
  throw-away copy of your run (saving, fights and screens are blocked meanwhile), then lists what changed: gold,
  cards, relics, buildings, blueprints, keep health, escalation. Each choice is tried twice: if both tries match it
  says "exactly what you'll get", otherwise it's one possible random result. Card pickers are answered with your
  forced deck card or the first card. The preview only runs when you press "Preview rewards".
- **Undo (shops, events, camps, workshops, shrines):** when you arrive at a non-fight tile the menu keeps a copy of
  your run. "UNDO" (Cheats, Map or Events tab, or the UndoEvent hotkey) puts it back and reopens that tile, as many
  times as you like, until you move to another tile.
- **Window size:** drag the bottom-right corner to resize; A- / A+ in the title bar change the text size. Auto Build was left out: the game's build placement runs through its own screens, so etches cover the same need more safely.
- **Overhaul tiers:** the game has one overhaul per building (tier 1). Higher tiers are a mod feature that
  multiplies the overhaul's bonus. Tier 0 removes it.
- **Un-upgrading a card** swaps it for a fresh base copy (the game can't undo an upgrade).
- **Relic pickup bonus:** one-time "when picked up" bonuses only happen if "Also give one-time pickup bonus" is ticked.
- Use in single-player only. Cheats in a real online co-op run would desync your partner.

## If something doesn't work

Open `BepInEx/LogOutput.log` and look for lines starting with `[Patch]`, `[Game]` or `[Ui]`, or check the Tools tab.

## Modes tab (v0.6)

- **Conditions on every fight:** Off / Random / My list. Random rolls between "fewest" and "most" conditions for
  every Skirmish and Elite fight (tick "Boss fights too" for bosses). My list gives every fight exactly your list.
- **Several conditions at once:** the game itself only runs one condition per fight. The menu applies each extra one
  in turn and keeps all their effects switched on. The game's announcement only shows the first one.
- **Duplicates:** with "Allow the same condition more than once", a condition taken twice has its numbers doubled for
  that fight (Cold Muster damage, Blood Moon damage, Last Brood bursts, Early Escalation stacks, Short Supply cut,
  Buried Yard rubble). Night Revel doesn't stack.
- **Random cost mode:** every card and building price is multiplied by a random x(lowest..highest); the cards show the
  new price and the game charges it (if some price slips past, the difference is settled right after the play). A new
  multiplier is rolled every N plays (cards, buildings, walls). Free Play / Free Build make things free regardless.
- **Map icons:** with conditions on every fight, all upcoming fight tiles get their conditions in advance, so the
  campaign map shows the condition icon. Switching the mode off puts the tiles back.
- **Lattice ticks:** every extra condition pays the same bonus ticks as the first (Pathfinder's Pact doubling included).
  Before and after the fight the condition tooltip lists all of them.
- **Show all in Codex** (Cheats tab): while the Codex screen is open, everything counts as seen/unlocked for display.
  Unlock, discovery and achievement calls are blocked during that time, so nothing is saved or unlocked.

## Time Rush (v0.7, Time tab)

- A countdown for the whole run, shown at the top centre whenever it's on. At 0:00 you lose (the fight is
  surrendered, or the run is abandoned if you're on the map). Turn it on/off any time; "Hardcore" makes switching it
  off mid-run lose the run.
- Timer runs all the time or only in fights, and can pause while the game is paused. The time left is saved per run.
- Rules: add as many as you like with "+ Add rule"; each has its own On switch and type (< > to change): reset at
  each new act / floor (optionally only raising the timer), bonus for Skirmish / Elite / Boss / any fight / per
  battlefield condition (negative takes time away). Every rule can have "...only if under X seconds" (for resets:
  how long the act / floor took; for bonuses: how long the fight took). All rules that apply stack.
- The timer colour goes green (full) -> yellow (66%) -> red (33%) and pulses in the last 15 seconds.
- "Fastest cleared run" is recorded on the Time tab.

## Options tab

- Every run setting goes back to default when a run ends, or when a new run is started over an old one, unless
  "Keep run settings after a run" is ticked.
- Every game launch starts with run settings at default, unless "Keep run settings between game launches" is ticked.
- Save the current settings under a name, load / update / delete presets.
