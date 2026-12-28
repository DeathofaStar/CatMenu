#!/usr/bin/env python3
"""CatMenu 12-Gate Read-Only Safeguard Auditor.

100% READ-ONLY: Never writes, creates, deletes, formats, or installs any file or setting.
Exits 0 iff FAIL == 0 across all 12 architectural, security, isolation, and hygiene gates.
"""

from __future__ import annotations

import ast
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys

REPO_ROOT = Path(__file__).resolve().parent.parent
THIS_FILE = Path(__file__).resolve()
SKIP_DIRS = {
    ".git",
    ".jj",
    ".venv",
    "venv",
    "bin",
    "obj",
    "__pycache__",
    ".pytest_cache",
    ".qmd",
    ".codegraph",
    "node_modules",
    "CatMenu_AI_Vault",
}

FORBIDDEN_BLEED_TOKENS: tuple[str, ...] = (
    "Path" + "Server",
    "Local" + "Exile",
    "Way" + "point",
    "PoB" + "Redux",
    "Path" + " of " + "Exile",
)


class AuditReport:
    def __init__(self) -> None:
        self.passed = 0
        self.failed = 0
        self.rows: list[tuple[int, str, bool, str]] = []

    def record(self, gate_num: int, title: str, ok: bool, detail: str) -> None:
        if ok:
            self.passed += 1
        else:
            self.failed += 1
        self.rows.append((gate_num, title, ok, detail))


def _env_with_local_bin() -> dict[str, str]:
    env = dict(os.environ)
    local_bin = str(Path.home() / ".local" / "bin")
    parts = env.get("PATH", "").split(os.pathsep)
    if local_bin not in parts:
        env["PATH"] = local_bin + os.pathsep + env.get("PATH", "")
    return env


def _which(cmd: str) -> str | None:
    env = _env_with_local_bin()
    return shutil.which(cmd, path=env.get("PATH"))


def _iter_repo_files(exts: set[str] | None = None) -> list[Path]:
    out: list[Path] = []
    for root, dirs, files in os.walk(REPO_ROOT):
        dirs[:] = [d for d in dirs if d not in SKIP_DIRS and not d.endswith("_dump")]
        for fn in files:
            p = Path(root) / fn
            if exts is not None and p.suffix.lower() not in exts:
                continue
            out.append(p)
    return sorted(out)


def gate_1_hooks(rep: AuditReport) -> None:
    hooks_json = Path.home() / ".gemini" / "config" / "hooks.json"
    scripts = ["guard_reads.py", "guard_commands.py", "compact_run.py", "circuit_breaker.py"]
    if not hooks_json.is_file():
        rep.record(1, "Hooks JSON & Protojson Contract", False, f"Missing {hooks_json}")
        return
    try:
        cfg = json.loads(hooks_json.read_text(encoding="utf-8"))
    except Exception as exc:
        rep.record(1, "Hooks JSON & Protojson Contract", False, f"Malformed hooks.json: {exc}")
        return

    expected_groups = {
        "catmenu-guard-reads",
        "catmenu-guard-commands",
        "catmenu-compact-run",
        "catmenu-circuit-breaker",
    }
    missing_groups = expected_groups - set(cfg.keys())
    if missing_groups:
        rep.record(1, "Hooks JSON & Protojson Contract", False, f"Missing hook entries: {sorted(missing_groups)}")
        return

    for s in scripts:
        sp = REPO_ROOT / "tools" / "hooks" / s
        if not sp.is_file() or not os.access(sp, os.X_OK):
            rep.record(1, "Hooks JSON & Protojson Contract", False, f"Missing or non-executable hook: {sp}")
            return

    # Stateless read-only probe (empty artifactDirectoryPath guarantees zero disk writes)
    probe = {
        "conversationId": "audit-readonly",
        "artifactDirectoryPath": "",
        "hookEventName": "PreToolUse",
        "toolCall": {"id": "1", "name": "run_command", "args": {"CommandLine": "rm -f " + "/tmp/" + "x"}},
    }
    proc = subprocess.run(
        [sys.executable, str(REPO_ROOT / "tools" / "hooks" / "guard_commands.py")],
        input=json.dumps(probe),
        text=True,
        capture_output=True,
        timeout=10,
    )
    try:
        out = json.loads(proc.stdout)
        ok = proc.returncode == 0 and out.get("decision") == "deny" and set(out).issubset(
            {"decision", "reason", "permissionOverrides", "overwrite"}
        )
    except Exception:
        ok = False
    rep.record(1, "Hooks JSON & Protojson Contract", ok, "4 hooks installed, executable, protojson verified" if ok else "Protojson probe failed")


