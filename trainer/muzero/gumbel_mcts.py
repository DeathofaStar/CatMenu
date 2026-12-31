"""Iterative Gumbel Planning (Gumbel-Top-k Sequential Halving) & Hybrid Exact-Fork MCTS.

Implements:
- Factored legal composite action enumeration with OpenCode human-steering prior bias
- Gumbel-Top-k Sequential Halving (Danihelka et al.) with completed Q-values sigma(q_hat)
  and provably policy-improved target distribution pi_imp
- Hybrid Exact-Fork leaf evaluation (`env.save_fork` / `env.load_fork`) alongside VQ-Chance latent rollouts
- Structured counterfactual `explain_action_delta` for OpenCode "Why did you do X instead of Y?" queries
"""

from __future__ import annotations

from dataclasses import dataclass, field
import math
from typing import Any

import numpy as np
import torch
import torch.nn.functional as F

from trainer.env.shm_bridge import (
    CandidateMoveInfo,
    ObservationBatch,
    PlannerActionPacket,
    UNTARGETED_INDEX,
    YARD_TARGETS,
)
from trainer.models.backbone import obs_batch_to_tensors
from trainer.muzero.world_model import MuZeroWorldModel

VERB_NAMES: tuple[str, ...] = (
    "Wait",
    "PlayCard",
    "PlaceBuilding",
    "PlaceWall",
    "ClearRubble",
    "CampaignSelectOption",
    "MapChooseNode",
    "BazaarBuy",
    "BazaarRemoveCard",
    "BazaarRerollOrLeave",
    "WorkshopEtch",
    "WorkshopAction",
    "HearthOrShrineChoice",
    "AnomalyOrSubPickerChoice",
    "LatticeInvest",
    "RunLifecycle",
)


@dataclass(frozen=True)
class CompositeAction:
    verb: int
    src: int
    tgt: int
    prior_logit: float = 0.0
    label: str = ""


@dataclass
class SteeringDirective:
    directive_text: str = ""
    boost_verbs: list[int] = field(default_factory=list)
    boost_keywords: list[str] = field(default_factory=list)
    forbid_keywords: list[str] = field(default_factory=list)
    beta_steer: float = 1.75


@dataclass
class GumbelSearchConfig:
    combat_simulations: int = 16
    campaign_simulations: int = 32
    max_considered_actions: int = 16
    max_depth: int = 3
    discount: float = 0.99
    c_visit: float = 50.0
    c_scale: float = 1.0
    cvar_alpha: float = 0.25
    use_gumbel_noise: bool = True
    hybrid_exact_fork: bool = False
    exact_fork_slot_base: int = 900


@dataclass
class GumbelSearchResult:
    chosen: CompositeAction
    candidates: list[CompositeAction]
    improved_policy: np.ndarray       # [len(candidates)] normalized pi_imp
    completed_q: np.ndarray           # [len(candidates)]
    visit_counts: np.ndarray          # [len(candidates)]
    root_v_fight: float
    root_v_run: float
    root_cvar_keep_hp: float
    root_clear_time_sec: float
    aux_3s: np.ndarray
    aux_10s: np.ndarray
    next_hidden: torch.Tensor
    rationale: str


def describe_composite_action(verb: int, src: int, tgt: int) -> str:
    v_name = VERB_NAMES[verb] if 0 <= verb < len(VERB_NAMES) else f"Verb{verb}"
    if tgt == UNTARGETED_INDEX:
        t_str = "Untargeted"
    elif 0 <= tgt < YARD_TARGETS:
        t_str = f"Yard({tgt % 12},{tgt // 12})"
    elif 72 <= tgt < 76:
        t_str = f"Lane{tgt - 72}"
    else:
        t_str = f"Target{tgt}"
    return f"{v_name}(src={src}, {t_str})"


