"""Gumbel Stochastic MuZero Learner: Retrace(lambda), AlphaStar UPGO, Reanalyse & Vault Logging."""

from __future__ import annotations

import argparse
import copy
from dataclasses import dataclass
import json
import os
from pathlib import Path
import shutil
import tempfile
import time
from typing import Any
import uuid

import numpy as np
import torch
import torch.nn.functional as F

from trainer.env.shm_bridge import (
    CognitiveTelemetryChannel,
    ObservationBatch,
    ShmRingBridge,
    UNTARGETED_INDEX,
    YARD_TARGETS,
)
from trainer.env.synthetic_pe_env import (
    PHASE_COMBAT,
    VERB_PLACE_BUILDING,
    VERB_PLACE_WALL,
    VERB_PLAY_CARD,
    SyntheticProcessionEnv,
)
from trainer.models.backbone import BackboneConfig, obs_batch_to_tensors
from trainer.muzero.gumbel_mcts import (
    GumbelMuZeroPlanner,
    GumbelSearchConfig,
    SteeringDirective,
    describe_composite_action,
)
from trainer.muzero.replay_buffer import (
    PrioritizedTrajectoryReplay,
    TrajectoryEpisode,
    TransitionStep,
)
from trainer.muzero.world_model import MuZeroWorldModel, WorldModelConfig
from trainer.telemetry.duckdb_store import DuckDbTelemetryStore, EpisodeRecord


@dataclass
class LearnerConfig:
    d_model: int = 128
    lr: float = 3e-4
    weight_decay: float = 1e-4
    batch_size: int = 8
    unroll_steps: int = 3
    discount: float = 0.99
    retrace_lambda: float = 0.95
    upgo_weight: float = 0.5
    ssl_weight: float = 0.5
    vq_weight: float = 0.5
    entropy_weight: float = 0.01
    grad_clip_norm: float = 5.0
    combat_sims: int = 12
    campaign_sims: int = 16


def compute_retrace_targets(
    rewards: np.ndarray,
    dones: np.ndarray,
    values: np.ndarray,
    q_taken: np.ndarray,
    target_log_probs: np.ndarray,
    behavior_log_probs: np.ndarray,
    bootstrap_value: float = 0.0,
    gamma: float = 0.99,
    lam: float = 0.95,
) -> np.ndarray:
    """Exact Retrace(lambda) off-policy value estimator (Munos et al., 2016)."""
    t_len = len(rewards)
    targets = np.zeros(t_len, dtype=np.float32)
    ratios = np.exp(np.clip(target_log_probs - behavior_log_probs, -10.0, 10.0))
    c_trace = lam * np.minimum(1.0, ratios)

    next_v = float(bootstrap_value)
    next_q_ret = float(bootstrap_value)
    next_q = float(bootstrap_value)
    next_c = 1.0

    for t in range(t_len - 1, -1, -1):
        non_term = 0.0 if dones[t] else 1.0
        if t == t_len - 1:
            q_ret = float(rewards[t]) + gamma * non_term * next_v
        else:
            q_ret = float(rewards[t]) + gamma * non_term * (next_v + next_c * (next_q_ret - next_q))
        targets[t] = q_ret
        next_v = float(values[t])
        next_q = float(q_taken[t])
        next_q_ret = q_ret
        next_c = float(c_trace[t])
    return targets


def compute_upgo_targets(
    rewards: np.ndarray,
    dones: np.ndarray,
    values: np.ndarray,
    q_taken: np.ndarray,
    bootstrap_value: float = 0.0,
    gamma: float = 0.99,
) -> np.ndarray:
    """Exact AlphaStar UPGO (Upgoing Policy Gradient) return estimator (Vinyals et al., 2019)."""
    t_len = len(rewards)
    upgo = np.zeros(t_len, dtype=np.float32)
    next_upgo = float(bootstrap_value)
    next_v = float(bootstrap_value)
    next_q = float(bootstrap_value)

    for t in range(t_len - 1, -1, -1):
        non_term = 0.0 if dones[t] else 1.0
        if t < t_len - 1 and next_q >= next_v:
            cont = next_upgo
        else:
            cont = next_v
        g_t = float(rewards[t]) + gamma * non_term * cont
        upgo[t] = g_t
        next_upgo = g_t
        next_v = float(values[t])
        next_q = float(q_taken[t])
    return upgo