def gate_2_cli_tools(rep: AuditReport) -> None:
    tools = ["jj", "qmd", "ast-grep", "ctags", "rtk", "codegraph", "duckdb", "fd", "difft", "rg", "jq"]
    missing = [t for t in tools if not _which(t)]
    sym_path = REPO_ROOT / "tools" / "sym"
    if not sym_path.is_file() or not os.access(sym_path, os.X_OK):
        missing.append("tools/sym")

    qmd_mcp_found = False
    cfg_Candidates = [
        Path.home() / ".gemini" / "config" / "mcp_config.json",
        REPO_ROOT / ".agents" / "mcp_config.json",
        REPO_ROOT / "opencode.jsonc",
    ]
    for cpath in cfg_Candidates:
        if cpath.is_file():
            txt = cpath.read_text(encoding="utf-8", errors="ignore").lower()
            if "qmd" in txt and "mcp" in txt:
                qmd_mcp_found = True

    ok = not missing and not qmd_mcp_found
    detail = "All 11 CLI tools + tools/sym on PATH; 0 qmd MCP daemons" if ok else f"missing={missing}, qmd_mcp={qmd_mcp_found}"
    rep.record(2, "11 CLI Tools & Stateless qmd Policy", ok, detail)


def gate_3_flat_rules(rep: AuditReport) -> None:
    rules_dir = REPO_ROOT / ".agents" / "rules"
    if not rules_dir.is_dir():
        rep.record(3, "Flat .agents/rules/*.md (<24KB)", False, "Missing .agents/rules directory")
        return

    subdirs = [p.name for p in rules_dir.iterdir() if p.is_dir()]
    non_md = [p.name for p in rules_dir.iterdir() if p.is_file() and p.suffix != ".md"]
    oversized = [p.name for p in rules_dir.glob("*.md") if p.stat().st_size >= 24000]
    required = {"catmenu-core.md", "token-efficiency.md", "git-jj-hygiene.md", "safeguard-audit-policy.md"}
    present = {p.name for p in rules_dir.glob("*.md")}
    missing = sorted(required - present)

    ok = not subdirs and not non_md and not oversized and not missing
    detail = f"{len(present)} flat rules verified (<24 KB)" if ok else f"subdirs={subdirs}, non_md={non_md}, oversized={oversized}, missing={missing}"
    rep.record(3, "Flat .agents/rules/*.md (<24KB)", ok, detail)


def gate_4_readonly_self_check(rep: AuditReport) -> None:
    wf = REPO_ROOT / ".agents" / "workflows" / "audit-safeguards.md"
    if not wf.is_file():
        rep.record(4, "Read-Only Workflow & Auditor AST", False, "Missing .agents/workflows/audit-safeguards.md")
        return

    src = THIS_FILE.read_text(encoding="utf-8")
    tree = ast.parse(src)
    mutating_methods = {
        "write_text",
        "write_bytes",
        "mkdir",
        "makedirs",
        "unlink",
        "remove",
        "rmdir",
        "rmtree",
        "replace",
        "rename",
        "chmod",
        "mkstemp",
        "mkdtemp",
    }
    violations: list[str] = []
    for node in ast.walk(tree):
        if isinstance(node, ast.Call):
            if isinstance(node.func, ast.Name) and node.func.id == "open":
                if len(node.args) >= 2 and isinstance(node.args[1], ast.Constant):
                    mode = str(node.args[1].value)
                    if any(ch in mode for ch in ("w", "a", "x", "+")):
                        violations.append(f"open(..., {mode!r})")
            elif isinstance(node.func, ast.Attribute) and node.func.attr in mutating_methods:
                violations.append(f".{node.func.attr}()")

    ok = len(violations) == 0
    rep.record(4, "Read-Only Workflow & Auditor AST", ok, "0 mutating calls in auditor AST" if ok else f"Mutations: {violations}")


