"""Zero-copy /dev/shm binary ring-buffer bridge ("CMRL" v1) and CognitiveTelemetryHub IPC client.

Matches `src/AI/ShmRingBuffer.cs` and `src/AI/CognitiveTelemetryHub.cs` byte-for-byte (68,416 bytes, 64-byte aligned).
"""

from __future__ import annotations

from dataclasses import dataclass, field
import hashlib
import json
import mmap
import os
from pathlib import Path
import socket
import struct
import tempfile
import time
from typing import Any

import numpy as np

MAGIC_CMRL = 0x434D524C
PROTOCOL_VERSION = 1

HEADER_BYTES = 64
YARD_OFFSET = 64
LANES_OFFSET = 8128
ENTITIES_OFFSET = 14272
ENTITY_IR_OFFSET = 29632
EDGES_OFFSET = 54208
PILES_OFFSET = 57280
GLOBAL_OFFSET = 57792

VERB_MASK_OFFSET = 57984
SRC_MASK_OFFSET = 58000
TGT_MASK_OFFSET = 59536
SRC_YARD_MASK_OFFSET = 60944

RESPONSE_OFFSET = 67904
TOTAL_BUFFER_BYTES = 68416

YARD_SHAPE = (12, 6, 28)
LANES_SHAPE = (4, 16, 24)
ENTITIES_SHAPE = (96, 40)
ENTITY_IR_SHAPE = (96, 64)
EDGES_SHAPE = (256, 3)
PILES_SHAPE = (32, 4)
GLOBAL_SHAPE = (48,)

NUM_VERBS = 16
NUM_SOURCES = 96
NUM_TARGETS = 88
YARD_TARGETS = 72
UNTARGETED_INDEX = 87


class ShmOpcode:
    NOP = 0
    STEP = 1
    RESET = 2
    SAVE_FORK = 3
    LOAD_FORK = 4
    CLOSE = 5


@dataclass
class ObservationBatch:
    yard: np.ndarray        # [12, 6, 28] float32
    lanes: np.ndarray       # [4, 16, 24] float32
    entities: np.ndarray    # [96, 40] float32
    entity_ir: np.ndarray   # [96, 64] float32
    edges: np.ndarray       # [256, 3] int32
    piles: np.ndarray       # [32, 4] float32
    glob: np.ndarray        # [48] float32
    verb_mask: np.ndarray   # [16] uint8
    src_mask: np.ndarray    # [16, 96] uint8
    tgt_mask: np.ndarray    # [16, 88] uint8
    src_yard_mask: np.ndarray  # [96, 72] uint8
    reward: float = 0.0
    done: bool = False
    in_fight: bool = False
    seed: int = 0
    trial_level: int = 0
    obs_seq: int = 0


@dataclass
class CandidateMoveInfo:
    verb: int
    src: int
    tgt: int
    prior: float
    q_value: float
    visits: float


@dataclass
class PlannerActionPacket:
    verb: int
    src: int
    tgt: int
    p_win_fight: float = 0.5
    p_win_run: float = 0.5
    cvar_keep_hp: float = 100.0
    pred_clear_sec: float = 45.0
    candidates: list[CandidateMoveInfo] = field(default_factory=list)
    rationale: str = "Prowling · Ready"
    opcode: int = ShmOpcode.STEP
    fork_slot_id: int = 0


def compute_mechanics_ir64(entity_id: str, description: str = "") -> np.ndarray:
    """Deterministic 64-dim SHA-256 + semantic keyword Mechanics IR matching `CatMenuModSdk.ComputeDeterministicMechanicsIr64`."""
    payload = f"{entity_id or ''}||{description or ''}".lower()
    digest = hashlib.sha256(payload.encode("utf-8")).digest()
    vec = np.zeros(64, dtype=np.float32)

    kw_groups = [
        ("damage", "strike"),
        ("shield", "armor", "wall"),
        ("heal", "hearth", "repair"),
        ("supply", "gold", "harvest"),
        ("accord", "partner", "adjacent"),
        ("haste", "speed", "cooldown"),
        ("bleed", "plague", "poison"),
        ("stun", "slow", "freeze"),
        ("aoe", "splash", "all"),
        ("spawn", "summon", "brood"),
        ("draw", "belt", "card"),
        ("elite", "boss"),
        ("curse", "rubble", "debris"),
        ("etch", "blueprint", "overhaul"),
        ("carrion", "walker", "hunter"),
        ("turret", "stronghold", "keep"),
    ]
    for idx, words in enumerate(kw_groups):
        if any(w in payload for w in words):
            vec[idx] = 1.0

    for i in range(16, 64):
        b1 = digest[(i - 16) % len(digest)]
        b2 = digest[(i * 7 + 3) % len(digest)]
        vec[i] = (((b1 << 8) | b2) / 65535.0) * 2.0 - 1.0
    return vec


