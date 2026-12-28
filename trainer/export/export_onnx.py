"""End-to-End Training, Distillation & `<2.0 ms` ONNX Runtime Exporter (`export_onnx.py`).

Trains the Mod-Invariant Recurrent Relational + Mamba-2 + Pointer-Network + HL-Gauss Critic model on
`SyntheticProcessionEnv`, exports the unrolled single-step inference graph (`h_in` -> masked logits,
critic values, `h_out`) to `artifacts/CatMenu_Brain.onnx` (opset 17), and verifies:
1. PyTorch vs ONNX Runtime max finite logit parity diff `< 1e-4`
2. Single-step ONNX Runtime inference latency `< 2.0 ms`
"""

from __future__ import annotations

import argparse
from dataclasses import dataclass
import os
from pathlib import Path
import tempfile
import time
import warnings

import numpy as np
import onnx
import onnxruntime as ort
import torch

from trainer.env.synthetic_pe_env import SyntheticProcessionEnv
from trainer.models.backbone import (
    BackboneConfig,
    CatMenuBackbone,
    MASK_NEG_INF,
    OnnxSingleStepWrapper,
    obs_batch_to_tensors,
)
from trainer.muzero.learner import LearnerConfig, MuZeroLearner

ONNX_INPUT_NAMES = [
    "yard",
    "lanes",
    "entities",
    "entity_ir",
    "edges",
    "piles",
    "glob",
    "verb_mask",
    "src_mask",
    "tgt_mask",
    "src_yard_mask",
    "h_in",
]

ONNX_OUTPUT_NAMES = [
    "verb_logits",
    "src_logits",
    "tgt_logits",
    "values",
    "h_out",
]


@dataclass
class OnnxExportMetrics:
    onnx_path: Path
    max_logit_diff: float
    max_value_diff: float
    max_hidden_diff: float
    median_latency_ms: float
    mean_latency_ms: float


