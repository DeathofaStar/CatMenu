---
description: Read-only 12-gate safeguard auditing policy and gotcha-to-gate escalation loop.
---
# Safeguard Audit & Continuous Hardening Policy

## 1. 100% Read-Only Auditor Mandate
- `tools/audit_safeguards.py` and `.agents/workflows/audit-safeguards.md` MUST remain **100% read-only**.
- The auditor inspects files, permissions, AST/regex patterns, line counts, git/jj metadata, and CLI read-only status checks, exiting `0` iff `FAIL == 0`.
- It **NEVER** writes, creates, deletes, formats, or installs any file, directory, hook, or configuration setting. Any remediation belongs in explicit bootstrap scripts (`tools/ensure_vm_tools.sh`, `tools/install_hooks.py`) or tracked source edits.

## 2. Structural Rules Layout & Living Docs Bounds
- `.agents/rules/` must remain strictly **flat** (`*.md` files directly inside `.agents/rules/`, zero nested subdirectories, each `< 24 KB`).
- Every SSOT living state document (`AGENTS.md`, `docs/state/*.md`, `docs/OPEN-ITEMS.md`, `docs/DEV-WORKFLOW-AND-COMMANDS.md`, `docs/NEW-CHAT-HANDOFF.md`) must stay strictly `< 350` lines.
- `docs/learned/gotchas.md` must stay strictly `< 200` lines (curated LRU of high-signal engineering lessons).

## 3. Escalating Gotchas into Automated Gates
- Whenever a non-obvious failure mode is discovered (IL2CPP crash signature, Basalt grammar edge case, Proton `/dev/shm` quirk, Save-Realm leak vector, or shell portability hazard):
  1. Record a concise root-cause entry in `docs/learned/gotchas.md`.
  2. Escalate enforceable invariants into `tools/hooks/guard_*.py` (preventive runtime block) and `tools/audit_safeguards.py` (static regression gate).
