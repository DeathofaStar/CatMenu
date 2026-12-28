# Self-Learning AI, `/dev/shm` IPC, `basalt-start` Multi-Model & `opencode` Live Copilot

## 1. Full-Game Observation & Factored Legal Action Space (`src/AI/`)
`ObservationExtractor.cs` encodes both live **Combat** and all **14 Campaign Screens** into a mod-invariant multi-modal tensor snapshot:
- **2D Yard Tensor `[W=12, H=6, C_yard=28]`**: Tile occupancy, catalog SHA-256 hash slot, footprint anchor/extents, active & candidate `AccordBoard` synergy links, Permanent `+15%` Haste column mask, rubble mask & normalized clear cost, Stronghold turret splash arcs by Act (`1..3`), Bloom/Grave/Module dock masks, etch modifiers, and HP/shield/cooldown ratios.
- **1D Multi-Bin Lane Profiles `[L=4, B=16, C_lane=24]`**: Spatial bins from Keep (`b=0`) to Enemy Portal (`b=15`) aggregating friendly/enemy HP, max HP, DPS, armor, bleed, plague, stun/slow, elite count, boss presence, and building-hunter priority threats (Carrion Walkers).
- **Entity Token Table `[N_max=96, C_ent=40]` + Sparse Relational Edges `[E_max=256, 3]`**: Unified tokens for Belt cards (`x` coordinate & `time_to_expiry`), Yard buildings, unlocked Codex buildables, Wall buttons, active Relics, active Battlefield Conditions, and Major Lane Threat Clusters. Every token pairs a deterministic 64-dim SHA-256 Mechanics IR vector with runtime scalars (zero fixed entity-ID ceiling). Edge types: `0=AccordPartner`, `1=PermanentColumn`, `2=ModuleDock`, `3=AuraReach`, `4=TurretArc`.
- **Exact Card-Counting Pile Multisets**: Remaining card counts and draw probabilities across `DrawPile`, `DiscardPile`, and `ExhaustPile`.
- **Global Context `[C_glob=48]`**: Screen/phase one-hot (`Combat` + 14 Campaign screens), Keep HP/Max, `RealGold`, Supply & Supply/sec velocity, Escalation timer/stacks, Act/Floor/Node, Trial `0..13` flags, Trial 12 cost multiplier & plays remaining, Co-op partner state, `SaveRealm` assert flag, and active OpenCode human-steering vector.

`LegalActionMasker.cs` & `ActionExecutor.cs` factorize every legal move into:
1. **Verb Head (`16` verbs)**: `0=Wait`, `1=PlayCard`, `2=PlaceBuilding`, `3=PlaceWall`, `4=ClearRubble`, `5=CampaignSelectOption`, `6=MapChooseNode`, `7=BazaarBuy`, `8=BazaarRemoveCard`, `9=BazaarRerollOrLeave`, `10=WorkshopEtch`, `11=WorkshopAction`, `12=HearthOrShrineChoice`, `13=AnomalyOrSubPickerChoice`, `14=LatticeInvest`, `15=RunLifecycle`.
2. **Source Pointer (`0..95`)**: Indexes into the Entity Token Table (Belt slot, Codex building, Wall type, Shop/Screen option, or Map node).
3. **Target Pointer (`0..87`)**: Covers flattened `12x6` Yard footprints (`0..71`), `4` Lanes (`72..75`), unit/building focus slots (`76..86`), and `Untargeted` (`87`) across all `TargetingMode` variants (`Untargeted`, `Lane`, `GroundTile`, `FriendlyUnit`, `EnemyUnit`, `FriendlyBuilding`, `EnemyBuilding`, `YardFootprint`). Wall actions dispatch exclusively via `FightActions.Sink` / UI controller without patching `PlaceWall`.

## 2. Lock-Free `/dev/shm` Ring Buffer & Live `CognitiveTelemetryHub`
- **Binary RL IPC (`src/AI/ShmRingBuffer.cs` <-> `trainer/env/shm_bridge.py`)**:
  - Memory-mapped over `/dev/shm/catmenu_rl_<worker>` (`Z:\dev\shm\catmenu_rl_<worker>` under Proton, with automatic `127.0.0.1` TCP fallback).
  - Cache-line-aligned 64-byte header: `magic = 0x434D524C` (`"CMRL"`), `version = 1`, `obs_seq`, `act_seq`, `worker_flags`, `save_realm_assert == 1` (hard refuses step if `SaveRealm != AiIsolated`), and `cmd_opcode` (`STEP`, `RESET`, `SAVE_FORK`, `LOAD_FORK`, `CLOSE`).
  - Response slab returns chosen `(verb, src, target)`, MCTS root `P(Win Fight)`, `P(Win Run)`, CVaR `KeepHP`, top-5 candidate Q-values, and causal rationale tags directly into the in-game Coach HUD.
- **Cognitive Telemetry & Control (`src/AI/CognitiveTelemetryHub.cs`)**:
  - Publishes atomic temp-write-rename JSON frames to `/dev/shm/catmenu_cognitive_<instance>.json` (32-tick history ring, `< 0.05 ms` overhead) and polls `/dev/shm/catmenu_ctrl_<instance>.json` for live OpenCode / in-game chat steering directives and conditional breakpoints.

