# CatMenu Living State Index (`docs/state/README.md`)

Single Source of Truth (SSOT) index for **CatMenu v1.0** (`< 350` lines per doc, `gotchas.md` `< 200` lines, indexed in `qmd` CLI collection `catmenu-docs`).

## 1. Subsystem State Documents
| Document | Scope & Key Modules |
|---|---|
| [`architecture-and-bridge.md`](./architecture-and-bridge.md) | Dual-target `CatMenu.csproj` + `CatMenu.ReferenceStubs`, `src/Core/*` (`SaveRealmManager`, `AiVaultStore`, `StateStore`), `src/GameBridge/*` (`BridgeResult<T>`), `src/Patches/*` (`SaveIsolationPatches`), Dump Sets 1–7. |
| [`features-trials-coop.md`](./features-trials-coop.md) | `src/Features/*` (Cheats, Fight, Modes, Time Rush, Trials 11–13, `Steady Clock`, Events undo/preview/force, Presets, Co-op lobby sync, TSV-to-JSON migration). |
| [`sota-ai-and-basalt.md`](./sota-ai-and-basalt.md) | `src/AI/*` (`/dev/shm` `CMRL` bridge, `CognitiveTelemetryHub`, `ObservationExtractor`, `ActionExecutor`, `OnnxPolicyRunner`) + `trainer/*` (Relational + Mamba-2 + Pointer-Net + HL-Gauss, Gumbel Stochastic MuZero, `basalt-start`, `opencode` 8-tool MCP, PFSP/ACCEL). |
| [`pastel-ugui-and-mod-sdk.md`](./pastel-ugui-and-mod-sdk.md) | `src/UI/*` ("Pastel Noir" uGUI + TextMeshPro, vector cat ears/paws, 15 tabs, Coach HUD, Live Chat Drawer, isolated `AI Vault Chronicle`, `QaHarnessTab`) + `src/ModApi/*` (`ICatMenuTestApi`). |

## 2. Operations, Backlog & Handoff
- [`../DEV-WORKFLOW-AND-COMMANDS.md`](../DEV-WORKFLOW-AND-COMMANDS.md): Pure-`fish` `cm-*` commands (`cm-sync`, `cm-build`, `cm-verify`, `cm-audit`, `cm-crash`, `cm-basalt`, `cm-opencode`, `cm-train`, `cm-bench`) and CLI navigation.
- [`../OPEN-ITEMS.md`](../OPEN-ITEMS.md): Milestone ledger (`M1`–`M6`) and `kuro@NilkimasRaven-Arch` RTX 5090 / 9950X3D scale-out targets.
- [`../NEW-CHAT-HANDOFF.md`](../NEW-CHAT-HANDOFF.md): Handoff checklist + **CatMenu Master Handoff Starter Prompt v2**.
- [`../learned/gotchas.md`](../learned/gotchas.md): Curated LRU (`< 200` lines) of IL2CPP, Save-Realm, Basalt, OpenCode, and Proton `/dev/shm` gotchas.
