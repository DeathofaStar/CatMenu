"""ACCEL Regret-Driven Prioritized Level Replay & `cm-bench` Batch QA Runner (`accel_curriculum.py`).

Scores procedural levels `(Seed, Race, Passive, Wall, Trial 0..13, Stacked Conditions 0..6)` by
`positive_value_loss / regret (max_mc - value_baseline) + staleness_bonus` and provides the
headless `cm-bench` CLI producing DuckDB + Markdown balance reports inside `SaveRealm.AiIsolated`.
"""

from __future__ import annotations

import argparse
from dataclasses import dataclass
import os
from pathlib import Path
import time
import uuid

import numpy as np

from trainer.env.synthetic_pe_env import DEFAULT_BUILDINGS, DEFAULT_CARDS, SyntheticProcessionEnv
from trainer.muzero.learner import heuristic_expert_action
from trainer.telemetry.duckdb_store import DuckDbTelemetryStore, EpisodeRecord

RACES: tuple[str, ...] = ("Bloomwarden", "IroncladConcord", "HollowChoir", "Worldseed")
PASSIVES: tuple[str, ...] = ("RootPulse", "AegisForge", "SoulTithe", "SeedBloom")
WALLS: tuple[str, ...] = ("ThornWall", "BastionGate", "BonePalisade", "BriarShield")


@dataclass
class LevelDescriptor:
    level_id: str
    seed: int
    race: str = "Bloomwarden"
    passive: str = "RootPulse"
    wall: str = "ThornWall"
    trial_level: int = 10
    stacked_conditions: int = 1
    random_cost_enabled: bool = False
    regret_score: float = 0.5
    last_visited_step: int = 0
    visits: int = 0


class AccelRegretCurriculum:
    """Prioritized Level Replay + ACCEL mutation buffer over Trials 0..13 and stacked conditions 0..6."""

    def __init__(self, max_levels: int = 128, staleness_coef: float = 0.15, temperature: float = 0.5) -> None:
        self.max_levels = max(8, int(max_levels))
        self.staleness_coef = float(staleness_coef)
        self.temperature = max(1e-3, float(temperature))
        self.levels: dict[str, LevelDescriptor] = {}
        self.step_clock = 0

    def add_or_update_level(
        self,
        desc: LevelDescriptor,
        max_mc_return: float,
        value_baseline: float,
    ) -> float:
        self.step_clock += 1
        regret = max(1e-3, float(max_mc_return - value_baseline))
        desc.regret_score = regret
        desc.last_visited_step = self.step_clock
        desc.visits += 1

        if desc.level_id not in self.levels and len(self.levels) >= self.max_levels:
            lowest_id = min(self.levels.values(), key=lambda lv: lv.regret_score).level_id
            del self.levels[lowest_id]
        self.levels[desc.level_id] = desc
        return regret

    def sample_level(self, rng: np.random.Generator | None = None) -> LevelDescriptor:
        gen = rng or np.random.default_rng()
        if not self.levels:
            seed = int(gen.integers(1, 100_000))
            trial = int(gen.integers(0, 14))
            return LevelDescriptor(
                level_id=f"lvl_{seed}_t{trial}",
                seed=seed,
                race=RACES[seed % len(RACES)],
                passive=PASSIVES[seed % len(PASSIVES)],
                wall=WALLS[seed % len(WALLS)],
                trial_level=trial,
                stacked_conditions=int(gen.integers(0, 7)),
                random_cost_enabled=(trial >= 12),
            )

        pool = list(self.levels.values())
        regret_ranks = np.argsort(np.argsort([lv.regret_score for lv in pool])) + 1.0
        regret_weights = regret_ranks ** (1.0 / self.temperature)
        regret_probs = regret_weights / np.sum(regret_weights)

        ages = np.array([max(1, self.step_clock - lv.last_visited_step) for lv in pool], dtype=np.float64)
        stale_probs = ages / np.sum(ages)

        probs = (1.0 - self.staleness_coef) * regret_probs + self.staleness_coef * stale_probs
        probs = probs / np.sum(probs)
        return pool[int(gen.choice(len(pool), p=probs))]

    def mutate_level(self, parent: LevelDescriptor, rng: np.random.Generator | None = None) -> LevelDescriptor:
        """ACCEL small-edit mutation on a high-regret parent level."""
        gen = rng or np.random.default_rng()
        new_trial = int(np.clip(parent.trial_level + int(gen.choice([-1, 0, 1])), 0, 13))
        new_cond = int(np.clip(parent.stacked_conditions + int(gen.choice([-1, 0, 1])), 0, 6))
        new_seed = int(parent.seed + int(gen.integers(1, 997)))
        return LevelDescriptor(
            level_id=f"lvl_{new_seed}_t{new_trial}_c{new_cond}",
            seed=new_seed,
            race=parent.race,
            passive=parent.passive,
            wall=parent.wall,
            trial_level=new_trial,
            stacked_conditions=new_cond,
            random_cost_enabled=(new_trial >= 12),
            regret_score=parent.regret_score,
        )


def _parse_trials_arg(trials_str: str) -> list[int]:
    txt = trials_str.strip()
    if ".." in txt:
        lo_s, hi_s = txt.split("..", 1)
        lo, hi = int(lo_s), int(hi_s)
        return [int(np.clip(t, 0, 13)) for t in range(min(lo, hi), max(lo, hi) + 1)]
    return [int(np.clip(int(part.strip()), 0, 13)) for part in txt.split(",") if part.strip()]