def heuristic_expert_action(obs: ObservationBatch) -> tuple[int, int, int]:
    """Python mirror of `HeuristicPilot.cs` scoring Accord neighbors, Permanent Haste col=4, and Belt expiry."""
    # Urgent expiring belt card (<1.8s) or affordable spell
    if obs.verb_mask[VERB_PLAY_CARD] > 0:
        srcs = np.flatnonzero(obs.src_mask[VERB_PLAY_CARD] > 0)
        if len(srcs) > 0:
            # Prefer expiring card
            best_s = max(srcs.tolist(), key=lambda s: float(obs.entities[s, 17] * 5.0 - obs.entities[s, 16]))
            tgts = np.flatnonzero(obs.tgt_mask[VERB_PLAY_CARD] > 0)
            if len(tgts) > 0:
                if 72 in tgts or 73 in tgts or 74 in tgts or 75 in tgts:
                    lane_pressures = [float(obs.lanes[l, :, 4].sum() + obs.lanes[l, :, 15].sum() * 3.0) for l in range(4)]
                    best_lane = int(np.argmax(lane_pressures))
                    cand_t = 72 + best_lane
                    if obs.tgt_mask[VERB_PLAY_CARD, cand_t] > 0:
                        return VERB_PLAY_CARD, int(best_s), cand_t
                return VERB_PLAY_CARD, int(best_s), int(tgts[0])

    # Combinatorial Yard placement scoring Permanent Haste col=4 + adjacent buildings
    if obs.verb_mask[VERB_PLACE_BUILDING] > 0:
        best_score = -1e9
        best_tuple: tuple[int, int, int] | None = None
        for s in np.flatnonzero(obs.src_mask[VERB_PLACE_BUILDING] > 0).tolist():
            valid_tiles = np.flatnonzero((obs.src_yard_mask[s] > 0) & (obs.tgt_mask[VERB_PLACE_BUILDING, :YARD_TARGETS] > 0))
            for flat in valid_tiles.tolist():
                x, y = flat % 12, flat // 12
                score = 2.5 if x == 4 else 0.0
                score += 1.0 if x <= 4 else 0.0
                for nx, ny in ((x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1)):
                    if 0 <= nx < 12 and 0 <= ny < 6 and obs.yard[nx, ny, 0] > 0.5:
                        score += 1.8
                if score > best_score:
                    best_score = score
                    best_tuple = (VERB_PLACE_BUILDING, int(s), int(flat))
        if best_tuple is not None:
            return best_tuple

    # Shield Carrion Walker lanes with walls
    if obs.verb_mask[VERB_PLACE_WALL] > 0:
        carrion_lanes = [l for l in range(4) if float(obs.lanes[l, :, 15].sum()) > 0.5]
        if carrion_lanes:
            srcs = np.flatnonzero(obs.src_mask[VERB_PLACE_WALL] > 0)
            y_row = min(5, carrion_lanes[0] * 2)
            for x in range(10, 5, -1):
                flat = y_row * 12 + x
                if obs.tgt_mask[VERB_PLACE_WALL, flat] > 0 and len(srcs) > 0:
                    return VERB_PLACE_WALL, int(srcs[0]), flat

    legal_verbs = np.flatnonzero(obs.verb_mask > 0)
    v = int(legal_verbs[-1]) if len(legal_verbs) > 0 else 0
    legal_srcs = np.flatnonzero(obs.src_mask[v] > 0)
    s = int(legal_srcs[0]) if len(legal_srcs) > 0 else 0
    legal_tgts = np.flatnonzero(obs.tgt_mask[v] > 0)
    t = int(legal_tgts[0]) if len(legal_tgts) > 0 else UNTARGETED_INDEX
    return v, s, t


