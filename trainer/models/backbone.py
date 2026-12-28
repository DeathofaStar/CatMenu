"""Mod-Invariant Recurrent Relational + Mamba-2 + Pointer-Network + HL-Gauss Backbone.

Processes the full Procession Engine observation space:
- `entity_ir` [B, 96, 64] + `entities` [B, 96, 40] -> zero-ID-ceiling Mechanics IR tokens
- `edges` [B, 256, 3] -> 5-relation edge-biased Multi-Head Self-Attention
- `yard` [B, 12, 6, 28] -> 2D Axial Row/Column Attention + Depthwise Residual Conv
- `lanes` [B, 4, 16, 24] -> Multi-scale Dilated 1D ConvNeXt (kernels 3 & 5, dilations 1 & 2)
- `piles` [B, 32, 4] -> Permutation-invariant card-counting DeepSets encoder
- `Mamba2RecurrentBlock` -> Selective State-Space recurrent core (with pure-PyTorch opset-17 scan)
- `PointerActionHead` -> Autoregressive Verb -> Source -> Target pointer logits with strict -1e9 legal masks
- `CriticAndAuxHeads` -> 51-bin HL-Gauss distributional critics (with CVaR) + +3s/+10s physics heads
"""

from __future__ import annotations

from dataclasses import dataclass
import math
from typing import Sequence

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

from trainer.env.shm_bridge import (
    NUM_SOURCES,
    NUM_TARGETS,
    NUM_VERBS,
    UNTARGETED_INDEX,
    VERB_MASK_OFFSET,
    YARD_TARGETS,
    ObservationBatch,
)

try:
    from mamba_ssm import Mamba2 as _CudaMamba2  # type: ignore[import-not-found]

    HAS_MAMBA_SSM = True
except Exception:
    _CudaMamba2 = None
    HAS_MAMBA_SSM = False

MASK_NEG_INF = -1.0e9


@dataclass
class BackboneConfig:
    d_model: int = 128
    n_heads: int = 4
    n_rel_types: int = 5
    ssm_state_dim: int = 16
    ssm_expand: int = 1
    hl_gauss_bins: int = 51
    hl_gauss_sigma_ratio: float = 0.75
    dropout: float = 0.0

    @property
    def d_inner(self) -> int:
        return self.d_model * self.ssm_expand


@dataclass
class BackboneOutput:
    latent_state: torch.Tensor         # [B, d_model]
    next_hidden: torch.Tensor          # [B, d_inner, ssm_state_dim]
    entity_tokens: torch.Tensor        # [B, 96, d_model]
    yard_tokens: torch.Tensor          # [B, 72, d_model]
    lane_tokens: torch.Tensor          # [B, 4, d_model]
    verb_logits: torch.Tensor          # [B, 16]
    chosen_verb: torch.Tensor          # [B]
    src_logits: torch.Tensor           # [B, 96]
    chosen_src: torch.Tensor           # [B]
    tgt_logits: torch.Tensor           # [B, 88]
    chosen_tgt: torch.Tensor           # [B]
    joint_log_prob: torch.Tensor       # [B]
    entropy: torch.Tensor              # [B]
    critic_logits: dict[str, torch.Tensor]
    critic_means: dict[str, torch.Tensor]
    keep_hp_cvar25: torch.Tensor       # [B]
    aux_3s: torch.Tensor               # [B, 6] (4 lane shifts, keep_dmg, supply_vel)
    aux_10s: torch.Tensor              # [B, 6]


def obs_batch_to_tensors(
    batch: ObservationBatch | Sequence[ObservationBatch],
    device: torch.device | str = "cpu",
) -> dict[str, torch.Tensor]:
    items = [batch] if isinstance(batch, ObservationBatch) else list(batch)
    return {
        "yard": torch.as_tensor(np.stack([o.yard for o in items], axis=0), dtype=torch.float32, device=device),
        "lanes": torch.as_tensor(np.stack([o.lanes for o in items], axis=0), dtype=torch.float32, device=device),
        "entities": torch.as_tensor(np.stack([o.entities for o in items], axis=0), dtype=torch.float32, device=device),
        "entity_ir": torch.as_tensor(np.stack([o.entity_ir for o in items], axis=0), dtype=torch.float32, device=device),
        "edges": torch.as_tensor(np.stack([o.edges for o in items], axis=0), dtype=torch.long, device=device),
        "piles": torch.as_tensor(np.stack([o.piles for o in items], axis=0), dtype=torch.float32, device=device),
        "glob": torch.as_tensor(np.stack([o.glob for o in items], axis=0), dtype=torch.float32, device=device),
        "verb_mask": torch.as_tensor(np.stack([o.verb_mask for o in items], axis=0), dtype=torch.float32, device=device),
        "src_mask": torch.as_tensor(np.stack([o.src_mask for o in items], axis=0), dtype=torch.float32, device=device),
        "tgt_mask": torch.as_tensor(np.stack([o.tgt_mask for o in items], axis=0), dtype=torch.float32, device=device),
        "src_yard_mask": torch.as_tensor(
            np.stack([o.src_yard_mask for o in items], axis=0), dtype=torch.float32, device=device
        ),
    }


