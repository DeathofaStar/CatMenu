# CatMenu Engineering Boot Index (`AGENTS.md`)

**CatMenu v1.0** (`https://github.com/DeathofaStar/CatMenu.git` · **100% Private Forever · Zero GitHub Actions**) is a BepInEx 6 Unity IL2CPP developer suite, "Pastel Noir" native uGUI + TextMeshPro mod, modded Trials 11–13 & Co-op extension, and self-learning Gumbel Stochastic MuZero + `basalt-start` + `opencode` live cognitive copilot for **Procession Engine**.

## 1. Non-Negotiable Architecture & Save/UI Isolation Invariants
1. **Human Modded Vanilla Save Safety**: Modded Trials `11..13` always hand `Trial 10` to vanilla structures; `Steady Clock` (`catmenu_steady_clock`) reports level `> 0` only while `LatticeScreen` is open; human modded runs move to `BepInEx/config/CatMenu_modded_chronicle.jsonl` and drop from vanilla via `RunTelemetry.DropRunRow` + `ChronicleCloud.DropRun`.
2. **Total AI-vs-Human Save & UI Realm Isolation (`SaveRealm.Human` vs `SaveRealm.AiIsolated`)**:
   - Every AI run (`AI Pilot` with `>= 1` AI action, `QA Harness`, `RunSave` Time-Machine forks, or `CATMENU_AI_WORKER=1` workers) runs inside `SaveRealm.AiIsolated` backed exclusively by `BepInEx/config/CatMenu_AI_Vault/` (or `$CATMENU_AI_VAULT_DIR`).
   - AI runs NEVER read-modify-write human `RunSave`, NEVER touch `CatMenu_modded_chronicle.jsonl`, and NEVER mutate `MetaProgress`, `UnlockTable`, Lattice currency, win streaks, `AchievementHub`, `SteamUserStats`, `RunTelemetry`, `ChronicleCloud`, or vanilla Gauntlet Ghosts.
   - Switching mid-Human-run from read-only `CoachOnly` (`0` AI actions -> `SaveRealm.Human`) into active AI execution calls `SaveRealmManager.ForkHumanRunToAiVault()`, freezing the human save untouched.
   - Vanilla Main Menu Continue and `ChronicleScreen` display 0 AI runs. AI runs use `=^･^= AI SANDBOX VAULT · HUMAN SAVES UNTOUCHED` and the isolated `AI Vault Chronicle`.
3. **IL2CPP Crash Bans**:
   - NEVER patch `PlaceWall` (use `WallButtonUI.{CheapestWallPrice,CheapestWallCost}` + `FightActions.Sink`).
   - NEVER patch `IsLockedNow` (`by-ref` crash).
   - NEVER walk generic `IEnumerator` on arbitrary IL2CPP collections (use `Count`/`Length` + `get_Item(i)`).
   - NEVER call `BattlefieldConditions.DisplayName` or `Description` during fight startup (warm on campaign map).
   - Cap stacked conditions at `MaxConditions = 6`; never fake Bazaar prices to `0` (use `99,999` shadow-gold purse).

## 2. Host, Tooling & Anti-Test-Churn Rules
- **Arch Host (`kuro@NilkimasRaven-Arch`)**: Pure `fish` only in `tools/fish/*.fish` and Arch command snippets. Prepend `~/Projects/Toolbox/bin` to `PATH` when present without modifying `$HOME` (never evaluate `Toolbox`'s `env.sh` wrapper; never emit system package-manager install commands).
- **Temp Files**: Allocate exclusively via `mktemp` / `tempfile.mkstemp` / `tempfile.mkdtemp`, verify non-symlink, and delete only that exact self-created path.
- **CLI Navigation**: Query docs with `qmd search <q> -c catmenu-docs` (CLI-only, zero MCP daemon), jump to symbols with `tools/sym <pat>`, run structural search with `ast-grep` (never `sg`), use lazy `codegraph explore`, and batch edits per subsystem under strict **Anti-Test-Churn** discipline.
- **Branch Policy**: Develop on `feat/antigravity-init` (colocated `jj` + `git`), keep `SPEC.md` untracked, and push ONLY `origin feat/antigravity-init`.

## 3. Living State Documentation Map (`docs/state/README.md`)
Read [`docs/state/README.md`](file:///home/antigravity/DeathofaStar/CatMenu/docs/state/README.md) for the subsystem map covering `src/*`, `trainer/*`, `tools/*`, open items, pure-`fish` `cm-*` commands, and handoff workflows.
