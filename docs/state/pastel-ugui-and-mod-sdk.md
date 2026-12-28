# "Pastel Noir" Native uGUI + TextMeshPro Redesign & Modder QA SDK

## 1. Visual Identity & Native uGUI Architecture (`src/UI/`)
Legacy IMGUI (`OnGUI`, `UiKit.cs`, `ClickBlocker`, and monolithic `DevMenu.cs`) is completely retired in favor of a DPI-scaled native **Unity uGUI + TextMeshPro** hierarchy (`Canvas`, `CanvasScaler`, `GraphicRaycaster`, `VerticalLayoutGroup` / `HorizontalLayoutGroup` / `GridLayoutGroup`, virtualized `ScrollRect`, and keyboard-focus-safe `TMP_InputField`).

### Palette (`src/UI/Theme/PastelNoirTheme.cs`)
| Token | Hex (RGBA) | Role |
|---|---|---|
| `SurfacePrimary` | `#101118F2` | Frosted Obsidian-Plum main window backdrop |
| `SurfaceCard` | `#171924FA` | Elevated section cards & modal drawers |
| `SurfaceWell` | `#0B0C12EB` | Inset scroll wells, `12x6` yard matrix & chat log |
| `HairlinePink` / `HairlineIce` | `#FFB3D938` / `#A8D8FF38` | 1 px frosted glass borders |
| `SakuraStart` -> `SakuraEnd` | `#FFB3D9` -> `#FFC8E4` | Signature Sakura Pink `TMP_Text` `VertexGradient` |
| `IceStart` -> `IceEnd` | `#A8D8FF` -> `#B8E2FF` | Celestial Ice Blue `VertexGradient` |
| `MintPurr` | `#B8F2E6` | Positive `ΔWin%` pills & `HUMAN REALM` safe indicator |
| `PeachWarn` / `CoralAlert` | `#FFD6A5` / `#FF9AA2` | Risk warnings, breakpoints & `AI SANDBOX VAULT` isolation badge |
| `CreamText` / `LilacSubtext` | `#F7F4FA` / `#A9A4B8` | Crisp primary copy & muted tactical metadata |

### Procedural Vector `MaskableGraphic` Components (`src/UI/Graphics/`)
- **`CatEarTabGraphic`**: Generates anti-aliased cat-ear active-tab silhouettes directly in `OnPopulateMesh(VertexHelper vh)` with zero external sprite dependencies.
- **`PawMotifGraphic`**: Procedural 4-toe + palm paw micro-badge rendered on header pills, Coach HUD status chips, and `MODDED` tags.
- **`RoundedGlassGraphic`**: Crisp multi-segment rounded-rectangle frosted glass panels with 1 px pastel hairline outlines.