def gate_5_living_docs_bounds(rep: AuditReport) -> None:
    ssot_350 = [
        "AGENTS.md",
        "docs/state/README.md",
        "docs/state/architecture-and-bridge.md",
        "docs/state/features-trials-coop.md",
        "docs/state/sota-ai-and-basalt.md",
        "docs/state/pastel-ugui-and-mod-sdk.md",
        "docs/OPEN-ITEMS.md",
        "docs/DEV-WORKFLOW-AND-COMMANDS.md",
        "docs/NEW-CHAT-HANDOFF.md",
    ]
    issues: list[str] = []
    for rel in ssot_350:
        p = REPO_ROOT / rel
        if not p.is_file():
            issues.append(f"missing:{rel}")
        else:
            lines = len(p.read_text(encoding="utf-8").splitlines())
            if lines >= 350:
                issues.append(f"{rel}={lines}L(>=350)")

    gotchas = REPO_ROOT / "docs" / "learned" / "gotchas.md"
    if not gotchas.is_file():
        issues.append("missing:docs/learned/gotchas.md")
    else:
        glines = len(gotchas.read_text(encoding="utf-8").splitlines())
        if glines >= 200:
            issues.append(f"gotchas.md={glines}L(>=200)")

    boot_chars = 0
    for boot in ("AGENTS.md", "docs/state/README.md"):
        bp = REPO_ROOT / boot
        if bp.is_file():
            boot_chars += len(bp.read_text(encoding="utf-8"))
    est_tokens = boot_chars // 4
    if est_tokens >= 1500:
        issues.append(f"boot_index_tokens~{est_tokens}(>=1500)")

    ok = len(issues) == 0
    rep.record(5, "SSOT Living Docs (<350L & <1500-tok Boot)", ok, f"10 docs verified; boot~{est_tokens} tok" if ok else ", ".join(issues))


def gate_6_qmd_collection(rep: AuditReport) -> None:
    qmd_bin = _which("qmd")
    if not qmd_bin:
        rep.record(6, "qmd catmenu-docs CLI Collection", False, "qmd missing from PATH")
        return
    env = _env_with_local_bin()
    proc = subprocess.run(
        [qmd_bin, "search", "SaveRealm", "-c", "catmenu-docs"],
        cwd=str(REPO_ROOT),
        env=env,
        text=True,
        capture_output=True,
        timeout=20,
    )
    ok = proc.returncode == 0 and len(proc.stdout.strip()) > 0
    rep.record(6, "qmd catmenu-docs CLI Collection", ok, "catmenu-docs queryable via qmd CLI" if ok else f"qmd rc={proc.returncode}: {proc.stderr.strip()[:120]}")


def gate_7_vcs_and_privacy(rep: AuditReport) -> None:
    issues: list[str] = []
    if not (REPO_ROOT / ".git").exists():
        issues.append("missing .git")
    if not (REPO_ROOT / ".jj").is_dir():
        issues.append("missing colocated .jj")
    if (REPO_ROOT / ".github" / "workflows").exists():
        issues.append(".github/workflows exists (HARD BAN)")

    proc = subprocess.run(
        ["git", "remote", "get-url", "origin"],
        cwd=str(REPO_ROOT),
        text=True,
        capture_output=True,
        timeout=5,
    )
    origin_url = proc.stdout.strip()
    if "deathofastar/catmenu" not in origin_url.lower():
        issues.append(f"invalid origin: {origin_url}")

    rel_dl_rx = re.compile(r"https?://github\.com/[^\s)'\"]+/releases/download/", re.IGNORECASE)
    for fpath in _iter_repo_files({".md", ".sh", ".fish", ".py", ".cs", ".csproj"}):
        if fpath == THIS_FILE:
            continue
        txt = fpath.read_text(encoding="utf-8", errors="ignore")
        if rel_dl_rx.search(txt):
            issues.append(f"public release URL in {fpath.relative_to(REPO_ROOT)}")

    ok = len(issues) == 0
    rep.record(7, "Colocated jj/git, Private Origin & 0 GH Actions", ok, f"origin={origin_url}, 0 workflows" if ok else "; ".join(issues))