class MechanicsEmbedder(nn.Module):
    """Zero-vocabulary-ceiling entity encoder fusing 64-dim SHA-256 Mechanics IR with 40-dim live stats."""

    def __init__(self, d_model: int) -> None:
        super().__init__()
        self.ir_proj = nn.Linear(64, d_model)
        self.ir_gate = nn.Linear(64, d_model)
        self.stat_proj = nn.Linear(40, d_model)
        self.out_mlp = nn.Sequential(
            nn.LayerNorm(d_model),
            nn.Linear(d_model, d_model),
            nn.SiLU(),
            nn.Linear(d_model, d_model),
        )

    def forward(self, entities: torch.Tensor, entity_ir: torch.Tensor) -> torch.Tensor:
        active = (entities[..., 0:1] > 0.5).to(entities.dtype)
        ir_feat = self.ir_proj(entity_ir) * torch.sigmoid(self.ir_gate(entity_ir))
        fused = ir_feat + self.stat_proj(entities)
        return self.out_mlp(fused) * active


class RelationalEntityEncoder(nn.Module):
    """Multi-head self-attention with learned 5-relation edge-bias tensor over [B, 96, d_model]."""

    def __init__(self, d_model: int, n_heads: int = 4, n_rel_types: int = 5) -> None:
        super().__init__()
        if d_model % n_heads != 0:
            raise ValueError(f"d_model ({d_model}) must be divisible by n_heads ({n_heads})")
        self.d_model = d_model
        self.n_heads = n_heads
        self.head_dim = d_model // n_heads
        self.n_rel_types = n_rel_types

        self.norm1 = nn.LayerNorm(d_model)
        self.qkv = nn.Linear(d_model, 3 * d_model)
        self.out_proj = nn.Linear(d_model, d_model)
        self.rel_bias = nn.Embedding(n_rel_types, n_heads)

        self.norm2 = nn.LayerNorm(d_model)
        self.ffn = nn.Sequential(
            nn.Linear(d_model, d_model * 2),
            nn.GELU(),
            nn.Linear(d_model * 2, d_model),
        )

    def _compute_edge_bias(self, edges: torch.Tensor, dtype: torch.dtype) -> torch.Tensor:
        # edges: [B, E=256, 3] -> O(E * H) opset-17 ScatterElements(add) into [B, H, 96, 96]
        bsz = edges.shape[0]
        src_idx = edges[..., 0].clamp(0, NUM_SOURCES - 1).long()
        dst_idx = edges[..., 1].clamp(0, NUM_SOURCES - 1).long()
        rel_idx = edges[..., 2].clamp(0, self.n_rel_types - 1).long()
        valid = ((edges[..., 0] >= 0) & (edges[..., 1] >= 0) & (edges[..., 2] >= 0)).to(dtype).unsqueeze(-1)

        edge_h = self.rel_bias(rel_idx).to(dtype) * valid  # [B, E, H]
        flat_pair = (src_idx * NUM_SOURCES + dst_idx).unsqueeze(-1).expand(-1, -1, self.n_heads)  # [B, E, H]
        bias_flat = torch.zeros((bsz, NUM_SOURCES * NUM_SOURCES, self.n_heads), dtype=dtype, device=edges.device)
        bias_flat = bias_flat.scatter_add(1, flat_pair, edge_h)
        return bias_flat.reshape(bsz, NUM_SOURCES, NUM_SOURCES, self.n_heads).permute(0, 3, 1, 2)

    def forward(self, tokens: torch.Tensor, entities_raw: torch.Tensor, edges: torch.Tensor) -> torch.Tensor:
        bsz, n_tok, _ = tokens.shape
        x = self.norm1(tokens)
        qkv = self.qkv(x).reshape(bsz, n_tok, 3, self.n_heads, self.head_dim).permute(2, 0, 3, 1, 4)
        q, k, v = qkv[0], qkv[1], qkv[2]  # [B, H, N, D_h]

        scores = torch.matmul(q, k.transpose(-2, -1)) / math.sqrt(self.head_dim)
        scores = scores + self._compute_edge_bias(edges, tokens.dtype)

        # Keep token 0 always attendable so softmax never sees an all -inf row (pure float32 mask for ONNX ORT)
        active_f = (entities_raw[..., 0] > 0.5).to(tokens.dtype)
        tok0_f = F.one_hot(
            torch.zeros(bsz, dtype=torch.long, device=tokens.device), num_classes=n_tok
        ).to(tokens.dtype)
        key_valid = ((active_f + tok0_f) > 0.5).unsqueeze(1).unsqueeze(2)  # [B, 1, 1, N]
        scores = torch.where(key_valid, scores, torch.full_like(scores, -1.0e4))

        attn = torch.softmax(scores, dim=-1)
        ctx = torch.matmul(attn, v).transpose(1, 2).reshape(bsz, n_tok, self.d_model)
        tokens = tokens + self.out_proj(ctx)
        tokens = tokens + self.ffn(self.norm2(tokens))
        return tokens