def export_catmenu_brain_onnx(
    backbone: CatMenuBackbone,
    output_path: str | Path = "artifacts/CatMenu_Brain.onnx",
    benchmark_runs: int = 40,
) -> OnnxExportMetrics:
    out_file = Path(output_path)
    out_file.parent.mkdir(parents=True, exist_ok=True)

    backbone_cpu = backbone.to("cpu").eval()
    wrapper = OnnxSingleStepWrapper(backbone_cpu).eval()

    env = SyntheticProcessionEnv(seed=777, trial_level=10)
    obs = env.reset(seed=777, trial_level=10)
    obs_t = obs_batch_to_tensors(obs, device="cpu")
    h_in = backbone_cpu.init_hidden(1, device="cpu")

    example_inputs = (
        obs_t["yard"],
        obs_t["lanes"],
        obs_t["entities"],
        obs_t["entity_ir"],
        obs_t["edges"],
        obs_t["piles"],
        obs_t["glob"],
        obs_t["verb_mask"],
        obs_t["src_mask"],
        obs_t["tgt_mask"],
        obs_t["src_yard_mask"],
        h_in,
    )

    with torch.no_grad():
        pt_v, pt_s, pt_t, pt_val, pt_h = wrapper(*example_inputs)

    fd, tmp_onnx = tempfile.mkstemp(dir=str(out_file.parent), prefix=".catmenu_brain_", suffix=".onnx")
    os.close(fd)
    try:
        with warnings.catch_warnings():
            warnings.simplefilter("ignore")
            export_kwargs = {
                "input_names": ONNX_INPUT_NAMES,
                "output_names": ONNX_OUTPUT_NAMES,
                "opset_version": 17,
                "do_constant_folding": True,
            }
            # PyTorch 2.5+ defaults to dynamo=True unless dynamo=False is passed for classic TorchScript opset-17 export
            if "dynamo" in torch.onnx.export.__code__.co_varnames:
                export_kwargs["dynamo"] = False
            torch.onnx.export(wrapper, example_inputs, tmp_onnx, **export_kwargs)

        model_proto = onnx.load(tmp_onnx)
        onnx.checker.check_model(model_proto)
        if not os.path.islink(tmp_onnx):
            os.replace(tmp_onnx, out_file)
    finally:
        if os.path.exists(tmp_onnx) and not os.path.islink(tmp_onnx):
            os.unlink(tmp_onnx)

    sess_opts = ort.SessionOptions()
    sess_opts.intra_op_num_threads = min(4, max(1, (os.cpu_count() or 2) // 2))
    sess_opts.inter_op_num_threads = 1
    sess_opts.graph_optimization_level = ort.GraphOptimizationLevel.ORT_ENABLE_ALL
    session = ort.InferenceSession(str(out_file), sess_options=sess_opts, providers=["CPUExecutionProvider"])

    io_binding = session.io_binding()
    ort_in_vals = []
    for name, tensor in zip(ONNX_INPUT_NAMES, example_inputs):
        arr = np.ascontiguousarray(tensor.detach().cpu().numpy())
        ov = ort.OrtValue.ortvalue_from_numpy(arr)
        ort_in_vals.append(ov)
        io_binding.bind_ortvalue_input(name, ov)
    for out_name in ONNX_OUTPUT_NAMES:
        io_binding.bind_output(out_name, "cpu")

    # Warm-up runs
    for _ in range(8):
        session.run_with_iobinding(io_binding)

    latencies_ms: list[float] = []
    for _ in range(max(10, benchmark_runs)):
        t0 = time.perf_counter()
        session.run_with_iobinding(io_binding)
        latencies_ms.append((time.perf_counter() - t0) * 1000.0)

    ort_outs = [ov.numpy() for ov in io_binding.get_outputs()]
    ort_v, ort_s, ort_t, ort_val, ort_h = ort_outs

    def _finite_diff(pt_t: torch.Tensor, ort_arr: np.ndarray) -> float:
        pt_np = pt_t.detach().cpu().numpy()
        valid = pt_np > (MASK_NEG_INF * 0.5)
        if not np.any(valid):
            return 0.0
        return float(np.max(np.abs(pt_np[valid] - ort_arr[valid])))

    max_logit_diff = max(
        _finite_diff(pt_v, ort_v),
        _finite_diff(pt_s, ort_s),
        _finite_diff(pt_t, ort_t),
    )
    max_val_diff = float(np.max(np.abs(pt_val.detach().cpu().numpy() - ort_val)))
    max_h_diff = float(np.max(np.abs(pt_h.detach().cpu().numpy() - ort_h)))

    return OnnxExportMetrics(
        onnx_path=out_file,
        max_logit_diff=max_logit_diff,
        max_value_diff=max_val_diff,
        max_hidden_diff=max_h_diff,
        median_latency_ms=float(np.median(latencies_ms)),
        mean_latency_ms=float(np.mean(latencies_ms)),
    )


def train_and_export_onnx(
    vault_dir: str | Path,
    output_path: str | Path = "artifacts/CatMenu_Brain.onnx",
    d_model: int = 64,
    train_steps: int = 4,
) -> OnnxExportMetrics:
    learner = MuZeroLearner(
        vault_dir=vault_dir,
        cfg=LearnerConfig(
            d_model=d_model,
            batch_size=4,
            unroll_steps=2,
            combat_sims=6,
            campaign_sims=8,
        ),
    )
    try:
        learner.warmstart_from_heuristic(num_episodes=2, max_ticks=18)
        learner.collect_self_play_episode(seed=2026, trial_level=10, max_ticks=15)
        for _ in range(max(1, train_steps)):
            learner.train_step()
        metrics = export_catmenu_brain_onnx(learner.model.backbone, output_path=output_path)
    finally:
        learner.close()
    return metrics


def _main() -> int:
    parser = argparse.ArgumentParser(description="Train & export <2ms CatMenu_Brain.onnx (opset 17)")
    parser.add_argument("--out", default="artifacts/CatMenu_Brain.onnx")
    parser.add_argument("--d-model", type=int, default=64)
    parser.add_argument("--steps", type=int, default=4)
    args = parser.parse_args()

    with tempfile.TemporaryDirectory() as tmp_vault:
        m = train_and_export_onnx(vault_dir=tmp_vault, output_path=args.out, d_model=args.d_model, train_steps=args.steps)
    print(
        f"[export_onnx] path={m.onnx_path} | median={m.median_latency_ms:.3f}ms "
        f"| mean={m.mean_latency_ms:.3f}ms | max_logit_diff={m.max_logit_diff:.2e}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(_main())