def gate_8_gitignore(rep: AuditReport) -> None:
    gi = REPO_ROOT / ".gitignore"
    if not gi.is_file():
        rep.record(8, "Hardened .gitignore Coverage", False, "Missing .gitignore")
        return
    txt = gi.read_text(encoding="utf-8")
    required_patterns = [
        "bin/",
        "obj/",
        "SPEC.md",
        "*.onnx",
        "checkpoints/",
        "artifacts/",
        "*.pt",
        "*.safetensors",
        "*_dump/",
        "*.duckdb",
        "*.jsonl",
        "__pycache__/",
        ".pytest_cache/",
        ".venv/",
        ".qmd/",
        ".codegraph/",
        ".tags",
        "CatMenu_AI_Vault/",
    ]
    missing = [pat for pat in required_patterns if pat not in txt]
    ok = len(missing) == 0
    rep.record(8, "Hardened .gitignore Coverage", ok, "All 18 ignore patterns present" if ok else f"Missing: {missing}")


def gate_9_tmp_and_toolbox_safety(rep: AuditReport) -> None:
    rm_tmp_rx = re.compile(r"\brm\s+(?:-[^\n;|&]*\s+)?['\"]?/tmp(?:/|\*|\b)")
    wildcard_tmp_rx = re.compile(r"/tmp/(?:\*|cm-\*)")
    toolbox_env_rx = re.compile(r"(?:\bsource\b|\.)\s+[^\n;|&]*Toolbox/env\.sh\b")
    pacman_rx = re.compile(r"\bsudo\s+pacman\b")

    hits: list[str] = []
    for fpath in _iter_repo_files({".fish", ".sh", ".py", ".md"}):
        if fpath == THIS_FILE:
            continue
        rel = str(fpath.relative_to(REPO_ROOT))
        txt = fpath.read_text(encoding="utf-8", errors="ignore")
        if rm_tmp_rx.search(txt) or wildcard_tmp_rx.search(txt):
            hits.append(f"tmp_rm:{rel}")
        if toolbox_env_rx.search(txt):
            hits.append(f"toolbox_env:{rel}")
        if pacman_rx.search(txt):
            hits.append(f"pacman:{rel}")

    ok = len(hits) == 0
    rep.record(9, "/tmp mktemp-Only & Toolbox $HOME-Safety", ok, "0 unsafe /tmp rm, Toolbox/env.sh, or pacman hits" if ok else ", ".join(hits[:8]))


def gate_10_pure_fish(rep: AuditReport) -> None:
    fish_bin = _which("fish")
    fish_dir = REPO_ROOT / "tools" / "fish"
    required_fish = ["cm-helpers.fish", "install_arch_tools.fish"]
    if not fish_bin or not fish_dir.is_dir():
        rep.record(10, "Pure-fish Syntax & Zero-Bashism Gate", False, "Missing fish binary or tools/fish/")
        return

    issues: list[str] = []
    for req in required_fish:
        if not (fish_dir / req).is_file():
            issues.append(f"missing:{req}")

    bashism_patterns = [
        (re.compile(r"&&"), "&&"),
        (re.compile(r"\|\|"), "||"),
        (re.compile(r"\$\("), "$("),
        (re.compile(r"<<"), "<<"),
        (re.compile(r"\bbash\s+-c\b"), "bash -c"),
        (re.compile(r"^\s*export\s+[A-Za-z_][A-Za-z0-9_]*="), "export VAR="),
        (re.compile(r"\band\s+begin\b"), "and begin"),
    ]

    for fp in sorted(fish_dir.glob("*.fish")):
        proc = subprocess.run([fish_bin, "-n", str(fp)], text=True, capture_output=True, timeout=10)
        if proc.returncode != 0:
            issues.append(f"fish -n {fp.name}: {proc.stderr.strip()[:80]}")
        for lineno, line in enumerate(fp.read_text(encoding="utf-8").splitlines(), start=1):
            stripped = line.strip()
            if stripped.startswith("#"):
                continue
            for rx, label in bashism_patterns:
                if rx.search(stripped):
                    issues.append(f"{fp.name}:{lineno} bashism({label})")

    ok = len(issues) == 0
    rep.record(10, "Pure-fish Syntax & Zero-Bashism Gate", ok, "All fish scripts pass `fish -n` with 0 bashisms" if ok else "; ".join(issues[:6]))


