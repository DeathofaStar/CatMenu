#!/usr/bin/env python3
"""Antigravity PreToolUse hook for run_command: enforces /tmp mktemp-only, branch/repo isolation, Toolbox safety, and tool discipline."""

from __future__ import annotations

import json
import re
import sys

RULES: list[tuple[re.Pattern[str], str]] = [
    (
        re.compile(r"\brm\b[^\n;|&]*(?:/tmp(?:/|\b)|/var/tmp(?:/|\b))"),
        "HARD BAN: Never pass literal or wildcard /tmp paths to rm. "
        "Allocate via mktemp, verify test ! -L \"$p\", and delete only that exact self-created variable path.",
    ),
    (
        re.compile(r"\brm\s+-[^\n;|&]*r[^\n;|&]*f[^\n;|&]*\s+(?:/|~|\$HOME|\.)(?:\s|$|[;&|])"),
        "Blocked catastrophic recursive rm -rf on root, $HOME, or repository root.",
    ),
    (
        re.compile(r"\bsudo\s+pacman\b"),
        "Toolbox Isolation Rule: Never emit or execute system-mutating pacman commands.",
    ),
    (
        re.compile(r"(?:\bsource\b|\.)\s+[^\n;|&]*Toolbox/env\.sh\b"),
        "Toolbox $HOME Safety Rule: Never evaluate the Toolbox env.sh wrapper (it hijacks $HOME). Prepend ~/Projects/Toolbox/bin to PATH only.",
    ),
    (
        re.compile(r"(?:^|[;&|]\s*|\$\()\s*sg\s+"),
        "Blocked `sg` invocation: on Linux `sg` is setgroups/newgrp! Always invoke the explicit `ast-grep` binary.",
    ),
    (
        re.compile(r"\bqmd\b[^\n;|&]*\bmcp\b"),
        "Blocked `qmd mcp` daemon: qmd must be used strictly as a stateless CLI (`qmd update`, `qmd search`, `qmd query`).",
    ),
    (
        re.compile(r"\bcodegraph\b[^\n;|&]*\b(?:index|build|init)\b"),
        "Blocked bulk project-wide `codegraph` indexing: use lazy `codegraph explore` only.",
    ),
    (
        re.compile(r"\bgit\s+push\b[^\n;|&]*(?:--force\b|-f\b|\+\s*(?:HEAD:)?(?:main|coop)\b)"),
        "Blocked force-push: never force-push shared branches.",
    ),
    (
        re.compile(r"\bgit\s+push\b[^\n;|&]*\borigin\s+(?:HEAD:)?(?:main|coop)(?:\s|$|[;&|])"),
        "Branch Policy (4B): Leave `main` and `coop` untouched on origin; push ONLY `feat/antigravity-init`.",
    ),
]

GITHUB_URL_RX = re.compile(r"github\.com[:/]([A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+?)(?:\.git)?(?:[\s'\"/]|$)")
GIT_WRITE_RX = re.compile(r"\bgit\s+(?:push|remote\s+add|remote\s+set-url)\b")
STEAM_SAVE_MUTATE_RX = re.compile(
    r"\b(?:rm|mv|cp|tee|truncate|dd)\b[^\n;|&]*(?:Procession Engine/Saves|Steam/userdata)"
)


def evaluate(payload: dict) -> dict:
    tool = payload.get("toolCall") or {}
    if tool.get("name") != "run_command":
        return {"decision": "allow"}

    args = tool.get("args") or {}
    cmd = str(args.get("CommandLine") or "").strip()
    if not cmd:
        return {"decision": "allow"}

    for pattern, reason in RULES:
        if pattern.search(cmd):
            return {"decision": "deny", "reason": reason}

    if GIT_WRITE_RX.search(cmd):
        for match in GITHUB_URL_RX.finditer(cmd):
            slug = match.group(1)
            if slug.lower() != "deathofastar/catmenu":
                return {
                    "decision": "deny",
                    "reason": f"Cross-repo write blocked ('{slug}'). Only DeathofaStar/CatMenu (origin) is permitted.",
                }

    if STEAM_SAVE_MUTATE_RX.search(cmd) and "CatMenu_AI_Vault" not in cmd:
        return {
            "decision": "deny",
            "reason": "Save-Realm Isolation Firewall: Blocked shell mutation of real Steam/Procession Engine human saves.",
        }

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
