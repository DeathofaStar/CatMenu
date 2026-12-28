"""Meta-RL Loop 2: Eureka Automated Potential-Based Reward Scientist (`eureka_scientist.py`).

Queries DuckDB failure summaries and synthesizes AST-whitelisted Python potential functions `Phi(s)`
wrapped in bounded potential-based shaping:
    r'_t = r_t + gamma * Phi(s_{t+1}) - Phi(s_t),   with |Phi(s)| <= phi_max

Mathematically preserves optimal-policy invariance (Ng, Harada & Russell, 1999) while blocking
imports, filesystem/network I/O, loops, and dunder attribute escapes at compile time.
"""

from __future__ import annotations

import ast
from dataclasses import dataclass
import math
from typing import Any, Callable

import numpy as np

from trainer.basalt.client import BasaltClient
from trainer.env.shm_bridge import ObservationBatch
from trainer.telemetry.duckdb_store import DuckDbTelemetryStore


class EurekaSandboxViolation(SecurityError if hasattr(__builtins__, "SecurityError") else ValueError):
    """Raised when candidate Eureka reward code violates the strict AST whitelist."""


_ALLOWED_BUILTINS: dict[str, Any] = {
    "min": min,
    "max": max,
    "abs": abs,
    "float": float,
    "int": int,
    "round": round,
    "sum": sum,
    "len": len,
}

_ALLOWED_MATH: dict[str, Any] = {
    "sqrt": math.sqrt,
    "tanh": math.tanh,
    "exp": math.exp,
    "log1p": math.log1p,
}

_ALLOWED_AST_NODES: tuple[type[ast.AST], ...] = (
    ast.Module,
    ast.FunctionDef,
    ast.arguments,
    ast.arg,
    ast.Return,
    ast.Assign,
    ast.AnnAssign,
    ast.AugAssign,
    ast.Expr,
    ast.If,
    ast.IfExp,
    ast.BinOp,
    ast.UnaryOp,
    ast.BoolOp,
    ast.Compare,
    ast.Call,
    ast.Constant,
    ast.Name,
    ast.Load,
    ast.Store,
    ast.Subscript,
    ast.Slice,
    ast.Tuple,
    ast.List,
    ast.Dict,
    ast.Add,
    ast.Sub,
    ast.Mult,
    ast.Div,
    ast.FloorDiv,
    ast.Mod,
    ast.Pow,
    ast.USub,
    ast.UAdd,
    ast.Not,
    ast.And,
    ast.Or,
    ast.Eq,
    ast.NotEq,
    ast.Lt,
    ast.LtE,
    ast.Gt,
    ast.GtE,
)

_FORBIDDEN_NAMES = {
    "__import__",
    "eval",
    "exec",
    "compile",
    "open",
    "getattr",
    "setattr",
    "delattr",
    "globals",
    "locals",
    "vars",
    "dir",
    "type",
    "object",
    "breakpoint",
    "input",
}


def obs_to_phi_features(obs: ObservationBatch) -> dict[str, float]:
    """Extracts safe scalar physics features from `ObservationBatch` for `potential_phi(feat)`."""
    return {
        "keep_hp_ratio": float(obs.glob[15]),
        "supply_ratio": float(obs.glob[18]),
        "supply_vel": float(obs.glob[20]),
        "accord_tiles": float(obs.yard[:, :, 7].sum()),
        "haste_col_buildings": float((obs.yard[4, :, 0] > 0.5).sum()),
        "rubble_tiles": float(obs.yard[:, :, 10].sum()),
        "carrion_threats": float(obs.lanes[:, :, 15].sum()),
        "enemy_front_pressure": float(obs.lanes[:, :4, 4].sum()),
        "expiring_belt_cards": float(obs.entities[:, 17].sum()),
    }


