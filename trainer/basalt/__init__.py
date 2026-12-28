"""Basalt v0.7+ Multi-Model Blackwell Engine & 4 Meta-RL Co-Processor Loops."""

from trainer.basalt.client import BasaltClient, BasaltClientConfig, BasaltCompletion
from trainer.basalt.eureka_scientist import (
    EurekaSandboxViolation,
    EurekaScientist,
    PotentialRewardShaper,
    compile_sandboxed_potential,
)
from trainer.basalt.fish_discovery import BasaltPackEntry, discover_basalt_from_fish
from trainer.basalt.macro_planner import MacroPlanner, MacroThesis
from trainer.basalt.mechanics_compiler import MechanicsCompiler, MechanicsIrRecord
from trainer.basalt.model_registry import BasaltModelRegistry
from trainer.basalt.postmortem import BlunderPostmortemAnalyzer
from trainer.basalt.schema_guard import BasaltSchemaGrammarError, validate_basalt_json_schema

__all__ = [
    "BasaltClient",
    "BasaltClientConfig",
    "BasaltCompletion",
    "BasaltModelRegistry",
    "BasaltPackEntry",
    "BasaltSchemaGrammarError",
    "BlunderPostmortemAnalyzer",
    "EurekaSandboxViolation",
    "EurekaScientist",
    "MacroPlanner",
    "MacroThesis",
    "MechanicsCompiler",
    "MechanicsIrRecord",
    "PotentialRewardShaper",
    "compile_sandboxed_potential",
    "discover_basalt_from_fish",
    "validate_basalt_json_schema",
]