class YardAxialEncoder(nn.Module):
    """2D 12x6 Yard depthwise-separable residual conv + Fused Row/Column Axial Self-Attention."""

    def __init__(self, d_model: int, n_heads: int = 4) -> None:
        super().__init__()
        self.d_model = d_model
        self.n_heads = n_heads
        self.head_dim = d_model // n_heads
        self.stem = nn.Conv2d(28, d_model, kernel_size=1)
        self.dw_conv = nn.Conv2d(d_model, d_model, kernel_size=3, padding=1, groups=d_model)
        self.pw_conv = nn.Conv2d(d_model, d_model, kernel_size=1)
        self.row_pos = nn.Parameter(torch.randn(1, 1, 12, d_model) * 0.02)
        self.col_pos = nn.Parameter(torch.randn(1, 6, 1, d_model) * 0.02)

        self.norm_row = nn.LayerNorm(d_model)
        self.row_qkv = nn.Linear(d_model, 3 * d_model)
        self.row_out = nn.Linear(d_model, d_model)

        self.norm_col = nn.LayerNorm(d_model)
        self.col_qkv = nn.Linear(d_model, 3 * d_model)
        self.col_out = nn.Linear(d_model, d_model)
        self.norm_out = nn.LayerNorm(d_model)

    def forward(self, yard: torch.Tensor) -> torch.Tensor:
        # yard: [B, W=12, H=6, C=28] -> conv layout [B, C=28, H=6, W=12]
        bsz = yard.shape[0]
        scale = 1.0 / math.sqrt(self.head_dim)
        feat = yard.permute(0, 3, 2, 1).contiguous()  # [B, 28, 6, 12]
        x = self.stem(feat)
        x = x + self.pw_conv(F.gelu(self.dw_conv(x)))

        # Grid tokens [B, H=6, W=12, D] so flatten(1, 2) maps (y, x) -> y * 12 + x
        grid = x.permute(0, 2, 3, 1) + self.row_pos + self.col_pos

        # Fused Row attention across W=12 for each of the 6 rows
        rqkv = self.row_qkv(self.norm_row(grid)).reshape(bsz * 6, 12, 3, self.n_heads, self.head_dim).permute(2, 0, 3, 1, 4)
        rq, rk, rv = rqkv[0], rqkv[1], rqkv[2]
        r_attn = torch.softmax(torch.matmul(rq, rk.transpose(-2, -1)) * scale, dim=-1)
        r_ctx = torch.matmul(r_attn, rv).transpose(1, 2).reshape(bsz, 6, 12, self.d_model)
        grid = grid + self.row_out(r_ctx)

        # Fused Column attention across H=6 for each of the 12 columns
        grid_t = grid.transpose(1, 2)  # [B, 12, 6, D]
        cqkv = self.col_qkv(self.norm_col(grid_t)).reshape(bsz * 12, 6, 3, self.n_heads, self.head_dim).permute(2, 0, 3, 1, 4)
        cq, ck, cv = cqkv[0], cqkv[1], cqkv[2]
        c_attn = torch.softmax(torch.matmul(cq, ck.transpose(-2, -1)) * scale, dim=-1)
        c_ctx = torch.matmul(c_attn, cv).transpose(1, 2).reshape(bsz, 12, 6, self.d_model)
        grid = (grid_t + self.col_out(c_ctx)).transpose(1, 2)

        return self.norm_out(grid.reshape(bsz, YARD_TARGETS, self.d_model))


class LaneMultiScaleConvNeXt(nn.Module):
    """Multi-scale dilated 1D ConvNeXt (kernels 3 & 5, dilations 1 & 2) over 4 tug-of-war lanes."""

    def __init__(self, d_model: int) -> None:
        super().__init__()
        self.stem = nn.Conv1d(24, d_model, kernel_size=1)
        self.dw_k3_d1 = nn.Conv1d(d_model, d_model, kernel_size=3, padding=1, dilation=1, groups=d_model)
        self.dw_k5_d2 = nn.Conv1d(d_model, d_model, kernel_size=5, padding=4, dilation=2, groups=d_model)
        self.pw1 = nn.Linear(d_model, d_model * 2)
        self.pw2 = nn.Linear(d_model * 2, d_model)
        self.norm = nn.LayerNorm(d_model)
        self.pool_proj = nn.Sequential(
            nn.Linear(d_model * 3, d_model),
            nn.GELU(),
            nn.LayerNorm(d_model),
        )

    def forward(self, lanes: torch.Tensor) -> torch.Tensor:
        # lanes: [B, 4, 16, 24]
        bsz = lanes.shape[0]
        x = lanes.reshape(bsz * 4, 16, 24).transpose(1, 2)  # [B*4, 24, 16]
        x = self.stem(x)
        ms = 0.5 * (self.dw_k3_d1(x) + self.dw_k5_d2(x))
        ms_t = self.norm(ms.transpose(1, 2))
        x = x + self.pw2(F.gelu(self.pw1(ms_t))).transpose(1, 2)  # [B*4, D, 16]

        mean_bin = x.mean(dim=-1)
        keep_front = x[..., 0]
        portal_back = x[..., -1]
        pooled = self.pool_proj(torch.cat([mean_bin, keep_front, portal_back], dim=-1))
        return pooled.reshape(bsz, 4, -1)


