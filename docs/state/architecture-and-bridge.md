# Architecture, Dual-Target Build, Save Realms & GameBridge

## 1. Dual-Compile Build Topology (`CatMenu.csproj` + `CatMenu.ReferenceStubs`)
`CatMenu.csproj` (`net6.0`, `AllowUnsafeBlocks=true`) compiles identically against either:
1. **Local Arch Linux Proton Install**: When `$(GameDir)/BepInEx/interop/TugOfWar.Runtime.dll` exists (`$PROCESSION_GAME_DIR`, defaulting to `/home/kuro/.local/share/Steam/steamapps/common/Procession Engine`), `CatMenu.csproj` binds directly to `$(GameDir)/BepInEx/core/*.dll` and `$(GameDir)/BepInEx/interop/*.dll` with `<Private>false</Private>`.
2. **Headless VM / Reference Build**: When game DLLs are absent, `CatMenu.csproj` automatically falls back to `<ProjectReference Include="tools/ReferenceStubs/CatMenu.ReferenceStubs.csproj" PrivateAssets="all" />` (`<Private>false</Private>`).

`CatMenu.ReferenceStubs` mirrors every required `TugOfWar.*`, `BepInEx.*`, `HarmonyLib`, `Il2CppInterop.*`, `Il2CppSystem.*`, `UnityEngine.*`, `UnityEngine.UI.*` (`Canvas`, `CanvasScaler`, `GraphicRaycaster`, `RectTransform`, `Image`, `RawImage`, `MaskableGraphic`, `VertexHelper`, `UIVertex`, `ScrollRect`, layout groups, `Button`, `Toggle`, `Slider`, `InputField`), `TMPro.*` (`TMP_Text`, `TextMeshProUGUI`, `TMP_InputField`, `TMP_FontAsset`, `VertexGradient`, `TextAlignmentOptions`), and `Steamworks.*` signature. Managed `Microsoft.ML.OnnxRuntime` is referenced with graceful runtime fallback if native `libonnxruntime` / `onnxruntime.dll` is unavailable.

## 2. Modular C# Directory & Namespace Map
- `CatMenu.Core` (`src/Core/`):
  - `Plugin.cs`: BepInEx IL2CPP entry point (`Guid = "CatMenu"`, `Version = "1.0.0"`), one-time legacy file rename, `StateStore` JSON migration, service wiring, `ClassInjector.RegisterTypeInIl2Cpp<CatMenuController>()`, Harmony `PatchRegistry.ApplyAll()`.
  - `CatMenuConfig.cs`: Typed BepInEx `ConfigEntry<T>` bindings for window geometry, UI scale, dump flags, AI Vault path, Basalt URL, and worker flags.
  - `StateStore.cs`: Atomic write-temp-rename schema-versioned JSON persistence (`CatMenu_state.json`, `CatMenu_presets.json`, `CatMenu_trials.json`) with automatic one-time import from legacy `ProcessionDevMenu_*` and `CatMenu_{presets,trials,timer,lattice,overhauls,conditions}.txt` TSV files.
  - `SaveRealm.cs`, `SaveRealmManager.cs`, `AiVaultStore.cs`: Enforces `SaveRealm.Human` vs `SaveRealm.AiIsolated`.
  - `InstanceRegistry.cs`: Event/lifecycle-cached references to `GameDirector`, `BattleController`, active campaign screens, and `HandUI`, eliminating hot-loop `FindObjectsOfType` scans.
- `CatMenu.Diagnostics` (`src/Diagnostics/`):
  - `Il2Reflect.cs`: Safe IL2CPP reflection helpers (`Count`/`Length` + `get_Item(i)` enumeration; zero unsafe generic `IEnumerator` walks).
  - `Dumper.cs`: Runtime IL2CPP reflection dumper writing `BepInEx/CatMenu_dump/key_classes{,_2.._6,_7_ai}.txt` and `all_types.txt`.
    - **Dump Set 6 (`key_classes_6.txt`)**: Co-op, lockstep, Steam matchmaking/networking, and RNG/sync methods.
    - **Dump Set 7 (`key_classes_7_ai.txt`)**: `AutoplayPolicy`, `PilotPolicy`, `PeQa`, `PeQaHotkeys`, `YardPlan`, `SimPlace`, `RacePlacement`, `AccordBoard`, `AccordRuntime`, `TugOfWar.Ghosts.*`, `TugOfWar.Battle.Commands.*`, `LocalFightActionSink`, `FightActions`, `BattleController`, `RunSave`, `RunTelemetry`, `ChronicleCloud`, `MetaProgress`, `UnlockTable`, `AchievementHub`, and all 14 campaign screens (`MainMenuScreen`, `RaceSelectScreen`, `CustomRunSetupScreen`, `MapScreen`, `PostFightRewardScreen`, `BazaarScreen`, `WorkshopScreen`, `HearthScreen`, `AnomalyScreen`, `RelicShrineScreen`, `BuildingRewardScreen`, `LatticeScreen`, `RunHistoryScreen`/`ChronicleScreen`, `EndOfRunScreen`, plus modal/card sub-pickers).

