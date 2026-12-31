"""Verification tests for Recurrent Relational + Mamba-2 + Pointer-Network + HL-Gauss & Gumbel Stochastic MuZero."""

from __future__ import annotations

from pathlib import Path
import numpy as np
import pytest
import torch

from trainer.env.synthetic_pe_env import CardArchetype, SyntheticProcessionEnv, VERB_PLACE_BUILDING
from trainer.models.backbone import BackboneConfig, CatMenuBackbone, obs_batch_to_tensors
from trainer.muzero.gumbel_mcts import (
    GumbelMuZeroPlanner,
    GumbelSearchConfig,
    SteeringDirective,
)
from trainer.muzero.learner import (
    LearnerConfig,
    MuZeroLearner,
    compute_retrace_targets,
    compute_upgo_targets,
)
from trainer.muzero.world_model import MuZeroWorldModel, WorldModelConfig


def test_backbone_forward_backward_mod_invariance_and_strict_masking() -> None:
    env = SyntheticProcessionEnv(seed=21, trial_level=12)
    # Register brand-new third-party modded card on Frame 1 (zero vocabulary resize!)
    env.register_modded_card(
        CardArchetype(
            card_id="mod_astral_cataclysm_v9",
            name="Astral Cataclysm",
            base_cost=2,
            targeting="lane",
            power=44.0,
            description="Modded splash strike with Accord haste and shield shred",
        )
    )
    obs1 = env.reset(seed=21, trial_level=12)
    # Force PlaceBuilding choice to test exact src_yard_mask intersection
    obs_t = obs_batch_to_tensors([obs1], device="cpu")

    cfg = BackboneConfig(d_model=64, n_heads=4, ssm_state_dim=16)
    backbone = CatMenuBackbone(cfg)
    h0 = backbone.init_hidden(1)

    forced_v = torch.tensor([VERB_PLACE_BUILDING], dtype=torch.long)
    legal_bld_srcs = np.flatnonzero(obs1.src_mask[VERB_PLACE_BUILDING] > 0)
    assert len(legal_bld_srcs) > 0
    chosen_s = int(legal_bld_srcs[0])
    legal_yard_tgts = np.flatnonzero(obs1.src_yard_mask[chosen_s] > 0)
    assert len(legal_yard_tgts) > 0
    forced_s = torch.tensor([chosen_s], dtype=torch.long)
    forced_t = torch.tensor([int(legal_yard_tgts[0])], dtype=torch.long)

    out = backbone(obs_t, h_prev=h0, forced_actions=(forced_v, forced_s, forced_t))

    # Strict -inf (-1e9) legal masking check: illegal entries MUST have exact probability 0.0
    v_probs = torch.softmax(out.verb_logits, dim=-1)[0].detach().numpy()
    illegal_verbs = np.flatnonzero(obs1.verb_mask == 0)
    assert np.all(v_probs[illegal_verbs] == 0.0)

    s_probs = torch.softmax(out.src_logits, dim=-1)[0].detach().numpy()
    illegal_srcs = np.flatnonzero(obs1.src_mask[VERB_PLACE_BUILDING] == 0)
    assert np.all(s_probs[illegal_srcs] == 0.0)

    t_probs = torch.softmax(out.tgt_logits, dim=-1)[0].detach().numpy()
    # Stronghold tiles (0,2), (1,2) are occupied (-1) so src_yard_mask == 0 -> exact 0.0 probability
    stronghold_flat = 2 * 12 + 0
    assert obs1.src_yard_mask[chosen_s, stronghold_flat] == 0
    assert t_probs[stronghold_flat] == 0.0

    # HL-Gauss CVaR_0.25 must be <= expected value E[KeepHP]
    mean_hp = float(out.critic_means["keep_hp_final"][0].item())
    cvar_hp = float(out.keep_hp_cvar25[0].item())
    assert 0.0 <= cvar_hp <= mean_hp + 1e-4

    # Backward gradient flow across relational edge-bias, Mamba-2 SSM, pointer head, and HL-Gauss
    loss = (
        -out.joint_log_prob.mean()
        + backbone.critics.v_fight.loss(out.critic_logits["v_fight"], torch.tensor([0.8]))
        + backbone.critics.keep_hp_final.loss(out.critic_logits["keep_hp_final"], torch.tensor([85.0]))
        + out.aux_3s.pow(2).mean()
    )
    loss.backward()
    assert backbone.recurrent_core.a_log.grad is not None
    assert backbone.relational_entities.rel_bias.weight.grad is not None


def test_gumbel_sequential_halving_steering_hybrid_fork_and_counterfactual_explain() -> None:
    env = SyntheticProcessionEnv(seed=33, trial_level=10)
    obs = env.reset(seed=33, trial_level=10)
    hp_snapshot = env.state.keep_hp
    tick_snapshot = env.state.tick

    wm = MuZeroWorldModel(WorldModelConfig(backbone=BackboneConfig(d_model=64, n_heads=4)))
    planner = GumbelMuZeroPlanner(
        wm,
        GumbelSearchConfig(
            combat_simulations=16,
            max_considered_actions=10,
            max_depth=2,
            hybrid_exact_fork=True,
        ),
    )

    res = planner.search(obs, env_for_fork=env, seed=33)
    # Hybrid exact fork rollout must leave live env state 100% restored!
    assert env.state.keep_hp == hp_snapshot
    assert env.state.tick == tick_snapshot
    assert pytest.approx(float(np.sum(res.improved_policy)), rel=1e-5) == 1.0
    assert float(np.sum(res.visit_counts)) == 16.0

    delta_info = planner.explain_action_delta(res)
    assert delta_info["chosen_action"] == res.chosen.label
    assert "summary" in delta_info

    # Verify OpenCode steering directive shifts search prior toward Permanent Haste column building
    steered_res = planner.search(
        obs,
        steering=SteeringDirective(
            directive_text="Build on Permanent Haste column",
            boost_verbs=[VERB_PLACE_BUILDING],
            boost_keywords=["haste"],
            beta_steer=4.0,
        ),
        env_for_fork=env,
        seed=33,
    )
    assert steered_res.chosen.verb == VERB_PLACE_BUILDING


