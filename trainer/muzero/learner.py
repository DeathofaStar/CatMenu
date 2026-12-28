"""Gumbel Stochastic MuZero Learner: Retrace(lambda), AlphaStar UPGO, Reanalyse & Vault Logging."""

from __future__ import annotations

import argparse
from dataclasses import dataclass
import json
import os
from pathlib import Path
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

    def close(self) -> None:
        self.telemetry.close()


def _main() -> int:
    parser = argparse.ArgumentParser(description="CatMenu Gumbel Stochastic MuZero Trainer (SaveRealm.AiIsolated)")
    parser.add_argument("--vault-dir", default=os.environ.get("CATMENU_AI_VAULT_DIR", "CatMenu_AI_Vault"))
    parser.add_argument("--mode", choices=["co-resident", "time-sliced"], default="co-resident")
    parser.add_argument("--workers", type=int, default=4)
    parser.add_argument("--episodes", type=int, default=3)
    parser.add_argument("--steps", type=int, default=6)
    args = parser.parse_args()

    learner = MuZeroLearner(vault_dir=args.vault_dir)
    try:
        demo_steps = learner.warmstart_from_heuristic(num_episodes=2)
        for ep_i in range(args.episodes):
            learner.collect_self_play_episode(seed=1000 + ep_i, trial_level=10)
        learner.reanalyse_batch(max_items=2)
        metrics: dict[str, float] = {}
        for _ in range(args.steps):
            metrics = learner.train_step()
        ckpt = learner.save_checkpoint("latest")
        print(
            f"[cm-train] mode={args.mode} workers={args.workers} demo_steps={demo_steps} "
            f"loss={metrics.get('total_loss', 0.0):.4f} ckpt={ckpt}"
        )
    finally:
        learner.close()
    return 0


if __name__ == "__main__":
    raise SystemExit(_main())
