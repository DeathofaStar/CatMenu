"""Meta-RL Loop 3: System-2 Macro Build Thesis & Draft/Bazaar Prior Planner (`macro_planner.py`)."""

from __future__ import annotations

import json
import os
from pathlib import Path
import tempfile
from typing import Any

from pydantic import BaseModel, Field

from trainer.basalt.client import BasaltClient
from trainer.basalt.schema_guard import validate_basalt_json_schema


class MacroThesis(BaseModel):
    archetype_name: str = Field(pattern=r"^[A-Za-z0-9 _-]{3,48}$")
    target_column: int = Field(ge=0, le=11, default=4)
    risk_posture: str = Field(pattern=r"^(aggressive|balanced|fortified)$", default="balanced")
    priority_accords: list[str] = Field(default_factory=lambda: ["Sunbloom Spire + Concord Foundry"])
    priority_cards: list[str] = Field(default_factory=lambda: ["Thorn Volley", "Worldseed Surge"])
    boss_trial_notes: str = "Anchor economy on Permanent +15% Haste column x=4 and shield Carrion Walker lanes."


class MacroPlanner:
    """Generates System-2 campaign build theses persisted inside `CatMenu_AI_Vault/macro_plan.json`."""

    def __init__(self, vault_dir: str | Path, client: BasaltClient | None = None) -> None:
        self.vault_dir = Path(vault_dir)
        self.vault_dir.mkdir(parents=True, exist_ok=True)
        self.plan_path = self.vault_dir / "macro_plan.json"
        self.client = client

    def update_macro_thesis(
        self,
        race: str = "Bloomwarden",
        trial_level: int = 10,
        act: int = 1,
        keep_hp: float = 100.0,
        active_directives: list[str] | None = None,
    ) -> MacroThesis:
        thesis = self._default_thesis(race, trial_level, keep_hp)

        if self.client is not None:
            schema = validate_basalt_json_schema(MacroThesis.model_json_schema())
            try:
                comp = self.client.chat_complete_sync(
                    [
                        {
                            "role": "user",
                            "content": (
                                f"Synthesize System-2 Procession Engine macro build thesis.\n"
                                f"race={race}, trial={trial_level}, act={act}, keep_hp={keep_hp}, "
                                f"directives={active_directives or []}"
                            ),
                        }
                    ],
                    reasoning_effort="low",
                    max_tokens=384,
                    json_schema=schema,
                    schema_name="macro_thesis",
                )
                thesis = MacroThesis.model_validate_json(comp.content)
            except Exception:
                pass

        self._save_plan(thesis, active_directives or [])
        return thesis

    def read_current_plan(self) -> dict[str, Any]:
        if self.plan_path.is_file():
            try:
                return json.loads(self.plan_path.read_text(encoding="utf-8"))
            except Exception:
                pass
        default = self._default_thesis("Bloomwarden", 10, 100.0)
        return {"thesis": default.model_dump(), "activeDirectives": []}

    @staticmethod
    def _default_thesis(race: str, trial_level: int, keep_hp: float) -> MacroThesis:
        posture = "fortified" if keep_hp < 45.0 or trial_level >= 12 else "balanced"
        notes = (
            "Anchor Concord Foundry adjacent to Sunbloom Spire on Permanent +15% Haste column (x=4); "
            "hold 3 supply reserve for front-row Carrion Walker wall blocks."
        )
        if trial_level >= 12:
            notes += " Trial 12 active: time high-base-cost buildings on <1.0x random cost roll windows."
        if trial_level in (11, 13):
            notes += " Time Attack active: prioritize aggressive lane-clear tempo to beat 20-minute clock."
        return MacroThesis(
            archetype_name=f"{race} Haste-Accord Engine",
            target_column=4,
            risk_posture=posture,
            priority_accords=["Sunbloom Spire + Concord Foundry", "Concord Foundry + Choir Reliquary"],
            priority_cards=["Thorn Volley", "Hollow Miasma", "Worldseed Surge"],
            boss_trial_notes=notes,
        )

    def _save_plan(self, thesis: MacroThesis, directives: list[str]) -> None:
        payload = {"thesis": thesis.model_dump(), "activeDirectives": directives}
        fd, tmp_name = tempfile.mkstemp(dir=str(self.vault_dir), prefix=".macro_", suffix=".tmp")
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                json.dump(payload, fh, indent=2)
            if not os.path.islink(tmp_name):
                os.replace(tmp_name, self.plan_path)
        finally:
            if os.path.exists(tmp_name) and not os.path.islink(tmp_name):
                os.unlink(tmp_name)
