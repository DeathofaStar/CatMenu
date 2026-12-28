"""Basalt v0.7+ Multi-Model Blackwell Engine & 4 Meta-RL Co-Processor Loops."""

from __future__ import annotations

import importlib
from typing import Any

_EXPORTS: dict[str, str] = {
    "BasaltClient": "trainer.basalt.client",
    "BasaltClientConfig": "trainer.basalt.client",
    "BasaltCompletion": "trainer.basalt.client",
    "BasaltModelRegistry": "trainer.basalt.model_registry",
    "BasaltPackEntry": "trainer.basalt.fish_discovery",
    "BasaltSchemaGrammarError": "trainer.basalt.schema_guard",
    "BlunderPostmortemAnalyzer": "trainer.basalt.postmortem",
    "EurekaSandboxViolation": "trainer.basalt.eureka_scientist",
    "EurekaScientist": "trainer.basalt.eureka_scientist",
    "MacroPlanner": "trainer.basalt.macro_planner",
    "MacroThesis": "trainer.basalt.macro_planner",
    "MechanicsCompiler": "trainer.basalt.mechanics_compiler",
    "MechanicsIrRecord": "trainer.basalt.mechanics_compiler",
    "PotentialRewardShaper": "trainer.basalt.eureka_scientist",
    "compile_sandboxed_potential": "trainer.basalt.eureka_scientist",
    "discover_basalt_from_fish": "trainer.basalt.fish_discovery",
    "validate_basalt_json_schema": "trainer.basalt.schema_guard",
}

__all__ = list(_EXPORTS)


def __getattr__(name: str) -> Any:
    target = _EXPORTS.get(name)
    if target is not None:
        mod = importlib.import_module(target)
        return getattr(mod, name)
    raise AttributeError(f"module {__name__!r} has no attribute {name!r}")
