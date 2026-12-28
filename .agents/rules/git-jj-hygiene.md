---
description: Colocated Jujutsu (jj) + Git repository hygiene, branch policy, .gitignore discipline, and cross-project isolation.
---
# Colocated `jj` / `git` Hygiene & Isolation

## 1. Colocated VCS & Branch Policy (`4B`)
- Maintain a healthy colocated `.jj/` + `.git/` workspace (`jj git init --colocate`).
- Work exclusively on `feat/antigravity-init` branched from `main` with `origin/coop` merged cleanly.
- Record atomic milestone commits (`M1` through `M6`) with clear prefixes (e.g., `m1: ...`, `m2: ...`).
- Push **ONLY** `git push -u origin feat/antigravity-init` to `https://github.com/DeathofaStar/CatMenu.git`.
- Leave `main` and `coop` untouched on `origin`, and **NEVER** force-push shared branches.

## 2. Untracked `SPEC.md` & Artifact Ignore Discipline
- Keep `SPEC.md` untracked at the repository root (covered by `.gitignore`) as the active milestone execution blueprint.
- Never commit build outputs (`bin/`, `obj/`), trained weights/exports (`*.onnx`, `*.pt`, `*.safetensors`, `checkpoints/`, `artifacts/`), runtime dumps (`*_dump/`), telemetry (`*.duckdb`, `*.jsonl`), caches (`.venv/`, `.qmd/`, `.codegraph/`, `.tags`), or isolated AI runtime data (`CatMenu_AI_Vault/`).
- Verify `git status --porcelain` is 100% clean before finalizing or pushing.

## 3. 100% Cross-Project Isolation
- `CatMenu` is a standalone **Procession Engine** mod, native uGUI suite, and self-learning AI platform.
- Never introduce identifiers, helper prefixes, domain terms, or paths from any other project or game into code, rules, tests, or documentation.
