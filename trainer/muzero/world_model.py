"""Stochastic MuZero + EfficientZero-V2 World Model with Afterstates, VQ-Chance & SimSiam L_SSL.

Separates deterministic player action consequences (yard placement / card play -> afterstate `u_t`)
from stochastic environment transitions (belt draws, Trial 12 cost rolls, enemy wave spawns -> VQ code `c_t`).
"""

from __future__ import annotations

from dataclasses import dataclass, field

import torch
import torch.nn as nn
import torch.nn.functional as F

from trainer.env.shm_bridge import NUM_SOURCES, NUM_TARGETS, NUM_VERBS
from trainer.models.backbone import BackboneConfig, BackboneOutput, CatMenuBackbone, HLGaussHead


@dataclass
class WorldModelConfig:
    backbone: BackboneConfig = field(default_factory=BackboneConfig)
    num_chance_codes: int = 32
    chance_dim: int = 64
    vq_commitment_beta: float = 0.25
    vq_ema_decay: float = 0.98
    ssl_proj_dim: int = 128
    ssl_pred_hidden: int = 64


class VQChanceCodebook(nn.Module):
    """Vector-Quantized Chance Codebook (K=32/64) with EMA codebook updates and commitment loss."""

    def __init__(self, d_model: int, num_codes: int = 32, chance_dim: int = 64, beta: float = 0.25, decay: float = 0.98) -> None:
        super().__init__()
        self.num_codes = num_codes
        self.chance_dim = chance_dim
        self.beta = beta
        self.decay = decay

        # Encodes residual between real next latent state s_{t+1} and deterministic afterstate u_t
        self.encoder = nn.Sequential(
            nn.LayerNorm(d_model * 2),
            nn.Linear(d_model * 2, d_model),
            nn.SiLU(),
            nn.Linear(d_model, chance_dim),
        )
        codebook_init = torch.randn(num_codes, chance_dim) * 0.1
        self.register_buffer("codebook", codebook_init.clone())
        self.register_buffer("ema_cluster_size", torch.ones(num_codes))
        self.register_buffer("ema_embed_sum", codebook_init.clone())

    def encode_chance_target(
        self, afterstate_u: torch.Tensor, real_next_s: torch.Tensor, update_ema: bool = True
    ) -> tuple[torch.Tensor, torch.Tensor, torch.Tensor]:
        """Maps `(u_t, sg(s_{t+1}^real))` -> `(quantized_code [B, C], code_idx [B], commitment_loss)`."""
        z_e = self.encoder(torch.cat([afterstate_u.detach(), real_next_s.detach()], dim=-1))  # [B, C]
        # Pairwise squared Euclidean distance ||z_e - e_k||^2
        dists = (
            z_e.pow(2).sum(dim=-1, keepdim=True)
            + self.codebook.pow(2).sum(dim=-1).unsqueeze(0)
            - 2.0 * torch.matmul(z_e, self.codebook.t())
        )
        code_idx = dists.argmin(dim=-1)  # [B]
        z_q = F.embedding(code_idx, self.codebook)

        if self.training and update_ema:
            with torch.no_grad():
                one_hot = F.one_hot(code_idx, num_classes=self.num_codes).to(z_e.dtype)  # [B, K]
                batch_counts = one_hot.sum(dim=0)
                batch_sums = torch.matmul(one_hot.t(), z_e)
                self.ema_cluster_size.mul_(self.decay).add_(batch_counts, alpha=1.0 - self.decay)
                self.ema_embed_sum.mul_(self.decay).add_(batch_sums, alpha=1.0 - self.decay)

                n_total = self.ema_cluster_size.sum()
                smoothed = (self.ema_cluster_size + 1e-5) / (n_total + self.num_codes * 1e-5) * n_total
                self.codebook.copy_(self.ema_embed_sum / smoothed.unsqueeze(-1))

        commit_loss = self.beta * F.mse_loss(z_e, z_q.detach())
        # Straight-through estimator
        z_q_st = z_e + (z_q - z_e).detach()
        return z_q_st, code_idx, commit_loss

    def lookup(self, code_idx: torch.Tensor) -> torch.Tensor:
        return F.embedding(code_idx.clamp(0, self.num_codes - 1), self.codebook)


class SimSiamConsistencyHead(nn.Module):
    """EfficientZero-V2 Self-Supervised Temporal Consistency (L_SSL) projector + predictor."""

    def __init__(self, d_model: int, proj_dim: int = 128, pred_hidden: int = 64) -> None:
        super().__init__()
        self.projector = nn.Sequential(
            nn.Linear(d_model, proj_dim),
            nn.LayerNorm(proj_dim),
            nn.SiLU(),
            nn.Linear(proj_dim, proj_dim),
            nn.LayerNorm(proj_dim),
        )
        self.predictor = nn.Sequential(
            nn.Linear(proj_dim, pred_hidden),
            nn.LayerNorm(pred_hidden),
            nn.SiLU(),
            nn.Linear(pred_hidden, proj_dim),
        )

    def loss(self, unrolled_s: torch.Tensor, real_target_s: torch.Tensor) -> torch.Tensor:
        proj_pred = self.predictor(self.projector(unrolled_s))
        with torch.no_grad():
            proj_tgt = self.projector(real_target_s.detach())
        cos_sim = F.cosine_similarity(proj_pred, proj_tgt, dim=-1)
        return (1.0 - cos_sim).mean()