## 3. Total Human-vs-AI Save & UI Realm Firewall (`SaveRealmManager` + `SaveIsolationPatches`)
```mermaid
flowchart LR
    H["SaveRealm.Human (Player & Read-Only Coach)"] -->|"Vanilla Trial 1..10"| VS["Vanilla RunSave & Chronicle"]
    H -->|"Modded Trial 11..13"| MC["BepInEx/config/CatMenu_modded_chronicle.jsonl"]
    H -->|"ForkHumanRunToAiVault() on AI Handover"| A["SaveRealm.AiIsolated"]
    A -->|"Active Run"| AR["CatMenu_AI_Vault/ai_active_run.json"]
    A -->|"Finished AI Runs"| AC["CatMenu_AI_Vault/ai_chronicle.jsonl"]
    A -->|"PFSP League & Forks"| AG["CatMenu_AI_Vault/{ai_ghosts,ai_forks,workers}/"]
```
- **Strict File & Engine Separation**:
  - When `SaveRealmManager.Current == SaveRealm.AiIsolated` (always true for `CATMENU_AI_WORKER=1`, `QA Harness`, `Time-Machine` forks, and any `AI Pilot` mode executing `>= 1` AI action):
    1. `RunSave.Save`, `RunSave.Load`, `RunSave.HasActiveRun`, `RunSave.Delete`, and `RunSave.ShareLive` prefixes redirect exclusively to `AiVaultStore.ActiveRunPath` (`CatMenu_AI_Vault/ai_active_run.json`, or `workers/worker_<id>/ai_active_run.json`). The player's vanilla `RunSave` on disk is **never read-modified-written or deleted**.
    2. `RunTelemetry.LogRunEnd` and `ChronicleCloud` writes are intercepted before disk/cloud I/O and appended exclusively to `CatMenu_AI_Vault/ai_chronicle.jsonl` (never `CatMenu_modded_chronicle.jsonl` and never vanilla Chronicle).
    3. All mutating methods on `MetaProgress`, `UnlockTable`, Lattice currency persistence, win streaks, `AchievementHub`, `SteamUserStats`, and vanilla Gauntlet Ghosts (`TugOfWar.Ghosts.*`) are short-circuited (`return false` in Harmony prefix).
  - **Mid-Run Handover (`ForkHumanRunToAiVault`)**: Read-only `CoachOnly` executes `0` AI actions and stays in `SaveRealm.Human`. Switching to `Overdrive`, `StandaloneOnnx`, or `HeuristicPilot` mid-run serializes `RunSave.ToJson(liveRun)` into `CatMenu_AI_Vault/ai_active_run.json`, re-Clone-hydrates `GameDirector.Run` as an isolated instance, and switches the session to `SaveRealm.AiIsolated`.
  - **Zero UI Mixing**: Vanilla Main Menu "Continue" checks only the real Human `RunSave`. Vanilla `RunHistoryScreen` (`ChronicleScreen`) displays only vanilla runs (normal tabs) or human modded runs (`MOD` pill from `CatMenu_modded_chronicle.jsonl`), with `0` AI runs mixed in.

## 4. Typed `CatMenu.GameBridge` Services (`BridgeResult<T>`)
All game queries and mutations flow through five typed domain services returning `BridgeResult<T>` (`Ok`, `Value`, `Message`, `ErrorCode`):
- `RunContext`: Live run snapshot, `SaveRealm`, shadow-gold `99,999` purse vs `RealGold`, seed, race, passive, wall, trial `0..13`, active stacked conditions, escalation, and supply.
- `CatalogIndex`: Race-aware cards, buildings, blueprints, overhauls, relics, walls, anomalies, and campaign-map-warmed condition metadata (respecting Invariants #5 and #6).
- `BattleBridge`: `12x6` Yard occupancy & `AccordBoard` links, Permanent `+15%` Haste columns, rubble clear costs, belt slots (`Seq`, `x`, `time_to_expiry`), Draw/Discard/Exhaust piles, lane unit clusters, and deterministic `FightActions.Sink` execution (cards, buildings, walls, rubble, surrender).
- `CampaignBridge`: Typed inspection & action dispatch across all 14 campaign screens (Map travel, Post-Fight rewards, Bazaar buy/remove/reroll/leave with shadow-gold protection, Workshop etch/blueprint/overhaul/imbue, Hearth, Relic Shrine, Anomaly choices & sub-pickers, Lattice `Steady Clock` & web nodes).
- `NativeAutoPilotBridge`: Safe reflection adapter around built-in `AutoplayPolicy`, `PilotPolicy`, `YardPlan`, `SimPlace`, and `PeQa`.