## 2. Complete 15-Tab Suite (`src/UI/Tabs/`)
1. **`CheatsTab`**: God Mode + 5 sub-switches, Everything Free (`99,999` shadow purse), Free Play, Co-Op synergies, Codex viewer, Gold & Starting Supply sliders/inputs/resets.
2. **`FightTab`**: Escalation, Fight Supply, Belt & Draw Speed, Instant Win, Reinforcement/Elite Waves, Lane A/B/Both Nuke, quick card Autoplay.
3. **`ModesTab`**: Stacked Battlefield Conditions (`Off` / `Random` / `Picked`, cap `6`), duplicate stacking, boss toggle, Random Cost Mode + HUD multiplier toggle.
4. **`TimeRushTab`**: Countdown controls, Hardcore mode, composable stacking rule builder, fastest clear records.
5. **`TrialsCoopTab`**: Modded Trials 11–13 progression status, `Steady Clock` Lattice summary, and Co-op Steam lobby sync (`SharedCost` / `SharedCountsBoth` / member version health).
6. **`CardsTab`**: Live deck upgrade/downgrade/remove + searchable race-filtered Card Catalog with virtualized scroll rows.
7. **`RelicsTab`**: Owned relic management + searchable Relic Catalog with optional `OnAcquired` pickup trigger.
8. **`BuildingsTab`**: Owned Codex buildings, overhaul tier `0..99` editor, and blueprint add/upgrade/remove sync.
9. **`EtchesYardTab`**: Interactive `12x6` uGUI yard matrix showing Stronghold, open tiles, Permanent `+15%` Haste columns, Accord links, and click-to-place/remove Etches.
10. **`MapTab`**: Act switcher (including endless acts `> 3`), floor/column node teleporter, and per-tile Battlefield Condition painter.
11. **`EventsTab`**: Live Anomaly dual-roll throwaway reward preview, greyed-choice unblocker, non-fight arrival `UNDO`, forced Relic/Card/DeckCard/Gamble pickers, and searchable all-events encyclopedia.
12. **`PresetsTab`**: Keep-after-run / keep-between-launches switches and named JSON preset save/load/update/delete.
13. **`HotkeysDiagTab`**: Interactive modifier-aware hotkey rebinder, Harmony `PatchRegistry` health table, UI scale controls, and one-click Dump Sets `1..7` triggers.
14. **`AiPilotTab` + `CoachHudOverlay` + `LiveCoachChatDrawer` + `AiVaultChronicleView`**:
    - **Mode Switcher**: *Coach Only (Read-Only · `SaveRealm.Human`)*, *Workstation Overdrive (Gumbel MuZero + `basalt-start`)*, *Standalone `< 2 ms` ONNX*, and *Heuristic Pilot*, plus *Pause / Step / Conditional Breakpoints*.
    - **Isolated AI Run Launcher**: *"Start New Isolated AI Run"*, *"Resume Parked AI Vault Run"*, and *"Fork Current Human Run into AI Vault (Leaves Human Save Untouched)"*.
    - **Stockfish-Style Coach HUD**: Draggable frosted-glass overlay rendering `P(Win Fight)` & `P(Win Run)` bars, cat tactical state (*"Prowling · 94.2% Win"*, *"Purrfect Accord Line +8.4%"*, *"Danger Whiskers · Carrion Walker Lane 2"*), Top-3 moves with `ΔWin%` pills, Yard Accord/Permanent-Column highlights, active `basalt-start` model badge, and active OpenCode steering pill.
    - **Live Coach Chat Drawer**: Bidirectional natural-language Q&A & tactical steering synced with `CognitiveTelemetryHub` and terminal `opencode`.
    - **Isolated `AI Vault Chronicle`**: Reads exclusively from `CatMenu_AI_Vault/ai_chronicle.jsonl` (zero mixing with vanilla `ChronicleScreen` or human `CatMenu_modded_chronicle.jsonl`), featuring worst-blunder `ΔP(Win)` turn jump, one-click *"Re-Solve in AI Vault Time-Machine"*, and safe *"Clear AI Vault"*.
15. **`QaHarnessTab`**: Batch playtest runner (`N` runs, seeds, races, Trials `0..13`, conditions, `ICatMenuTestApi` assertions) executing inside `SaveRealm.AiIsolated` and exporting DuckDB + JSON + Markdown balance reports.

## 3. Third-Party Modder SDK (`src/ModApi/ICatMenuTestApi.cs` & `CatMenuModSdk.cs`)
Other BepInEx mods can resolve `CatMenuModSdk.Api` (`ICatMenuTestApi`) without hard assembly coupling to:
- Register custom cards, buildings, relics, or battlefield conditions along with structured **64-dim Mechanics IR hints** (`RegisterMechanicsHint`) so the AI understands custom mechanics on Frame 1 without retraining.
- Register custom per-tick / end-of-run invariants (`RegisterQaAssertion`).
- Programmatically launch headless or in-game batch regression suites (`RunIsolatedBatchQa`) strictly inside `SaveRealm.AiIsolated` (`CatMenu_AI_Vault/`), receiving win-rate confidence intervals, pick/win-delta tables, and deterministic crash/blunder repro seeds.
