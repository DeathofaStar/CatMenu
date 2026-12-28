"""Contract & end-to-end isolation tests for Core Invariant #2 (SaveRealm.Human vs SaveRealm.AiIsolated)."""

from __future__ import annotations

import hashlib
from pathlib import Path

from trainer.league.accel_curriculum import run_batch_benchmark
from trainer.league.pfsp_league import PfspGhostLeague
from trainer.muzero.learner import LearnerConfig, MuZeroLearner

REPO_ROOT = Path(__file__).resolve().parent.parent


def _sha256_bytes(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def test_ai_training_and_benchmark_never_touch_human_saves_or_modded_chronicle(tmp_path: Path) -> None:
    config_dir = tmp_path / "BepInEx" / "config"
    config_dir.mkdir(parents=True)

    # Simulate pre-existing mid-Act-2 Human RunSave and Human modded chronicle on disk
    human_run_save = config_dir / "RunSave.json"
    human_modded_chronicle = config_dir / "CatMenu_modded_chronicle.jsonl"
    human_run_save.write_text('{"runId":"human_act2_precious","act":2,"floor":4,"gold":315}', encoding="utf-8")
    human_modded_chronicle.write_text('{"runId":"human_t12_win","trial":12,"victory":true}\n', encoding="utf-8")

    human_save_hash = _sha256_bytes(human_run_save)
    human_chron_hash = _sha256_bytes(human_modded_chronicle)

    vault_dir = config_dir / "CatMenu_AI_Vault"
    learner = MuZeroLearner(
        vault_dir=vault_dir,
        cfg=LearnerConfig(d_model=64, batch_size=4, unroll_steps=2, combat_sims=4, campaign_sims=4),
    )
    try:
        learner.collect_self_play_episode(seed=55, trial_level=13, max_ticks=12)
        learner.train_step()
    finally:
        learner.close()

    report = run_batch_benchmark(vault_dir=vault_dir, runs=4, trials=[10, 11, 12, 13])
    league = PfspGhostLeague(vault_dir=vault_dir)
    league.register_ghost_checkpoint("ghost_main_0", "main", step_count=1)

    # Verify AI artifacts exist strictly inside CatMenu_AI_Vault
    assert (vault_dir / "ai_chronicle.jsonl").is_file()
    assert (vault_dir / "telemetry.duckdb").is_file()
    assert (vault_dir / "ai_ghosts" / "ghost_main_0.pt").is_file()
    assert report.is_file()

    # Verify Human RunSave and Human modded chronicle are 100% byte-for-byte untouched!
    assert _sha256_bytes(human_run_save) == human_save_hash
    assert _sha256_bytes(human_modded_chronicle) == human_chron_hash


def test_csharp_save_realm_firewall_and_pastel_noir_ugui_contracts() -> None:
    srm = (REPO_ROOT / "src" / "Core" / "SaveRealmManager.cs").read_text(encoding="utf-8")
    avc = (REPO_ROOT / "src" / "Core" / "AiVaultStore.cs").read_text(encoding="utf-8")
    sip = (REPO_ROOT / "src" / "Patches" / "SaveIsolationPatches.cs").read_text(encoding="utf-8")
    ui_ctrl = (REPO_ROOT / "src" / "UI" / "CatMenuController.cs").read_text(encoding="utf-8")
    ai_chron_ui = (REPO_ROOT / "src" / "UI" / "Overlays" / "AiVaultChronicleView.cs").read_text(encoding="utf-8")

    # Fork-on-handover & isolated header badge
    assert "ForkHumanRunToAiVault" in srm
    assert "=^･^= AI SANDBOX VAULT · HUMAN SAVES UNTOUCHED" in srm
    assert "AssertAndRecordAiAction" in srm

    # Zero file overlap between CatMenu_AI_Vault and CatMenu_modded_chronicle.jsonl
    assert "CatMenu_AI_Vault" in avc
    assert "ai_active_run.json" in avc
    assert "ai_chronicle.jsonl" in avc
    assert "CatMenu_modded_chronicle.jsonl" not in avc

    # Hard firewall patches covering RunSave, RunTelemetry, ChronicleCloud, MetaProgress, SteamUserStats, Ghosts, Chronicle UI
    for target in ("RunSave", "RunTelemetry", "ChronicleCloud", "MetaProgress", "SteamUserStats", "Ghost"):
        assert target in sip, f"SaveIsolationPatches must guard {target}"

    # AiVaultChronicleView reads strictly from AiVaultStore.ReadAiChronicle
    assert "AiVaultStore.ReadAiChronicle" in ai_chron_ui

    # Verify Pastel Noir native uGUI retired IMGUI OnGUI and ClickBlocker completely
    assert "CanvasScaler" in ui_ctrl
    assert "CatEarTabGraphic" in ui_ctrl
    for cs_file in (REPO_ROOT / "src" / "UI").rglob("*.cs"):
        txt = cs_file.read_text(encoding="utf-8")
        assert "void OnGUI(" not in txt, f"Forbidden legacy IMGUI OnGUI found in {cs_file.name}"
        assert "ClickBlocker" not in txt, f"Forbidden legacy ClickBlocker hack found in {cs_file.name}"
