"""Meta-RL Loop 4: Stockfish-Style Counterfactual Blunder & Mod Balance Postmortem (`postmortem.py`)."""

from __future__ import annotations

from dataclasses import dataclass
from pathlib import Path
from typing import Any

from trainer.telemetry.duckdb_store import DuckDbTelemetryStore


@dataclass
class BlunderEvent:
    step_idx: int
    phase: str
    chosen_action: str
    best_action: str
    delta_win: float
    keep_hp: float
    rationale: str


class BlunderPostmortemAnalyzer:
    """Detects `Delta P(Win) <= -0.10` blunders and generates Markdown balance/postmortem reports in AI Vault."""

    BLUNDER_THRESHOLD = -0.10

    def __init__(self, vault_dir: str | Path, store: DuckDbTelemetryStore | None = None) -> None:
        self.vault_dir = Path(vault_dir)
        self.reports_dir = self.vault_dir / "reports"
        self.reports_dir.mkdir(parents=True, exist_ok=True)
        self.store = store

    def detect_trajectory_blunders(self, step_records: list[dict[str, Any]]) -> list[BlunderEvent]:
        events: list[BlunderEvent] = []
        for idx in range(1, len(step_records)):
            prev_p = float(step_records[idx - 1].get("p_win_fight", 0.5))
            cur_p = float(step_records[idx].get("p_win_fight", 0.5))
            delta = cur_p - prev_p
            if delta <= self.BLUNDER_THRESHOLD:
                events.append(
                    BlunderEvent(
                        step_idx=idx,
                        phase=str(step_records[idx].get("phase", "Combat")),
                        chosen_action=str(step_records[idx - 1].get("chosen_action", "Unknown")),
                        best_action=str(step_records[idx - 1].get("best_action", "CounterfactualTopQ")),
                        delta_win=delta,
                        keep_hp=float(step_records[idx].get("keep_hp", 100.0)),
                        rationale=str(step_records[idx - 1].get("rationale", "")),
                    )
                )
        return events

    def generate_markdown_report(self, run_id: str, events: list[BlunderEvent] | None = None) -> Path:
        rows: list[dict[str, Any]] = []
        if events is not None:
            rows = [
                {
                    "phase": e.phase,
                    "chosen_action": e.chosen_action,
                    "best_action": e.best_action,
                    "delta_win": e.delta_win,
                    "rationale": f"step={e.step_idx} hp={e.keep_hp:.1f} | {e.rationale}",
                }
                for e in events
            ]
        elif self.store is not None:
            rows = self.store.query_failure_summary().get("top_blunders", [])

        lines = [
            f"# CatMenu AI Vault Postmortem & Balance Report — `{run_id}`",
            "",
            "- **Save Realm**: `SaveRealm.AiIsolated` (Human saves & Chronicle untouched)",
            f"- **Blunder Threshold**: `Delta P(Win) <= {self.BLUNDER_THRESHOLD:.2f}`",
            f"- **Flagged Blunders**: `{len(rows)}`",
            "",
            "| Phase | Chosen Move | Counterfactual Best | Delta P(Win) | Context |",
            "| :--- | :--- | :--- | ---: | :--- |",
        ]
        for r in rows:
            lines.append(
                f"| {r['phase']} | `{r['chosen_action']}` | `{r['best_action']}` | "
                f"{float(r['delta_win']) * 100.0:+.1f}% | {r['rationale']} |"
            )
        if not rows:
            lines.append("| None | — | — | 0.0% | Clean tactical execution (0 blunders <= -10%) |")

        out_path = self.reports_dir / f"postmortem_{run_id}.md"
        out_path.write_text("\n".join(lines) + "\n", encoding="utf-8")
        return out_path
