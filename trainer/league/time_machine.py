"""`RunSave` Counterfactual Time-Machine (`time_machine.py`).

Stores high-regret fight snapshots inside `CatMenu_AI_Vault/ai_forks/` (`SaveRealm.AiIsolated`)
and rewinds lost fights under an **8x Gumbel search simulation budget** to synthesize winning
counterfactual trajectories for `PrioritizedTrajectoryReplay`.
"""

from __future__ import annotations

import copy
from dataclasses import dataclass
import json
import os
from pathlib import Path
import tempfile
import time
from typing import Any

from trainer.env.synthetic_pe_env import SimState, SyntheticProcessionEnv
from trainer.muzero.gumbel_mcts import GumbelMuZeroPlanner, GumbelSearchConfig
from trainer.muzero.replay_buffer import TrajectoryEpisode, TransitionStep
from trainer.muzero.world_model import MuZeroWorldModel


@dataclass
class ForkSnapshot:
    fork_id: str
    seed: int
    trial_level: int
    stacked_conditions: int
    regret_score: float
    saved_state: SimState
    fork_json_path: str


@dataclass
class TimeMachineRecovery:
    fork_id: str
    base_budget: int
    amplified_budget: int
    recovered_victory: bool
    keep_hp_final: float
    episode: TrajectoryEpisode


class CounterfactualTimeMachine:
    """Rewinds high-regret lost fights from `CatMenu_AI_Vault/ai_forks/` under 8x Gumbel MCTS budget."""

    SEARCH_MULTIPLIER = 8

    def __init__(self, vault_dir: str | Path, model: MuZeroWorldModel | None = None, base_sims: int = 8) -> None:
        self.vault_dir = Path(vault_dir)
        self.forks_dir = self.vault_dir / "ai_forks"
        self.forks_dir.mkdir(parents=True, exist_ok=True)
        self.model = model or MuZeroWorldModel()
        self.base_sims = max(4, int(base_sims))
        self._snapshots: dict[str, ForkSnapshot] = {}

    def archive_high_regret_fork(
        self,
        fork_id: str,
        env: SyntheticProcessionEnv,
        regret_score: float,
    ) -> ForkSnapshot:
        state_copy = copy.deepcopy(env.state)
        state_copy.done = False
        state_copy.victory = False

        fork_path = self.forks_dir / f"{fork_id}.json"
        meta = {
            "forkId": fork_id,
            "saveRealm": "AiIsolated",
            "seed": state_copy.seed,
            "trialLevel": state_copy.trial_level,
            "stackedConditions": state_copy.stacked_conditions,
            "keepHp": state_copy.keep_hp,
            "supply": state_copy.supply,
            "tick": state_copy.tick,
            "regretScore": round(float(regret_score), 4),
            "createdTs": time.time(),
        }
        fd, tmp_name = tempfile.mkstemp(dir=str(self.forks_dir), prefix=".fork_", suffix=".tmp")
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                json.dump(meta, fh, indent=2)
            if not os.path.islink(tmp_name):
                os.replace(tmp_name, fork_path)
        finally:
            if os.path.exists(tmp_name) and not os.path.islink(tmp_name):
                os.unlink(tmp_name)

        snap = ForkSnapshot(
            fork_id=fork_id,
            seed=state_copy.seed,
            trial_level=state_copy.trial_level,
            stacked_conditions=state_copy.stacked_conditions,
            regret_score=float(regret_score),
            saved_state=state_copy,
            fork_json_path=str(fork_path),
        )
        self._snapshots[fork_id] = snap
        return snap

    def rewind_and_resolve(self, fork_id: str, max_recovery_steps: int = 20) -> TimeMachineRecovery:
        if fork_id not in self._snapshots:
            raise KeyError(f"Unknown AI Vault fork snapshot: {fork_id}")
        snap = self._snapshots[fork_id]

        amplified_sims = self.base_sims * self.SEARCH_MULTIPLIER
        planner = GumbelMuZeroPlanner(
            self.model,
            GumbelSearchConfig(
                combat_simulations=amplified_sims,
                campaign_simulations=amplified_sims,
                hybrid_exact_fork=True,
            ),
        )

        env = SyntheticProcessionEnv(
            seed=snap.seed,
            trial_level=snap.trial_level,
            max_ticks=snap.saved_state.tick + max_recovery_steps,
        )
        env.state = copy.deepcopy(snap.saved_state)
        obs = env.observe()
        h_state = self.model.backbone.init_hidden(1)

        steps: list[TransitionStep] = []
        for idx in range(max_recovery_steps):
            if env.state.done:
                break
            res = planner.search(obs, h_prev=h_state, env_for_fork=env, seed=snap.seed + idx * 13)
            h_state = res.next_hidden
            chosen_i = res.candidates.index(res.chosen)
            beh_lp = float(max(-12.0, float(res.improved_policy[chosen_i])))
            next_obs, r, done, _ = env.step(res.chosen.verb, res.chosen.src, res.chosen.tgt)
            steps.append(
                TransitionStep(
                    obs=obs,
                    verb=res.chosen.verb,
                    src=res.chosen.src,
                    tgt=res.chosen.tgt,
                    reward=r,
                    done=done,
                    behavior_log_prob=beh_lp,
                    root_value=res.root_v_fight,
                    keep_hp=env.state.keep_hp,
                    candidate_actions=[(c.verb, c.src, c.tgt) for c in res.candidates],
                    improved_policy=res.improved_policy,
                )
            )
            obs = next_obs

        ep = TrajectoryEpisode(
            run_id=f"tm_{fork_id}",
            seed=snap.seed,
            trial_level=snap.trial_level,
            victory=env.state.victory,
            keep_hp_final=env.state.keep_hp,
            clear_time_sec=float(len(steps) * 1.5),
            steps=steps,
        )
        return TimeMachineRecovery(
            fork_id=fork_id,
            base_budget=self.base_sims,
            amplified_budget=amplified_sims,
            recovered_victory=env.state.victory,
            keep_hp_final=env.state.keep_hp,
            episode=ep,
        )
