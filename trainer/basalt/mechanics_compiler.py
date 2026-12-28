"""Meta-RL Loop 1: Zero-Shot Mechanics IR Compiler (`mechanics_compiler.py`).

Compiles reflected IL2CPP definitions and card/building/relic/condition descriptions into
SHA-256-cached 64-dim Mechanics IR vectors (`CatMenu_AI_Vault/mechanics_ir_cache.json`) with
Basalt structured-output extraction (`reasoning_effort="none"`) when online and deterministic
offline fallback when `:8080` is unreachable.
"""

from __future__ import annotations

from dataclasses import dataclass
import hashlib
import json
import os
from pathlib import Path
import tempfile
from typing import Any

import numpy as np
from pydantic import BaseModel, Field

from trainer.basalt.client import BasaltClient
from trainer.basalt.schema_guard import validate_basalt_json_schema
from trainer.env.shm_bridge import compute_mechanics_ir64


class MechanicsIrSchema(BaseModel):
    primary_role: str = Field(pattern=r"^[a-z_]{2,24}$")
    damage_rating: float = Field(ge=0.0, le=1.0)
    defense_rating: float = Field(ge=0.0, le=1.0)
    economy_rating: float = Field(ge=0.0, le=1.0)
    accord_synergy: float = Field(ge=0.0, le=1.0)
    haste_affinity: float = Field(ge=0.0, le=1.0)
    aoe_coverage: float = Field(ge=0.0, le=1.0)
    anti_carrion: float = Field(ge=0.0, le=1.0)
    deck_tempo: float = Field(ge=0.0, le=1.0)


@dataclass
class MechanicsIrRecord:
    entity_id: str
    sha256_key: str
    source: str  # "basalt" | "offline_deterministic"
    vector64: list[float]
    attributes: dict[str, Any]


class MechanicsCompiler:
    """SHA-256-cached 64-dim Mechanics IR compiler scoped strictly inside `CatMenu_AI_Vault/`."""

    def __init__(self, vault_dir: str | Path, client: BasaltClient | None = None) -> None:
        self.vault_dir = Path(vault_dir)
        self.vault_dir.mkdir(parents=True, exist_ok=True)
        self.cache_path = self.vault_dir / "mechanics_ir_cache.json"
        self.client = client
        self._cache: dict[str, dict[str, Any]] = self._load_cache()

    def _load_cache(self) -> dict[str, dict[str, Any]]:
        if not self.cache_path.is_file():
            return {}
        try:
            return json.loads(self.cache_path.read_text(encoding="utf-8"))
        except Exception:
            return {}

    def _save_cache(self) -> None:
        fd, tmp_name = tempfile.mkstemp(dir=str(self.vault_dir), prefix=".mech_ir_", suffix=".tmp")
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                json.dump(self._cache, fh, indent=2)
            if not os.path.islink(tmp_name):
                os.replace(tmp_name, self.cache_path)
        finally:
            if os.path.exists(tmp_name) and not os.path.islink(tmp_name):
                os.unlink(tmp_name)

    def compile_entity(
        self, entity_id: str, description: str, reflected_fields: str = ""
    ) -> MechanicsIrRecord:
        raw_text = f"{entity_id}||{description}||{reflected_fields}"
        sha_key = hashlib.sha256(raw_text.encode("utf-8")).hexdigest()

        if sha_key in self._cache:
            entry = self._cache[sha_key]
            return MechanicsIrRecord(
                entity_id=entity_id,
                sha256_key=sha_key,
                source=entry["source"],
                vector64=entry["vector64"],
                attributes=entry["attributes"],
            )

        base_vec = compute_mechanics_ir64(entity_id, f"{description} {reflected_fields}").copy()
        source = "offline_deterministic"
        attrs: dict[str, Any] = {"primary_role": "hybrid"}

        if self.client is not None:
            schema = validate_basalt_json_schema(MechanicsIrSchema.model_json_schema())
            try:
                comp = self.client.chat_complete_sync(
                    [
                        {
                            "role": "user",
                            "content": (
                                f"Compile Procession Engine entity into Mechanics IR JSON.\n"
                                f"id={entity_id}\ndescription={description}\nfields={reflected_fields}"
                            ),
                        }
                    ],
                    reasoning_effort="none",
                    max_tokens=256,
                    json_schema=schema,
                    schema_name="mechanics_ir",
                )
                parsed = MechanicsIrSchema.model_validate_json(comp.content)
                attrs = parsed.model_dump()
                base_vec[0] = parsed.damage_rating
                base_vec[1] = parsed.defense_rating
                base_vec[3] = parsed.economy_rating
                base_vec[4] = parsed.accord_synergy
                base_vec[5] = parsed.haste_affinity
                base_vec[8] = parsed.aoe_coverage
                base_vec[10] = parsed.deck_tempo
                base_vec[14] = parsed.anti_carrion
                source = "basalt"
            except Exception:
                source = "offline_deterministic"

        vec_list = [round(float(x), 6) for x in base_vec.tolist()]
        rec_dict = {
            "entity_id": entity_id,
            "source": source,
            "vector64": vec_list,
            "attributes": attrs,
        }
        self._cache[sha_key] = rec_dict
        self._save_cache()
        return MechanicsIrRecord(
            entity_id=entity_id,
            sha256_key=sha_key,
            source=source,
            vector64=vec_list,
            attributes=attrs,
        )

    def get_vector(self, entity_id: str, description: str = "") -> np.ndarray:
        rec = self.compile_entity(entity_id, description)
        return np.asarray(rec.vector64, dtype=np.float32)
