"""Prioritized Trajectory Replay Buffer for Gumbel Stochastic MuZero + BC/DAgger Warm-Start."""

from __future__ import annotations

from dataclasses import dataclass, field
import numpy as np

from trainer.env.shm_bridge import ObservationBatch


@dataclass
class TransitionStep:
    obs: ObservationBatch
    verb: int
    src: int
    tgt: int
    reward: float
    done: bool
    behavior_log_prob: float
    root_value: float
    keep_hp: float = 100.0
    clear_time_sec: float = 30.0
    candidate_actions: list[tuple[int, int, int]] = field(default_factory=list)
    improved_policy: np.ndarray | None = None
    is_expert_demo: bool = False


@dataclass
class TrajectoryEpisode:
    run_id: str
    seed: int
    trial_level: int
    victory: bool
    keep_hp_final: float
    clear_time_sec: float
    steps: list[TransitionStep]


class PrioritizedTrajectoryReplay:
    """PER buffer over complete episodes supporting K-step MuZero unrolls, Retrace, UPGO & Reanalyse."""

    def __init__(self, capacity_episodes: int = 512, alpha: float = 0.6, beta: float = 0.4) -> None:
        self.capacity_episodes = max(8, int(capacity_episodes))
        self.alpha = float(alpha)
        self.beta = float(beta)
        self.episodes: list[TrajectoryEpisode] = []
        self._step_index: list[tuple[int, int]] = []
        self._priorities: list[float] = []

    @property
    def num_episodes(self) -> int:
        return len(self.episodes)

    @property
    def num_steps(self) -> int:
        return len(self._step_index)

    def add_episode(self, ep: TrajectoryEpisode) -> None:
        if not ep.steps:
            return
        if len(self.episodes) >= self.capacity_episodes:
            self.episodes.pop(0)
            self._rebuild_index()
            start_ep_idx = len(self.episodes)
            self.episodes.append(ep)
        else:
            start_ep_idx = len(self.episodes)
            self.episodes.append(ep)

        outcome = 1.0 if ep.victory else 0.0
        for s_idx, st in enumerate(ep.steps):
            td_err = abs(outcome - st.root_value) + (0.25 if st.is_expert_demo else 0.05)
            self._step_index.append((start_ep_idx, s_idx))
            self._priorities.append(float(max(1e-4, td_err)))

    def _rebuild_index(self) -> None:
        self._step_index.clear()
        self._priorities.clear()
        for e_idx, ep in enumerate(self.episodes):
            outcome = 1.0 if ep.victory else 0.0
            for s_idx, st in enumerate(ep.steps):
                td_err = abs(outcome - st.root_value) + (0.25 if st.is_expert_demo else 0.05)
                self._step_index.append((e_idx, s_idx))
                self._priorities.append(float(max(1e-4, td_err)))

    def update_priorities(self, flat_indices: list[int], td_errors: np.ndarray) -> None:
        for idx, err in zip(flat_indices, td_errors.tolist()):
            if 0 <= idx < len(self._priorities):
                self._priorities[idx] = float(max(1e-4, abs(err) + 1e-3))

    def sample_unrolls(
        self,
        batch_size: int,
        unroll_steps: int = 3,
        rng: np.random.Generator | None = None,
    ) -> tuple[list[tuple[TrajectoryEpisode, int, list[TransitionStep]]], list[int], np.ndarray]:
        if not self._step_index:
            raise ValueError("Replay buffer is empty")
        gen = rng or np.random.default_rng()
        prios = np.asarray(self._priorities, dtype=np.float64) ** self.alpha
        probs = prios / np.sum(prios)

        n_total = len(self._step_index)
        replace = n_total < batch_size
        chosen_flat = gen.choice(n_total, size=batch_size, replace=replace, p=probs).tolist()

        weights = (n_total * probs[chosen_flat]) ** (-self.beta)
        weights = (weights / np.max(weights)).astype(np.float32)

        samples: list[tuple[TrajectoryEpisode, int, list[TransitionStep]]] = []
        for flat_idx in chosen_flat:
            ep_idx, st_idx = self._step_index[flat_idx]
            ep = self.episodes[ep_idx]
            window: list[TransitionStep] = []
            for k in range(unroll_steps + 1):
                cur = min(len(ep.steps) - 1, st_idx + k)
                window.append(ep.steps[cur])
            samples.append((ep, st_idx, window))
        return samples, chosen_flat, weights
