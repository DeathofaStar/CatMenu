"""AlphaStar Prioritized Fictitious Self-Play (PFSP) Gauntlet Ghost League (`pfsp_league.py`).

Maintains Main Agent (`50%` self-play, `35%` PFSP historical checkpoints, `15%` exploiter snapshots)
+ Main Exploiter + League Exploiter using `f_hard(p) = p * (1 - p)`.

Hard Save-Realm Invariant #2:
All Gauntlet Ghost checkpoints & metadata live EXCLUSIVELY inside `CatMenu_AI_Vault/ai_ghosts/`,
never touching vanilla `TugOfWar.Ghosts.*` or Steam Cloud ghost pools.
"""

from __future__ import annotations

from dataclasses import asdict, dataclass
import json
import os
from pathlib import Path
import tempfile
import time
from typing import Any

import numpy as np
import torch


def pfsp_hard_weight(win_prob: float | np.ndarray) -> np.ndarray:
    """AlphaStar PFSP hard-opponent weighting `f_hard(p) = p * (1 - p)` peaking at p = 0.5."""
    p = np.clip(np.asarray(win_prob, dtype=np.float64), 0.0, 1.0)
    return np.maximum(1e-4, p * (1.0 - p))


@dataclass
class GauntletGhostSnapshot:
    ghost_id: str
    role: str  # "main" | "main_exploiter" | "league_exploiter"
    step_count: int
    checkpoint_file: str
    games_played: int = 0
    main_wins_against: int = 0
    created_ts: float = 0.0

    @property
    def main_win_rate(self) -> float:
        if self.games_played <= 0:
            return 0.5
        return float(self.main_wins_against) / float(self.games_played)

    def to_dict(self) -> dict[str, Any]:
        d = asdict(self)
        d["main_win_rate"] = round(self.main_win_rate, 4)
        return d


class PfspGhostLeague:
    """Manages isolated Gauntlet Ghost checkpoints inside `CatMenu_AI_Vault/ai_ghosts/`."""

    MAIN_SELF_PLAY_PROB = 0.50
    MAIN_PFSP_HIST_PROB = 0.35
    MAIN_EXPLOITER_PROB = 0.15

    def __init__(self, vault_dir: str | Path) -> None:
        self.vault_dir = Path(vault_dir)
        self.ghosts_dir = self.vault_dir / "ai_ghosts"
        self.ghosts_dir.mkdir(parents=True, exist_ok=True)
        self.manifest_path = self.ghosts_dir / "league_manifest.json"
        self.snapshots: dict[str, GauntletGhostSnapshot] = {}
        self._load_manifest()

    def _load_manifest(self) -> None:
        if not self.manifest_path.is_file():
            return
        try:
            raw = json.loads(self.manifest_path.read_text(encoding="utf-8"))
            for item in raw.get("snapshots", []):
                item.pop("main_win_rate", None)
                snap = GauntletGhostSnapshot(**item)
                self.snapshots[snap.ghost_id] = snap
        except Exception:
            self.snapshots.clear()

    def _save_manifest(self) -> None:
        payload = {
            "saveRealm": "AiIsolated",
            "ghostsDir": str(self.ghosts_dir),
            "snapshots": [s.to_dict() for s in self.snapshots.values()],
        }
        fd, tmp_name = tempfile.mkstemp(dir=str(self.ghosts_dir), prefix=".league_", suffix=".tmp")
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                json.dump(payload, fh, indent=2)
            if not os.path.islink(tmp_name):
                os.replace(tmp_name, self.manifest_path)
        finally:
            if os.path.exists(tmp_name) and not os.path.islink(tmp_name):
                os.unlink(tmp_name)

    def register_ghost_checkpoint(
        self,
        ghost_id: str,
        role: str,
        step_count: int,
        state_dict: dict[str, torch.Tensor] | None = None,
    ) -> GauntletGhostSnapshot:
        if role not in ("main", "main_exploiter", "league_exploiter"):
            raise ValueError(f"Unsupported league role: {role}")

        ckpt_path = self.ghosts_dir / f"{ghost_id}.pt"
        if state_dict is not None:
            fd, tmp_name = tempfile.mkstemp(dir=str(self.ghosts_dir), prefix=".ghost_", suffix=".tmp")
            os.close(fd)
            try:
                torch.save({"ghost_id": ghost_id, "role": role, "step": step_count, "state_dict": state_dict}, tmp_name)
                if not os.path.islink(tmp_name):
                    os.replace(tmp_name, ckpt_path)
            finally:
                if os.path.exists(tmp_name) and not os.path.islink(tmp_name):
                    os.unlink(tmp_name)
        else:
            ckpt_path.write_bytes(b"CM_GHOST_METADATA_STUB")

        snap = GauntletGhostSnapshot(
            ghost_id=ghost_id,
            role=role,
            step_count=int(step_count),
            checkpoint_file=str(ckpt_path),
            created_ts=time.time(),
        )
        self.snapshots[ghost_id] = snap
        self._save_manifest()
        return snap

    def record_match_result(self, opponent_ghost_id: str, main_won: bool) -> None:
        if opponent_ghost_id not in self.snapshots:
            return
        snap = self.snapshots[opponent_ghost_id]
        snap.games_played += 1
        if main_won:
            snap.main_wins_against += 1
        self._save_manifest()

    def sample_opponent_for_main(self, rng: np.random.Generator | None = None) -> tuple[str, GauntletGhostSnapshot | None]:
        """Samples opponent mode (`self_play` | `pfsp_historical` | `exploiter`) using 50/35/15 split & `f_hard(p)`."""
        gen = rng or np.random.default_rng()
        hist_pool = [s for s in self.snapshots.values() if s.role == "main"]
        exp_pool = [s for s in self.snapshots.values() if s.role in ("main_exploiter", "league_exploiter")]

        roll = float(gen.random())
        if roll < self.MAIN_SELF_PLAY_PROB or (not hist_pool and not exp_pool):
            return "self_play", None

        if roll < self.MAIN_SELF_PLAY_PROB + self.MAIN_PFSP_HIST_PROB and hist_pool:
            win_rates = np.array([s.main_win_rate for s in hist_pool], dtype=np.float64)
            weights = pfsp_hard_weight(win_rates)
            probs = weights / np.sum(weights)
            chosen = hist_pool[int(gen.choice(len(hist_pool), p=probs))]
            return "pfsp_historical", chosen

        pool = exp_pool if exp_pool else hist_pool
        win_rates = np.array([s.main_win_rate for s in pool], dtype=np.float64)
        weights = pfsp_hard_weight(win_rates)
        probs = weights / np.sum(weights)
        chosen = pool[int(gen.choice(len(pool), p=probs))]
        return "exploiter", chosen
