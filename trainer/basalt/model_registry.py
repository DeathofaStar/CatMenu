"""Dynamic Multi-Model Registry for `basalt-start` + Live `/v1/models` Hot-Swap Discovery."""

from __future__ import annotations

import argparse
from dataclasses import dataclass, field
import json
import os
from typing import Any

import httpx

from trainer.basalt.fish_discovery import BasaltPackEntry, discover_basalt_from_fish


@dataclass
class BasaltModelStatus:
    base_url: str
    online: bool
    active_model_id: str | None
    active_context_length: int
    hot_swapped: bool
    previous_model_id: str | None
    live_server_models: list[str] = field(default_factory=list)
    configured_fish_packs: list[BasaltPackEntry] = field(default_factory=list)

    def to_dict(self) -> dict[str, Any]:
        return {
            "baseUrl": self.base_url,
            "online": self.online,
            "activeModelId": self.active_model_id,
            "activeContextLength": self.active_context_length,
            "hotSwapped": self.hot_swapped,
            "previousModelId": self.previous_model_id,
            "liveServerModels": self.live_server_models,
            "configuredFishPacks": [p.to_dict() for p in self.configured_fish_packs],
        }


class BasaltModelRegistry:
    """Tracks live `/v1/models` and `basalt-start` presets with zero hardcoded single-model assumptions."""

    def __init__(
        self,
        base_url: str | None = None,
        fish_source: str | None = None,
        transport: httpx.BaseTransport | None = None,
        timeout_sec: float = 2.0,
    ) -> None:
        raw_url = base_url or os.environ.get("CATMENU_BASALT_URL", "http://127.0.0.1:8080/v1")
        self.base_url = raw_url.rstrip("/")
        self._fish_source = fish_source
        self._transport = transport
        self._timeout_sec = timeout_sec
        self._last_active_model: str | None = None

    def discover_fish_packs(self) -> list[BasaltPackEntry]:
        return discover_basalt_from_fish(self._fish_source)

    def probe(self) -> BasaltModelStatus:
        packs = self.discover_fish_packs()
        pack_by_id = {p.model_id: p for p in packs}

        live_models: list[str] = []
        live_ctx_map: dict[str, int] = {}
        online = False

        try:
            with httpx.Client(transport=self._transport, timeout=self._timeout_sec) as client:
                resp = client.get(f"{self.base_url}/models")
                if resp.status_code == 200:
                    payload = resp.json()
                    for item in payload.get("data", []):
                        mid = str(item.get("id", "")).strip()
                        if mid:
                            live_models.append(mid)
                            ctx = item.get("context_length") or item.get("max_model_len") or item.get("ctx_len")
                            if isinstance(ctx, int) and ctx > 0:
                                live_ctx_map[mid] = ctx
                    online = len(live_models) > 0 or isinstance(payload.get("data"), list)
        except Exception:
            online = False

        active_id: str | None = live_models[0] if live_models else (packs[0].model_id if packs else None)
        prev_id = self._last_active_model
        hot_swapped = bool(prev_id is not None and active_id is not None and active_id != prev_id)
        if active_id is not None:
            self._last_active_model = active_id

        ctx_len = 262144
        if active_id and active_id in live_ctx_map:
            ctx_len = live_ctx_map[active_id]
        elif active_id and active_id in pack_by_id:
            ctx_len = pack_by_id[active_id].context_length
        elif packs:
            ctx_len = packs[0].context_length

        return BasaltModelStatus(
            base_url=self.base_url,
            online=online,
            active_model_id=active_id,
            active_context_length=ctx_len,
            hot_swapped=hot_swapped,
            previous_model_id=prev_id,
            live_server_models=live_models,
            configured_fish_packs=packs,
        )

    def all_known_models(self) -> list[dict[str, Any]]:
        st = self.probe()
        merged: dict[str, dict[str, Any]] = {}
        for p in st.configured_fish_packs:
            merged[p.model_id] = {
                "id": p.model_id,
                "alias": p.alias,
                "packPath": p.pack_path,
                "contextLength": p.context_length,
                "vramReserveMib": p.vram_reserve_mib,
                "parallelSlots": p.parallel_slots,
                "supportsThinking": p.supports_thinking,
                "activeOnServer": p.model_id in st.live_server_models,
            }
        for mid in st.live_server_models:
            if mid not in merged:
                merged[mid] = {
                    "id": mid,
                    "alias": mid,
                    "packPath": "",
                    "contextLength": st.active_context_length,
                    "vramReserveMib": 10240,
                    "parallelSlots": 4,
                    "supportsThinking": True,
                    "activeOnServer": True,
                }
        return list(merged.values())


def _main() -> int:
    parser = argparse.ArgumentParser(description="CatMenu Basalt Multi-Model Discovery & Probe CLI")
    parser.add_argument("--status", action="store_true", help="Print human-readable status summary")
    parser.add_argument("--list-models", action="store_true", help="List all live & basalt-start configured models")
    parser.add_argument("--probe", action="store_true", help="Emit JSON probe of /v1/models + fish presets")
    args = parser.parse_args()

    reg = BasaltModelRegistry()
    st = reg.probe()
    if args.probe:
        print(json.dumps(st.to_dict(), indent=2))
        return 0
    if args.list_models:
        models = reg.all_known_models()
        if not models:
            print("[cm-basalt] No live /v1/models or basalt-start fish packs discovered (offline fallback active).")
        for m in models:
            badge = "ACTIVE" if m["activeOnServer"] else "PRESET"
            print(
                f"  [{badge}] {m['id']} (alias={m['alias']}, ctx={m['contextLength']}, "
                f"vram_reserve={m['vramReserveMib']}MiB, slots={m['parallelSlots']})"
            )
        return 0

    state_lbl = "ONLINE" if st.online else "OFFLINE (deterministic local fallback ready)"
    print(f"[cm-basalt] endpoint={st.base_url} | status={state_lbl}")
    print(f"[cm-basalt] active_model={st.active_model_id or 'none'} | ctx={st.active_context_length}")
    print(f"[cm-basalt] basalt-start fish packs discovered={len(st.configured_fish_packs)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(_main())