class PileMultisetEncoder(nn.Module):
    """Permutation-invariant DeepSets encoder over exact Draw/Discard/Exhaust card-counting multisets."""

    def __init__(self, d_model: int) -> None:
        super().__init__()
        self.slot_mlp = nn.Sequential(
            nn.Linear(4, d_model),
            nn.SiLU(),
            nn.Linear(d_model, d_model),
        )
        self.out_mlp = nn.Sequential(
            nn.LayerNorm(d_model * 2),
            nn.Linear(d_model * 2, d_model),
            nn.GELU(),
        )

    def forward(self, piles: torch.Tensor) -> torch.Tensor:
        # piles: [B, 32, 4]
        h = self.slot_mlp(piles)
        present = (piles.abs().sum(dim=-1, keepdim=True) > 1e-6).to(piles.dtype)
        denom = present.sum(dim=1).clamp(min=1.0)
        mean_pool = (h * present).sum(dim=1) / denom
        max_pool = h.max(dim=1).values
        return self.out_mlp(torch.cat([mean_pool, max_pool], dim=-1))


class Mamba2RecurrentBlock(nn.Module):
    """Selective State-Space (Mamba-2 / Gated-SSM) recurrent core with opset-17 single-step & sequence scan."""

    def __init__(self, d_model: int, d_inner: int, ssm_state_dim: int = 16) -> None:
        super().__init__()
        self.d_model = d_model
        self.d_inner = d_inner
        self.ssm_state_dim = ssm_state_dim

        self.norm = nn.LayerNorm(d_model)
        self.in_proj = nn.Linear(d_model, d_inner * 2)
        self.dt_proj = nn.Linear(d_inner, d_inner)
        self.b_proj = nn.Linear(d_inner, ssm_state_dim)
        self.c_proj = nn.Linear(d_inner, ssm_state_dim)

        a_init = torch.arange(1, ssm_state_dim + 1, dtype=torch.float32).unsqueeze(0).repeat(d_inner, 1)
        self.a_log = nn.Parameter(torch.log(a_init))
        self.d_skip = nn.Parameter(torch.ones(d_inner))
        self.out_proj = nn.Linear(d_inner, d_model)

        nn.init.constant_(self.dt_proj.bias, -1.5)

    def init_hidden(self, batch_size: int = 1, device: torch.device | str = "cpu") -> torch.Tensor:
        return torch.zeros(batch_size, self.d_inner, self.ssm_state_dim, dtype=torch.float32, device=device)

    def forward_step(self, z_t: torch.Tensor, h_prev: torch.Tensor) -> tuple[torch.Tensor, torch.Tensor]:
        x_norm = self.norm(z_t)
        xz = self.in_proj(x_norm)
        x_branch, z_gate = xz.chunk(2, dim=-1)  # [B, d_inner]
        x_act = F.silu(x_branch)

        dt = F.softplus(self.dt_proj(x_act)).clamp(min=1e-4, max=5.0).unsqueeze(-1)  # [B, d_inner, 1]
        a_neg = -torch.exp(self.a_log).unsqueeze(0)  # [1, d_inner, N_state]
        b_t = self.b_proj(x_act).unsqueeze(1)        # [B, 1, N_state]
        c_t = self.c_proj(x_act).unsqueeze(1)        # [B, 1, N_state]

        a_bar = torch.exp(dt * a_neg)                # [B, d_inner, N_state]
        b_bar = dt * b_t                             # [B, d_inner, N_state]
        h_next = a_bar * h_prev + b_bar * x_act.unsqueeze(-1)

        y = (h_next * c_t).sum(dim=-1) + self.d_skip.unsqueeze(0) * x_act
        y = y * F.silu(z_gate)
        return z_t + self.out_proj(y), h_next

    def forward_sequence(
        self, z_seq: torch.Tensor, h_init: torch.Tensor | None = None
    ) -> tuple[torch.Tensor, torch.Tensor]:
        # z_seq: [B, T, d_model]
        bsz, seq_len, _ = z_seq.shape
        h = self.init_hidden(bsz, z_seq.device) if h_init is None else h_init
        outputs: list[torch.Tensor] = []
        for t in range(seq_len):
            s_t, h = self.forward_step(z_seq[:, t], h)
            outputs.append(s_t)
        return torch.stack(outputs, dim=1), h