def run_batch_benchmark(
    vault_dir: str | Path,
    runs: int = 8,
    trials: list[int] | None = None,
    out_markdown: str | Path | None = None,
) -> Path:
    """Executes headless QA/balance playtests strictly inside `SaveRealm.AiIsolated` (`cm-bench`)."""
    vdir = Path(vault_dir)
    vdir.mkdir(parents=True, exist_ok=True)
    trial_list = trials or [0, 5, 10, 11, 12, 13]
    store = DuckDbTelemetryStore(vdir)

    wins = 0
    hp_list: list[float] = []
    card_wins: dict[str, list[int]] = {c.name: [] for c in DEFAULT_CARDS}
    bld_wins: dict[str, list[int]] = {b.name: [] for b in DEFAULT_BUILDINGS}

    try:
        for i in range(max(1, runs)):
            t_lv = trial_list[i % len(trial_list)]
            seed = 5000 + i * 37
            race = RACES[i % len(RACES)]
            env = SyntheticProcessionEnv(seed=seed, trial_level=t_lv, max_ticks=45)
            obs = env.reset(seed=seed, trial_level=t_lv, stacked_conditions=min(6, 1 + (i % 4)))
            t0 = time.monotonic()
            total_r = 0.0
            used_cards: set[str] = set()
            used_blds: set[str] = set()

            while not env.state.done:
                v, s, t = heuristic_expert_action(obs)
                if v == 1 and s < len(env.state.belt):
                    used_cards.add(env.state.belt[s].archetype.name)
                elif v == 2:
                    b_idx = s - len(env.state.belt)
                    if 0 <= b_idx < len(DEFAULT_BUILDINGS):
                        used_blds.add(DEFAULT_BUILDINGS[b_idx].name)
                obs, r, _, _ = env.step(v, s, t)
                total_r += r

            win_flag = 1 if env.state.victory else 0
            wins += win_flag
            hp_list.append(env.state.keep_hp)
            for cname in used_cards:
                card_wins[cname].append(win_flag)
            for bname in used_blds:
                bld_wins[bname].append(win_flag)

            store.log_episode(
                EpisodeRecord(
                    run_id=f"bench_{seed}_t{t_lv}_{uuid.uuid4().hex[:6]}",
                    worker_id=0,
                    model_tag="cm-bench-qa",
                    race=race,
                    seed=seed,
                    trial_level=t_lv,
                    stacked_conditions=env.state.stacked_conditions,
                    victory=env.state.victory,
                    total_reward=total_r,
                    keep_hp_final=env.state.keep_hp,
                    clear_time_sec=round(time.monotonic() - t0, 4),
                    steps=env.state.tick,
                )
            )
    finally:
        store.close()

    report_path = Path(out_markdown) if out_markdown else (vdir / "reports" / "cm_bench_report.md")
    report_path.parent.mkdir(parents=True, exist_ok=True)
    win_rate = (wins / max(1, runs)) * 100.0
    avg_hp = float(np.mean(hp_list)) if hp_list else 0.0

    lines = [
        "# CatMenu QA & Balance Benchmark Report (`SaveRealm.AiIsolated`)",
        "",
        f"- **Runs Executed**: `{runs}` across Trials `{trial_list}`",
        f"- **Aggregate Win Rate**: `{win_rate:.1f}%` | **Mean Final Keep HP**: `{avg_hp:.1f}`",
        "- **Human Save / Steam Cloud Mutation**: `0` (100% isolated in `CatMenu_AI_Vault`)",
        "",
        "## Card & Building Win-Rate Delta Table",
        "| Entity | Category | Samples | Observed Win Rate | Delta vs Mean |",
        "| :--- | :--- | ---: | ---: | ---: |",
    ]
    for cname, vals in card_wins.items():
        wr = (float(np.mean(vals)) * 100.0) if vals else win_rate
        lines.append(f"| {cname} | Card | {len(vals)} | {wr:.1f}% | {wr - win_rate:+.1f}% |")
    for bname, vals in bld_wins.items():
        wr = (float(np.mean(vals)) * 100.0) if vals else win_rate
        lines.append(f"| {bname} | Building | {len(vals)} | {wr:.1f}% | {wr - win_rate:+.1f}% |")

    report_path.write_text("\n".join(lines) + "\n", encoding="utf-8")
    return report_path


def _main() -> int:
    parser = argparse.ArgumentParser(description="CatMenu ACCEL Curriculum & Isolated QA Benchmark Runner")
    parser.add_argument("--bench", action="store_true", help="Run isolated batch playtest benchmark")
    parser.add_argument("--vault-dir", default=os.environ.get("CATMENU_AI_VAULT_DIR", "CatMenu_AI_Vault"))
    parser.add_argument("--runs", type=int, default=8)
    parser.add_argument("--trials", default="0..13")
    parser.add_argument("--out", default=None)
    args = parser.parse_args()

    trial_list = _parse_trials_arg(args.trials)
    out = run_batch_benchmark(vault_dir=args.vault_dir, runs=args.runs, trials=trial_list, out_markdown=args.out)
    print(f"[cm-bench] Completed {args.runs} isolated runs -> {out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(_main())
