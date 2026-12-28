"""DuckDB Analytics & Episode Telemetry Store scoped exclusively inside `CatMenu_AI_Vault/`."""

from __future__ import annotations

from dataclasses import dataclass
from pathlib import Path
from typing import Any

import duckdb


@dataclass
class EpisodeRecord:
    run_id: str
    worker_id: int
    model_tag: str
    race: str
    seed: int
    trial_level: int
    stacked_conditions: int
    victory: bool
    total_reward: float
    keep_hp_final: float
    clear_time_sec: float
    steps: int
    worst_blunder_step: int = -1
    worst_blunder_delta_win: float = 0.0


class DuckDbTelemetryStore:
    """Stores AI Vault episode trajectories, blunders, and card/building pick-win deltas in DuckDB."""

    def __init__(self, vault_dir: str | Path) -> None:
        self.vault_dir = Path(vault_dir)
        self.vault_dir.mkdir(parents=True, exist_ok=True)
        self.db_path = self.vault_dir / "telemetry.duckdb"
        self._con = duckdb.connect(str(self.db_path))
        self._init_schema()

    def _init_schema(self) -> None:
        self._con.execute(
            """
            CREATE TABLE IF NOT EXISTS episodes (
                run_id VARCHAR PRIMARY KEY,
                ts TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
                worker_id INTEGER,
                model_tag VARCHAR,
                race VARCHAR,
                seed INTEGER,
                trial_level INTEGER,
                stacked_conditions INTEGER,
                victory BOOLEAN,
                total_reward DOUBLE,
                keep_hp_final DOUBLE,
                clear_time_sec DOUBLE,
                steps INTEGER,
                worst_blunder_step INTEGER,
                worst_blunder_delta_win DOUBLE
            );
            CREATE TABLE IF NOT EXISTS blunders (
                run_id VARCHAR,
                step_idx INTEGER,
                phase VARCHAR,
                chosen_action VARCHAR,
                best_action VARCHAR,
                delta_win DOUBLE,
                keep_hp DOUBLE,
                rationale VARCHAR
            );
            """
        )

    def log_episode(self, ep: EpisodeRecord) -> None:
        self._con.execute(
            """
            INSERT OR REPLACE INTO episodes
            (run_id, worker_id, model_tag, race, seed, trial_level, stacked_conditions,
             victory, total_reward, keep_hp_final, clear_time_sec, steps,
             worst_blunder_step, worst_blunder_delta_win)
            VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            """,
            [
                ep.run_id,
                ep.worker_id,
                ep.model_tag,
                ep.race,
                ep.seed,
                ep.trial_level,
                ep.stacked_conditions,
                ep.victory,
                ep.total_reward,
                ep.keep_hp_final,
                ep.clear_time_sec,
                ep.steps,
                ep.worst_blunder_step,
                ep.worst_blunder_delta_win,
            ],
        )

    def log_blunder(
        self,
        run_id: str,
        step_idx: int,
        phase: str,
        chosen_action: str,
        best_action: str,
        delta_win: float,
        keep_hp: float,
        rationale: str,
    ) -> None:
        self._con.execute(
            "INSERT INTO blunders VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
            [run_id, step_idx, phase, chosen_action, best_action, delta_win, keep_hp, rationale],
        )

    def query_recent_episodes(self, limit: int = 20) -> list[dict[str, Any]]:
        rows = self._con.execute(
            """
            SELECT run_id, model_tag, race, seed, trial_level, victory,
                   total_reward, keep_hp_final, clear_time_sec, worst_blunder_delta_win
            FROM episodes
            ORDER BY ts DESC
            LIMIT ?
            """,
            [int(limit)],
        ).fetchall()
        cols = [
            "run_id",
            "model_tag",
            "race",
            "seed",
            "trial_level",
            "victory",
            "total_reward",
            "keep_hp_final",
            "clear_time_sec",
            "worst_blunder_delta_win",
        ]
        return [dict(zip(cols, r)) for r in rows]

    def query_failure_summary(self) -> dict[str, Any]:
        row = self._con.execute(
            """
            SELECT COUNT(*) AS total,
                   COALESCE(AVG(CASE WHEN victory THEN 1.0 ELSE 0.0 END), 0.0) AS win_rate,
                   COALESCE(AVG(keep_hp_final), 0.0) AS avg_keep_hp,
                   COALESCE(AVG(clear_time_sec), 0.0) AS avg_clear_sec
            FROM episodes
            """
        ).fetchone()
        blunders = self._con.execute(
            "SELECT phase, chosen_action, best_action, delta_win, rationale FROM blunders ORDER BY delta_win ASC LIMIT 10"
        ).fetchall()
        return {
            "total_episodes": int(row[0]) if row else 0,
            "win_rate": float(row[1]) if row else 0.0,
            "avg_keep_hp": float(row[2]) if row else 0.0,
            "avg_clear_sec": float(row[3]) if row else 0.0,
            "top_blunders": [
                {
                    "phase": b[0],
                    "chosen_action": b[1],
                    "best_action": b[2],
                    "delta_win": float(b[3]),
                    "rationale": b[4],
                }
                for b in blunders
            ],
        }

    def close(self) -> None:
        self._con.close()