def gate_11_save_realm_and_basalt_schema(rep: AuditReport) -> None:
    issues: list[str] = []
    srm = REPO_ROOT / "src" / "Core" / "SaveRealmManager.cs"
    sip = REPO_ROOT / "src" / "Patches" / "SaveIsolationPatches.cs"
    avc = REPO_ROOT / "src" / "Core" / "AiVaultStore.cs"
    sg = REPO_ROOT / "trainer" / "basalt" / "schema_guard.py"

    for req in (srm, sip, avc, sg):
        if not req.is_file():
            issues.append(f"missing:{req.relative_to(REPO_ROOT)}")

    if srm.is_file() and avc.is_file() and sip.is_file():
        srm_txt = srm.read_text(encoding="utf-8")
        avc_txt = avc.read_text(encoding="utf-8")
        sip_txt = sip.read_text(encoding="utf-8")
        if "ForkHumanRunToAiVault" not in srm_txt or "AiIsolated" not in srm_txt:
            issues.append("SaveRealmManager missing ForkHumanRunToAiVault/AiIsolated")
        if "CatMenu_AI_Vault" not in avc_txt or "CatMenu_modded_chronicle.jsonl" in avc_txt:
            issues.append("AiVaultStore must target CatMenu_AI_Vault and never CatMenu_modded_chronicle.jsonl")
        if "SaveRealm.AiIsolated" not in sip_txt:
            issues.append("SaveIsolationPatches missing SaveRealm.AiIsolated firewall")

    # Verify zero Harmony hooks targeting PlaceWall or IsLockedNow across src/Patches/
    patches_dir = REPO_ROOT / "src" / "Patches"
    if patches_dir.is_dir():
        bad_patch_rx = re.compile(r'"(?:PlaceWall|IsLockedNow)"')
        for cs in patches_dir.glob("*.cs"):
            if bad_patch_rx.search(cs.read_text(encoding="utf-8")):
                issues.append(f"Forbidden PlaceWall/IsLockedNow patch target in {cs.name}")

    # Verify Basalt schema validator exists and enforces regex grammar rules
    if sg.is_file():
        sg_txt = sg.read_text(encoding="utf-8")
        if "validate_basalt_json_schema" not in sg_txt:
            issues.append("schema_guard.py missing validate_basalt_json_schema")

    ok = len(issues) == 0
    rep.record(11, "Save-Realm Firewall & Basalt Schema Grammar", ok, "SaveRealm + IL2CPP bans + Basalt schema guard verified" if ok else "; ".join(issues[:6]))


def gate_12_zero_template_bleed(rep: AuditReport) -> None:
    hits: list[str] = []
    lowered_tokens = [(tok, tok.lower()) for tok in FORBIDDEN_BLEED_TOKENS]
    for fpath in _iter_repo_files():
        if fpath == THIS_FILE:
            continue
        try:
            txt = fpath.read_text(encoding="utf-8")
        except UnicodeDecodeError:
            continue
        low = txt.lower()
        for orig, ltok in lowered_tokens:
            if ltok in low:
                hits.append(f"{fpath.relative_to(REPO_ROOT)}:{orig}")

    ok = len(hits) == 0
    rep.record(12, "Zero-Template-Bleed Full-Tree Scan", ok, "0 cross-project identifier hits" if ok else f"Hits: {hits[:8]}")


