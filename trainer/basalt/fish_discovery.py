"""Read-only parser for the user's Arch Linux `basalt-start` fish function.

Discovers all `.basalt` model packs, switch/case aliases, context lengths, parallel slot flags,
and `--vram-reserve-mib` budgets without ever mutating user shell configs or hardcoding one model ID.
"""

from __future__ import annotations

from dataclasses import asdict, dataclass
import os
from pathlib import Path
import re
import shutil
import subprocess
from typing import Any


@dataclass(frozen=True)
class BasaltPackEntry:
    alias: str
    model_id: str
    pack_path: str
    context_length: int = 262144
    vram_reserve_mib: int = 10240
    parallel_slots: int = 4
    supports_thinking: bool = True

    def to_dict(self) -> dict[str, Any]:
        return asdict(self)


_BASALT_PACK_RX = re.compile(r"(['\"]?([^\s'\";|()]+\.basalt)['\"]?)")
_CASE_RX = re.compile(r"^\s*case\s+(.+)$")
_CTX_RX = re.compile(r"--(?:ctx(?:-len|-size)?|max-seq-len|max-model-len)\s+(\d+)")
_VRAM_RX = re.compile(r"--vram-reserve-mib\s+(\d+)")
_PAR_RX = re.compile(r"--(?:parallel|max-running)\s+(\d+)")


def read_live_basalt_fish_function() -> str:
    """Reads `$CATMENU_BASALT_FISH_DEF` or queries `fish -c 'functions basalt-start'` read-only."""
    env_def = os.environ.get("CATMENU_BASALT_FISH_DEF", "").strip()
    if env_def:
        return env_def

    fish_bin = shutil.which("fish")
    if not fish_bin:
        return ""
    try:
        proc = subprocess.run(
            [fish_bin, "-c", "if functions -q basalt-start; functions basalt-start; end"],
            text=True,
            capture_output=True,
            timeout=3,
        )
        if proc.returncode == 0:
            return proc.stdout.strip()
    except Exception:
        return ""
    return ""


def parse_basalt_fish_source(fish_source: str) -> list[BasaltPackEntry]:
    """Extracts all `.basalt` packs and switch/case presets from a `basalt-start` fish function body."""
    if not fish_source or not fish_source.strip():
        return []

    global_ctx = 262144
    global_vram = 10240
    global_par = 4

    m_ctx = _CTX_RX.search(fish_source)
    if m_ctx:
        global_ctx = max(4096, int(m_ctx.group(1)))
    m_vram = _VRAM_RX.search(fish_source)
    if m_vram:
        global_vram = int(m_vram.group(1))
    m_par = _PAR_RX.search(fish_source)
    if m_par:
        global_par = max(1, int(m_par.group(1)))

    entries: list[BasaltPackEntry] = []
    seen_ids: set[str] = set()
    current_case_alias: str | None = None
    var_map: dict[str, str] = {}

    for raw_line in fish_source.splitlines():
        line = raw_line.strip()
        if not line or line.startswith("#"):
            continue

        if line == "end":
            current_case_alias = None
            continue

        case_match = _CASE_RX.match(line)
        if case_match:
            tokens = [
                tok.strip("'\"")
                for tok in case_match.group(1).split()
                if tok.strip("'\"") and tok.strip("'\"") != "*"
            ]
            current_case_alias = tokens[0] if tokens else None
            continue

        # Capture `set ... VAR /path/to/Model.basalt` variable bindings
        set_match = re.match(r"^set\s+(?:-[a-zA-Z]+\s+)*([A-Za-z_][A-Za-z0-9_]*)\s+(.+)$", line)
        if set_match:
            var_name = set_match.group(1)
            var_val = set_match.group(2).strip().strip("'\"")
            if var_val.endswith(".basalt"):
                var_map[var_name] = var_val

        line_ctx = int(_CTX_RX.search(line).group(1)) if _CTX_RX.search(line) else global_ctx
        line_vram = int(_VRAM_RX.search(line).group(1)) if _VRAM_RX.search(line) else global_vram
        line_par = int(_PAR_RX.search(line).group(1)) if _PAR_RX.search(line) else global_par

        for _, pack_raw in _BASALT_PACK_RX.findall(line):
            resolved_path = pack_raw
            # Expand `$VAR/foo.basalt` if `$VAR` was seen
            for vn, vv in var_map.items():
                resolved_path = resolved_path.replace(f"${vn}", vv)

            stem = Path(resolved_path).stem
            if not stem or stem in seen_ids:
                continue
            seen_ids.add(stem)

            low_stem = stem.lower()
            is_fast_flash = any(tag in low_stem for tag in ("flash", "instruct-fast", "mini", "nano", "nonthink"))
            alias = current_case_alias or stem
            entries.append(
                BasaltPackEntry(
                    alias=alias,
                    model_id=stem,
                    pack_path=resolved_path,
                    context_length=line_ctx,
                    vram_reserve_mib=line_vram,
                    parallel_slots=line_par,
                    supports_thinking=not is_fast_flash,
                )
            )

    return entries


def discover_basalt_from_fish(fish_source: str | None = None) -> list[BasaltPackEntry]:
    src = read_live_basalt_fish_function() if fish_source is None else fish_source
    return parse_basalt_fish_source(src)
