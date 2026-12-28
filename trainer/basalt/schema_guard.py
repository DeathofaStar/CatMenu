"""Static JSON-Schema Regex Grammar Validator for `jesdga95/basalt` v0.7+.

Basalt's constrained FSM structured-output engine rejects:
1. Word-boundary assertions `\\b` or `\\B`
2. Lookarounds & group extensions `(?...)` (`(?=...)`, `(?!...)`, `(?<=...)`, `(?<!...)`, `(?:...)`, `(?P<...>)`)
3. Negated shorthand escapes `\\D`, `\\W`, `\\S` inside character classes `[...]`

Every Pydantic / MCP schema sent via `response_format={"type": "json_schema", ...}` passes through
`validate_basalt_json_schema(schema)` before network dispatch.
"""

from __future__ import annotations

import re
from typing import Any


class BasaltSchemaGrammarError(ValueError):
    """Raised when a JSON Schema contains regex constructs unsupported by Basalt's grammar compiler."""


def _find_negated_shorthand_in_char_class(pattern: str) -> str | None:
    in_class = False
    i = 0
    n = len(pattern)
    while i < n:
        ch = pattern[i]
        if ch == "\\":
            if i + 1 < n:
                esc = pattern[i + 1]
                if in_class and esc in ("D", "W", "S"):
                    return f"\\{esc}"
                i += 2
                continue
        elif ch == "[" and not in_class:
            in_class = True
        elif ch == "]" and in_class:
            in_class = False
        i += 1
    return None


def _has_word_boundary_escape(pattern: str) -> bool:
    i = 0
    n = len(pattern)
    while i < n:
        if pattern[i] == "\\" and i + 1 < n:
            if pattern[i + 1] in ("b", "B"):
                return True
            i += 2
            continue
        i += 1
    return False


def _has_group_extension_or_lookaround(pattern: str) -> bool:
    in_class = False
    i = 0
    n = len(pattern)
    while i < n:
        ch = pattern[i]
        if ch == "\\":
            i += 2
            continue
        if ch == "[" and not in_class:
            in_class = True
        elif ch == "]" and in_class:
            in_class = False
        elif not in_class and ch == "(" and i + 1 < n and pattern[i + 1] == "?":
            return True
        i += 1
    return False


def validate_basalt_regex(pattern: str, json_path: str = "$") -> None:
    if _has_word_boundary_escape(pattern):
        raise BasaltSchemaGrammarError(
            f"Basalt grammar forbids word-boundary escapes (\\b / \\B) at {json_path}: {pattern!r}"
        )
    if _has_group_extension_or_lookaround(pattern):
        raise BasaltSchemaGrammarError(
            f"Basalt grammar forbids lookarounds/group extensions (?...) at {json_path}: {pattern!r}"
        )
    bad_cc = _find_negated_shorthand_in_char_class(pattern)
    if bad_cc is not None:
        raise BasaltSchemaGrammarError(
            f"Basalt grammar forbids negated shorthand {bad_cc} inside [...] character class at {json_path}: {pattern!r}"
        )
    try:
        re.compile(pattern)
    except re.error as exc:
        raise BasaltSchemaGrammarError(f"Invalid regular expression at {json_path}: {exc}") from exc


def validate_basalt_json_schema(schema: dict[str, Any], path: str = "$") -> dict[str, Any]:
    """Recursively validates a JSON Schema dictionary for 100% `jesdga95/basalt` v0.7+ compatibility."""
    if not isinstance(schema, dict):
        raise BasaltSchemaGrammarError(f"Expected JSON Schema dict at {path}, got {type(schema).__name__}")

    def _walk(node: Any, cur_path: str) -> None:
        if isinstance(node, dict):
            if "pattern" in node and isinstance(node["pattern"], str):
                validate_basalt_regex(node["pattern"], f"{cur_path}.pattern")
            if "patternProperties" in node and isinstance(node["patternProperties"], dict):
                for pat_key, sub_val in node["patternProperties"].items():
                    validate_basalt_regex(str(pat_key), f"{cur_path}.patternProperties[{pat_key!r}]")
                    _walk(sub_val, f"{cur_path}.patternProperties[{pat_key!r}]")
            for k, v in node.items():
                if k not in ("pattern", "patternProperties"):
                    _walk(v, f"{cur_path}.{k}")
        elif isinstance(node, list):
            for idx, item in enumerate(node):
                _walk(item, f"{cur_path}[{idx}]")

    _walk(schema, path)
    return schema