def _compute_steering_bias(
    verb: int,
    src: int,
    tgt: int,
    label: str,
    obs: ObservationBatch,
    steering: SteeringDirective | None,
) -> float:
    if steering is None:
        return 0.0
    bias = 0.0
    if verb in steering.boost_verbs:
        bias += 1.0
    low_lbl = label.lower()
    text_low = (steering.directive_text or "").lower()

    for kw in steering.boost_keywords:
        kw_l = kw.lower()
        if kw_l in low_lbl:
            bias += 0.9
        if kw_l in ("haste", "column") and verb == 2 and 0 <= tgt < YARD_TARGETS and (tgt % 12) == 4:
            bias += 1.1
        if kw_l in ("rubble", "clear") and verb == 4:
            bias += 1.2
        if kw_l in ("wall", "shield") and verb == 3:
            bias += 1.1
        if kw_l in ("save", "wait", "conserve") and verb == 0:
            bias += 1.0

    if "haste" in text_low and verb == 2 and 0 <= tgt < YARD_TARGETS and (tgt % 12) == 4:
        bias += 0.8
    if "rubble" in text_low and verb == 4:
        bias += 0.9
    if "wall" in text_low and verb == 3:
        bias += 0.9

    for fkw in steering.forbid_keywords:
        f_l = fkw.lower()
        if f_l in low_lbl:
            bias -= 2.5
        if f_l == "wall" and verb == 3:
            bias -= 2.5
        if f_l == "building" and verb == 2:
            bias -= 2.5
    return bias * steering.beta_steer


def enumerate_legal_actions(
    model: MuZeroWorldModel,
    obs: ObservationBatch,
    s_t: torch.Tensor,
    ent_tok: torch.Tensor,
    yard_tok: torch.Tensor,
    lane_tok: torch.Tensor,
    obs_t: dict[str, torch.Tensor],
    max_actions: int = 16,
    steering: SteeringDirective | None = None,
) -> list[CompositeAction]:
    """Enumerates legal `(verb, src, tgt)` tuples and scores exact autoregressive joint log-probabilities."""
    phead = model.backbone.pointer_head
    with torch.no_grad():
        v_logits = phead.compute_verb_logits(s_t, obs_t["verb_mask"])
        v_logp = F.log_softmax(v_logits, dim=-1)[0].cpu().numpy()
        target_bank = phead.build_target_bank(s_t, yard_tok, lane_tok)

        legal_verbs = np.flatnonzero(obs.verb_mask > 0)
        if len(legal_verbs) == 0:
            return [CompositeAction(0, 0, UNTARGETED_INDEX, 0.0, describe_composite_action(0, 0, UNTARGETED_INDEX))]

        all_candidates: list[CompositeAction] = []
        for v in legal_verbs.tolist():
            v_tensor = torch.tensor([v], dtype=torch.long, device=s_t.device)
            s_logits = phead.compute_src_logits(s_t, ent_tok, v_tensor, obs_t["src_mask"])
            s_logp = F.log_softmax(s_logits, dim=-1)[0].cpu().numpy()

            legal_srcs = np.flatnonzero(obs.src_mask[v] > 0)
            if len(legal_srcs) == 0:
                continue
            # Take top-6 sources per verb to keep combinatorial yard expansion tight (<0.4 ms)
            ranked_srcs = sorted(legal_srcs.tolist(), key=lambda si: float(s_logp[si]), reverse=True)[:6]

            for s in ranked_srcs:
                s_tensor = torch.tensor([s], dtype=torch.long, device=s_t.device)
                t_logits = phead.compute_tgt_logits(
                    s_t, ent_tok, target_bank, v_tensor, s_tensor, obs_t["tgt_mask"], obs_t["src_yard_mask"]
                )
                t_logp = F.log_softmax(t_logits, dim=-1)[0].cpu().numpy()

                if v == 2:
                    t_mask = (obs.tgt_mask[v, :YARD_TARGETS] > 0) & (obs.src_yard_mask[s] > 0)
                    legal_tgts = np.flatnonzero(t_mask).tolist()
                else:
                    legal_tgts = np.flatnonzero(obs.tgt_mask[v] > 0).tolist()

                if not legal_tgts:
                    continue
                if steering is not None:
                    ranked_tgts = sorted(
                        legal_tgts,
                        key=lambda ti: float(t_logp[ti])
                        + _compute_steering_bias(v, s, ti, describe_composite_action(v, s, ti), obs, steering),
                        reverse=True,
                    )[:6]
                else:
                    ranked_tgts = sorted(legal_tgts, key=lambda ti: float(t_logp[ti]), reverse=True)[:6]
                for t in ranked_tgts:
                    lbl = describe_composite_action(v, s, t)
                    joint_lp = float(v_logp[v] + s_logp[s] + t_logp[t])
                    joint_lp += _compute_steering_bias(v, s, t, lbl, obs, steering)
                    all_candidates.append(CompositeAction(v, s, t, joint_lp, lbl))

    if not all_candidates:
        return [CompositeAction(0, 0, UNTARGETED_INDEX, 0.0, describe_composite_action(0, 0, UNTARGETED_INDEX))]

    all_candidates.sort(key=lambda c: c.prior_logit, reverse=True)
    return all_candidates[: max(1, max_actions)]


