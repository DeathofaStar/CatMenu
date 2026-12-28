# New Chat Handoff Guide & Master Starter Prompt (`docs/NEW-CHAT-HANDOFF.md`)

## 1. Pre-Handoff Checklist
Before ending an engineering session or opening a fresh agent conversation:
1. Run `cm-verify` (or `python3 tools/audit_safeguards.py`) and confirm `FAIL=0` across all 12 read-only safeguard gates.
2. Confirm `git status --porcelain` is clean (`SPEC.md`, `*.onnx`, dumps, `.venv/`, `.qmd/`, and `CatMenu_AI_Vault/` remain untracked via `.gitignore`).
3. Update `docs/OPEN-ITEMS.md` and `docs/learned/gotchas.md` (`< 200` lines) if any new engine signatures or lessons were discovered, then run `qmd update`.
4. Commit atomically via colocated `jj` / `git` on `feat/antigravity-init` and push **only** `git push -u origin feat/antigravity-init`.

---

## 2. Copy-Pasteable CatMenu Master Handoff Starter Prompt v2

```markdown
You are working in the strictly PRIVATE repository `https://github.com/DeathofaStar/CatMenu.git` (branch `feat/antigravity-init`).

Boot Sequence (Token-Efficient, Anti-Test-Churn):
1. Read ONLY `AGENTS.md`, `docs/state/README.md`, `docs/OPEN-ITEMS.md`, and `docs/learned/gotchas.md` first (<1,500-token boot index), plus untracked `SPEC.md` if present.
2. Use `qmd search "<topic>" -c catmenu-docs` (stateless CLI only — NEVER start a `qmd` MCP daemon), `tools/sym <Symbol>`, `ast-grep` (NEVER `sg`), and bounded `view_file` (`StartLine`/`EndLine`) rather than full-file reads.
3. Verify environment hooks & tools once if needed via `bash tools/ensure_vm_tools.sh && python3 tools/install_hooks.py` (never run builds/tests after individual file edits; batch all edits per subsystem and run one consolidated verification pass at the end).

Non-Negotiable Invariants:
- Zero GitHub Actions (`.github/workflows` is banned), zero public release download URLs, and zero writes outside `DeathofaStar/CatMenu` (`origin`, branch `feat/antigravity-init`).
- Arch Linux (`kuro@NilkimasRaven-Arch`, `fish 4.9+`): 100% pure `fish` syntax in `.fish` scripts & Arch commands; prepend `~/Projects/Toolbox/bin` to `PATH` without altering `$HOME` (never evaluate `Toolbox`'s `env.sh` wrapper; never emit system package-manager install commands); allocate temp paths strictly via `mktemp`, verify `test ! -L "$p"`, and delete only that exact self-created path.
- Procession Engine IL2CPP & Save-Realm Firewall:
  1. Modded Trials 11–13 report Trial 10 to vanilla structures; `Steady Clock` reports level > 0 only while `LatticeScreen` is open; human modded runs log to `CatMenu_modded_chronicle.jsonl` and drop from vanilla local/cloud logs.
  2. ALL AI runs (`AI Pilot` executing >= 1 action, `QA Harness`, `Time-Machine` forks, `CATMENU_AI_WORKER=1` workers) run strictly in `SaveRealm.AiIsolated` (`CatMenu_AI_Vault/`), never touching human `RunSave`, `CatMenu_modded_chronicle.jsonl`, `MetaProgress`, `UnlockTable`, `AchievementHub`, `SteamUserStats`, `RunTelemetry`, `ChronicleCloud`, or vanilla Chronicle/Continue UI. Switching from read-only Coach to active AI mid-run invokes `SaveRealmManager.ForkHumanRunToAiVault()`.
  3. NEVER patch `PlaceWall` or `IsLockedNow`; index IL2CPP collections strictly via `Count`/`Length` + `get_Item(i)`; warm `BattlefieldConditions` descriptions only on the campaign map; cap `MaxConditions = 6`; keep the `99,999` shadow-gold purse in Bazaar.
- Basalt & OpenCode Live Copilot:
  - Discover models dynamically via `GET $CATMENU_BASALT_URL/models` + read-only `basalt-start` fish function parser; enforce `n = 1`, snake_case `reasoning_effort`, `<think>` stripping, and `validate_basalt_json_schema` regex compliance; keep `"encoding": "none"` and `catmenu-live` MCP in `opencode.jsonc`.

Current Task:
<DESCRIBE NEXT TASK OR TARGET SUBSYSTEM HERE>
```