def resolve_shm_dir(override_dir: str | Path | None = None) -> Path:
    if override_dir is not None:
        p = Path(override_dir)
        p.mkdir(parents=True, exist_ok=True)
        return p
    env_dir = os.environ.get("CATMENU_SHM_DIR")
    if env_dir:
        p = Path(env_dir)
        p.mkdir(parents=True, exist_ok=True)
        return p
    dev_shm = Path("/dev/shm")
    if dev_shm.is_dir() and os.access(dev_shm, os.W_OK):
        return dev_shm
    vault = Path(os.environ.get("CATMENU_AI_VAULT_DIR", "CatMenu_AI_Vault")) / "ipc"
    vault.mkdir(parents=True, exist_ok=True)
    return vault


class ShmRingBridge:
    """Bidirectional zero-copy /dev/shm ring buffer supporting both Worker (game/env) and Planner (Python trainer) roles."""

    HEADER_STRUCT = struct.Struct("<IIQQIIIfiii12x")
    CAND_STRUCT = struct.Struct("<iiifff")

    def __init__(self, worker_id: str | int = "0", shm_dir: str | Path | None = None) -> None:
        self.worker_id = str(worker_id)
        self.base_dir = resolve_shm_dir(shm_dir)
        self.path = self.base_dir / f"catmenu_rl_{self.worker_id}"
        self._fd: int | None = None
        self._mm: mmap.mmap | None = None
        self._last_obs_seq = 0
        self._last_act_seq = 0

    def open(self, create: bool = True, consume_pending: bool = False) -> Path:
        self.close()
        flags = os.O_RDWR | (os.O_CREAT if create else 0)
        self._fd = os.open(str(self.path), flags, 0o600)
        st = os.fstat(self._fd)
        if st.st_size < TOTAL_BUFFER_BYTES:
            os.ftruncate(self._fd, TOTAL_BUFFER_BYTES)
        self._mm = mmap.mmap(self._fd, TOTAL_BUFFER_BYTES, access=mmap.ACCESS_WRITE)

        magic, ver = struct.unpack_from("<II", self._mm, 0)
        if magic != MAGIC_CMRL:
            self.HEADER_STRUCT.pack_into(
                self._mm, 0, MAGIC_CMRL, PROTOCOL_VERSION, 0, 0, 1, 1, ShmOpcode.NOP, 0.0, 0, 0, 0
            )
        magic, ver, obs_seq, act_seq, *_ = self.HEADER_STRUCT.unpack_from(self._mm, 0)
        if ver != PROTOCOL_VERSION:
            raise ValueError(f"Unsupported CMRL protocol version: {ver}")
        if consume_pending and obs_seq > act_seq:
            self._last_obs_seq = max(0, obs_seq - 1)
        else:
            self._last_obs_seq = obs_seq
        self._last_act_seq = act_seq
        return self.path

    def write_observation(self, obs: ObservationBatch, save_realm_assert: int = 1) -> int:
        if self._mm is None:
            raise RuntimeError("ShmRingBridge is not open")
        if save_realm_assert != 1:
            raise PermissionError("SaveRealm Firewall: Refusing /dev/shm write when save_realm_assert != 1 (AiIsolated)")

        np.ndarray(YARD_SHAPE, dtype=np.float32, buffer=self._mm, offset=YARD_OFFSET)[:] = obs.yard
        np.ndarray(LANES_SHAPE, dtype=np.float32, buffer=self._mm, offset=LANES_OFFSET)[:] = obs.lanes
        np.ndarray(ENTITIES_SHAPE, dtype=np.float32, buffer=self._mm, offset=ENTITIES_OFFSET)[:] = obs.entities
        np.ndarray(ENTITY_IR_SHAPE, dtype=np.float32, buffer=self._mm, offset=ENTITY_IR_OFFSET)[:] = obs.entity_ir
        np.ndarray(EDGES_SHAPE, dtype=np.int32, buffer=self._mm, offset=EDGES_OFFSET)[:] = obs.edges
        np.ndarray(PILES_SHAPE, dtype=np.float32, buffer=self._mm, offset=PILES_OFFSET)[:] = obs.piles
        np.ndarray(GLOBAL_SHAPE, dtype=np.float32, buffer=self._mm, offset=GLOBAL_OFFSET)[:] = obs.glob

        np.ndarray((NUM_VERBS,), dtype=np.uint8, buffer=self._mm, offset=VERB_MASK_OFFSET)[:] = obs.verb_mask
        np.ndarray((NUM_VERBS, NUM_SOURCES), dtype=np.uint8, buffer=self._mm, offset=SRC_MASK_OFFSET)[:] = obs.src_mask
        np.ndarray((NUM_VERBS, NUM_TARGETS), dtype=np.uint8, buffer=self._mm, offset=TGT_MASK_OFFSET)[:] = obs.tgt_mask
        np.ndarray((NUM_SOURCES, YARD_TARGETS), dtype=np.uint8, buffer=self._mm, offset=SRC_YARD_MASK_OFFSET)[:] = obs.src_yard_mask

        _, _, prev_obs_seq, act_seq, _, _, cmd, _, fork_id, _, _ = self.HEADER_STRUCT.unpack_from(self._mm, 0)
        new_obs_seq = prev_obs_seq + 1
        flags = 1 | (2 if obs.in_fight else 0) | (4 if obs.done else 0)
        self.HEADER_STRUCT.pack_into(
            self._mm,
            0,
            MAGIC_CMRL,
            PROTOCOL_VERSION,
            new_obs_seq,
            act_seq,
            flags,
            1,
            cmd,
            float(obs.reward),
            fork_id,
            int(obs.seed),
            int(obs.trial_level),
        )
        self._last_obs_seq = new_obs_seq
        return new_obs_seq

    def read_observation(self, wait_new: bool = False, timeout_sec: float = 0.5) -> ObservationBatch | None:
        if self._mm is None:
            raise RuntimeError("ShmRingBridge is not open")
        deadline = time.monotonic() + max(0.0, timeout_sec)
        while True:
            magic, ver, obs_seq, _, flags, realm_assert, _, reward, _, seed, trial = self.HEADER_STRUCT.unpack_from(self._mm, 0)
            if magic != MAGIC_CMRL or ver != PROTOCOL_VERSION:
                raise ValueError("Invalid CMRL header magic/version")
            if realm_assert != 1:
                raise PermissionError("SaveRealm Firewall: Detected non-isolated frame (save_realm_assert != 1)")
            if not wait_new or obs_seq > self._last_obs_seq:
                self._last_obs_seq = obs_seq
                return ObservationBatch(
                    yard=np.ndarray(YARD_SHAPE, dtype=np.float32, buffer=self._mm, offset=YARD_OFFSET).copy(),
                    lanes=np.ndarray(LANES_SHAPE, dtype=np.float32, buffer=self._mm, offset=LANES_OFFSET).copy(),
                    entities=np.ndarray(ENTITIES_SHAPE, dtype=np.float32, buffer=self._mm, offset=ENTITIES_OFFSET).copy(),
                    entity_ir=np.ndarray(ENTITY_IR_SHAPE, dtype=np.float32, buffer=self._mm, offset=ENTITY_IR_OFFSET).copy(),
                    edges=np.ndarray(EDGES_SHAPE, dtype=np.int32, buffer=self._mm, offset=EDGES_OFFSET).copy(),
                    piles=np.ndarray(PILES_SHAPE, dtype=np.float32, buffer=self._mm, offset=PILES_OFFSET).copy(),
                    glob=np.ndarray(GLOBAL_SHAPE, dtype=np.float32, buffer=self._mm, offset=GLOBAL_OFFSET).copy(),
                    verb_mask=np.ndarray((NUM_VERBS,), dtype=np.uint8, buffer=self._mm, offset=VERB_MASK_OFFSET).copy(),
                    src_mask=np.ndarray((NUM_VERBS, NUM_SOURCES), dtype=np.uint8, buffer=self._mm, offset=SRC_MASK_OFFSET).copy(),
                    tgt_mask=np.ndarray((NUM_VERBS, NUM_TARGETS), dtype=np.uint8, buffer=self._mm, offset=TGT_MASK_OFFSET).copy(),
                    src_yard_mask=np.ndarray((NUM_SOURCES, YARD_TARGETS), dtype=np.uint8, buffer=self._mm, offset=SRC_YARD_MASK_OFFSET).copy(),
                    reward=float(reward),
                    done=bool(flags & 4),
                    in_fight=bool(flags & 2),
                    seed=int(seed),
                    trial_level=int(trial),
                    obs_seq=int(obs_seq),
                )
            if time.monotonic() >= deadline:
                return None
            time.sleep(0.0005)

    def write_action_response(self, pkt: PlannerActionPacket, for_obs_seq: int | None = None) -> int:
        if self._mm is None:
            raise RuntimeError("ShmRingBridge is not open")

        struct.pack_into(
            "<iiiffff",
            self._mm,
            RESPONSE_OFFSET,
            int(pkt.verb),
            int(pkt.src),
            int(pkt.tgt),
            float(pkt.p_win_fight),
            float(pkt.p_win_run),
            float(pkt.cvar_keep_hp),
            float(pkt.pred_clear_sec),
        )

        cand_off = RESPONSE_OFFSET + 28
        for i in range(5):
            if i < len(pkt.candidates):
                c = pkt.candidates[i]
                self.CAND_STRUCT.pack_into(self._mm, cand_off + i * 24, c.verb, c.src, c.tgt, c.prior, c.q_value, c.visits)
            else:
                self.CAND_STRUCT.pack_into(self._mm, cand_off + i * 24, 0, 0, UNTARGETED_INDEX, 0.0, 0.0, 0.0)

        rat_bytes = (pkt.rationale or "").encode("utf-8")[:363]
        rat_padded = rat_bytes + b"\x00" * (364 - len(rat_bytes))
        self._mm[RESPONSE_OFFSET + 148 : RESPONSE_OFFSET + 512] = rat_padded

        prev_act_seq = struct.unpack_from("<Q", self._mm, 16)[0]
        if for_obs_seq is not None and int(for_obs_seq) > 0:
            new_act_seq = int(for_obs_seq)
        else:
            new_act_seq = prev_act_seq + 1
        # Update only Python-owned response header fields so C#-owned obs_seq/flags/reward are never clobbered.
        struct.pack_into("<II", self._mm, 28, 1, int(pkt.opcode))
        struct.pack_into("<i", self._mm, 40, int(pkt.fork_slot_id))
        struct.pack_into("<Q", self._mm, 16, new_act_seq)
        self._last_act_seq = new_act_seq
        return new_act_seq

    def read_action_response(self, wait_new: bool = False, timeout_sec: float = 0.5) -> PlannerActionPacket | None:
        if self._mm is None:
            raise RuntimeError("ShmRingBridge is not open")
        deadline = time.monotonic() + max(0.0, timeout_sec)
        while True:
            _, _, _, act_seq, _, realm_assert, opcode, _, fork_id, _, _ = self.HEADER_STRUCT.unpack_from(self._mm, 0)
            if realm_assert != 1:
                raise PermissionError("SaveRealm Firewall: Invalid save_realm_assert in response")
            if not wait_new or act_seq > self._last_act_seq:
                self._last_act_seq = act_seq
                verb, src, tgt, pwf, pwr, cvar, csec = struct.unpack_from("<iiiffff", self._mm, RESPONSE_OFFSET)
                cands: list[CandidateMoveInfo] = []
                cand_off = RESPONSE_OFFSET + 28
                for i in range(5):
                    cv, cs, ct, cp, cq, cn = self.CAND_STRUCT.unpack_from(self._mm, cand_off + i * 24)
                    if cn > 0 or cp > 0:
                        cands.append(CandidateMoveInfo(cv, cs, ct, cp, cq, cn))
                raw_rat = bytes(self._mm[RESPONSE_OFFSET + 148 : RESPONSE_OFFSET + 512]).split(b"\x00", 1)[0]
                return PlannerActionPacket(
                    verb=verb,
                    src=src,
                    tgt=tgt,
                    p_win_fight=pwf,
                    p_win_run=pwr,
                    cvar_keep_hp=cvar,
                    pred_clear_sec=csec,
                    candidates=cands,
                    rationale=raw_rat.decode("utf-8", errors="replace"),
                    opcode=opcode,
                    fork_slot_id=fork_id,
                )
            if time.monotonic() >= deadline:
                return None
            time.sleep(0.0005)

    def unlink(self) -> None:
        self.close()
        if self.path.exists() and not self.path.is_symlink():
            self.path.unlink()

    def close(self) -> None:
        if self._mm is not None:
            self._mm.close()
            self._mm = None
        if self._fd is not None:
            os.close(self._fd)
            self._fd = None

    def __enter__(self) -> ShmRingBridge:
        self.open(create=True)
        return self

    def __exit__(self, exc_type: Any, exc: Any, tb: Any) -> None:
        self.close()


