# CatMenu Living State Index (`docs/state/README.md`)

Single Source of Truth (SSOT) index for **CatMenu v1.0**. Every document in this set is capped strictly below `350` lines (`docs/learned/gotchas.md` `< 200` lines) and indexed into the stateless `qmd` CLI collection `catmenu-docs`.

## 1. Subsystem State Documents
| Document | Scope & Key Modules |
|---|---|
| [`architecture-and-bridge.md`](./architecture-and-bridge.md) | Dual-target `CatMenu.csproj` + `CatMenu.ReferenceStubs`, `src/Core/*` (`SaveRealmManager`, `AiVaultStore`, `StateStore`, `InstanceRegistry`), `src/GameBridge/*` (`BridgeResult<T>`), `src/Patches/*` (`SaveIsolationPatches`), Dump Sets 1–7. |
| [`features-trials-coop.md`](./features-trials-coop.md) | `src/Features/*` (Cheats, Fight, Modes, Time Rush, Modded Trials 11–13, `Steady Clock`, Events preview/undo/force, Presets, Co-op Steam lobby sync, legacy TSV-to-JSON atomic migration). |
| [`sota-ai-and-basalt.md`](./sota-ai-and-basalt.md) | `src/AI/*` (`/dev/shm` `CMRL` ring buffer, `CognitiveTelemetryHub`, `ObservationExtractor`, `LegalActionMasker`, `ActionExecutor`, `HeuristicPilot`, `OnnxPolicyRunner`) + `trainer/*` (Relational + Mamba-2 + Pointer-Net + HL-Gauss, Gumbel Stochastic MuZero, `basalt-start` multi-model client, `opencode` 8-tool MCP server, PFSP/ACCEL league). |
| [`pastel-ugui-and-mod-sdk.md`](./pastel-ugui-and-mod-sdk.md) | `src/UI/*` ("Pastel Noir" native Unity uGUI + TextMeshPro, procedural vector cat ears/paws, 15 modular tabs, Stockfish-style Coach HUD, Live Coach Chat Drawer, isolated `AI Vault Chronicle`, `QaHarnessTab`) + `src/ModApi/*` (`ICatMenuTestApi`). |

## 2. Operations, Backlog & Handoff
- [`../DEV-WORKFLOW-AND-COMMANDS.md`](../DEV-WORKFLOW-AND-COMMANDS.md): Pure-`fish` `cm-*` CLI suite (`cm-sync`, `cm-build`, `cm-verify`, `cm-audit`, `cm-crash`, `cm-basalt`, `cm-opencode`, `cm-train`, `cm-bench`), dual-build verification, and `qmd`/`ast-grep`/`sym` recipes.
- [`../OPEN-ITEMS.md`](../OPEN-ITEMS.md): Current milestone ledger (`M1`–`M6`), live hardware tuning targets on `kuro@NilkimasRaven-Arch` (RTX 5090 `sm_120` + Ryzen 9 9950X3D), and future expansion hooks.
- [`../NEW-CHAT-HANDOFF.md`](../NEW-CHAT-HANDOFF.md): Session handoff checklist + copy-pasteable **CatMenu Master Handoff Starter Prompt v2**.
- [`../learned/gotchas.md`](../learned/gotchas.md): Curated LRU (`< 200` lines) of IL2CPP, Save-Realm, Basalt `n=1` / `reasoning_effort` / JSON-Schema regex, OpenCode `encoding: "none"`, and Proton `/dev/shm` gotchas.