class PointerActionHead(nn.Module):
    """Autoregressive Factored Pointer-Network Action Decoder with strict -1e9 legal masking."""

    def __init__(self, d_model: int) -> None:
        super().__init__()
        self.d_model = d_model
        self.verb_head = nn.Sequential(
            nn.LayerNorm(d_model),
            nn.Linear(d_model, d_model),
            nn.SiLU(),
            nn.Linear(d_model, NUM_VERBS),
        )
        self.verb_emb = nn.Embedding(NUM_VERBS, d_model)
        self.src_query = nn.Linear(d_model, d_model)
        self.src_key = nn.Linear(d_model, d_model)

        self.tgt_query = nn.Linear(d_model, d_model)
        self.tgt_key = nn.Linear(d_model, d_model)
        # Targets 76..87 (11 unit/sub-slot targets + index 87 UNTARGETED)
        self.extra_target_basis = nn.Parameter(torch.randn(1, 12, d_model) * 0.02)
        self.extra_target_ctx = nn.Linear(d_model, d_model)

    @staticmethod
    def _apply_strict_mask(raw_logits: torch.Tensor, mask: torch.Tensor, fallback_idx: int = 0) -> torch.Tensor:
        valid_f = (mask > 0.5).to(raw_logits.dtype)
        any_valid = valid_f.sum(dim=-1, keepdim=True) > 0.5
        fb_indices = torch.full((raw_logits.shape[0],), fallback_idx, dtype=torch.long, device=raw_logits.device)
        fallback_f = F.one_hot(fb_indices, num_classes=raw_logits.shape[-1]).to(raw_logits.dtype)
        safe_valid_f = torch.where(any_valid, valid_f, fallback_f)
        return torch.where(safe_valid_f > 0.5, raw_logits, torch.full_like(raw_logits, MASK_NEG_INF))

    def build_target_bank(
        self, s_t: torch.Tensor, yard_tokens: torch.Tensor, lane_tokens: torch.Tensor
    ) -> torch.Tensor:
        bsz = s_t.shape[0]
        extra = self.extra_target_basis.expand(bsz, -1, -1) + self.extra_target_ctx(s_t).unsqueeze(1)
        return torch.cat([yard_tokens, lane_tokens, extra], dim=1)  # [B, 72 + 4 + 12 = 88, D]

    def compute_verb_logits(self, s_t: torch.Tensor, verb_mask: torch.Tensor) -> torch.Tensor:
        raw = self.verb_head(s_t)
        return self._apply_strict_mask(raw, verb_mask, fallback_idx=0)

    def compute_src_logits(
        self,
        s_t: torch.Tensor,
        entity_tokens: torch.Tensor,
        chosen_verb: torch.Tensor,
        src_mask: torch.Tensor,
    ) -> torch.Tensor:
        q = self.src_query(s_t + self.verb_emb(chosen_verb)).unsqueeze(1)  # [B, 1, D]
        k = self.src_key(entity_tokens)                                    # [B, 96, D]
        raw = torch.matmul(q, k.transpose(-2, -1)).squeeze(1) / math.sqrt(self.d_model)

        # Gather per-batch mask row src_mask[b, chosen_verb[b]] via one-hot matmul (ONNX-friendly)
        v_oh = F.one_hot(chosen_verb.clamp(0, NUM_VERBS - 1), num_classes=NUM_VERBS).to(src_mask.dtype)
        active_src_mask = torch.matmul(v_oh.unsqueeze(1), src_mask).squeeze(1)  # [B, 96]
        return self._apply_strict_mask(raw, active_src_mask, fallback_idx=0)

    def compute_tgt_logits(
        self,
        s_t: torch.Tensor,
        entity_tokens: torch.Tensor,
        target_bank: torch.Tensor,
        chosen_verb: torch.Tensor,
        chosen_src: torch.Tensor,
        tgt_mask: torch.Tensor,
        src_yard_mask: torch.Tensor,
    ) -> torch.Tensor:
        s_oh = F.one_hot(chosen_src.clamp(0, NUM_SOURCES - 1), num_classes=NUM_SOURCES).to(entity_tokens.dtype)
        src_emb = torch.matmul(s_oh.unsqueeze(1), entity_tokens).squeeze(1)  # [B, D]

        q = self.tgt_query(s_t + self.verb_emb(chosen_verb) + src_emb).unsqueeze(1)  # [B, 1, D]
        k = self.tgt_key(target_bank)                                                # [B, 88, D]
        raw = torch.matmul(q, k.transpose(-2, -1)).squeeze(1) / math.sqrt(self.d_model)

        v_oh = F.one_hot(chosen_verb.clamp(0, NUM_VERBS - 1), num_classes=NUM_VERBS).to(tgt_mask.dtype)
        base_tgt_mask = torch.matmul(v_oh.unsqueeze(1), tgt_mask).squeeze(1)  # [B, 88]

        # Intersect yard footprint placement legality when chosen_verb == 2 (PlaceBuilding)
        sy_row = torch.matmul(s_oh.unsqueeze(1), src_yard_mask).squeeze(1)  # [B, 72]
        is_place_bld = (chosen_verb == 2).unsqueeze(-1)
        yard_slice = torch.where(is_place_bld, base_tgt_mask[:, :YARD_TARGETS] * sy_row, base_tgt_mask[:, :YARD_TARGETS])
        combined_mask = torch.cat([yard_slice, base_tgt_mask[:, YARD_TARGETS:]], dim=-1)
        return self._apply_strict_mask(raw, combined_mask, fallback_idx=UNTARGETED_INDEX)

    def forward(
        self,
        s_t: torch.Tensor,
        entity_tokens: torch.Tensor,
        yard_tokens: torch.Tensor,
        lane_tokens: torch.Tensor,
        verb_mask: torch.Tensor,
        src_mask: torch.Tensor,
        tgt_mask: torch.Tensor,
        src_yard_mask: torch.Tensor,
        forced_actions: tuple[torch.Tensor, torch.Tensor, torch.Tensor] | None = None,
        deterministic: bool = False,
    ) -> tuple[torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor]:
        v_logits = self.compute_verb_logits(s_t, verb_mask)
        v_logp_all = F.log_softmax(v_logits, dim=-1)
        v_probs = torch.softmax(v_logits, dim=-1)
        if forced_actions is not None:
            v_act = forced_actions[0].long()
        elif deterministic:
            v_act = v_logits.argmax(dim=-1)
        else:
            v_act = torch.multinomial(v_probs, num_samples=1).squeeze(-1)

        s_logits = self.compute_src_logits(s_t, entity_tokens, v_act, src_mask)
        s_logp_all = F.log_softmax(s_logits, dim=-1)
        s_probs = torch.softmax(s_logits, dim=-1)
        if forced_actions is not None:
            s_act = forced_actions[1].long()
        elif deterministic:
            s_act = s_logits.argmax(dim=-1)
        else:
            s_act = torch.multinomial(s_probs, num_samples=1).squeeze(-1)

        target_bank = self.build_target_bank(s_t, yard_tokens, lane_tokens)
        t_logits = self.compute_tgt_logits(s_t, entity_tokens, target_bank, v_act, s_act, tgt_mask, src_yard_mask)
        t_logp_all = F.log_softmax(t_logits, dim=-1)
        t_probs = torch.softmax(t_logits, dim=-1)
        if forced_actions is not None:
            t_act = forced_actions[2].long()
        elif deterministic:
            t_act = t_logits.argmax(dim=-1)
        else:
            t_act = torch.multinomial(t_probs, num_samples=1).squeeze(-1)

        joint_logp = (
            v_logp_all.gather(-1, v_act.unsqueeze(-1)).squeeze(-1)
            + s_logp_all.gather(-1, s_act.unsqueeze(-1)).squeeze(-1)
            + t_logp_all.gather(-1, t_act.unsqueeze(-1)).squeeze(-1)
        )
        ent = (
            -(v_probs * v_logp_all.clamp(min=-30.0)).sum(dim=-1)
            - (s_probs * s_logp_all.clamp(min=-30.0)).sum(dim=-1)
            - (t_probs * t_logp_all.clamp(min=-30.0)).sum(dim=-1)
        )
        return v_logits, v_act, s_logits, s_act, t_logits, t_act, joint_logp, ent