## 3. Recurrent Relational Backbone + Gumbel Stochastic MuZero (`trainer/`)
- **Backbone (`trainer/models/backbone.py`)**:
  - `MechanicsEmbedder` (64-dim Mechanics IR + runtime stats -> `d_model`) -> `RelationalEntityEncoder` (5-relation edge-bias self-attention) + `YardAxialEncoder` (`12x6` row/col axial attention + depthwise residual) + `LaneMultiScaleConvNeXt` (dilated kernels `3, 5`) + `PileMultisetEncoder` -> cross-attended latent state $s_t$.
  - `Mamba2RecurrentBlock`: Selective State-Space recurrent memory $h_t$ ($O(1)$ per tick; native `mamba_ssm` CUDA kernel when available on RTX 5090 `sm_120`, with pure-PyTorch selective scan fallback for CPU VMs and opset-17 ONNX export).
  - `PointerActionHead`: Autoregressive $\log\pi(\text{verb}|s_t) + \log\pi(\text{src}|s_t,\text{verb}) + \log\pi(\text{target}|s_t,\text{verb},\text{src})$ with strict `-inf` (`-1e9` in `bf16`) legal masking at each factor.
  - `CriticAndAuxHeads`: 51-bin **HL-Gauss** distributional critics for `V_fight`, `V_run`, `KeepHP_final` (with CVaR $\alpha$ risk-averse evaluation), `ClearTime_sec`, and `Gold_delta`, plus `+3s` and `+10s` lane-front, Keep-damage, and supply-velocity grounding heads.
- **Gumbel Stochastic MuZero (`trainer/muzero/`)**:
  - Separates deterministic player afterstate $\psi(s_t, a_t) \to u_t$ from stochastic environment outcomes via a **VQ-VAE Chance Codebook** ($K = 32/64$, EMA + commitment loss) and transition $g(u_t, c_t) \to (s_{t+1}, \hat r_t)$, stabilized by EfficientZero-V2 SimSiam temporal consistency $L_{\text{SSL}}$.
  - `gumbel_mcts.py`: **Gumbel-Top-$k$ Sequential Halving** ($16\text{–}32$ combat sims, $128\text{–}512$ campaign sims), OpenCode steering prior bias $\tilde\ell(a) = \ell(a) + \beta_{\text{steer}} b_{\text{opencode}}(a)$, counterfactual `explain_action_delta`, and Hybrid Exact Fork rollouts (`SAVE_FORK`/`LOAD_FORK`).
  - `learner.py`: Prioritized trajectory replay, MuZero Reanalyse, Retrace($\lambda$), AlphaStar UPGO, and BC/DAgger warm-start from `HeuristicPilot` / `DemoRecorder`.

## 4. `basalt-start` Multi-Model Engine, `opencode` MCP Copilot & PFSP League
- **Dynamic Multi-Model Client (`trainer/basalt/`)**:
  - Discovers active models via `GET $CATMENU_BASALT_URL/models` (`http://127.0.0.1:8080/v1/models`) AND read-only parsing of the user's `basalt-start` fish shortcut (`fish_discovery.py`), transparently surviving mid-run model hot-swaps.
  - Enforces **`n = 1`** strictly (fanning out parallel candidates via `asyncio.Semaphore` + distinct `seed`), passes snake_case `"reasoning_effort"` (`"none"|"low"|"high"|"xhigh"`), strips `<think>...</think>`, and validates all Pydantic schemas via `validate_basalt_json_schema` (banning `\b`, `(?...)`, and `[\D\W\S]`).
  - Runs 4 Meta-RL loops: `mechanics_compiler.py` (SHA-256 cached 64-dim IR), `eureka_scientist.py` (AST-whitelisted bounded potential shaping $r'_t = r_t + \gamma\Phi(s_{t+1}) - \Phi(s_t)$), `macro_planner.py` (System-2 run theses), and `postmortem.py` (`\Delta P(\text{Win}) \le -0.10` blunder analyzer).
- **Live `opencode` MCP Server (`trainer/opencode/catmenu_mcp_server.py`)**:
  - Supports both `stdio` and Streamable HTTP (`127.0.0.1:8766/mcp`) with 8 tools: `catmenu_get_live_thoughts`, `catmenu_explain_decision`, `catmenu_what_if`, `catmenu_get_macro_plan`, `catmenu_steer_ai`, `catmenu_control_pilot`, `catmenu_query_ai_vault`, and `catmenu_basalt_models`.
  - `sync_opencode_config.py` writes `opencode.jsonc` with `"encoding": "none"`, explicit `262144` / discovered context windows, `catmenu-live` MCP, and the `catmenu-copilot` persona; `chat_bridge.py` shares the exact 8 tools with the in-game Coach Chat Drawer.
- **League & `< 2 ms` ONNX (`trainer/league/`, `trainer/export/`)**:
  - AlphaStar PFSP (`50%` self-play, `35%` PFSP historical, `15%` exploiters in `CatMenu_AI_Vault/ai_ghosts/`), ACCEL regret curriculum, `RunSave` Counterfactual Time-Machine (`CatMenu_AI_Vault/ai_forks/`), and opset-17 `CatMenu_Brain.onnx` inference via `OnnxPolicyRunner.cs` (`< 2.0 ms`, auto-fallback to `HeuristicPilot`).
