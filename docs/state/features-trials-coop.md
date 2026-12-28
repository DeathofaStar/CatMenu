# User Features, Modded Trials 11–13, Co-op Sync & State Migration

## 1. Preserved & Upgraded Feature Services (`src/Features/`)
Every capability from CatMenu `v0.10.7` (`main`) and `origin/coop` is preserved 100% atop `CatMenu.GameBridge`:

1. **`CheatsService`**:
   - **God Mode** (master toggle + 5 granular switches: `NoBuildingDamage` including Keep/Stronghold, `NoUnitDamage`, `FreeBuild`, `FreeShopBuy`, `TravelAnywhere`).
   - **Costs**: `FreeEverything` (`99,999` display wallet + shadow `RealGold` purse; never fakes Bazaar prices to `0`, restoring exact `RealGold` when toggled off or exiting shop) and `FreePlay` (0-cost spells/buildings + instant supply lock refund).
   - **Single-Player Cross-Race**: `CoopSynergies` + `CoopUi` + `OtherRaces` (automatically enables `RunRules.MixedBlood` across all races so foreign cards, relics, and buildings survive combat transitions and save reloads).
   - **Codex Viewer**: `ShowAllCodex` scoped strictly to while `CodexBrowserScreen` is open, blocking all `MetaProgress`, `UnlockTable`, `AchievementHub`, and `SteamUserStats` unlock/stat mutations (never hooking `IsLockedNow`).
   - **Per-Run / Per-Fight Originals**: Exact `Reset` support for Gold, Starting Supply, Escalation, Fight Supply, and Belt/Draw Speed.

2. **`CombatPatches` (Deterministic Belt & Draw Scaling + Safe Wall Pricing)**:
   - Scales `DeckState.Tick(ref float dt)` AND deterministically scales per-seat `DrawTimer` deltas by `BeltSpeed` without fragile frame-direction voting.
   - Hooks `TugOfWar.UI.WallButtonUI.{CheapestWallPrice,CheapestWallCost}` for random-cost wall pricing without ever patching `PlaceWall`.

3. **`ModesPatches` & Stacked Conditions**:
   - Battlefield conditions on every fight (`Off`, `Random [min..max]`, `Picked List`), optional duplicates (multiplying `ColdMuster`, `LastBrood`, `BloodMoon`, `EarlyEscalation`, `ShortSupply`, and `Debris` constants for the fight and restoring statics cleanly afterward), boss inclusion, pre-rolled map tile icons, and proportional `ComputeBonusTicks` Lattice credit.
   - Enforces `MaxConditions = 6` (`7+` crashes vanilla UI/combat buffers; overridable only inside `SaveRealm.AiIsolated` QA stress runs).
   - Random Cost Mode (`x[CostMin..CostMax]` rerolled every `N` card/building/wall plays, with outer-depth guard and post-play supply reconciliation).

4. **`TimeRushService` & `SteadyClockService` (`LatticeMod`)**:
   - Run-wide or combat-only countdown timer (`0:00` surrenders active fight via `FightActions.Sink.RequestSurrender` or abandons map run), Hardcore lock, mid-fight Save & Quit snapshot rollback, fastest-clear tracker, and composable rule blocks (`ResetAct`, `ResetFloor`, `Skirmish`, `Elite`, `Boss`, `PerCondition`, `AnyFight`, `OnlyIfUnder`, `OnlyRaise`).
   - **`Steady Clock` (`catmenu_steady_clock`)**: Modded outer-ring Lattice node (`Lv 1..4`, `50/100/150/200g`) slowing timer drain at `2x`/`3x` battle speed down to `1x`. Stored exclusively in `StateStore` (`CatMenu_state.json`), reporting `Level > 0` to `LatticeState.{LevelOf,TicksOf,Owns}` **only** while `LatticeScreen.ScreenOpen` is `true` so vanilla Lattice ticks and saves remain 100% unmodded.

5. **`TrialsService` & `ChronicleIsolationService` (Modded Trials 11–13)**:
   - Integrates seamlessly into `RaceSelectController`:
     - **Trial 11 — The Quickening**: 20:00 Time Attack (combat-only drain; `+1:00` normal, `+5:00` elite, `+3:00` per condition, `10:00` act floor reset).
     - **Trial 12 — Unreliable Workers**: `0.5x..2.0x` supply cost multiplier rerolled every `3` plays (stacked atop Trial 11).
     - **Trial 13 — Insanity**: Continuous timer drain outside combat, seed-deterministic hidden elites (`35%` chance with `MinEliteGap = 2` BFS spacing revealed on `StartBattle`), and mandatory multi-condition encounters (`2–5` on elites by act, `1–2` on normal/bosses).
   - **Clean Effective-Config Resolver**: Replaces legacy per-frame `Trials.Enforce()` global mutation with read-only effective resolvers (`TrialsService.EffectiveRandomCost`, `TrialsService.EffectiveTimeRush`) so user preset state is never silently clobbered.
   - **Vanilla Trial 10 Masking & Human Modded Chronicle**: Passes `Trial 10` to `GameDirector.StartNewRun` / `FillRunState`, blocks `MetaProgress.MarkTrialBeaten` / `MarkCoopTrialBeaten` on modded runs, and in `SaveRealm.Human` moves finished modded run rows into `CatMenu_modded_chronicle.jsonl` while calling `RunTelemetry.DropRunRow` + `ChronicleCloud.DropRun`.

6. **`CoopSyncService` (Merged & Reconciled `origin/coop`)**:
   - Reads `CoopLobbyContext.{Active,AsHost,Lobby,TrialCap,LocalTrialBest}` and syncs Steam lobby key `"catmenu"` (`v=<ver>|t=<modTrial>|sc=<sharedCost>|sb=<sharedBoth>`) + member key `"catmenu_v"`.
   - Automatically disables cheats and cheat hotkeys upon entering a co-op lobby (`ResetCheatsOnly()`), enables modded Trials 11–13 in co-op **only** when every lobby member reports matching `catmenu_v`, and enforces Trial 10 vanilla framing on both host and guest via `GameDirector.FillRunState`.

7. **`EventsHistoryService` & `PresetsService`**:
   - Throwaway `RunSave.ToJson` / `FromJson` dual-roll Anomaly choice reward preview (with `Save`, `ShareLive`, `OweFight`, screen transitions, and card-pickers sandboxed), non-fight arrival snapshot `UNDO` across Shops/Anomalies/Workshops/Hearths/Shrines, forced event Relic/Card/DeckCard/Gamble rolls, and named run-setting presets.

## 2. Atomic JSON Persistence & Legacy Migration (`StateStore`)
- All CatMenu config state persists via atomic `mkstemp` + `File.Replace`/`Move` JSON files under `BepInEx/config/`:
  - `CatMenu_state.json` (`schema_version: 1`: run timers, Steady Clock levels, overhaul tiers `> 1`, map node condition assignments).
  - `CatMenu_presets.json` (`schema_version: 1`: named run setting presets).
  - `CatMenu_trials.json` (`schema_version: 1`: per-race & `coop` highest beaten modded trial, last picked trial, tagged modded `runId -> level`).
- On startup, `StateStore.MigrateLegacyFiles()` renames any `ProcessionDevMenu_*` files to `CatMenu_*` and imports existing `CatMenu_{presets,trials,timer,lattice,overhauls,conditions}.txt` TSV data losslessly into the versioned JSON stores once.
