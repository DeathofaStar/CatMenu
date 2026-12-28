# Developer Workflow & Pure-`fish` Command Suite (`docs/DEV-WORKFLOW-AND-COMMANDS.md`)

All host workflows target **Arch Linux (`fish 4.9+`)** on `kuro@NilkimasRaven-Arch` (and run identically inside Ubuntu 24.04 cloud VMs with `fish >= 3.6`).

## 1. Environment Variables & Toolbox `$HOME` Safety
- `$CATMENU_DIR`: Repository root (default `~/Projects/CatMenu` on Arch; auto-detected from script path).
- `$PROCESSION_GAME_DIR`: Steam game install path (default `/home/kuro/.local/share/Steam/steamapps/common/Procession Engine`).
- `$CATMENU_AI_VAULT_DIR`: Optional override for isolated AI runtime vault (defaults to `$PROCESSION_GAME_DIR/BepInEx/config/CatMenu_AI_Vault` in-game or `$CATMENU_DIR/CatMenu_AI_Vault` in headless CLI runs).
- `$CATMENU_BASALT_URL`: OpenAI-compatible Basalt server root (default `http://127.0.0.1:8080/v1`).
- **Toolbox Safety**: `cm-*` commands prepend `~/Projects/Toolbox/bin` to `PATH` when present while preserving real `$HOME` intact so `~/.config/gh`, `~/.config/opencode`, `~/.config/fish`, and `~/.local/share/Steam` remain accessible. Never evaluate `Toolbox`'s `env.sh` wrapper.

## 2. Installing the Pure-`fish` `cm-*` Suite
```fish
fish tools/fish/install_arch_tools.fish
source ~/.config/fish/conf.d/catmenu.fish
```

## 3. The 9 `cm-*` Commands (`tools/fish/cm-helpers.fish`)
| Command | Purpose |
|---|---|
| `cm-sync` | Runs `git fetch origin --prune`, prints colocated `jj` / `git` branch status, and updates `qmd` `catmenu-docs`. |
| `cm-build [--deploy]` | Compiles `CatMenu.csproj` (`dotnet build -c Release -v minimal --nologo`); `--deploy` copies `CatMenu.dll` (plus `CatMenu_Brain.onnx` & managed ONNX runtime bindings if present) into `$PROCESSION_GAME_DIR/BepInEx/plugins/CatMenu/`. |
| `cm-verify` | Consolidated verification pass: `dotnet build -c Release -v minimal --nologo`, `pytest -q`, `fish -n` syntax checks, and `cm-audit`. |
| `cm-audit` | Runs the 100% read-only 12-gate `python3 tools/audit_safeguards.py` safeguard auditor. |
| `cm-crash` | Prints targeted tail diagnostics from `$PROCESSION_GAME_DIR/BepInEx/LogOutput.log`, Unity `Player.log`, and `CatMenu_AI_Vault/logs/` without broad home-directory globs. |
| `cm-basalt [status\|models\|start\|probe]` | Inspects your `basalt-start` fish function read-only to list all configured `.basalt` models, probes `GET $CATMENU_BASALT_URL/models`, reports active Blackwell model readiness, or delegates `cm-basalt start <args>` to `basalt-start`. |
| `cm-opencode [sync\|chat\|serve]` | Syncs active `/v1/models` + `basalt-start` models into project-local `opencode.jsonc` (`encoding: "none"` + `catmenu-live` MCP server) and launches `opencode` wired live to CatMenu's Cognitive Telemetry stream. |
| `cm-train [--mode co-resident\|time-sliced] [--workers N]` | Launches the Gumbel Stochastic MuZero + Proton worker fleet + Basalt Meta-RL trainer scoped strictly inside `CatMenu_AI_Vault/workers/`. |
| `cm-bench [--runs N] [--trials 0..13] [--out report.md]` | Executes headless batch balance/regression playtests in `SaveRealm.AiIsolated` and writes Markdown + DuckDB telemetry summaries. |

## 4. Fast Token-Efficient Code & Doc Navigation
```fish
# Search living architecture & invariant docs (stateless CLI only; never start a qmd MCP daemon)
qmd search "SaveRealm" -c catmenu-docs

# Jump directly to C# or Python symbol definitions via Universal Ctags
tools/sym SaveRealmManager
tools/sym GumbelMctsPlanner

# Structural AST queries (always invoke explicit ast-grep, NEVER sg)
ast-grep run -p 'class $NAME : MaskableGraphic' -l cs src/UI/

# Lazy call-graph exploration on a targeted file (never bulk-index the repo)
codegraph explore src/Core/SaveRealmManager.cs
```

## 5. Strict Anti-Test-Churn & Temporary Path Discipline
- Batch all subsystem edits per milestone before running `cm-verify`. When diagnosing a single Python failure, run targeted `pytest tests/test_muzero.py -k test_gumbel_halving -q`.
- Allocate temporary paths solely via `mktemp` / `tempfile.mkstemp` / `tempfile.mkdtemp`, guard cleanup with `test ! -L "$tmp_path"` (`not os.path.islink(p)`), and remove only that exact self-created path.
