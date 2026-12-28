#!/usr/bin/env python3
"""Antigravity PreToolUse/PostToolUse hook for run_command: nudges compact build/test flags to conserve context tokens."""

from __future__ import annotations

import json
import re
import sys

DOTNET_BUILD_RX = re.compile(r"\bdotnet\s+build\b")
PYTEST_RX = re.compile(r"(?:^|[;&|]\s*|\venv/bin/)pytest\b")


def evaluate(payload: dict) -> dict:
    event = payload.get("hookEventName") or "PreToolUse"
    if event == "PostToolUse":
        return {}

    tool = payload.get("toolCall") or {}
    if tool.get("name") != "run_command":
        return {"decision": "allow"}

    args = tool.get("args") or {}
    cmd = str(args.get("CommandLine") or "").strip()
    if not cmd:
        return {"decision": "allow"}

    if DOTNET_BUILD_RX.search(cmd) and not any(f in cmd for f in ("-v ", "--verbosity", "rtk ")):
        return {
            "decision": "allow",
            "reason": "Token-efficiency nudge: prefer `dotnet build -c Release -v minimal --nologo` (or `rtk`).",
        }

    if PYTEST_RX.search(cmd) and not any(f in cmd for f in ("-q", "--quiet", "rtk ")):
        return {
            "decision": "allow",
            "reason": "Token-efficiency nudge: prefer `pytest -q --tb=short` to avoid noisy test log output.",
        }

    return {"decision": "allow"}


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
