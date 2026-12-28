"""Gumbel Stochastic MuZero / EfficientZero-V2 World Model, Planner, Replay & Learner."""

from __future__ import annotations

import importlib
from typing import Any

_EXPORTS: dict[str, str] = {
    "CompositeAction": "trainer.muzero.gumbel_mcts",
    "GumbelMuZeroPlanner": "trainer.muzero.gumbel_mcts",
    "GumbelSearchConfig": "trainer.muzero.gumbel_mcts",
    "GumbelSearchResult": "trainer.muzero.gumbel_mcts",
    "LearnerConfig": "trainer.muzero.learner",
    "MuZeroLearner": "trainer.muzero.learner",
    "MuZeroWorldModel": "trainer.muzero.world_model",
    "PrioritizedTrajectoryReplay": "trainer.muzero.replay_buffer",
    "SteeringDirective": "trainer.muzero.gumbel_mcts",
    "TrajectoryEpisode": "trainer.muzero.replay_buffer",
    "TransitionStep": "trainer.muzero.replay_buffer",
    "VQChanceCodebook": "trainer.muzero.world_model",
    "WorldModelConfig": "trainer.muzero.world_model",
    "compute_retrace_targets": "trainer.muzero.learner",
    "compute_upgo_targets": "trainer.muzero.learner",
    "enumerate_legal_actions": "trainer.muzero.gumbel_mcts",
}

__all__ = list(_EXPORTS)


def __getattr__(name: str) -> Any:
    target = _EXPORTS.get(name)
    if target is not None:
        mod = importlib.import_module(target)
        return getattr(mod, name)
    raise AttributeError(f"module {__name__!r} has no attribute {name!r}")
