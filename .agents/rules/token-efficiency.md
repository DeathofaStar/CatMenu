---
description: Token-efficient search, bounded file reads, CLI tool discipline, and strict anti-test-churn batching.
---
# Token Efficiency & Anti-Test-Churn Discipline

## 1. Search & Navigation First (`qmd`, `sym`, `ast-grep`, `rg`, `fd`)
- **Living Docs (`qmd` CLI-only)**: Query `qmd search <query> -c catmenu-docs` or `qmd query <query> -c catmenu-docs`. **NEVER** register or start a `qmd` MCP daemon.
- **Symbol Definitions (`sym`)**: Jump directly to C# or Python class/method line numbers with `tools/sym <pattern>` (`sym <pattern>`).
- **Structural AST Search (`ast-grep`)**: Always invoke the explicit `ast-grep` binary (`ast-grep run -p '...' -l cs src/`). **NEVER** run `sg`, which is Linux `setgroups`/`newgrp`.
- **Call-Graph Exploration (`codegraph`)**: Use lazy `codegraph explore` on specific files/symbols only. **NEVER** run bulk project-wide `codegraph` indexing.
- **Telemetry & Diffs**: Inspect episodes/chronicles via `duckdb` + `jq`, file trees via `fd`, and structural AST diffs via `difft`.

## 2. Bounded File Reads
- Never perform unbounded `view_file` reads on files `> 600` lines, `*_dump/**`, `key_classes*.txt`, `*.jsonl`, or binary artifacts (`*.onnx`, `*.pt`, `*.safetensors`, `*.duckdb`).
- Locate exact line spans with `sym`, `rg -n`, or `ast-grep`, then pass explicit `StartLine` and `EndLine` bounds.

## 3. Strict Anti-Test-Churn Batching
- **NEVER** run `dotnet build`, full `pytest`, `qmd update`, or `tools/audit_safeguards.py` after individual file edits.
- Batch all file creations and edits cleanly per milestone subsystem.
- Run at most ONE fast compile/smoke check at major language boundaries (`M2`/`M3` C# build check, `M5` Python check) or targeted `pytest path/to/test.py -k <single_test>` only when diagnosing a specific failure, followed by ONE consolidated end-of-run verification pass across all gates.
- Always pass compact output flags (`dotnet build -c Release -v minimal --nologo`, `pytest -q --tb=short`, or `rtk`) to prevent noisy log bloat.
