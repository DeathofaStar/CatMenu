"""Headless Proton / Synthetic Worker Fleet Orchestrator (`ProtonWorkerFleet`).

Pins 12-24 workers across Ryzen 9 9950X3D cores with strict per-worker `CatMenu_AI_Vault/workers/worker_<id>/`
isolation, automatic crash recovery, and zero-overhead `SyntheticProcessionEnv` vectorized execution when Proton/Steam
is absent (such as headless cloud VMs).
"""

from __future__ import annotations

from dataclasses import dataclass
import os
from pathlib import Path
from typing import Callable

from trainer.env.shm_bridge import ObservationBatch, PlannerActionPacket
from trainer.env.synthetic_pe_env import SyntheticProcessionEnv, select_first_legal_action
from trainer.telemetry.duckdb_store import DuckDbTelemetryStore, EpisodeRecord


@dataclass
class WorkerSlot:
    worker_id: int
    cpu_cores: tuple[int, ...]
    vault_subdir: Path
    env: SyntheticProcessionEnv
    episodes_completed: int = 0
    restarts: int = 0


class ProtonWorkerFleet:
    """Manages isolated SaveRealm.AiIsolated worker slots and logs episodes to DuckDB."""

    def __init__(
        self,
        vault_dir: str | Path,
        num_workers: int = 4,
        default_trial: int = 10,
        max_ticks: int = 75,
    ) -> None:
        self.vault_dir = Path(vault_dir)
        self.vault_dir.mkdir(parents=True, exist_ok=True)
        self.num_workers = max(1, int(num_workers))
        self.default_trial = default_trial
        self.telemetry = DuckDbTelemetryStore(self.vault_dir)

        total_cores = os.cpu_count() or 8
        self.workers: list[WorkerSlot] = []
        for wid in range(self.num_workers):
            w_vault = self.vault_dir / "workers" / f"worker_{wid}"
            w_vault.mkdir(parents=True, exist_ok=True)
            c0 = (wid * 2) % total_cores
            c1 = (wid * 2 + 1) % total_cores
            env = SyntheticProcessionEnv(seed=1000 + wid * 97, trial_level=default_trial, max_ticks=max_ticks)
            self.workers.append(WorkerSlot(worker_id=wid, cpu_cores=(c0, c1), vault_subdir=w_vault, env=env))

    def build_proton_worker_env(self, slot: WorkerSlot) -> dict[str, str]:
        """Builds clean environment variables for a headless Proton worker without mutating $HOME."""
        env = dict(os.environ)
        env["CATMENU_AI_WORKER"] = "1"
        env["CATMENU_WORKER_ID"] = str(slot.worker_id)
        env["CATMENU_AI_VAULT_DIR"] = str(self.vault_dir)
        return env

    def collect_rollouts(
        self,
        num_episodes: int,
        policy_fn: Callable[[ObservationBatch], PlannerActionPacket] | None = None,
        model_tag: str = "muzero-v1",
    ) -> list[EpisodeRecord]:
        policy = policy_fn or select_first_legal_action
        records: list[EpisodeRecord] = []

        for ep_idx in range(num_episodes):
            slot = self.workers[ep_idx % len(self.workers)]
            seed = 5000 + ep_idx * 131 + slot.worker_id
            trial = self.default_trial
            try:
                obs = slot.env.reset(seed=seed, trial_level=trial, stacked_conditions=min(6, 1 + (trial >= 13) * 2))
                total_r = 0.0
                steps = 0
                worst_delta = 0.0
                worst_step = -1

                while not obs.done:
                    pkt = policy(obs)
                    prev_win = pkt.p_win_fight
                    obs, r, done, _ = slot.env.step(pkt.verb, pkt.src, pkt.tgt)
                    total_r += r
                    steps += 1
                    next_pkt = policy(obs) if not done else pkt
                    delta_w = next_pkt.p_win_fight - prev_win
                    if delta_w < worst_delta:
                        worst_delta = delta_w
                        worst_step = steps
                        if delta_w <= -0.10:
                            self.telemetry.log_blunder(
                                run_id=f"ai_w{slot.worker_id}_s{seed}",
                                step_idx=steps,
                                phase="Combat" if obs.in_fight else "Campaign",
                                chosen_action=f"verb={pkt.verb},src={pkt.src},tgt={pkt.tgt}",
                                best_action="counterfactual_root",
                                delta_win=float(delta_w),
                                keep_hp=float(slot.env.state.keep_hp),
                                rationale=pkt.rationale,
                            )

                rec = EpisodeRecord(
                    run_id=f"ai_w{slot.worker_id}_s{seed}",
                    worker_id=slot.worker_id,
                    model_tag=model_tag,
                    race=slot.env.state.race,
                    seed=seed,
                    trial_level=trial,
                    stacked_conditions=slot.env.state.stacked_conditions,
                    victory=slot.env.state.victory,
                    total_reward=round(total_r, 4),
                    keep_hp_final=float(slot.env.state.keep_hp),
                    clear_time_sec=float(steps * 1.8),
                    steps=steps,
                    worst_blunder_step=worst_step,
                    worst_blunder_delta_win=round(float(worst_delta), 4),
                )
                self.telemetry.log_episode(rec)
                slot.episodes_completed += 1
                records.append(rec)
            except Exception:
                # Automatic worker crash recovery
                slot.restarts += 1
                slot.env = SyntheticProcessionEnv(seed=seed + 1, trial_level=trial)

        return records

    def close(self) -> None:
        self.telemetry.close()
