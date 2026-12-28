---
description: Run the 100% read-only 12-gate CatMenu safeguard auditor and interpret results.
---
# Read-Only Safeguard Audit Workflow

1. Execute the read-only 12-gate auditor from the repository root:
   ```fish
   python3 tools/audit_safeguards.py
   ```
   *(Or run `cm-audit` after sourcing `tools/fish/cm-helpers.fish`.)*

2. Review the 12 read-only verification gates:
   - **Gate 1**: `~/.gemini/config/hooks.json` & 4 hook executables valid + protojson contract verified.
   - **Gate 2**: All 11 CLI tools on `PATH` + zero `qmd` MCP daemon registrations.
   - **Gate 3**: Flat `.agents/rules/*.md` only (zero subdirectories, each `< 24 KB`).
   - **Gate 4**: `.agents/workflows/audit-safeguards.md` & `tools/audit_safeguards.py` verified 100% read-only.
   - **Gate 5**: All SSOT living docs exist and are strictly `< 350` lines (`docs/learned/gotchas.md` `< 200` lines).
   - **Gate 6**: `qmd` collection `catmenu-docs` registered and queryable via CLI.
   - **Gate 7**: Colocated `.jj/` + `.git/` healthy, `origin` points strictly to `DeathofaStar/CatMenu`, and `.github/workflows` is absent.
   - **Gate 8**: Hardened `.gitignore` covers `bin/`, `obj/`, `SPEC.md`, weights/artifacts, dumps, DuckDB/JSONL, Python caches/venv, `.qmd/`, `.codegraph/`, `.tags`, and `CatMenu_AI_Vault/`.
   - **Gate 9**: `mktemp`-only temporary cleanup & Toolbox `$HOME`-safety static scan across `.fish`, `.sh`, `.py`, and `.md`.
   - **Gate 10**: Pure-`fish` static syntax (`fish -n`) and zero-bashism scan across `tools/fish/*.fish`.
   - **Gate 11**: Save-Realm Isolation (`SaveRealmManager`, `SaveIsolationPatches`, `CatMenu_AI_Vault` vs `CatMenu_modded_chronicle.jsonl`) & Basalt JSON-schema regex compliance.
   - **Gate 12**: Zero-Template-Bleed full-tree scan (`0` occurrences of unrelated project/game identifiers).

3. If any gate reports `[FAIL]`:
   - Do **NOT** add mutating auto-fixes to `tools/audit_safeguards.py`.
   - Fix the underlying rule, doc, script, or source file directly (or run `bash tools/ensure_vm_tools.sh` / `python3 tools/install_hooks.py --test` if VM bootstrap was skipped), then re-run `python3 tools/audit_safeguards.py` once all fixes are batched.
