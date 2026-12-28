# CatMenu Milestone Ledger & Open Hardware Tuning Items (`docs/OPEN-ITEMS.md`)

## 1. Milestone Completion Matrix (`M1`–`M6`)
| Milestone | Subsystem Deliverable | Branch Status |
|---|---|---|
| `M1` | Antigravity bootstrap, 11 CLI tools, 4 protojson hooks, flat `.agents/rules/*.md`, 12-gate read-only `audit_safeguards.py`, SSOT docs (`qmd` `catmenu-docs`), pure-`fish` `cm-*` suite | Completed on `feat/antigravity-init` |
| `M2` | Clean merge of `origin/coop`, Dump Set 7 (`key_classes_7_ai.txt`), dual-target `CatMenu.ReferenceStubs`, `SaveRealmManager` + `SaveIsolationPatches`, typed `GameBridge`, `ICatMenuTestApi` | Completed on `feat/antigravity-init` |
| `M3` | Full-game `ObservationExtractor`, 16-verb `LegalActionMasker` & `ActionExecutor`, `HeuristicPilot`, `/dev/shm` `CMRL` binary ring buffer, `CognitiveTelemetryHub`, `SimAccelerator` & `SyntheticProcessionEnv` | Completed on `feat/antigravity-init` |
| `M4` | Mod-invariant Recurrent Relational + Mamba-2 + Pointer-Network + 51-bin HL-Gauss backbone, Gumbel Stochastic MuZero (VQ-Chance + SimSiam $L_{\text{SSL}}$ + Hybrid `RunSave` fork + Reanalyse/Retrace/UPGO) | Completed on `feat/antigravity-init` |
| `M5` | Dynamic `basalt-start` multi-model discovery + Basalt v0.7+ client (`n=1`, `reasoning_effort`, schema regex guard), 4 Meta-RL loops, `opencode` 8-tool live MCP server (`stdio` + HTTP `:8766`), PFSP/ACCEL league | Completed on `feat/antigravity-init` |
| `M6` | "Pastel Noir" native Unity uGUI + TextMeshPro (15 tabs, procedural cat ears/paws, Coach HUD, Live Coach Chat Drawer, isolated `AI Vault Chronicle`, `QaHarnessTab`) + `< 2.0 ms` `CatMenu_Brain.onnx` & `OnnxPolicyRunner` | Completed on `feat/antigravity-init` |

## 2. Live Arch Workstation Validation & Scale-Out Runs (`kuro@NilkimasRaven-Arch`)
Once `feat/antigravity-init` is fetched and deployed on `kuro@NilkimasRaven-Arch` (RTX 5090 32 GB `sm_120`, Ryzen 9 9950X3D 32 threads, 64 GiB DDR5):
1. **Dump Set 7 Live Capture**:
   - Launch Procession Engine once with `cm-build --deploy` (or click **Write `key_classes_7_ai.txt`** in **Hotkeys & Diag**) to inspect any new game-patch fields on `AutoplayPolicy`, `PilotPolicy`, or `TugOfWar.Ghosts.*`.
2. **RTX 5090 Co-Resident vs Time-Sliced League Training (`cm-train`)**:
   - Run `cm-train --mode co-resident --workers 16` alongside `basalt-start` (`--vram-reserve-mib 10240`) to scale the `d_model=256` Gumbel Stochastic MuZero checkpoint across 16 Proton `CATMENU_AI_WORKER=1` workers pinned across CCD0/CCD1 cores, then re-export `CatMenu_Brain.onnx` and deploy with `cm-build --deploy`.
3. **Co-op Live Steam Lobby Verification**:
   - Verify two-seat Steam lobby sync for Trial 12 shared random-cost multiplier (`SharedCost` + `SharedCountsBoth`) across host and guest instances on matching `catmenu_v = 1.0.0`.
4. **Optional Native CUDA `mamba_ssm` Acceleration**:
   - `Mamba2RecurrentBlock` automatically activates `mamba_ssm` fused CUDA scan kernels if installed in the Arch Python venv while keeping identical weights for the pure-tensor opset-17 ONNX export graph.