class HLGaussHead(nn.Module):
    """51-bin Histogram-Loss Gaussian (HL-Gauss) distributional head with exact mean & CVaR_alpha."""

    def __init__(self, d_model: int, vmin: float, vmax: float, num_bins: int = 51, sigma_ratio: float = 0.75) -> None:
        super().__init__()
        self.vmin = float(vmin)
        self.vmax = float(vmax)
        self.num_bins = int(num_bins)
        self.bin_width = (self.vmax - self.vmin) / self.num_bins
        self.sigma = max(1e-5, self.bin_width * sigma_ratio)
        self.net = nn.Sequential(
            nn.Linear(d_model, d_model),
            nn.SiLU(),
            nn.Linear(d_model, self.num_bins),
        )
        edges = torch.linspace(self.vmin, self.vmax, self.num_bins + 1)
        centers = 0.5 * (edges[:-1] + edges[1:])
        self.register_buffer("bin_edges", edges)
        self.register_buffer("bin_centers", centers)

    def forward(self, s_t: torch.Tensor) -> torch.Tensor:
        return self.net(s_t)

    def expected_value(self, logits: torch.Tensor) -> torch.Tensor:
        probs = torch.softmax(logits, dim=-1)
        return (probs * self.bin_centers.unsqueeze(0)).sum(dim=-1)

    def cvar(self, logits: torch.Tensor, alpha: float = 0.25) -> torch.Tensor:
        alpha_clamped = float(max(1e-3, min(1.0, alpha)))
        probs = torch.softmax(logits, dim=-1)
        cdf_prev = torch.cumsum(probs, dim=-1) - probs
        rem = (alpha_clamped - cdf_prev).clamp(min=0.0)
        tail_weight = torch.minimum(probs, rem) / alpha_clamped
        return (tail_weight * self.bin_centers.unsqueeze(0)).sum(dim=-1)

    def target_distribution(self, target_scalars: torch.Tensor) -> torch.Tensor:
        clamped = target_scalars.clamp(self.vmin, self.vmax).unsqueeze(-1)  # [B, 1]
        denom = math.sqrt(2.0) * self.sigma
        cdf_vals = 0.5 * (1.0 + torch.erf((self.bin_edges.unsqueeze(0) - clamped) / denom))
        bin_probs = (cdf_vals[:, 1:] - cdf_vals[:, :-1]).clamp(min=1e-8)
        return bin_probs / bin_probs.sum(dim=-1, keepdim=True)

    def loss(self, logits: torch.Tensor, target_scalars: torch.Tensor) -> torch.Tensor:
        target_probs = self.target_distribution(target_scalars)
        log_probs = F.log_softmax(logits, dim=-1)
        return -(target_probs * log_probs).sum(dim=-1).mean()


