#!/usr/bin/env python3
"""Antigravity PreToolUse hook for view_file: blocks unbounded large/dump/binary reads and queues JIT reminders."""

from __future__ import annotations

import json
import os
from pathlib import Path
import sys
import tempfile

BINARY_EXTS = {".onnx", ".pt", ".pth", ".safetensors", ".duckdb"}
STREAM_LOG_EXTS = {".jsonl"}
MAX_UNBOUNDED_LINES = 600

PATCHES_REMINDER = (
    "[CatMenu JIT · IL2CPP & SaveRealm Invariants] "
    "1) Enforce SaveRealm.AiIsolated firewall (CatMenu_AI_Vault only; zero human RunSave/Chronicle/MetaProgress/Steam writes). "
    "2) NEVER patch PlaceWall (use WallButtonUI.{CheapestWallPrice,CheapestWallCost} + FightActions.Sink). "
    "3) NEVER patch IsLockedNow (by-ref crash). "
    "4) Index IL2CPP collections strictly via Count/Length + get_Item(i). "
    "5) NEVER call BattlefieldConditions.DisplayName/Description during fight startup. "
    "6) Cap stacked conditions at MaxConditions=6; keep 99,999 shadow-gold purse in Bazaar."
)

BASALT_REMINDER = (
    "[CatMenu JIT · Basalt v0.7+ & OpenCode Contract] "
    "1) Enforce n=1 on every /v1/chat/completions call; parallelize via asyncio.Semaphore + distinct seed. "
    "2) Pass snake_case 'reasoning_effort' ('none'|'low'|'high'|'xhigh') and strip <think>...</think> blocks. "
    "3) Validate all JSON schemas via validate_basalt_json_schema (ban \\b, (?...), and [\\D\\W\\S]). "
    "4) Discover models dynamically from GET /v1/models + read-only basalt-start fish function."
)


def _queue_jit_notice(payload: dict, key: str, message: str) -> None:
    art_dir = payload.get("artifactDirectoryPath") or ""
    if not art_dir:
        return
    conv_id = payload.get("conversationId") or "default"
    scratch = Path(art_dir) / "scratch"
    state_file = scratch / ".hook_state.json"
    try:
        scratch.mkdir(parents=True, exist_ok=True)
        state: dict = {}
        if state_file.is_file():
            state = json.loads(state_file.read_text(encoding="utf-8"))
        convs = state.setdefault("conversations", {})
        cstate = convs.setdefault(conv_id, {})
        seen = cstate.setdefault("jit_seen", {})
        step_idx = int(payload.get("stepIdx") or 0)
        last_step = seen.get(key, -999)
        if step_idx - last_step >= 12:
            seen[key] = step_idx
            pending = cstate.setdefault("pending_messages", [])
            if message not in pending:
                pending.append(message)
            fd, tmp_path = tempfile.mkstemp(dir=str(scratch), prefix=".hook_state_", suffix=".tmp")
            try:
                with os.fdopen(fd, "w", encoding="utf-8") as fh:
                    json.dump(state, fh)
                if not os.path.islink(tmp_path):
                    os.replace(tmp_path, state_file)
            finally:
                if os.path.exists(tmp_path) and not os.path.islink(tmp_path):
                    os.unlink(tmp_path)
    except Exception:
        pass


def _count_lines_capped(path: Path, cap: int) -> int:
    count = 0
    with path.open("rb") as fh:
        for _ in fh:
            count += 1
            if count > cap:
                return count
    return count


def evaluate(payload: dict) -> dict:
    tool = payload.get("toolCall") or {}
    if tool.get("name") != "view_file":
        return {"decision": "allow"}

    args = tool.get("args") or {}
    raw_path = str(args.get("AbsolutePath") or "")
    if not raw_path:
        return {"decision": "allow"}

    norm = raw_path.replace("\\", "/")
    p = Path(raw_path)
    name_lower = p.name.lower()
    suffix_lower = p.suffix.lower()
    has_bounds = args.get("StartLine") is not None and args.get("EndLine") is not None

    if suffix_lower in BINARY_EXTS:
        return {
            "decision": "deny",
            "reason": (
                f"Blocked view_file on binary artifact '{p.name}'. "
                "Inspect ONNX/PyTorch/DuckDB artifacts via python3 or duckdb CLI queries instead."
            ),
        }

    is_dump = (
        "_dump/" in norm
        or "/catmenu_dump/" in norm.lower()
        or name_lower.startswith("key_classes")
        or name_lower == "all_types.txt"
    )
    if not has_bounds and (is_dump or suffix_lower in STREAM_LOG_EXTS):
        return {
            "decision": "deny",
            "reason": (
                f"Blocked unbounded view_file on '{p.name}'. "
                "Search first with rg/qmd/duckdb or pass explicit StartLine and EndLine bounds."
            ),
        }

    if not has_bounds and p.is_file():
        try:
            lines = _count_lines_capped(p, MAX_UNBOUNDED_LINES)
            if lines > MAX_UNBOUNDED_LINES:
                return {
                    "decision": "deny",
                    "reason": (
                        f"Blocked unbounded view_file on '{p.name}' (>{MAX_UNBOUNDED_LINES} lines). "
                        "Locate targets with sym/ast-grep/rg and specify StartLine and EndLine."
                    ),
                }
        except OSError:
            pass

    if "/src/Patches/" in norm or name_lower.endswith("patches.cs"):
        _queue_jit_notice(payload, "patches_jit", PATCHES_REMINDER)
        return {"decision": "allow", "reason": PATCHES_REMINDER}

    if "/trainer/basalt/" in norm:
        _queue_jit_notice(payload, "basalt_jit", BASALT_REMINDER)
        return {"decision": "allow", "reason": BASALT_REMINDER}

    return {"decision": "allow"}


def main() -> int:
    try:
        raw = sys.stdin.read()
        payload = json.loads(raw) if raw.strip() else {}
        result = evaluate(payload)
    except Exception:
        result = {"decision": "allow"}
    sys.stdout.write(json.dumps(result) + "\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
