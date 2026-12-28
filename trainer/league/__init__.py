"""AlphaStar PFSP Gauntlet Ghost League, ACCEL Regret Curriculum & RunSave Time-Machine."""

from __future__ import annotations

import importlib
from typing import Any

_EXPORTS: dict[str, str] = {
    "AccelRegretCurriculum": "trainer.league.accel_curriculum",
    "CounterfactualTimeMachine": "trainer.league.time_machine",
    "ForkSnapshot": "trainer.league.time_machine",
    "GauntletGhostSnapshot": "trainer.league.pfsp_league",
    "LevelDescriptor": "trainer.league.accel_curriculum",
    "PfspGhostLeague": "trainer.league.pfsp_league",
    "TimeMachineRecovery": "trainer.league.time_machine",
    "pfsp_hard_weight": "trainer.league.pfsp_league",
    "run_batch_benchmark": "trainer.league.accel_curriculum",
}

__all__ = list(_EXPORTS)


def __getattr__(name: str) -> Any:
    target = _EXPORTS.get(name)
    if target is not None:
        mod = importlib.import_module(target)
        return getattr(mod, name)
    raise AttributeError(f"module {__name__!r} has no attribute {name!r}")