class CriticAndAuxHeads(nn.Module):
    """Distributional HL-Gauss critics + +3s/+10s multi-horizon physics self-grounding heads."""

    def __init__(self, cfg: BackboneConfig) -> None:
        super().__init__()
        self.norm = nn.LayerNorm(cfg.d_model)
        self.v_fight = HLGaussHead(cfg.d_model, 0.0, 1.0, cfg.hl_gauss_bins, cfg.hl_gauss_sigma_ratio)
        self.v_run = HLGaussHead(cfg.d_model, 0.0, 1.0, cfg.hl_gauss_bins, cfg.hl_gauss_sigma_ratio)
        self.keep_hp_final = HLGaussHead(cfg.d_model, 0.0, 100.0, cfg.hl_gauss_bins, cfg.hl_gauss_sigma_ratio)
        self.clear_time_sec = HLGaussHead(cfg.d_model, 0.0, 300.0, cfg.hl_gauss_bins, cfg.hl_gauss_sigma_ratio)
        self.gold_delta = HLGaussHead(cfg.d_model, -100.0, 200.0, cfg.hl_gauss_bins, cfg.hl_gauss_sigma_ratio)

        self.aux_3s = nn.Linear(cfg.d_model, 6)
        self.aux_10s = nn.Linear(cfg.d_model, 6)

    def forward(
        self, s_t: torch.Tensor, cvar_alpha: float = 0.25
    ) -> tuple[dict[str, torch.Tensor], dict[str, torch.Tensor], torch.Tensor, torch.Tensor, torch.Tensor]:
        h = self.norm(s_t)
        logits = {
            "v_fight": self.v_fight(h),
            "v_run": self.v_run(h),
            "keep_hp_final": self.keep_hp_final(h),
            "clear_time_sec": self.clear_time_sec(h),
            "gold_delta": self.gold_delta(h),
        }
        means = {
            "v_fight": self.v_fight.expected_value(logits["v_fight"]),
            "v_run": self.v_run.expected_value(logits["v_run"]),
            "keep_hp_final": self.keep_hp_final.expected_value(logits["keep_hp_final"]),
            "clear_time_sec": self.clear_time_sec.expected_value(logits["clear_time_sec"]),
            "gold_delta": self.gold_delta.expected_value(logits["gold_delta"]),
        }
        cvar_hp = self.keep_hp_final.cvar(logits["keep_hp_final"], alpha=cvar_alpha)
        return logits, means, cvar_hp, self.aux_3s(h), self.aux_10s(h)