class MuZeroLearner:
    """Self-learning trainer running strictly inside `CatMenu_AI_Vault/` (SaveRealm.AiIsolated)."""

    def __init__(
        self,
        vault_dir: str | Path,
        cfg: LearnerConfig | None = None,
        device: torch.device | str = "cpu",
    ) -> None:
        self.vault_dir = Path(vault_dir)
        self.vault_dir.mkdir(parents=True, exist_ok=True)
        (self.vault_dir / "checkpoints").mkdir(parents=True, exist_ok=True)
        (self.vault_dir / "workers").mkdir(parents=True, exist_ok=True)
        self.chronicle_path = self.vault_dir / "ai_chronicle.jsonl"

        self.cfg = cfg or LearnerConfig()
        self.device = torch.device(device)

        wm_cfg = WorldModelConfig(backbone=BackboneConfig(d_model=self.cfg.d_model))
        self.model = MuZeroWorldModel(wm_cfg).to(self.device)
        self.planner = GumbelMuZeroPlanner(
            self.model,
            GumbelSearchConfig(
                combat_simulations=self.cfg.combat_sims,
                campaign_simulations=self.cfg.campaign_sims,
            ),
            device=self.device,
        )
        self.optimizer = torch.optim.AdamW(
            self.model.parameters(), lr=self.cfg.lr, weight_decay=self.cfg.weight_decay
        )
        self.replay = PrioritizedTrajectoryReplay(capacity_episodes=256)
        self.telemetry = DuckDbTelemetryStore(self.vault_dir)
        self.cog_channel = CognitiveTelemetryChannel("0", shm_dir=self.vault_dir / "ipc")
        self.step_count = 0

    def warmstart_from_heuristic(self, num_episodes: int = 4, max_ticks: int = 35, seed_base: int = 100) -> int:
        """Collects expert trajectories from `heuristic_expert_action` for BC/DAgger warm-start."""
        added_steps = 0
        for ep_i in range(num_episodes):
            env = SyntheticProcessionEnv(seed=seed_base + ep_i, trial_level=10, max_ticks=max_ticks)
            obs = env.reset(seed=seed_base + ep_i, trial_level=10)
            steps: list[TransitionStep] = []
            while not env.state.done:
                v, s, t = heuristic_expert_action(obs)
                next_obs, r, done, _ = env.step(v, s, t)
                steps.append(
                    TransitionStep(
                        obs=obs,
                        verb=v,
                        src=s,
                        tgt=t,
                        reward=r,
                        done=done,
                        behavior_log_prob=0.0,
                        root_value=0.65,
                        keep_hp=env.state.keep_hp,
                        clear_time_sec=float(env.state.tick * 1.5),
                        candidate_actions=[(v, s, t)],
                        improved_policy=np.array([1.0], dtype=np.float32),
                        is_expert_demo=True,
                    )
                )
                obs = next_obs
            ep = TrajectoryEpisode(
                run_id=f"demo_{seed_base + ep_i}_{uuid.uuid4().hex[:6]}",
                seed=seed_base + ep_i,
                trial_level=10,
                victory=env.state.victory,
                keep_hp_final=env.state.keep_hp,
                clear_time_sec=float(env.state.tick * 1.5),
                steps=steps,
            )
            self.replay.add_episode(ep)
            added_steps += len(steps)
        return added_steps

    def collect_self_play_episode(
        self,
        seed: int = 42,
        trial_level: int = 10,
        max_ticks: int = 40,
        reward_shaper: Any | None = None,
    ) -> TrajectoryEpisode:
        env = SyntheticProcessionEnv(seed=seed, trial_level=trial_level, max_ticks=max_ticks)
        obs = env.reset(seed=seed, trial_level=trial_level)
        h_state = self.model.backbone.init_hidden(1, self.device)
        steps: list[TransitionStep] = []
        run_id = f"ai_{seed}_t{trial_level}_{uuid.uuid4().hex[:6]}"

        worst_blunder_step = -1
        worst_blunder_delta = 0.0
        prev_v_fight = 0.5
        t0 = time.monotonic()

        while not env.state.done:
            res = self.planner.search(obs, h_prev=h_state, env_for_fork=env, seed=seed + len(steps))
            h_state = res.next_hidden

            chosen_idx = res.candidates.index(res.chosen)
            beh_lp = float(np.log(max(1e-6, float(res.improved_policy[chosen_idx]))))

            next_obs, raw_r, done, _ = env.step(res.chosen.verb, res.chosen.src, res.chosen.tgt)
            shaped_r = float(raw_r)
            if reward_shaper is not None:
                shaped_r = float(reward_shaper(obs, next_obs, raw_r, self.cfg.discount))

            delta_win = res.root_v_fight - prev_v_fight
            if len(steps) > 0 and delta_win < worst_blunder_delta:
                worst_blunder_delta = delta_win
                worst_blunder_step = len(steps)
                if delta_win <= -0.10:
                    best_alt = res.candidates[int(np.argmax(res.completed_q))].label
                    self.telemetry.log_blunder(
                        run_id=run_id,
                        step_idx=len(steps),
                        phase="Combat" if obs.in_fight else "Campaign",
                        chosen_action=res.chosen.label,
                        best_action=best_alt,
                        delta_win=delta_win,
                        keep_hp=env.state.keep_hp,
                        rationale=res.rationale,
                    )
            prev_v_fight = res.root_v_fight

            steps.append(
                TransitionStep(
                    obs=obs,
                    verb=res.chosen.verb,
                    src=res.chosen.src,
                    tgt=res.chosen.tgt,
                    reward=shaped_r,
                    done=done,
                    behavior_log_prob=beh_lp,
                    root_value=res.root_v_fight,
                    keep_hp=env.state.keep_hp,
                    clear_time_sec=float(env.state.tick * 1.5),
                    candidate_actions=[(c.verb, c.src, c.tgt) for c in res.candidates],
                    improved_policy=res.improved_policy,
                )
            )
            self._publish_live_frame(run_id, env, obs, res)
            obs = next_obs

        elapsed = max(0.01, time.monotonic() - t0)
        ep = TrajectoryEpisode(
            run_id=run_id,
            seed=seed,
            trial_level=trial_level,
            victory=env.state.victory,
            keep_hp_final=env.state.keep_hp,
            clear_time_sec=round(elapsed, 3),
            steps=steps,
        )
        self.replay.add_episode(ep)
        self._record_vault_episode(ep, worst_blunder_step, worst_blunder_delta)
        return ep

    def reanalyse_batch(self, max_items: int = 4) -> int:
        """MuZero Reanalyse: refreshes stored policy & root value targets using latest network + Gumbel search."""
        if self.replay.num_steps == 0:
            return 0
        samples, _, _ = self.replay.sample_unrolls(min(max_items, self.replay.num_steps), unroll_steps=1)
        refreshed = 0
        for _, _, window in samples:
            st = window[0]
            res = self.planner.search(st.obs, seed=st.obs.seed + refreshed)
            st.root_value = res.root_v_fight
            st.candidate_actions = [(c.verb, c.src, c.tgt) for c in res.candidates]
            st.improved_policy = res.improved_policy
            chosen_idx = res.candidates.index(res.chosen)
            st.verb, st.src, st.tgt = res.chosen.verb, res.chosen.src, res.chosen.tgt
            st.behavior_log_prob = float(np.log(max(1e-6, float(res.improved_policy[chosen_idx]))))
            refreshed += 1
        return refreshed

    def train_step(self) -> dict[str, float]:
        if self.replay.num_steps == 0:
            self.warmstart_from_heuristic(num_episodes=2, max_ticks=25)

        samples, flat_indices, is_weights = self.replay.sample_unrolls(
            batch_size=min(self.cfg.batch_size, self.replay.num_steps),
            unroll_steps=self.cfg.unroll_steps,
        )
        bsz = len(samples)
        self.model.train()

        # Root step batch tensors
        root_obs = obs_batch_to_tensors([w[0].obs for _, _, w in samples], device=self.device)
        forced_v = torch.tensor([w[0].verb for _, _, w in samples], dtype=torch.long, device=self.device)
        forced_s = torch.tensor([w[0].src for _, _, w in samples], dtype=torch.long, device=self.device)
        forced_t = torch.tensor([w[0].tgt for _, _, w in samples], dtype=torch.long, device=self.device)

        root_out = self.model.backbone(
            root_obs,
            forced_actions=(forced_v, forced_s, forced_t),
            deterministic=True,
        )

        # Compute Retrace(lambda) & AlphaStar UPGO targets per sampled trajectory window
        retrace_v_targets: list[float] = []
        upgo_advantages: list[float] = []
        run_win_targets: list[float] = []
        hp_targets: list[float] = []
        time_targets: list[float] = []

        with torch.no_grad():
            cur_lps = root_out.joint_log_prob.detach().cpu().numpy()

        for b_idx, (ep, _, window) in enumerate(samples):
            rews = np.array([st.reward for st in window[:-1]], dtype=np.float32)
            dones = np.array([st.done for st in window[:-1]], dtype=bool)
            vals = np.array([st.root_value for st in window[:-1]], dtype=np.float32)
            qs = vals.copy()
            beh_lps = np.array([st.behavior_log_prob for st in window[:-1]], dtype=np.float32)
            tgt_lps = beh_lps.copy()
            tgt_lps[0] = float(cur_lps[b_idx])
            boot = 1.0 if ep.victory else float(window[-1].root_value)

            ret = compute_retrace_targets(
                rews, dones, vals, qs, tgt_lps, beh_lps, boot, self.cfg.discount, self.cfg.retrace_lambda
            )
            upgo = compute_upgo_targets(rews, dones, vals, qs, boot, self.cfg.discount)
            v_target = float(np.clip(ret[0], 0.0, 1.0))
            retrace_v_targets.append(v_target)
            upgo_advantages.append(float(upgo[0] - vals[0]))
            run_win_targets.append(1.0 if ep.victory else 0.0)
            hp_targets.append(float(ep.keep_hp_final))
            time_targets.append(float(ep.clear_time_sec))

        t_v_fight = torch.tensor(retrace_v_targets, dtype=torch.float32, device=self.device)
        t_v_run = torch.tensor(run_win_targets, dtype=torch.float32, device=self.device)
        t_hp = torch.tensor(hp_targets, dtype=torch.float32, device=self.device)
        t_time = torch.tensor(time_targets, dtype=torch.float32, device=self.device)
        t_upgo_adv = torch.tensor(upgo_advantages, dtype=torch.float32, device=self.device)
        w_per = torch.tensor(is_weights, dtype=torch.float32, device=self.device)

        # 1. Distributional HL-Gauss critic losses
        crit = self.model.backbone.critics
        value_loss = (
            crit.v_fight.loss(root_out.critic_logits["v_fight"], t_v_fight)
            + crit.v_run.loss(root_out.critic_logits["v_run"], t_v_run)
            + 0.5 * crit.keep_hp_final.loss(root_out.critic_logits["keep_hp_final"], t_hp)
            + 0.25 * crit.clear_time_sec.loss(root_out.critic_logits["clear_time_sec"], t_time)
        )

        # 2. Policy distillation (BC / Gumbel improved policy) + AlphaStar UPGO advantage term
        bc_advantage = torch.where(
            torch.tensor([w[0].is_expert_demo for _, _, w in samples], dtype=torch.bool, device=self.device),
            torch.ones_like(t_upgo_adv),
            1.0 + self.cfg.upgo_weight * t_upgo_adv.clamp(-1.0, 2.0),
        )
        policy_loss = -(w_per * bc_advantage * root_out.joint_log_prob).mean()
        entropy_loss = -self.cfg.entropy_weight * root_out.entropy.mean()

        # 3. K-step Stochastic MuZero unroll: Afterstate -> VQ-Chance -> Transition -> SimSiam L_SSL
        s_unroll = root_out.latent_state
        ssl_loss = torch.tensor(0.0, device=self.device)
        vq_loss = torch.tensor(0.0, device=self.device)
        reward_loss = torch.tensor(0.0, device=self.device)

        for k in range(self.cfg.unroll_steps):
            vk = torch.tensor([w[k].verb for _, _, w in samples], dtype=torch.long, device=self.device)
            sk = torch.tensor([w[k].src for _, _, w in samples], dtype=torch.long, device=self.device)
            tk = torch.tensor([w[k].tgt for _, _, w in samples], dtype=torch.long, device=self.device)
            rk = torch.tensor([w[k].reward for _, _, w in samples], dtype=torch.float32, device=self.device)

            next_obs_k = obs_batch_to_tensors([w[k + 1].obs for _, _, w in samples], device=self.device)
            with torch.no_grad():
                real_next_s, _, _, _, _ = self.model.backbone.encode_observation(
                    next_obs_k["yard"],
                    next_obs_k["lanes"],
                    next_obs_k["entities"],
                    next_obs_k["entity_ir"],
                    next_obs_k["edges"],
                    next_obs_k["piles"],
                    next_obs_k["glob"],
                )

            u_k, chance_logits, _ = self.model.afterstate_step(s_unroll, vk, sk, tk)
            z_q, code_idx, commit_loss = self.model.vq_chance.encode_chance_target(u_k, real_next_s, update_ema=True)
            chance_ce = F.cross_entropy(chance_logits, code_idx)
            s_next, r_logits, _ = self.model.stochastic_transition(u_k, z_q)

            vq_loss = vq_loss + (commit_loss + 0.5 * chance_ce) / self.cfg.unroll_steps
            reward_loss = reward_loss + self.model.reward_head.loss(r_logits, rk) / self.cfg.unroll_steps
            ssl_loss = ssl_loss + self.model.ssl_head.loss(s_next, real_next_s) / self.cfg.unroll_steps
            # Gradient scale 0.5 along unrolled dynamics (MuZero standard)
            s_unroll = 0.5 * s_next + 0.5 * s_next.detach()

        total_loss = (
            policy_loss
            + value_loss
            + reward_loss
            + self.cfg.vq_weight * vq_loss
            + self.cfg.ssl_weight * ssl_loss
            + entropy_loss
        )

        self.optimizer.zero_grad(set_to_none=True)
        total_loss.backward()
        grad_norm = float(torch.nn.utils.clip_grad_norm_(self.model.parameters(), self.cfg.grad_clip_norm).item())
        self.optimizer.step()
        self.step_count += 1

        with torch.no_grad():
            td_errs = (root_out.critic_means["v_fight"] - t_v_fight).abs().detach().cpu().numpy()
        self.replay.update_priorities(flat_indices, td_errs)

        return {
            "step": float(self.step_count),
            "total_loss": float(total_loss.item()),
            "policy_loss": float(policy_loss.item()),
            "value_loss": float(value_loss.item()),
            "reward_loss": float(reward_loss.item()),
            "vq_loss": float(vq_loss.item()),
            "ssl_loss": float(ssl_loss.item()),
            "grad_norm": grad_norm,
        }

    def save_checkpoint(self, tag: str = "latest") -> Path:
        ckpt_path = self.vault_dir / "checkpoints" / f"muzero_{tag}.pt"
        fd, tmp_name = tempfile.mkstemp(dir=str(ckpt_path.parent), prefix=".ckpt_", suffix=".tmp")
        os.close(fd)
        try:
            torch.save(
                {
                    "step_count": self.step_count,
                    "d_model": self.cfg.d_model,
                    "state_dict": self.model.state_dict(),
                },
                tmp_name,
            )
            if not os.path.islink(tmp_name):
                os.replace(tmp_name, ckpt_path)
        finally:
            if os.path.exists(tmp_name) and not os.path.islink(tmp_name):
                os.unlink(tmp_name)
        return ckpt_path

    def _publish_live_frame(
        self,
        run_id: str,
        env: SyntheticProcessionEnv,
        obs: ObservationBatch,
        res: Any,
    ) -> None:
        order = np.argsort(-res.improved_policy)[:5].tolist()
        priors = np.exp(np.array([c.prior_logit for c in res.candidates]) - max(c.prior_logit for c in res.candidates))
        priors = priors / np.sum(priors)
        top_moves = [
            {
                "action": res.candidates[i].label,
                "verb": res.candidates[i].verb,
                "src": res.candidates[i].src,
                "tgt": res.candidates[i].tgt,
                "prior": round(float(priors[i]), 4),
                "pi": round(float(res.improved_policy[i]), 4),
                "visits": float(res.visit_counts[i]),
                "q_value": round(float(res.completed_q[i]), 4),
                "delta_win_pct": round(float((res.completed_q[i] - res.root_v_fight) * 100.0), 2),
            }
            for i in order
        ]
        frame = {
            "timestamp": time.time(),
            "runId": run_id,
            "saveRealm": "AiIsolated",
            "humanSavesUntouched": True,
            "phase": "Combat" if env.state.phase == PHASE_COMBAT else f"CampaignPhase_{env.state.phase}",
            "tick": env.state.tick,
            "seed": env.state.seed,
            "trialLevel": env.state.trial_level,
            "keepHp": round(env.state.keep_hp, 1),
            "keepMaxHp": round(env.state.keep_max_hp, 1),
            "gold": env.state.gold,
            "supply": round(env.state.supply, 1),
            "pWinFight": round(res.root_v_fight, 4),
            "pWinRun": round(res.root_v_run, 4),
            "cvarKeepHp": round(res.root_cvar_keep_hp, 1),
            "predClearSec": round(res.root_clear_time_sec, 1),
            "chosenAction": res.chosen.label,
            "rationale": res.rationale,
            "topCandidates": top_moves,
            "forecast3s": {"keepDmg": round(float(res.aux_3s[4]), 2), "supplyVel": round(float(res.aux_3s[5]), 2)},
            "forecast10s": {"keepDmg": round(float(res.aux_10s[4]), 2), "supplyVel": round(float(res.aux_10s[5]), 2)},
            "pileDigest": {
                "drawCount": len(env.state.draw_pile),
                "discardCount": len(env.state.discard_pile),
                "beltCount": len(env.state.belt),
            },
        }
        self.cog_channel.publish_cognitive_frame(frame)

    def _record_vault_episode(self, ep: TrajectoryEpisode, blunder_step: int, blunder_delta: float) -> None:
        rec = EpisodeRecord(
            run_id=ep.run_id,
            worker_id=0,
            model_tag=f"muzero_step{self.step_count}",
            race="Bloomwarden",
            seed=ep.seed,
            trial_level=ep.trial_level,
            stacked_conditions=1,
            victory=ep.victory,
            total_reward=float(sum(s.reward for s in ep.steps)),
            keep_hp_final=ep.keep_hp_final,
            clear_time_sec=ep.clear_time_sec,
            steps=len(ep.steps),
            worst_blunder_step=blunder_step,
            worst_blunder_delta_win=blunder_delta,
        )
        self.telemetry.log_episode(rec)
        entry = {
            "runId": ep.run_id,
            "saveRealm": "AiIsolated",
            "modelTag": rec.model_tag,
            "seed": ep.seed,
            "trialLevel": ep.trial_level,
            "victory": ep.victory,
            "keepHpFinal": round(ep.keep_hp_final, 1),
            "steps": len(ep.steps),
            "worstBlunderStep": blunder_step,
            "worstBlunderDeltaWin": round(blunder_delta, 4),
            "ts": time.time(),
        }
        with self.chronicle_path.open("a", encoding="utf-8") as fh:
            fh.write(json.dumps(entry) + "\n")

    def load_checkpoint(self, tag: str = "latest") -> bool:
        ckpt_path = self.vault_dir / "checkpoints" / f"muzero_{tag}.pt"
        if not ckpt_path.is_file():
            return False
        try:
            payload = torch.load(ckpt_path, map_location=self.device, weights_only=True)
            if int(payload.get("d_model", -1)) != int(self.cfg.d_model):
                return False
            self.model.load_state_dict(payload["state_dict"])
            self.step_count = int(payload.get("step_count", 0))
            return True
        except Exception:
            return False

    def export_onnx_safe(self, output_paths: list[Path]) -> Path | None:
        """Exports a CPU clone of the backbone to ONNX without moving a CUDA training model off GPU."""
        if not output_paths:
            return None
        from trainer.export.export_onnx import export_catmenu_brain_onnx

        primary = output_paths[0]
        backbone_clone = copy.deepcopy(self.model.backbone).to("cpu").eval()
        export_catmenu_brain_onnx(backbone_clone, output_path=primary, benchmark_runs=10)
        for extra in output_paths[1:]:
            try:
                extra.parent.mkdir(parents=True, exist_ok=True)
                fd, tmp_name = tempfile.mkstemp(dir=str(extra.parent), prefix=".catmenu_brain_", suffix=".onnx")
                os.close(fd)
                try:
                    shutil.copy2(primary, tmp_name)
                    if not os.path.islink(tmp_name):
                        os.replace(tmp_name, extra)
                finally:
                    if os.path.exists(tmp_name) and not os.path.islink(tmp_name):
                        os.unlink(tmp_name)
            except Exception:
                pass
        return primary

    def run_live_shm_loop(
        self,
        worker_id: str | int = "0",
        shm_dir: str | Path | None = None,
        train_every: int = 8,
        segment_len: int = 24,
        max_steps: int = 0,
        poll_timeout_sec: float = 0.5,
        export_onnx_paths: list[Path] | None = None,
        quiet: bool = False,
    ) -> dict[str, Any]:
        """Connects to the live visible Steam Procession Engine window via /dev/shm Overdrive.

        Receives real game observations + legal action masks, runs Gumbel Stochastic MuZero search,
        immediately writes the chosen action + Q-value rationale back to SHM so the game plays visually,
        and continuously trains on live transitions strictly inside SaveRealm.AiIsolated.
        """
        bridge = ShmRingBridge(worker_id=worker_id, shm_dir=shm_dir)
        ctrl_channel = CognitiveTelemetryChannel(instance_id=worker_id, shm_dir=shm_dir)
        shm_path = bridge.open(create=True, consume_pending=True)

        if not quiet:
            print(
                f"[cm-train --live] Attached to {shm_path} (device={self.device}, step={self.step_count}, SaveRealm.AiIsolated)",
                flush=True,
            )
            print(
                "[cm-train --live] In Procession Engine: press F1 -> AI Pilot -> Start New Isolated AI Run -> Overdrive (MuZero + Basalt).",
                flush=True,
            )
            print(
                "[cm-train --live] Tip: toggle 'Auto-Restart Isolated AI Runs' in AI Pilot tab to watch continuous runs learn nonstop. Ctrl+C to save & stop.",
                flush=True,
            )

        h_state = self.model.backbone.init_hidden(1, self.device)
        current_steps: list[TransitionStep] = []
        active_seed = 0
        active_trial = 10
        last_hp_ratio = 1.0
        live_steps_processed = 0
        episodes_completed = 0
        train_updates = 0
        last_metrics: dict[str, float] = {}
        ep_t0 = time.monotonic()
        run_id = f"live_{uuid.uuid4().hex[:8]}"
        prev_v_fight = 0.5
        worst_blunder_step = -1
        worst_blunder_delta = 0.0
        waiting_notice_at = time.monotonic()

        def _commit_steps(
            steps_to_commit: list[TransitionStep],
            is_terminal: bool,
            final_hp_ratio: float,
            seed_val: int,
            trial_val: int,
            confirmed_win: bool = False,
        ) -> None:
            nonlocal episodes_completed, train_updates, last_metrics
            nonlocal ep_t0, run_id, worst_blunder_step, worst_blunder_delta, h_state
            if not steps_to_commit:
                return
            elapsed = max(0.01, time.monotonic() - ep_t0)
            victory = bool(is_terminal and confirmed_win and final_hp_ratio > 0.01)
            ep = TrajectoryEpisode(
                run_id=run_id if is_terminal else f"{run_id}_seg{live_steps_processed}",
                seed=seed_val,
                trial_level=trial_val,
                victory=victory,
                keep_hp_final=round(max(0.0, final_hp_ratio) * 100.0, 1),
                clear_time_sec=round(elapsed, 3),
                steps=list(steps_to_commit),
            )
            self.replay.add_episode(ep)
            if is_terminal:
                episodes_completed += 1
                self._record_vault_episode(ep, worst_blunder_step, worst_blunder_delta)
                for _ in range(3):
                    last_metrics = self.train_step()
                    train_updates += 1
                ckpt = self.save_checkpoint("latest")
                exported = self.export_onnx_safe(export_onnx_paths or [])
                if not quiet:
                    exp_note = f" onnx={exported.name}" if exported else ""
                    print(
                        f"[cm-train --live] Episode #{episodes_completed} finished ({'WIN' if victory else 'END'}) "
                        f"steps={len(ep.steps)} keepHP={ep.keep_hp_final:.1f}% loss={last_metrics.get('total_loss', 0.0):.4f} "
                        f"ckpt={ckpt.name}{exp_note}",
                        flush=True,
                    )
                h_state = self.model.backbone.init_hidden(1, self.device)
                ep_t0 = time.monotonic()
                run_id = f"live_{uuid.uuid4().hex[:8]}"
                worst_blunder_step = -1
                worst_blunder_delta = 0.0

        try:
            while max_steps <= 0 or live_steps_processed < max_steps:
                obs = bridge.read_observation(wait_new=True, timeout_sec=poll_timeout_sec)
                if obs is None:
                    now = time.monotonic()
                    if not quiet and live_steps_processed == 0 and (now - waiting_notice_at) >= 10.0:
                        waiting_notice_at = now
                        print(f"[cm-train --live] Still waiting for live frames on {shm_path}...", flush=True)
                    continue

                t_step = time.perf_counter()
                hp_ratio = float(obs.glob[15]) if len(obs.glob) > 15 else 1.0

                # Detect mid-run seed switch BEFORE attaching rewards so old run's reward/HP are never polluted by new run
                switched_steps: list[TransitionStep] = []
                switched_hp = last_hp_ratio
                switched_seed = active_seed
                switched_trial = active_trial
                seed_switched = bool(current_steps and obs.seed != active_seed and active_seed != 0 and not obs.done)
                if seed_switched:
                    switched_steps = list(current_steps)
                    current_steps = []
                    h_state = self.model.backbone.init_hidden(1, self.device)
                elif current_steps:
                    current_steps[-1].reward = float(obs.reward)
                    current_steps[-1].done = bool(obs.done)

                if obs.done:
                    # Respond immediately with matching obs_seq so C# never stalls, then finalize episode & update
                    res = self.planner.search(obs, h_prev=h_state, env_for_fork=None, seed=obs.seed + live_steps_processed)
                    bridge.write_action_response(self.planner.to_action_packet(res), for_obs_seq=obs.obs_seq)
                    live_steps_processed += 1
                    done_steps = list(current_steps)
                    current_steps = []
                    _commit_steps(
                        done_steps,
                        is_terminal=True,
                        final_hp_ratio=hp_ratio,
                        seed_val=active_seed,
                        trial_val=active_trial,
                        confirmed_win=(obs.reward >= 0.0 and hp_ratio > 0.01),
                    )
                    last_hp_ratio = hp_ratio
                    continue

                active_seed = int(obs.seed)
                active_trial = int(obs.trial_level)
                last_hp_ratio = hp_ratio

                # Read optional live steering directive from in-game Coach Chat / OpenCode
                steering: SteeringDirective | None = None
                ctrl = ctrl_channel.read_control()
                if ctrl and (ctrl.get("directiveText") or ctrl.get("boostVerbs") or ctrl.get("boostKeywords") or ctrl.get("forbidKeywords")):
                    exp_at = float(ctrl.get("expiresAtUnixSec", 0.0) or 0.0)
                    if exp_at <= 0.0 or time.time() <= exp_at:
                        steering = SteeringDirective(
                            directive_text=str(ctrl.get("directiveText", "")),
                            boost_verbs=[int(v) for v in ctrl.get("boostVerbs", [])],
                            boost_keywords=[str(k) for k in ctrl.get("boostKeywords", [])],
                            forbid_keywords=[str(k) for k in ctrl.get("forbidKeywords", [])],
                        )

                res = self.planner.search(
                    obs,
                    h_prev=h_state,
                    steering=steering,
                    env_for_fork=None,
                    seed=obs.seed + obs.obs_seq + live_steps_processed,
                )
                h_state = res.next_hidden

                # Write action packet to /dev/shm IMMEDIATELY with exact obs_seq correlation before any training
                pkt = self.planner.to_action_packet(res)
                bridge.write_action_response(pkt, for_obs_seq=obs.obs_seq)
                plan_ms = (time.perf_counter() - t_step) * 1000.0
                live_steps_processed += 1

                # Commit aborted/switched prior run AFTER replying to the new run's observation
                if switched_steps:
                    _commit_steps(
                        switched_steps,
                        is_terminal=False,
                        final_hp_ratio=switched_hp,
                        seed_val=switched_seed,
                        trial_val=switched_trial,
                        confirmed_win=False,
                    )

                chosen_idx = res.candidates.index(res.chosen)
                beh_lp = float(np.log(max(1e-6, float(res.improved_policy[chosen_idx]))))

                delta_win = res.root_v_fight - prev_v_fight
                if live_steps_processed > 1 and delta_win < worst_blunder_delta:
                    worst_blunder_delta = delta_win
                    worst_blunder_step = len(current_steps)
                    if delta_win <= -0.10:
                        best_alt = res.candidates[int(np.argmax(res.completed_q))].label
                        self.telemetry.log_blunder(
                            run_id=run_id,
                            step_idx=len(current_steps),
                            phase="Combat" if obs.in_fight else "Campaign",
                            chosen_action=res.chosen.label,
                            best_action=best_alt,
                            delta_win=delta_win,
                            keep_hp=round(max(0.0, hp_ratio) * 100.0, 1),
                            rationale=res.rationale,
                        )
                prev_v_fight = res.root_v_fight

                current_steps.append(
                    TransitionStep(
                        obs=obs,
                        verb=res.chosen.verb,
                        src=res.chosen.src,
                        tgt=res.chosen.tgt,
                        reward=0.0,
                        done=False,
                        behavior_log_prob=beh_lp,
                        root_value=res.root_v_fight,
                        keep_hp=round(max(0.0, hp_ratio) * 100.0, 1),
                        clear_time_sec=round(max(0.01, time.monotonic() - ep_t0), 2),
                        candidate_actions=[(c.verb, c.src, c.tgt) for c in res.candidates],
                        improved_policy=res.improved_policy,
                    )
                )

                # Commit mid-run segments so gradient learning happens live while watching long fights/runs
                if len(current_steps) >= max(self.cfg.unroll_steps + 2, segment_len):
                    seg = list(current_steps)
                    current_steps = []
                    _commit_steps(seg, is_terminal=False, final_hp_ratio=hp_ratio, seed_val=active_seed, trial_val=active_trial)

                if train_every > 0 and live_steps_processed % train_every == 0 and self.replay.num_steps > 0:
                    last_metrics = self.train_step()
                    train_updates += 1
                    if train_updates % 10 == 0:
                        self.save_checkpoint("latest")

                if not quiet and (live_steps_processed <= 3 or live_steps_processed % max(1, train_every) == 0):
                    loss_str = f"{last_metrics['total_loss']:.4f}" if "total_loss" in last_metrics else "warmup"
                    phase_tag = "Combat" if obs.in_fight else "Campaign"
                    print(
                        f"[live] step={live_steps_processed} ep={episodes_completed + 1} phase={phase_tag} "
                        f"act={res.chosen.label} pWin={res.root_v_fight * 100.0:.1f}% r={obs.reward:+.2f} "
                        f"loss={loss_str} ({plan_ms:.1f}ms)",
                        flush=True,
                    )
        except KeyboardInterrupt:
            if not quiet:
                print("\n[cm-train --live] Stopping cleanly — saving checkpoint & exporting ONNX...", flush=True)
        finally:
            if len(current_steps) >= self.cfg.unroll_steps + 1:
                _commit_steps(
                    list(current_steps),
                    is_terminal=False,
                    final_hp_ratio=last_hp_ratio,
                    seed_val=active_seed,
                    trial_val=active_trial,
                )
            if train_updates > 0 or live_steps_processed > 0:
                self.save_checkpoint("latest")
                if export_onnx_paths:
                    try:
                        self.export_onnx_safe(export_onnx_paths)
                    except Exception:
                        pass
            bridge.close()

        return {
            "live_steps": live_steps_processed,
            "episodes_completed": episodes_completed,
            "train_updates": train_updates,
            "step_count": self.step_count,
            "last_metrics": last_metrics,
            "shm_path": str(shm_path),
        }

    def close(self) -> None:
        self.telemetry.close()