def compile_sandboxed_potential(source_code: str) -> Callable[[dict[str, float]], float]:
    """Parses, AST-whitelists, and compiles `def potential_phi(feat): -> float` with zero I/O or dunders."""
    try:
        tree = ast.parse(source_code, mode="exec")
    except SyntaxError as exc:
        raise EurekaSandboxViolation(f"Syntax error in candidate potential_phi: {exc}") from exc

    fn_defs = [n for n in tree.body if isinstance(n, ast.FunctionDef)]
    if len(tree.body) != 1 or len(fn_defs) != 1 or fn_defs[0].name != "potential_phi":
        raise EurekaSandboxViolation("Eureka source must contain exactly one top-level `def potential_phi(feat):`")

    for node in ast.walk(tree):
        if isinstance(node, ast.Attribute):
            # Allow ONLY `math.<safe_fn>` and `feat.get`
            if node.attr.startswith("_"):
                raise EurekaSandboxViolation(f"Dunder/private attribute forbidden: {node.attr}")
            if isinstance(node.value, ast.Name) and node.value.id == "math" and node.attr in _ALLOWED_MATH:
                continue
            if isinstance(node.value, ast.Name) and node.attr == "get":
                continue
            raise EurekaSandboxViolation(f"Forbidden attribute access: {ast.dump(node)}")

        if not isinstance(node, _ALLOWED_AST_NODES):
            raise EurekaSandboxViolation(f"Forbidden AST construct in Eureka sandbox: {type(node).__name__}")

        if isinstance(node, ast.Name):
            if node.id.startswith("__") or node.id in _FORBIDDEN_NAMES:
                raise EurekaSandboxViolation(f"Forbidden identifier in Eureka sandbox: {node.id}")

        if isinstance(node, ast.Call):
            if isinstance(node.func, ast.Name):
                if node.func.id not in _ALLOWED_BUILTINS:
                    raise EurekaSandboxViolation(f"Forbidden function call: {node.func.id}")
            elif isinstance(node.func, ast.Attribute):
                if not (
                    isinstance(node.func.value, ast.Name)
                    and (
                        (node.func.value.id == "math" and node.func.attr in _ALLOWED_MATH)
                        or node.func.attr == "get"
                    )
                ):
                    raise EurekaSandboxViolation(f"Forbidden method call: {ast.dump(node.func)}")
            else:
                raise EurekaSandboxViolation("Dynamic callable expressions are forbidden in Eureka sandbox")

    safe_globals: dict[str, Any] = {
        "__builtins__": dict(_ALLOWED_BUILTINS),
        "math": type("SafeMath", (), _ALLOWED_MATH)(),
    }
    safe_locals: dict[str, Any] = {}
    compiled = compile(tree, filename="<eureka_potential_phi>", mode="exec")
    exec(compiled, safe_globals, safe_locals)  # noqa: S102 - strictly AST-whitelisted above
    phi_fn = safe_locals["potential_phi"]

    def _wrapped(feat: dict[str, float]) -> float:
        val = float(phi_fn(feat))
        if not math.isfinite(val):
            return 0.0
        return val

    return _wrapped


@dataclass
class PotentialRewardShaper:
    """Bounded potential-based reward shaper: `r'_t = r_t + gamma * Phi(s_{t+1}) - Phi(s_t)`."""

    phi_fn: Callable[[dict[str, float]], float]
    phi_max: float = 0.5
    source_code: str = ""

    def phi(self, obs: ObservationBatch) -> float:
        raw = self.phi_fn(obs_to_phi_features(obs))
        return float(np.clip(raw, -self.phi_max, self.phi_max))

    def __call__(
        self,
        obs_t: ObservationBatch,
        obs_next: ObservationBatch,
        raw_reward: float,
        gamma: float = 0.99,
    ) -> float:
        # Terminal states have Phi(s_terminal) = 0 to preserve episodic policy invariance cleanly
        phi_t = self.phi(obs_t)
        phi_next = 0.0 if obs_next.done else self.phi(obs_next)
        return float(raw_reward + gamma * phi_next - phi_t)


DEFAULT_EUREKA_POTENTIAL_SRC = """def potential_phi(feat):
    synergy = 0.08 * min(6.0, feat["accord_tiles"]) + 0.06 * min(4.0, feat["haste_col_buildings"])
    safety = 0.15 * feat["keep_hp_ratio"] - 0.05 * min(4.0, feat["carrion_threats"]) - 0.03 * feat["rubble_tiles"]
    tempo = 0.05 * feat["supply_vel"] - 0.04 * feat["expiring_belt_cards"]
    return max(-0.45, min(0.45, synergy + safety + tempo))
"""


class EurekaScientist:
    """Evolves potential-based reward shaping functions from DuckDB failure modes."""

    def __init__(self, store: DuckDbTelemetryStore, client: BasaltClient | None = None, phi_max: float = 0.5) -> None:
        self.store = store
        self.client = client
        self.phi_max = phi_max

    def synthesize_shaper(self) -> PotentialRewardShaper:
        summary = self.store.query_failure_summary()
        candidate_src = DEFAULT_EUREKA_POTENTIAL_SRC

        if self.client is not None and summary.get("total_episodes", 0) > 0:
            prompt = (
                "Write ONLY a single Python function `def potential_phi(feat):` returning a float in [-0.45, 0.45]. "
                "Allowed keys in `feat`: keep_hp_ratio, supply_ratio, supply_vel, accord_tiles, haste_col_buildings, "
                "rubble_tiles, carrion_threats, enemy_front_pressure, expiring_belt_cards. "
                "No imports, no loops, no attributes except math.sqrt/tanh/exp/log1p.\n"
                f"Failure summary: {summary}"
            )
            try:
                comp = self.client.chat_complete_sync(
                    [{"role": "user", "content": prompt}],
                    reasoning_effort="high",
                    max_tokens=512,
                )
                code = comp.content.strip()
                if "```" in code:
                    parts = code.split("```")
                    code = parts[1].removeprefix("python").strip() if len(parts) > 1 else code
                fn = compile_sandboxed_potential(code)
                return PotentialRewardShaper(phi_fn=fn, phi_max=self.phi_max, source_code=code)
            except Exception:
                candidate_src = DEFAULT_EUREKA_POTENTIAL_SRC

        fn = compile_sandboxed_potential(candidate_src)
        return PotentialRewardShaper(phi_fn=fn, phi_max=self.phi_max, source_code=candidate_src)