class CatMenuBackbone(nn.Module):
    """Unified Mod-Invariant Recurrent Relational + Mamba-2 + Pointer-Network + HL-Gauss Architecture."""

    def __init__(self, cfg: BackboneConfig | None = None) -> None:
        super().__init__()
        self.cfg = cfg or BackboneConfig()
        d = self.cfg.d_model

        self.mechanics_embedder = MechanicsEmbedder(d)
        self.relational_entities = RelationalEntityEncoder(d, self.cfg.n_heads, self.cfg.n_rel_types)
        self.yard_encoder = YardAxialEncoder(d, self.cfg.n_heads)
        self.lane_encoder = LaneMultiScaleConvNeXt(d)
        self.pile_encoder = PileMultisetEncoder(d)
        self.glob_proj = nn.Sequential(
            nn.Linear(48, d),
            nn.SiLU(),
            nn.Linear(d, d),
        )

        self.cross_q = nn.Linear(d, d)
        self.cross_kv = nn.Linear(d, 2 * d)
        self.cross_out = nn.Linear(d, d)
        self.fusion_norm = nn.LayerNorm(d)
        self.recurrent_core = Mamba2RecurrentBlock(d, self.cfg.d_inner, self.cfg.ssm_state_dim)
        self.pointer_head = PointerActionHead(d)
        self.critics = CriticAndAuxHeads(self.cfg)

    def init_hidden(self, batch_size: int = 1, device: torch.device | str = "cpu") -> torch.Tensor:
        return self.recurrent_core.init_hidden(batch_size, device)

    def encode_observation(
        self,
        yard: torch.Tensor,
        lanes: torch.Tensor,
        entities: torch.Tensor,
        entity_ir: torch.Tensor,
        edges: torch.Tensor,
        piles: torch.Tensor,
        glob: torch.Tensor,
        h_prev: torch.Tensor | None = None,
    ) -> tuple[torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor]:
        bsz = yard.shape[0]
        if h_prev is None:
            h_prev = self.init_hidden(bsz, yard.device)

        ent_emb = self.mechanics_embedder(entities, entity_ir)
        ent_tokens = self.relational_entities(ent_emb, entities, edges)
        yard_tokens = self.yard_encoder(yard)
        lane_tokens = self.lane_encoder(lanes)
        pile_emb = self.pile_encoder(piles)
        glob_emb = self.glob_proj(glob)

        q_base = self.fusion_norm(glob_emb + pile_emb)  # [B, D]
        kv_bank = torch.cat([ent_tokens, yard_tokens, lane_tokens], dim=1)  # [B, 172, D]
        h_cnt = self.cfg.n_heads
        h_dim = self.cfg.d_model // h_cnt
        q_mh = self.cross_q(q_base).reshape(bsz, h_cnt, 1, h_dim)
        kv_mh = self.cross_kv(kv_bank).reshape(bsz, 172, 2, h_cnt, h_dim).permute(2, 0, 3, 1, 4)
        k_mh, v_mh = kv_mh[0], kv_mh[1]
        c_attn = torch.softmax(torch.matmul(q_mh, k_mh.transpose(-2, -1)) / math.sqrt(h_dim), dim=-1)
        attn_ctx = self.cross_out(torch.matmul(c_attn, v_mh).reshape(bsz, self.cfg.d_model))
        z_t = q_base + attn_ctx

        s_t, h_next = self.recurrent_core.forward_step(z_t, h_prev)
        return s_t, h_next, ent_tokens, yard_tokens, lane_tokens

    def forward(
        self,
        obs: dict[str, torch.Tensor],
        h_prev: torch.Tensor | None = None,
        forced_actions: tuple[torch.Tensor, torch.Tensor, torch.Tensor] | None = None,
        deterministic: bool = False,
        cvar_alpha: float = 0.25,
    ) -> BackboneOutput:
        s_t, h_next, ent_tok, yard_tok, lane_tok = self.encode_observation(
            obs["yard"],
            obs["lanes"],
            obs["entities"],
            obs["entity_ir"],
            obs["edges"],
            obs["piles"],
            obs["glob"],
            h_prev=h_prev,
        )
        v_logits, v_act, s_logits, s_act, t_logits, t_act, joint_logp, ent = self.pointer_head(
            s_t,
            ent_tok,
            yard_tok,
            lane_tok,
            obs["verb_mask"],
            obs["src_mask"],
            obs["tgt_mask"],
            obs["src_yard_mask"],
            forced_actions=forced_actions,
            deterministic=deterministic,
        )
        c_logits, c_means, cvar_hp, aux3, aux10 = self.critics(s_t, cvar_alpha=cvar_alpha)
        return BackboneOutput(
            latent_state=s_t,
            next_hidden=h_next,
            entity_tokens=ent_tok,
            yard_tokens=yard_tok,
            lane_tokens=lane_tok,
            verb_logits=v_logits,
            chosen_verb=v_act,
            src_logits=s_logits,
            chosen_src=s_act,
            tgt_logits=t_logits,
            chosen_tgt=t_act,
            joint_log_prob=joint_logp,
            entropy=ent,
            critic_logits=c_logits,
            critic_means=c_means,
            keep_hp_cvar25=cvar_hp,
            aux_3s=aux3,
            aux_10s=aux10,
        )


class OnnxSingleStepWrapper(nn.Module):
    """Deterministic greedy single-step ONNX opset-17 inference graph (`h_in` -> masked logits, scalar values, `h_out`)."""

    def __init__(self, backbone: CatMenuBackbone) -> None:
        super().__init__()
        self.backbone = backbone

    def forward(
        self,
        yard: torch.Tensor,
        lanes: torch.Tensor,
        entities: torch.Tensor,
        entity_ir: torch.Tensor,
        edges: torch.Tensor,
        piles: torch.Tensor,
        glob: torch.Tensor,
        verb_mask: torch.Tensor,
        src_mask: torch.Tensor,
        tgt_mask: torch.Tensor,
        src_yard_mask: torch.Tensor,
        h_in: torch.Tensor,
    ) -> tuple[torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor]:
        out = self.backbone(
            {
                "yard": yard,
                "lanes": lanes,
                "entities": entities,
                "entity_ir": entity_ir,
                "edges": edges.long(),
                "piles": piles,
                "glob": glob,
                "verb_mask": verb_mask,
                "src_mask": src_mask,
                "tgt_mask": tgt_mask,
                "src_yard_mask": src_yard_mask,
            },
            h_prev=h_in,
            deterministic=True,
        )
        # Pack scalar value vector: [p_win_fight, p_win_run, keep_hp_mean, keep_hp_cvar25, clear_time_sec, gold_delta]
        values = torch.stack(
            [
                out.critic_means["v_fight"],
                out.critic_means["v_run"],
                out.critic_means["keep_hp_final"],
                out.keep_hp_cvar25,
                out.critic_means["clear_time_sec"],
                out.critic_means["gold_delta"],
            ],
            dim=-1,
        )
        return out.verb_logits, out.src_logits, out.tgt_logits, values, out.next_hidden
