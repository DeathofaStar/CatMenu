"""Verification tests for `/dev/shm` CMRL binary ring buffer, CognitiveTelemetryChannel & TCP fallback."""

from __future__ import annotations

from pathlib import Path
import socket
import threading

import numpy as np
import pytest

from trainer.env.shm_bridge import (
    CandidateMoveInfo,
    CognitiveTelemetryChannel,
    PlannerActionPacket,
    ShmOpcode,
    ShmRingBridge,
    TOTAL_BUFFER_BYTES,
    tcp_loopback_exchange,
)
from trainer.env.synthetic_pe_env import SyntheticProcessionEnv, select_first_legal_action


def test_cmrl_ring_buffer_observation_and_response_roundtrip(tmp_path: Path) -> None:
    env = SyntheticProcessionEnv(seed=123, trial_level=12)
    obs_orig = env.reset(seed=123, trial_level=12)

    with ShmRingBridge(worker_id="unit0", shm_dir=tmp_path) as worker_shm, ShmRingBridge(
        worker_id="unit0", shm_dir=tmp_path
    ) as planner_shm:
        assert worker_shm.path.stat().st_size == TOTAL_BUFFER_BYTES

        seq = worker_shm.write_observation(obs_orig, save_realm_assert=1)
        assert seq == 1

        obs_read = planner_shm.read_observation(wait_new=True, timeout_sec=0.2)
        assert obs_read is not None
        assert obs_read.obs_seq == 1
        assert obs_read.seed == 123
        assert obs_read.trial_level == 12
        assert obs_read.in_fight is True
        np.testing.assert_allclose(obs_read.yard, obs_orig.yard)
        np.testing.assert_allclose(obs_read.lanes, obs_orig.lanes)
        np.testing.assert_allclose(obs_read.entities, obs_orig.entities)
        np.testing.assert_allclose(obs_read.entity_ir, obs_orig.entity_ir)
        np.testing.assert_array_equal(obs_read.edges, obs_orig.edges)
        np.testing.assert_allclose(obs_read.piles, obs_orig.piles)
        np.testing.assert_allclose(obs_read.glob, obs_orig.glob)
        np.testing.assert_array_equal(obs_read.verb_mask, obs_orig.verb_mask)
        np.testing.assert_array_equal(obs_read.src_mask, obs_orig.src_mask)
        np.testing.assert_array_equal(obs_read.tgt_mask, obs_orig.tgt_mask)
        np.testing.assert_array_equal(obs_read.src_yard_mask, obs_orig.src_yard_mask)

        act = select_first_legal_action(obs_read)
        act.p_win_fight = 0.742
        act.p_win_run = 0.615
        act.cvar_keep_hp = 88.5
        act.pred_clear_sec = 37.2
        act.rationale = "Purrfect Haste Line · +8.4%"
        act.candidates = [
            CandidateMoveInfo(act.verb, act.src, act.tgt, 0.65, 0.742, 18.0),
            CandidateMoveInfo(0, 0, 87, 0.35, 0.690, 8.0),
        ]

        planner_shm.write_action_response(act)
        resp = worker_shm.read_action_response(wait_new=True, timeout_sec=0.2)
        assert resp is not None
        assert (resp.verb, resp.src, resp.tgt) == (act.verb, act.src, act.tgt)
        assert pytest.approx(resp.p_win_fight, rel=1e-5) == 0.742
        assert pytest.approx(resp.cvar_keep_hp, rel=1e-4) == 88.5
        assert len(resp.candidates) == 2
        assert "Purrfect Haste Line" in resp.rationale

    worker_shm.unlink()
    assert not worker_shm.path.exists()


def test_cmrl_save_realm_firewall_rejects_non_isolated_frame(tmp_path: Path) -> None:
    env = SyntheticProcessionEnv(seed=7, trial_level=5)
    obs = env.observe()
    with ShmRingBridge(worker_id="firewall", shm_dir=tmp_path) as shm:
        with pytest.raises(PermissionError, match="SaveRealm Firewall"):
            shm.write_observation(obs, save_realm_assert=0)


def test_serve_shm_step_and_fork_opcodes(tmp_path: Path) -> None:
    env = SyntheticProcessionEnv(seed=99, trial_level=10)
    with ShmRingBridge(worker_id="forkw", shm_dir=tmp_path) as w_shm, ShmRingBridge(
        worker_id="forkw", shm_dir=tmp_path
    ) as p_shm:
        # Save fork in slot 3 via IPC
        t1 = threading.Thread(target=env.serve_shm_step, args=(w_shm, 0.5))
        t1.start()
        obs0 = p_shm.read_observation(wait_new=True, timeout_sec=0.5)
        assert obs0 is not None
        p_shm.write_action_response(PlannerActionPacket(0, 0, 87, opcode=ShmOpcode.SAVE_FORK, fork_slot_id=3))
        t1.join(timeout=1.0)
        _ = p_shm.read_observation(wait_new=True, timeout_sec=0.5)

        hp_before = env.state.keep_hp
        env.step(0, 0, 87)
        env.state.keep_hp = 12.0

        # Restore fork slot 3 via IPC
        t2 = threading.Thread(target=env.serve_shm_step, args=(w_shm, 0.5))
        t2.start()
        _ = p_shm.read_observation(wait_new=True, timeout_sec=0.5)
        p_shm.write_action_response(PlannerActionPacket(0, 0, 87, opcode=ShmOpcode.LOAD_FORK, fork_slot_id=3))
        t2.join(timeout=1.0)
        assert env.state.keep_hp == hp_before


def test_cognitive_telemetry_channel_and_tcp_fallback(tmp_path: Path) -> None:
    chan = CognitiveTelemetryChannel(instance_id="live0", shm_dir=tmp_path)
    chan.publish_cognitive_frame({"saveRealm": "AiIsolated", "pWinFight": 0.88, "chosenAction": "PlayCard"})
    read_back = chan.read_cognitive_frame()
    assert read_back["saveRealm"] == "AiIsolated"
    assert read_back["pWinFight"] == 0.88

    ctrl = chan.send_control(command="steer", directive_text="Focus column 4", boost_verbs=[2], ttl_seconds=90)
    assert ctrl["commandSeq"] > 0
    assert chan.read_control()["directiveText"] == "Focus column 4"

    # TCP loopback fallback check
    srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    srv.bind(("127.0.0.1", 0))
    srv.listen(1)
    port = srv.getsockname()[1]

    def _echo_512() -> None:
        conn, _ = srv.accept()
        with conn:
            _ = conn.recv(1024)
            conn.sendall(b"R" * 512)
        srv.close()

    th = threading.Thread(target=_echo_512)
    th.start()
    reply = tcp_loopback_exchange("127.0.0.1", port, b"CMRL_OBS", timeout=1.0)
    th.join(timeout=1.0)
    assert len(reply) == 512