class MuZeroWorldModel(nn.Module):
    """Complete Stochastic MuZero World Model wrapping CatMenuBackbone."""

    def __init__(self, cfg: WorldModelConfig | None = None) -> None:
        super().__init__()
        self.cfg = cfg or WorldModelConfig()
        d = self.cfg.backbone.d_model

        self.backbone = CatMenuBackbone(self.cfg.backbone)
        self.verb_emb = nn.Embedding(NUM_VERBS, d)
        self.src_emb = nn.Embedding(NUM_SOURCES, d)
        self.tgt_emb = nn.Embedding(NUM_TARGETS, d)
        self.action_proj = nn.Linear(d * 3, d)

        # Deterministic Afterstate psi(s_t, a_t) -> u_t
        self.afterstate_net = nn.Sequential(
            nn.LayerNorm(d * 2),
            nn.Linear(d * 2, d * 2),
            nn.GELU(),
            nn.Linear(d * 2, d),
            nn.LayerNorm(d),
        )
        self.afterstate_value = HLGaussHead(d, 0.0, 1.0, self.cfg.backbone.hl_gauss_bins)
        self.chance_prior_head = nn.Linear(d, self.cfg.num_chance_codes)
        self.vq_chance = VQChanceCodebook(
            d_model=d,
            num_codes=self.cfg.num_chance_codes,
            chance_dim=self.cfg.chance_dim,
            beta=self.cfg.vq_commitment_beta,
            decay=self.cfg.vq_ema_decay,
        )

        # Stochastic transition g(u_t, c_t) -> (s_{t+1}, r_hat_t)
        self.transition_net = nn.Sequential(
            nn.LayerNorm(d + self.cfg.chance_dim),
            nn.Linear(d + self.cfg.chance_dim, d * 2),
            nn.GELU(),
            nn.Linear(d * 2, d),
            nn.LayerNorm(d),
        )
        self.reward_head = HLGaussHead(d, -2.0, 2.0, self.cfg.backbone.hl_gauss_bins)

        # Latent policy prior heads for internal MCTS nodes where raw spatial grids are unrolled in latent space
        self.latent_verb_head = nn.Linear(d, NUM_VERBS)
        self.latent_src_head = nn.Linear(d, NUM_SOURCES)
        self.latent_tgt_head = nn.Linear(d, NUM_TARGETS)

        self.ssl_head = SimSiamConsistencyHead(d, self.cfg.ssl_proj_dim, self.cfg.ssl_pred_hidden)

    def initial_inference(
        self,
        obs_tensors: dict[str, torch.Tensor],
        h_prev: torch.Tensor | None = None,
        deterministic: bool = True,
    ) -> BackboneOutput:
        return self.backbone(obs_tensors, h_prev=h_prev, deterministic=deterministic)

    def embed_action(self, verb: torch.Tensor, src: torch.Tensor, tgt: torch.Tensor) -> torch.Tensor:
        ve = self.verb_emb(verb.clamp(0, NUM_VERBS - 1).long())
        se = self.src_emb(src.clamp(0, NUM_SOURCES - 1).long())
        te = self.tgt_emb(tgt.clamp(0, NUM_TARGETS - 1).long())
        return self.action_proj(torch.cat([ve, se, te], dim=-1))

    def afterstate_step(
        self, s_t: torch.Tensor, verb: torch.Tensor, src: torch.Tensor, tgt: torch.Tensor
    ) -> tuple[torch.Tensor, torch.Tensor, torch.Tensor]:
        """Returns `(afterstate_u [B, D], chance_logits [B, K], afterstate_q_fight [B])`."""
        a_emb = self.embed_action(verb, src, tgt)
        u_t = s_t + self.afterstate_net(torch.cat([s_t, a_emb], dim=-1))
        chance_logits = self.chance_prior_head(u_t)
        q_after = self.afterstate_value.expected_value(self.afterstate_value(u_t))
        return u_t, chance_logits, q_after

    def stochastic_transition(
        self, afterstate_u: torch.Tensor, chance_vec_or_idx: torch.Tensor
    ) -> tuple[torch.Tensor, torch.Tensor, torch.Tensor]:
        """Returns `(s_next [B, D], reward_logits [B, bins], reward_mean [B])`."""
        if chance_vec_or_idx.dtype in (torch.int32, torch.int64):
            c_vec = self.vq_chance.lookup(chance_vec_or_idx)
        else:
            c_vec = chance_vec_or_idx
        s_next = afterstate_u + self.transition_net(torch.cat([afterstate_u, c_vec], dim=-1))
        r_logits = self.reward_head(s_next)
        r_mean = self.reward_head.expected_value(r_logits)
        return s_next, r_logits, r_mean

    def latent_value_and_policy(
        self, s_latent: torch.Tensor, cvar_alpha: float = 0.25
    ) -> tuple[torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor]:
        """Evaluates latent unrolled node `s_latent` -> `(v_fight, v_run, keep_cvar, verb_logits, src_logits, tgt_logits)`."""
        _, means, cvar_hp, _, _ = self.backbone.critics(s_latent, cvar_alpha=cvar_alpha)
        return (
            means["v_fight"],
            means["v_run"],
            cvar_hp,
            self.latent_verb_head(s_latent),
            self.latent_src_head(s_latent),
            self.latent_tgt_head(s_latent),
        )