class GumbelMuZeroPlanner:
    """Gumbel-Top-k Sequential Halving planner with Stochastic VQ-Chance & Hybrid Exact Fork support."""

    def __init__(
        self,
        model: MuZeroWorldModel,
        cfg: GumbelSearchConfig | None = None,
        device: torch.device | str = "cpu",
    ) -> None:
        self.model = model
        self.cfg = cfg or GumbelSearchConfig()
        self.device = torch.device(device)

    def _sample_gumbel(self, n: int, rng: np.random.Generator) -> np.ndarray:
        if not self.cfg.use_gumbel_noise:
            return np.zeros(n, dtype=np.float64)
        u = np.clip(rng.uniform(1e-6, 1.0 - 1e-6, size=n), 1e-6, 1.0 - 1e-6)
        return -np.log(-np.log(u))

    def _sigma_transform(self, q_vals: np.ndarray, max_visits: float) -> np.ndarray:
        return (self.cfg.c_visit + max_visits) * self.cfg.c_scale * q_vals

    def _latent_rollout(
        self,
        s_root: torch.Tensor,
        act: CompositeAction,
        rng: np.random.Generator,
    ) -> float:
        with torch.no_grad():
            s_cur = s_root
            v_t = torch.tensor([act.verb], dtype=torch.long, device=self.device)
            src_t = torch.tensor([act.src], dtype=torch.long, device=self.device)
            tgt_t = torch.tensor([act.tgt], dtype=torch.long, device=self.device)

            total_return = 0.0
            discount = 1.0

            for depth in range(self.cfg.max_depth):
                u_t, chance_logits, _ = self.model.afterstate_step(s_cur, v_t, src_t, tgt_t)
                chance_probs = torch.softmax(chance_logits, dim=-1)[0].cpu().numpy()
                c_idx = int(rng.choice(len(chance_probs), p=chance_probs / chance_probs.sum()))
                c_tensor = torch.tensor([c_idx], dtype=torch.long, device=self.device)

                s_next, _, r_mean = self.model.stochastic_transition(u_t, c_tensor)
                step_r = float(r_mean[0].item())
                total_return += discount * step_r
                discount *= self.cfg.discount
                s_cur = s_next

                if depth + 1 < self.cfg.max_depth:
                    _, _, _, lv, ls, lt = self.model.latent_value_and_policy(s_cur, self.cfg.cvar_alpha)
                    v_t = lv.argmax(dim=-1)
                    src_t = ls.argmax(dim=-1)
                    tgt_t = lt.argmax(dim=-1)

            v_fight, v_run, _, _, _, _ = self.model.latent_value_and_policy(s_cur, self.cfg.cvar_alpha)
            leaf_v = 0.65 * float(v_fight[0].item()) + 0.35 * float(v_run[0].item())
            return float(np.clip(total_return + discount * leaf_v, -1.0, 2.0))

    def _exact_fork_rollout(self, env: Any, act: CompositeAction, slot_id: int) -> float:
        env.save_fork(slot_id)
        try:
            obs_next, r_exact, done, info = env.step(act.verb, act.src, act.tgt)
            if done:
                leaf_val = 1.0 if info.get("victory") else 0.0
            else:
                with torch.no_grad():
                    nt = obs_batch_to_tensors(obs_next, device=self.device)
                    nout = self.model.initial_inference(nt, deterministic=True)
                    leaf_val = 0.65 * float(nout.critic_means["v_fight"][0].item()) + 0.35 * float(
                        nout.critic_means["v_run"][0].item()
                    )
            return float(np.clip(r_exact + self.cfg.discount * leaf_val, -1.0, 2.0))
        finally:
            env.load_fork(slot_id)

    def search(
        self,
        obs: ObservationBatch,
        h_prev: torch.Tensor | None = None,
        steering: SteeringDirective | None = None,
        env_for_fork: Any | None = None,
        seed: int | None = None,
    ) -> GumbelSearchResult:
        rng = np.random.default_rng(seed if seed is not None else (obs.seed + obs.obs_seq + 17))
        self.model.eval()

        with torch.no_grad():
            obs_t = obs_batch_to_tensors(obs, device=self.device)
            root_out = self.model.initial_inference(obs_t, h_prev=h_prev, deterministic=True)
            s_root = root_out.latent_state

            candidates = enumerate_legal_actions(
                self.model,
                obs,
                s_root,
                root_out.entity_tokens,
                root_out.yard_tokens,
                root_out.lane_tokens,
                obs_t,
                max_actions=self.cfg.max_considered_actions,
                steering=steering,
            )

        k_cand = len(candidates)
        prior_logits = np.array([c.prior_logit for c in candidates], dtype=np.float64)
        prior_logits = prior_logits - np.max(prior_logits)
        priors = np.exp(prior_logits)
        priors = priors / np.sum(priors)

        root_vf = float(root_out.critic_means["v_fight"][0].item())
        root_vr = float(root_out.critic_means["v_run"][0].item())
        root_cvar = float(root_out.keep_hp_cvar25[0].item())
        root_clear = float(root_out.critic_means["clear_time_sec"][0].item())
        root_value_mix = 0.65 * root_vf + 0.35 * root_vr

        if k_cand == 1:
            return GumbelSearchResult(
                chosen=candidates[0],
                candidates=candidates,
                improved_policy=np.array([1.0], dtype=np.float32),
                completed_q=np.array([root_value_mix], dtype=np.float32),
                visit_counts=np.array([1.0], dtype=np.float32),
                root_v_fight=root_vf,
                root_v_run=root_vr,
                root_cvar_keep_hp=root_cvar,
                root_clear_time_sec=root_clear,
                aux_3s=root_out.aux_3s[0].detach().cpu().numpy(),
                aux_10s=root_out.aux_10s[0].detach().cpu().numpy(),
                next_hidden=root_out.next_hidden.detach(),
                rationale=self._build_rationale(candidates[0], root_vf, root_cvar, obs, steering),
            )

        budget = self.cfg.combat_simulations if obs.in_fight else self.cfg.campaign_simulations
        budget = max(4, int(budget))
        gumbel = self._sample_gumbel(k_cand, rng)

        m_init = min(k_cand, budget)
        active_indices = np.argsort(-(gumbel + prior_logits))[:m_init].tolist()
        num_phases = max(1, int(math.ceil(math.log2(max(2, len(active_indices))))))

        visit_counts = np.zeros(k_cand, dtype=np.float64)
        q_sums = np.zeros(k_cand, dtype=np.float64)
        rem_budget = budget

        for phase in range(num_phases):
            if len(active_indices) <= 1 or rem_budget <= 0:
                break
            phases_left = num_phases - phase
            sims_per_action = max(1, rem_budget // max(1, phases_left * len(active_indices)))

            use_fork_now = (
                self.cfg.hybrid_exact_fork
                and env_for_fork is not None
                and hasattr(env_for_fork, "save_fork")
                and len(active_indices) <= 4
            )

            for idx in active_indices:
                for s_iter in range(sims_per_action):
                    if use_fork_now and s_iter == 0:
                        q_sample = self._exact_fork_rollout(
                            env_for_fork, candidates[idx], self.cfg.exact_fork_slot_base
                        )
                    else:
                        q_sample = self._latent_rollout(s_root, candidates[idx], rng)
                    q_sums[idx] += q_sample
                    visit_counts[idx] += 1.0
                    rem_budget -= 1
                    if rem_budget <= 0:
                        break
                if rem_budget <= 0:
                    break

            max_n = float(np.max(visit_counts))
            q_emp = np.divide(q_sums, np.maximum(1.0, visit_counts))
            sigma_q = self._sigma_transform(q_emp, max_n)
            scores = [(gumbel[i] + prior_logits[i] + sigma_q[i], i) for i in active_indices]
            scores.sort(key=lambda pair: pair[0], reverse=True)
            keep_n = max(1, len(active_indices) // 2)
            active_indices = [pair[1] for pair in scores[:keep_n]]

        # Completed Q-values for provable policy improvement (Danihelka et al., Eq. 11)
        total_visits = float(np.sum(visit_counts))
        visited_mask = visit_counts > 0
        if np.any(visited_mask):
            q_empirical = np.where(visited_mask, q_sums / np.maximum(1.0, visit_counts), 0.0)
            pi_vis_sum = float(np.sum(priors[visited_mask]))
            weighted_q = float(np.sum(priors[visited_mask] * q_empirical[visited_mask])) / max(1e-6, pi_vis_sum)
            v_mix = (root_value_mix + total_visits * weighted_q) / (1.0 + total_visits)
        else:
            q_empirical = np.zeros(k_cand, dtype=np.float64)
            v_mix = root_value_mix

        completed_q = np.where(visited_mask, q_empirical, v_mix)
        max_visits = float(np.max(visit_counts))
        improved_logits = prior_logits + self._sigma_transform(completed_q, max_visits)
        improved_logits = improved_logits - np.max(improved_logits)
        pi_imp = np.exp(improved_logits)
        pi_imp = (pi_imp / np.sum(pi_imp)).astype(np.float32)

        best_idx = active_indices[0] if active_indices else int(np.argmax(pi_imp))
        chosen = candidates[best_idx]
        rationale = self._build_rationale(chosen, root_vf, root_cvar, obs, steering)

        return GumbelSearchResult(
            chosen=chosen,
            candidates=candidates,
            improved_policy=pi_imp,
            completed_q=completed_q.astype(np.float32),
            visit_counts=visit_counts.astype(np.float32),
            root_v_fight=root_vf,
            root_v_run=root_vr,
            root_cvar_keep_hp=root_cvar,
            root_clear_time_sec=root_clear,
            aux_3s=root_out.aux_3s[0].detach().cpu().numpy(),
            aux_10s=root_out.aux_10s[0].detach().cpu().numpy(),
            next_hidden=root_out.next_hidden.detach(),
            rationale=rationale,
        )

    def to_action_packet(self, res: GumbelSearchResult) -> PlannerActionPacket:
        order = np.argsort(-res.improved_policy)[:5]
        priors = np.exp(np.array([c.prior_logit for c in res.candidates]) - max(c.prior_logit for c in res.candidates))
        priors = priors / np.sum(priors)
        cands = [
            CandidateMoveInfo(
                verb=res.candidates[i].verb,
                src=res.candidates[i].src,
                tgt=res.candidates[i].tgt,
                prior=float(priors[i]),
                q_value=float(res.completed_q[i]),
                visits=float(res.visit_counts[i]),
            )
            for i in order.tolist()
        ]
        return PlannerActionPacket(
            verb=res.chosen.verb,
            src=res.chosen.src,
            tgt=res.chosen.tgt,
            p_win_fight=res.root_v_fight,
            p_win_run=res.root_v_run,
            cvar_keep_hp=res.root_cvar_keep_hp,
            pred_clear_sec=res.root_clear_time_sec,
            candidates=cands,
            rationale=res.rationale,
        )

    def explain_action_delta(
        self,
        res: GumbelSearchResult,
        alternative_query: str | None = None,
    ) -> dict[str, Any]:
        """Grounds OpenCode 'Why did you choose X instead of Y?' answers in exact MuZero search numbers."""
        chosen_idx = res.candidates.index(res.chosen)
        alt_idx: int | None = None

        if alternative_query:
            q_low = alternative_query.lower()
            for idx, cand in enumerate(res.candidates):
                if idx != chosen_idx and (q_low in cand.label.lower()):
                    alt_idx = idx
                    break
        if alt_idx is None:
            ranked = np.argsort(-res.improved_policy).tolist()
            for idx in ranked:
                if idx != chosen_idx:
                    alt_idx = idx
                    break

        if alt_idx is None:
            return {
                "chosen_action": res.chosen.label,
                "chosen_q": float(res.completed_q[chosen_idx]),
                "alternative_action": None,
                "delta_q": 0.0,
                "delta_win_pct": 0.0,
                "summary": f"Only legal tactical move was {res.chosen.label}.",
            }

        alt = res.candidates[alt_idx]
        dq = float(res.completed_q[chosen_idx] - res.completed_q[alt_idx])
        dpi = float(res.improved_policy[chosen_idx] - res.improved_policy[alt_idx])
        keep_dmg_3s = float(res.aux_3s[4])
        keep_dmg_10s = float(res.aux_10s[4])

        reasons: list[str] = []
        if res.chosen.verb == 2 and 0 <= res.chosen.tgt < YARD_TARGETS and (res.chosen.tgt % 12) == 4:
            reasons.append("aligns with Permanent +15% Haste column (x=4)")
        if res.chosen.verb == 1 and 72 <= res.chosen.tgt < 76:
            reasons.append(f"clears high-threat pressure in Lane {res.chosen.tgt - 72}")
        if dq >= 0:
            reasons.append(f"yields +{dq * 100.0:.2f}% higher completed MuZero Q-value")
        else:
            reasons.append("explored via Gumbel top-k stochastic tie-break")

        return {
            "chosen_action": res.chosen.label,
            "chosen_q": float(res.completed_q[chosen_idx]),
            "chosen_visits": float(res.visit_counts[chosen_idx]),
            "chosen_pi": float(res.improved_policy[chosen_idx]),
            "alternative_action": alt.label,
            "alternative_q": float(res.completed_q[alt_idx]),
            "alternative_visits": float(res.visit_counts[alt_idx]),
            "alternative_pi": float(res.improved_policy[alt_idx]),
            "delta_q": dq,
            "delta_win_pct": dq * 100.0,
            "delta_policy_mass": dpi,
            "forecast_keep_dmg_3s": keep_dmg_3s,
            "forecast_keep_dmg_10s": keep_dmg_10s,
            "causal_reasons": reasons,
            "summary": (
                f"Chose {res.chosen.label} (Q={res.completed_q[chosen_idx]:.3f}, N={res.visit_counts[chosen_idx]:.0f}) "
                f"over {alt.label} (Q={res.completed_q[alt_idx]:.3f}, N={res.visit_counts[alt_idx]:.0f}): "
                + "; ".join(reasons)
            ),
        }

    @staticmethod
    def _build_rationale(
        chosen: CompositeAction,
        v_fight: float,
        cvar_hp: float,
        obs: ObservationBatch,
        steering: SteeringDirective | None,
    ) -> str:
        carrion_lanes = [l for l in range(4) if float(obs.lanes[l, :, 15].sum()) > 0.5]
        parts: list[str] = []
        if carrion_lanes:
            parts.append(f"Danger Whiskers · Carrion Walker L{carrion_lanes[0]}")
        elif chosen.verb == 2 and 0 <= chosen.tgt < YARD_TARGETS and (chosen.tgt % 12) == 4:
            parts.append(f"Purrfect Haste Line · {v_fight * 100.0:.1f}% Win")
        else:
            parts.append(f"Prowling · {v_fight * 100.0:.1f}% Win (CVaR HP {cvar_hp:.0f})")
        parts.append(chosen.label)
        if steering and steering.directive_text:
            parts.append(f"Steered: {steering.directive_text[:36]}")
        return " | ".join(parts)
