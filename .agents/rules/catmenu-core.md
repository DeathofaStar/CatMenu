---
description: Core Procession Engine IL2CPP invariants, Total AI-vs-Human Save & UI Realm Isolation, private-repo zero-GH-Actions policy, Basalt/OpenCode contracts, and Arch Linux host safety.
---
# CatMenu Core Architecture & Invariants

## 1. Repository Privacy & Branch Firewall
- `https://github.com/DeathofaStar/CatMenu.git` is **100% PRIVATE FOREVER**.
- **Zero GitHub Actions**: Never create `.github/workflows/*` or reference public release download URLs.
- Never write or push to any repository other than `DeathofaStar/CatMenu` (`origin`).
- Active branch: `feat/antigravity-init` (leave `main` untouched; never force-push shared branches).

## 2. Eight Non-Negotiable Procession Engine IL2CPP & Save/UI Isolation Invariants
1. **100% Vanilla Save & Steam Cloud Safety for Human Modded Runs**:
   - Modded Trials `11..13` always hand `Trial 10` to vanilla engine structures (`StartNewRun` / `FillRunState`).
   - `Steady Clock` (`catmenu_steady_clock`) reports level `> 0` only while `LatticeScreen` is open.
   - Human-played modded runs record to `BepInEx/config/CatMenu_modded_chronicle.jsonl` and drop from vanilla local & Steam Cloud logs via `RunTelemetry.DropRunRow` + `ChronicleCloud.DropRun`.
2. **Total AI-vs-Human Save & UI Realm Isolation (`SaveRealm.Human` vs `SaveRealm.AiIsolated`)**:
   - Every AI run (`AI Pilot` with `>= 1` AI action, `QA Harness`, `RunSave` Time-Machine forks, or `CATMENU_AI_WORKER=1` workers) runs inside `SaveRealm.AiIsolated` backed by `BepInEx/config/CatMenu_AI_Vault/` (or `$CATMENU_AI_VAULT_DIR`, with `workers/worker_<id>/` per fleet worker).
   - AI runs NEVER read-modify-write the player's vanilla `RunSave`, NEVER append to `CatMenu_modded_chronicle.jsonl`, and NEVER mutate `MetaProgress`, `UnlockTable`, Lattice currency, win streaks, `AchievementHub`, `SteamUserStats`, `RunTelemetry`, `ChronicleCloud`, or vanilla Gauntlet Ghosts (`TugOfWar.Ghosts.*`).
   - Switching mid-Human-run from read-only `Coach Overlay` (`0` AI actions -> `SaveRealm.Human`) into active AI execution calls `SaveRealmManager.ForkHumanRunToAiVault()`, cloning `RunSave.ToJson()` into `CatMenu_AI_Vault/ai_active_run.json` while leaving the human save frozen on disk.
   - Vanilla Main Menu "Continue" and `ChronicleScreen` only display Human runs. AI runs use dedicated AI Vault controls, the `=^･^= AI SANDBOX VAULT · HUMAN SAVES UNTOUCHED` header pill, and the isolated `AI Vault Chronicle`.
3. **NEVER patch `PlaceWall`**: Crashes IL2CPP. Hook `TugOfWar.UI.WallButtonUI.{CheapestWallPrice,CheapestWallCost}` for pricing and route wall placement through `FightActions.Sink` / UI controller.
4. **NEVER patch `IsLockedNow`**: Its `by-ref` `entry` parameter crashes the Codex screen.
5. **NEVER walk generic `IEnumerator` on arbitrary IL2CPP collections**: Index strictly via `Count`/`Length` + `get_Item(i)`.
6. **NEVER call `BattlefieldConditions.DisplayName` or `Description` during fight startup**: Warm and cache condition metadata safely while on the campaign map screen.
7. **Cap stacked Battlefield Conditions at `MaxConditions = 6`**: Override permitted only inside an isolated `SaveRealm.AiIsolated` QA stress harness.
8. **Never fake Bazaar gold prices to `0`**: Preserve the `99,999` display wallet + shadow real-gold purse pattern and restore exact real gold when toggled off or leaving the shop.

## 3. Basalt Multi-Model & OpenCode Live Copilot Rules
- Discover active Blackwell models dynamically from `GET $CATMENU_BASALT_URL/models` (`http://127.0.0.1:8080/v1/models`) and read-only inspection of the user's `basalt-start` fish function.
- Enforce `n = 1` on every `/v1/chat/completions` call; fan out parallel candidates via `asyncio.Semaphore` + distinct `seed`.
- Use snake_case `"reasoning_effort"` (`"none"|"low"|"high"|"xhigh"`), strip `<think>...</think>`, and validate every JSON-Schema regex (`validate_basalt_json_schema`: ban `\b`, lookarounds `(?...)`, and negated character-class shorthands `[\D\W\S]`).
- OpenCode provider configs (`opencode.jsonc`) MUST set `"encoding": "none"` and wire the `catmenu-live` MCP server.

## 4. Arch Host, Toolbox `$HOME` Safety & `mktemp`-Only Cleanup
- Prepend `~/Projects/Toolbox/bin` to `PATH` when present while preserving real `$HOME`; never evaluate the Toolbox `env.sh` wrapper and never emit system-mutating package-manager commands.
- Every `.fish` script and Arch command snippet must use 100% pure `fish` (`begin; ...; end`, `and`, `or`, `set -lx`, `(cmd)` — zero bashisms or Windows/PowerShell syntax).
- Allocate temporary files/directories exclusively with `mktemp` / `tempfile.mkstemp` / `tempfile.mkdtemp`, verify non-symlink (`test ! -L "$p"` / `not os.path.islink(p)`), and remove only that exact self-created variable path (never pass literal or wildcard `/tmp` paths to `rm`).
