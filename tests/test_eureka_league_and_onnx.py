"""Verification tests for Eureka AST sandbox, PFSP/ACCEL League, RunSave Time-Machine & `<2.0 ms` ONNX export."""

from __future__ import annotations

from pathlib import Path
import numpy as np
import pytest

from trainer.basalt.eureka_scientist import (
    DEFAULT_EUREKA_POTENTIAL_SRC,
    EurekaSandboxViolation,
    EurekaScientist,
    PotentialRewardShaper,
    compile_sandboxed_potential,
)
from trainer.basalt.mechanics_compiler import MechanicsCompiler
from trainer.basalt.postmortem import BlunderPostmortemAnalyzer
from trainer.env.synthetic_pe_env import SyntheticProcessionEnv
from trainer.export.export_onnx import train_and_export_onnx
from trainer.league.accel_curriculum import AccelRegretCurriculum, LevelDescriptor
from trainer.league.pfsp_league import PfspGhostLeague, pfsp_hard_weight
from trainer.league.time_machine import CounterfactualTimeMachine
from trainer.muzero.world_model import MuZeroWorldModel, WorldModelConfig
from trainer.models.backbone import BackboneConfig
from trainer.telemetry.duckdb_store import DuckDbTelemetryStore


def test_eureka_ast_sandbox_security_and_potential_invariance(tmp_path: Path) -> None:
    phi_fn = compile_sandboxed_potential(DEFAULT_EUREKA_POTENTIAL_SRC)
    shaper = PotentialRewardShaper(phi_fn=phi_fn, phi_max=0.5)

    env = SyntheticProcessionEnv(seed=10, trial_level=10, max_ticks=8)
    obs = env.reset(seed=10, trial_level=10)
    assert -0.5 <= shaper.phi(obs) <= 0.5

    # Verify gamma=1.0 telescoping potential invariance: sum(r'_t) == sum(r_t) - Phi(s_0)
    phi_0 = shaper.phi(obs)
    raw_sum = 0.0
    shaped_sum = 0.0
    while not env.state.done:
        next_obs, r, _, _ = env.step(0, 0, 87)
        raw_sum += r
        shaped_sum += shaper(obs, next_obs, r, gamma=1.0)
        obs = next_obs
    assert pytest.approx(shaped_sum, abs=1e-5) == raw_sum - phi_0

    # Block imports, file open, dunders, and eval/exec
    malicious_snippets = [
        "import os\ndef potential_phi(feat):\n    return 0.0\n",
        "def potential_phi(feat):\n    return len(open('/etc/hosts').read())\n",
        "def potential_phi(feat):\n    return feat.__class__.__bases__[0]\n",
        "def potential_phi(feat):\n    return eval('1+1')\n",
    ]
    for bad in malicious_snippets:
        with pytest.raises(EurekaSandboxViolation):
            compile_sandboxed_potential(bad)

    store = DuckDbTelemetryStore(tmp_path / "vault")
    try:
        scientist = EurekaScientist(store)
        evolved = scientist.synthesize_shaper()
        assert -0.5 <= evolved.phi(obs) <= 0.5
    finally:
        store.close()


def test_mechanics_compiler_postmortem_pfsp_accel_and_time_machine(tmp_path: Path) -> None:
    vault = tmp_path / "CatMenu_AI_Vault"
    comp = MechanicsCompiler(vault)
    r1 = comp.compile_entity("bld_sun_spire", "Ranged Accord tower with haste cooldown")
    r2 = comp.compile_entity("bld_sun_spire", "Ranged Accord tower with haste cooldown")
    assert len(r1.vector64) == 64
    assert r1.sha256_key == r2.sha256_key
    assert (vault / "mechanics_ir_cache.json").is_file()

    # Postmortem blunder detector (Delta P(Win) <= -0.10)
    pm = BlunderPostmortemAnalyzer(vault)
    blunders = pm.detect_trajectory_blunders(
        [
            {"p_win_fight": 0.72, "chosen_action": "Wait", "best_action": "PlaceWall", "phase": "Combat"},
            {"p_win_fight": 0.49, "keep_hp": 52.0, "phase": "Combat"},
        ]
    )
    assert len(blunders) == 1
    assert blunders[0].delta_win <= -0.10
    md_path = pm.generate_markdown_report("run_test", blunders)
    assert md_path.is_file()

    # PFSP hard weighting peaks at 0.5
    assert float(pfsp_hard_weight(0.5)) > float(pfsp_hard_weight(0.95))
    league = PfspGhostLeague(vault)
    league.register_ghost_checkpoint("main_v1", "main", step_count=10)
    league.register_ghost_checkpoint("exp_v1", "main_exploiter", step_count=12)
    league.record_match_result("main_v1", main_won=True)
    rng = np.random.default_rng(7)
    modes = {league.sample_opponent_for_main(rng)[0] for _ in range(40)}
    assert "self_play" in modes

    # ACCEL Regret Curriculum
    cur = AccelRegretCurriculum()
    lv_easy = LevelDescriptor("easy", seed=1, trial_level=2)
    lv_hard = LevelDescriptor("hard", seed=2, trial_level=13, stacked_conditions=4)
    cur.add_or_update_level(lv_easy, max_mc_return=0.8, value_baseline=0.78)
    cur.add_or_update_level(lv_hard, max_mc_return=0.9, value_baseline=0.25)
    mutated = cur.mutate_level(lv_hard, rng=rng)
    assert 0 <= mutated.trial_level <= 13

    # RunSave Counterfactual Time-Machine (8x Gumbel search budget)
    wm = MuZeroWorldModel(WorldModelConfig(backbone=BackboneConfig(d_model=64, n_heads=4)))
    tm = CounterfactualTimeMachine(vault, model=wm, base_sims=4)
    env = SyntheticProcessionEnv(seed=404, trial_level=12, max_ticks=18)
    env.reset(seed=404, trial_level=12)
    snap = tm.archive_high_regret_fork("lost_fight_404", env, regret_score=0.62)
    assert Path(snap.fork_json_path).is_file()
    rec = tm.rewind_and_resolve("lost_fight_404", max_recovery_steps=5)
    assert rec.amplified_budget == 4 * 8
    assert len(rec.episode.steps) == 5


def test_end_to_end_training_onnx_export_parity_and_sub_2ms_latency(tmp_path: Path) -> None:
    onnx_out = tmp_path / "artifacts" / "CatMenu_Brain.onnx"
    metrics = train_and_export_onnx(
        vault_dir=tmp_path / "vault",
        output_path=onnx_out,
        d_model=64,
        train_steps=3,
    )
    assert metrics.onnx_path.is_file()
    assert metrics.max_logit_diff < 1e-4
    assert metrics.max_value_diff < 1e-4
    assert metrics.max_hidden_diff < 1e-4
    assert metrics.median_latency_ms < 2.0, f"Expected < 2.0 ms ONNX latency, got {metrics.median_latency_ms:.3f} ms"