class CognitiveTelemetryChannel:
    """Atomic temp-write-rename reader/writer for `catmenu_cognitive_<id>.json` and `catmenu_ctrl_<id>.json`."""

    def __init__(self, instance_id: str | int = "0", shm_dir: str | Path | None = None) -> None:
        self.instance_id = str(instance_id)
        self.base_dir = resolve_shm_dir(shm_dir)
        self.cognitive_path = self.base_dir / f"catmenu_cognitive_{self.instance_id}.json"
        self.control_path = self.base_dir / f"catmenu_ctrl_{self.instance_id}.json"
        self._cmd_seq = int(time.time() * 1000)

    def read_cognitive_frame(self) -> dict[str, Any]:
        if not self.cognitive_path.is_file():
            return {}
        try:
            return json.loads(self.cognitive_path.read_text(encoding="utf-8"))
        except Exception:
            return {}

    def publish_cognitive_frame(self, frame: dict[str, Any]) -> None:
        self._atomic_write_json(self.cognitive_path, frame)

    def send_control(
        self,
        command: str = "",
        directive_text: str = "",
        boost_verbs: list[int] | None = None,
        boost_keywords: list[str] | None = None,
        forbid_keywords: list[str] | None = None,
        steering_vector3: list[float] | None = None,
        ttl_seconds: int = 180,
        ttl_nodes: int = 1,
        breakpoints: list[str] | None = None,
        assistant_reply: str = "",
    ) -> dict[str, Any]:
        self._cmd_seq += 1
        existing = self.read_control()
        payload = {
            "commandSeq": self._cmd_seq,
            "command": command,
            "directiveText": directive_text if directive_text else existing.get("directiveText", ""),
            "boostVerbs": boost_verbs if boost_verbs is not None else existing.get("boostVerbs", []),
            "boostKeywords": boost_keywords if boost_keywords is not None else existing.get("boostKeywords", []),
            "forbidKeywords": forbid_keywords if forbid_keywords is not None else existing.get("forbidKeywords", []),
            "steeringVector3": steering_vector3 if steering_vector3 is not None else existing.get("steeringVector3", [0.0, 0.0, 0.0]),
            "expiresAtUnixSec": time.time() + max(1, ttl_seconds),
            "remainingNodesTtl": ttl_nodes,
            "breakpoints": breakpoints if breakpoints is not None else existing.get("breakpoints", []),
            "latestAssistantReply": assistant_reply or existing.get("latestAssistantReply", ""),
        }
        self._atomic_write_json(self.control_path, payload)
        return payload

    def read_control(self) -> dict[str, Any]:
        if not self.control_path.is_file():
            return {}
        try:
            return json.loads(self.control_path.read_text(encoding="utf-8"))
        except Exception:
            return {}

    def _atomic_write_json(self, target: Path, data: dict[str, Any]) -> None:
        target.parent.mkdir(parents=True, exist_ok=True)
        fd, tmp_name = tempfile.mkstemp(dir=str(target.parent), prefix=f".{target.name}_", suffix=".tmp")
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                json.dump(data, fh)
            if not os.path.islink(tmp_name):
                os.replace(tmp_name, target)
        finally:
            if os.path.exists(tmp_name) and not os.path.islink(tmp_name):
                os.unlink(tmp_name)


def tcp_loopback_exchange(host: str, port: int, obs_bytes: bytes, timeout: float = 0.2) -> bytes:
    """Fallback TCP transport matching `ShmRingBuffer.TryTcpFallbackExchange`."""
    with socket.create_connection((host, port), timeout=timeout) as sock:
        sock.sendall(obs_bytes)
        chunks: list[bytes] = []
        rem = 512
        while rem > 0:
            part = sock.recv(rem)
            if not part:
                raise ConnectionError("TCP loopback closed prematurely")
            chunks.append(part)
            rem -= len(part)
        return b"".join(chunks)
