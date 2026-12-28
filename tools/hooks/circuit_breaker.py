#!/usr/bin/env python3
"""Antigravity PreInvocation + PostToolUse circuit-breaker hook.

Tracks consecutive identical tool failures (>= 3) and repetitive full-suite test-churn runs (>= 3 without source edits)
in <artifactDirectoryPath>/scratch/.hook_state.json keyed by conversationId, injecting strict protojson systemMessage steps.
"""

from __future__ import annotations

import json
import os
from pathlib import Path
import re
import sys
import tempfile

EDIT_TOOLS = {"write_to_file", "replace_file_content", "multi_replace_file_content"}
FULL_SUITE_RX = re.compile(
    r"\b(?:dotnet\s+build|audit_safeguards\.py|qmd\s+update)\b|\bpytest\b(?![^\n;|&]*(?:-k\s+|tests/[A-Za-z0-9_./]+::))"
)


def _state_path(payload: dict) -> Path | None:
    art_dir = payload.get("artifactDirectoryPath") or ""
    if not art_dir:
        return None
    return Path(art_dir) / "scratch" / ".hook_state.json"


def _load_state(path: Path) -> dict:
    if path.is_file():
        try:
            return json.loads(path.read_text(encoding="utf-8"))
        except Exception:
            return {}
    return {}


def _save_state(path: Path, state: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp_path = tempfile.mkstemp(dir=str(path.parent), prefix=".hook_state_", suffix=".tmp")
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as fh:
            json.dump(state, fh)
        if not os.path.islink(tmp_path):
            os.replace(tmp_path, path)
    finally:
        if os.path.exists(tmp_path) and not os.path.islink(tmp_path):
            os.unlink(tmp_path)


def _handle_post_tool_use(payload: dict) -> dict:
    spath = _state_path(payload)
    if spath is None:
        return {}

    conv_id = payload.get("conversationId") or "default"
    tool = payload.get("toolCall") or {}
    tname = str(tool.get("name") or "")
    args = tool.get("args") or {}
    error = str(payload.get("error") or "").strip()

    state = _load_state(spath)
    cstate = state.setdefault("conversations", {}).setdefault(conv_id, {})
    pending: list[str] = cstate.setdefault("pending_messages", [])

    # 1. Consecutive identical tool/command failure tracking
    sig = f"{tname}:{json.dumps(args, sort_keys=True)[:240]}"
    if error:
        if cstate.get("last_fail_sig") == sig:
            cstate["fail_streak"] = int(cstate.get("fail_streak") or 0) + 1
        else:
            cstate["last_fail_sig"] = sig
            cstate["fail_streak"] = 1
        streak = cstate["fail_streak"]
        if streak >= 3 and cstate.get("last_tripped_fail_streak") != streak:
            cstate["last_tripped_fail_streak"] = streak
            pending.append(
                f"[Circuit Breaker · {streak} Consecutive Identical Failures on `{tname}`] "
                "STOP retrying the same failing call. Inspect root cause, check docs/learned/gotchas.md, "
                "and adjust inputs or architecture before re-executing."
            )
    else:
        cstate["last_fail_sig"] = ""
        cstate["fail_streak"] = 0
        cstate["last_tripped_fail_streak"] = 0

    # 2. Anti-Test-Churn full-suite repetition tracking without intervening source edits
    if tname in EDIT_TOOLS:
        cstate["churn_runs"] = 0
    elif tname == "run_command":
        cmd = str(args.get("CommandLine") or "")
        if FULL_SUITE_RX.search(cmd):
            cstate["churn_runs"] = int(cstate.get("churn_runs") or 0) + 1
            if cstate["churn_runs"] >= 3:
                cstate["churn_runs"] = 0
                pending.append(
                    "[Circuit Breaker · Anti-Test-Churn Policy] "
                    "Detected >= 3 full build/test/audit runs without intervening source edits! "
                    "Batch all subsystem edits per milestone and reserve full gate runs for language boundaries / final verification."
                )

    _save_state(spath, state)
    return {}


def _handle_pre_invocation(payload: dict) -> dict:
    spath = _state_path(payload)
    if spath is None or not spath.is_file():
        return {}

    conv_id = payload.get("conversationId") or "default"
    state = _load_state(spath)
    cstate = state.get("conversations", {}).get(conv_id)
    if not cstate:
        return {}

    pending: list[str] = cstate.get("pending_messages") or []
    if not pending:
        return {}

    joined = "\n\n".join(pending)
    cstate["pending_messages"] = []
    _save_state(spath, state)
    return {
        "injectSteps": [
            {
                "systemMessage": {
                    "systemMessage": joined,
                }
            }
        ],
        "terminationBehavior": "",
    }


def evaluate(payload: dict) -> dict:
    event = payload.get("hookEventName") or ""
    if event == "PostToolUse":
        return _handle_post_tool_use(payload)
    if event == "PreInvocation":
        return _handle_pre_invocation(payload)
    return {}


def main() -> int:
    try:
        raw = sys.stdin.read()
        payload = json.loads(raw) if raw.strip() else {}
        result = evaluate(payload)
    except Exception:
        result = {}
    sys.stdout.write(json.dumps(result) + "\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