def _resolve_device(device_arg: str) -> str:
    if device_arg == "auto":
        return "cuda" if torch.cuda.is_available() else "cpu"
    return device_arg


def _main() -> int:
    parser = argparse.ArgumentParser(description="CatMenu Gumbel Stochastic MuZero Trainer (SaveRealm.AiIsolated)")
    parser.add_argument("--vault-dir", default=os.environ.get("CATMENU_AI_VAULT_DIR", "CatMenu_AI_Vault"))
    parser.add_argument("--mode", choices=["co-resident", "time-sliced"], default="co-resident")
    parser.add_argument("--live", "--live-shm", dest="live_shm", action="store_true", help="Attach to live visible Steam Procession Engine via /dev/shm Overdrive")
    parser.add_argument("--worker-id", default=os.environ.get("CATMENU_WORKER_ID", "0"))
    parser.add_argument("--shm-dir", default=None)
    parser.add_argument("--device", choices=["auto", "cuda", "cpu"], default="auto")
    parser.add_argument("--train-every", type=int, default=8)
    parser.add_argument("--max-steps", type=int, default=0, help="Stop after N live SHM steps (0 = run until Ctrl+C)")
    parser.add_argument("--no-resume", action="store_true")
    parser.add_argument("--export-onnx", default="artifacts/CatMenu_Brain.onnx")
    parser.add_argument("--workers", type=int, default=4)
    parser.add_argument("--episodes", type=int, default=3)
    parser.add_argument("--steps", type=int, default=6)
    args = parser.parse_args()

    device = _resolve_device(args.device)
    learner = MuZeroLearner(vault_dir=args.vault_dir, device=device)
    try:
        if not args.no_resume:
            resumed = learner.load_checkpoint("latest")
            if resumed and args.live_shm:
                print(f"[cm-train --live] Resumed checkpoint muzero_latest.pt (step={learner.step_count})", flush=True)

        if args.live_shm:
            onnx_targets = [Path(args.export_onnx)]
            game_dir = os.environ.get("PROCESSION_GAME_DIR", "")
            if game_dir:
                plugin_dir = Path(game_dir) / "BepInEx" / "plugins" / "CatMenu"
                if plugin_dir.is_dir():
                    onnx_targets.append(plugin_dir / "CatMenu_Brain.onnx")
            stats = learner.run_live_shm_loop(
                worker_id=args.worker_id,
                shm_dir=args.shm_dir,
                train_every=max(1, args.train_every),
                max_steps=max(0, args.max_steps),
                export_onnx_paths=onnx_targets,
            )
            print(
                f"[cm-train --live] Done: live_steps={stats['live_steps']} episodes={stats['episodes_completed']} "
                f"updates={stats['train_updates']} total_step={stats['step_count']}",
                flush=True,
            )
            return 0

        demo_steps = learner.warmstart_from_heuristic(num_episodes=2)
        for ep_i in range(args.episodes):
            learner.collect_self_play_episode(seed=1000 + ep_i, trial_level=10)
        learner.reanalyse_batch(max_items=2)
        metrics: dict[str, float] = {}
        for _ in range(args.steps):
            metrics = learner.train_step()
        ckpt = learner.save_checkpoint("latest")
        print(
            f"[cm-train] mode={args.mode} device={device} workers={args.workers} demo_steps={demo_steps} "
            f"loss={metrics.get('total_loss', 0.0):.4f} ckpt={ckpt}"
        )
    finally:
        learner.close()
    return 0


if __name__ == "__main__":
    raise SystemExit(_main())