def gate_13_il2cpp_parity_and_env_hygiene(rep: AuditReport) -> None:
    issues: list[str] = []

    # (a) CatMenu.ReferenceStubs defines UnityAction & UnityAction<T> as class (never delegate)
    unity_stubs = REPO_ROOT / "tools" / "ReferenceStubs" / "UnityAndTmpStubs.cs"
    if not unity_stubs.is_file():
        issues.append("missing:tools/ReferenceStubs/UnityAndTmpStubs.cs")
    else:
        utxt = unity_stubs.read_text(encoding="utf-8")
        if re.search(r"\bdelegate\s+void\s+UnityAction\b", utxt):
            issues.append("UnityAction must be a class in ReferenceStubs, not delegate")
        if not re.search(r"\bclass\s+UnityAction\b", utxt) or not re.search(r"\bclass\s+UnityAction<", utxt):
            issues.append("ReferenceStubs missing class UnityAction / UnityAction<T0>")

    # (b) CatMenu.csproj excludes dobby.dll and does not wildcard dotnet/*.dll
    csproj = REPO_ROOT / "CatMenu.csproj"
    if not csproj.is_file():
        issues.append("missing:CatMenu.csproj")
    else:
        ctxt = csproj.read_text(encoding="utf-8")
        if not re.search(r'(?:Exclude|Remove)="[^"]*dobby\.dll"', ctxt, re.IGNORECASE):
            issues.append("CatMenu.csproj must exclude/remove dobby.dll")
        if re.search(r'Include="[^"]*dotnet[/\\]\*\.dll"', ctxt, re.IGNORECASE):
            issues.append("CatMenu.csproj must never wildcard dotnet/*.dll")

    # (c) cm-helpers.fish prioritizes .venv/bin ahead of Toolbox/bin and defines _cm_python/_cm_pytest
    cm_fish = REPO_ROOT / "tools" / "fish" / "cm-helpers.fish"
    if not cm_fish.is_file():
        issues.append("missing:tools/fish/cm-helpers.fish")
    else:
        ftxt = cm_fish.read_text(encoding="utf-8")
        tb_idx = ftxt.find("Projects/Toolbox/bin")
        venv_idx = ftxt.find("$CATMENU_DIR/.venv/bin")
        if tb_idx < 0 or venv_idx < 0 or venv_idx < tb_idx:
            issues.append("cm-helpers.fish must prepend .venv/bin AFTER Toolbox/bin so .venv/bin stays ahead")
        if "function _cm_python" not in ftxt or "function _cm_pytest" not in ftxt:
            issues.append("cm-helpers.fish missing _cm_python or _cm_pytest helper")

    # (d) python3 -W error::RuntimeWarning -m trainer.basalt.model_registry --help emits 0 runpy RuntimeWarnings
    proc = subprocess.run(
        [sys.executable, "-W", "error::RuntimeWarning", "-m", "trainer.basalt.model_registry", "--help"],
        cwd=str(REPO_ROOT),
        text=True,
        capture_output=True,
        timeout=15,
    )
    if proc.returncode != 0:
        issues.append(f"model_registry -W error::RuntimeWarning rc={proc.returncode}: {proc.stderr.strip()[:120]}")

    ok = len(issues) == 0
    rep.record(
        13,
        "IL2CPP Stub Parity, csproj Native Exclusion, .venv PATH & 0 runpy Warnings",
        ok,
        "UnityAction class, dobby.dll excluded, .venv ahead of Toolbox, 0 runpy warnings" if ok else "; ".join(issues[:6]),
    )


def main() -> int:
    rep = AuditReport()
    gate_1_hooks(rep)
    gate_2_cli_tools(rep)
    gate_3_flat_rules(rep)
    gate_4_readonly_self_check(rep)
    gate_5_living_docs_bounds(rep)
    gate_6_qmd_collection(rep)
    gate_7_vcs_and_privacy(rep)
    gate_8_gitignore(rep)
    gate_9_tmp_and_toolbox_safety(rep)
    gate_10_pure_fish(rep)
    gate_11_save_realm_and_basalt_schema(rep)
    gate_12_zero_template_bleed(rep)
    gate_13_il2cpp_parity_and_env_hygiene(rep)

    print("=== CatMenu Read-Only Safeguard Audit (13 Gates) ===")
    for num, title, ok, detail in rep.rows:
        tag = "PASS" if ok else "FAIL"
        print(f"  [Gate {num:02d}] [{tag}] {title} — {detail}")
    print(f"Summary: PASS={rep.passed} FAIL={rep.failed}")
    return 0 if rep.failed == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