def test_retrace_upgo_vq_chance_ssl_and_reanalyse(tmp_path: Path) -> None:
    rewards = np.array([0.1, 0.2, 0.5], dtype=np.float32)
    dones = np.array([False, False, True])
    values = np.array([0.4, 0.5, 0.6], dtype=np.float32)
    q_taken = np.array([0.45, 0.75, 0.65], dtype=np.float32)
    tgt_lp = np.array([-0.5, -0.4, -0.3], dtype=np.float32)
    beh_lp = np.array([-0.5, -0.8, -0.3], dtype=np.float32)

    ret = compute_retrace_targets(rewards, dones, values, q_taken, tgt_lp, beh_lp, bootstrap_value=1.0)
    upgo = compute_upgo_targets(rewards, dones, values, q_taken, bootstrap_value=1.0)
    assert ret.shape == (3,)
    assert upgo.shape == (3,)
    assert np.all(np.isfinite(ret))
    assert np.all(np.isfinite(upgo))

    learner = MuZeroLearner(
        vault_dir=tmp_path / "vault",
        cfg=LearnerConfig(d_model=64, batch_size=4, unroll_steps=2, combat_sims=6, campaign_sims=6),
    )
    try:
        added = learner.warmstart_from_heuristic(num_episodes=2, max_ticks=14)
        assert added > 0
        ep = learner.collect_self_play_episode(seed=88, trial_level=11, max_ticks=12)
        assert len(ep.steps) > 0
        refreshed = learner.reanalyse_batch(max_items=2)
        assert refreshed == 2
        metrics = learner.train_step()
        assert metrics["vq_loss"] >= 0.0
        assert metrics["ssl_loss"] >= 0.0
        assert np.isfinite(metrics["total_loss"])
    finally:
        learner.close()


def test_live_shm_overdrive_loop_end_to_end(tmp_path: Path) -> None:
    import threading
    from trainer.env.shm_bridge import ShmOpcode, ShmRingBridge

    shm_dir = tmp_path / "shm"
    shm_dir.mkdir(parents=True, exist_ok=True)
    vault_dir = tmp_path / "vault"
    onnx_out = tmp_path / "CatMenu_Brain.onnx"

    # Producer simulates the live visible Steam Procession Engine publishing 6 ticks + terminal EndOfRun
    producer_errors: list[Exception] = []
    received_packets = []

    def _mock_live_game() -> None:
        env = SyntheticProcessionEnv(seed=77, trial_level=10, max_ticks=6)
        obs = env.reset(seed=77, trial_level=10)
        game_bridge = ShmRingBridge(worker_id="live_test", shm_dir=shm_dir)
        game_bridge.open(create=True)
        try:
            for step_i in range(6):
                obs.done = (step_i == 5)
                obs.reward = 1.0 if obs.done else 0.15
                sent_obs_seq = game_bridge.write_observation(obs, save_realm_assert=1)
                pkt = game_bridge.read_action_response(wait_new=True, timeout_sec=10.0)
                assert pkt is not None, f"Timed out waiting for planner response at step {step_i}"
                assert game_bridge._last_act_seq == sent_obs_seq
                assert pkt.opcode == ShmOpcode.STEP
                assert obs.verb_mask[pkt.verb] > 0
                received_packets.append(pkt)
                if not obs.done:
                    obs, _, _, _ = env.step(pkt.verb, pkt.src, pkt.tgt)
        except Exception as exc:
            producer_errors.append(exc)
        finally:
            game_bridge.close()

    learner = MuZeroLearner(
        vault_dir=vault_dir,
        cfg=LearnerConfig(d_model=64, batch_size=4, unroll_steps=2, combat_sims=4, campaign_sims=4),
        device="cpu",
    )
    t = threading.Thread(target=_mock_live_game, daemon=True)
    try:
        t.start()
        stats = learner.run_live_shm_loop(
            worker_id="live_test",
            shm_dir=shm_dir,
            train_every=3,
            segment_len=4,
            max_steps=6,
            poll_timeout_sec=0.05,
            export_onnx_paths=[onnx_out],
            quiet=True,
        )
        t.join(timeout=10.0)
        assert not producer_errors, f"Mock game producer failed: {producer_errors}"
        assert len(received_packets) == 6
        assert stats["live_steps"] == 6
        assert stats["episodes_completed"] == 1
        assert stats["train_updates"] >= 3
        assert onnx_out.is_file()
        assert (vault_dir / "checkpoints" / "muzero_latest.pt").is_file()
        assert (vault_dir / "ai_chronicle.jsonl").is_file()

        # Verify checkpoint reload restores step_count cleanly
        learner2 = MuZeroLearner(
            vault_dir=vault_dir,
            cfg=LearnerConfig(d_model=64, batch_size=4, unroll_steps=2, combat_sims=4, campaign_sims=4),
            device="cpu",
        )
        try:
            assert learner2.load_checkpoint("latest") is True
            assert learner2.step_count == learner.step_count
        finally:
            learner2.close()
    finally:
        learner.close()
