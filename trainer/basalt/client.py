"""Blackwell `basalt-start` OpenAI-Compatible Client (`jesdga95/basalt` v0.7+).

Enforces exact Basalt v0.7+ protocol invariants:
- `n = 1` strictly on every `/v1/chat/completions` payload (parallel candidates use `asyncio.Semaphore` + distinct `seed`)
- snake_case `"reasoning_effort"` (`"none" | "low" | "medium" | "high" | "xhigh"`)
- Automatic `<think>...</think>` extraction + `reasoning_content` normalization across all model families
- Static prefix prompt ordering for maximum Blackwell KV-cache reuse
- Transparent `/v1/models` hot-swap refresh when the user switches `basalt-start` models mid-session
"""

from __future__ import annotations

import asyncio
from dataclasses import dataclass, field
import json
import os
import re
from typing import Any

import httpx

from trainer.basalt.model_registry import BasaltModelRegistry
from trainer.basalt.schema_guard import validate_basalt_json_schema

VALID_REASONING_EFFORTS = {"none", "low", "medium", "high", "xhigh"}
_THINK_BLOCK_RX = re.compile(r"<think>(.*?)</think>", re.DOTALL | re.IGNORECASE)

STATIC_KV_SYSTEM_PREFIX = (
    "You are CatMenu's Procession Engine Tactical & Meta-RL Co-Processor (=^･^=). "
    "Operate strictly on grounded engine telemetry inside SaveRealm.AiIsolated (Human saves untouched). "
    "Respect Procession Engine physics: 12x6 Yard grid, Permanent +15% Haste column x=4, Accord adjacency pairs, "
    "4-lane tug-of-war with Carrion Walker building-hunters, Belt card TTL expiry, and Trials 0..13."
)


@dataclass
class BasaltClientConfig:
    base_url: str = field(default_factory=lambda: os.environ.get("CATMENU_BASALT_URL", "http://127.0.0.1:8080/v1"))
    max_parallel_slots: int = 4
    vram_reserve_mib: int = 10240
    mode: str = "co-resident"  # "co-resident" | "time-sliced"
    timeout_sec: float = 30.0
    default_temperature: float = 0.2


@dataclass
class BasaltCompletion:
    content: str
    reasoning_content: str
    model_id: str
    hot_swapped: bool = False
    seed: int | None = None
    usage: dict[str, Any] = field(default_factory=dict)


def strip_and_extract_thinking(raw_content: str, explicit_reasoning: str = "") -> tuple[str, str]:
    """Strips `<think>...</think>` blocks from `content` and merges them cleanly with `reasoning_content`."""
    thoughts: list[str] = []
    if explicit_reasoning and explicit_reasoning.strip():
        thoughts.append(explicit_reasoning.strip())
    for match in _THINK_BLOCK_RX.finditer(raw_content or ""):
        blk = match.group(1).strip()
        if blk:
            thoughts.append(blk)
    cleaned = _THINK_BLOCK_RX.sub("", raw_content or "").strip()
    return cleaned, "\n\n".join(thoughts)


class BasaltClient:
    """Async & sync client for `basalt-start` enforcing `n=1`, `reasoning_effort`, and Basalt schema grammar."""

    def __init__(
        self,
        cfg: BasaltClientConfig | None = None,
        registry: BasaltModelRegistry | None = None,
        async_transport: httpx.AsyncBaseTransport | None = None,
        sync_transport: httpx.BaseTransport | None = None,
    ) -> None:
        self.cfg = cfg or BasaltClientConfig()
        self.base_url = self.cfg.base_url.rstrip("/")
        self.registry = registry or BasaltModelRegistry(
            base_url=self.base_url, transport=sync_transport, timeout_sec=min(3.0, self.cfg.timeout_sec)
        )
        self._async_transport = async_transport
        self._sync_transport = sync_transport
        self._active_model_id: str | None = None
        self.last_payloads: list[dict[str, Any]] = []

    def resolve_active_model(self, force_refresh: bool = False) -> tuple[str, bool]:
        if self._active_model_id is None or force_refresh:
            st = self.registry.probe()
            self._active_model_id = st.active_model_id or "basalt-local"
            return self._active_model_id, st.hot_swapped
        return self._active_model_id, False

    def build_chat_payload(
        self,
        messages: list[dict[str, Any]],
        *,
        reasoning_effort: str = "none",
        temperature: float | None = None,
        max_tokens: int = 1024,
        seed: int | None = None,
        json_schema: dict[str, Any] | None = None,
        schema_name: str = "catmenu_response",
        tools: list[dict[str, Any]] | None = None,
        n: int = 1,
    ) -> dict[str, Any]:
        if n != 1:
            raise ValueError(
                f"Basalt v0.7+ refuses n > 1 (got n={n}); use generate_candidates() for multi-slot fan-out."
            )
        if reasoning_effort not in VALID_REASONING_EFFORTS:
            raise ValueError(f"Invalid reasoning_effort={reasoning_effort!r}; expected one of {VALID_REASONING_EFFORTS}")

        model_id, _ = self.resolve_active_model(force_refresh=False)

        # Prepend shared static system prefix for Blackwell KV-cache reuse unless caller supplied system prompt
        ordered_msgs: list[dict[str, Any]] = []
        if not messages or messages[0].get("role") != "system":
            ordered_msgs.append({"role": "system", "content": STATIC_KV_SYSTEM_PREFIX})
        ordered_msgs.extend(messages)

        payload: dict[str, Any] = {
            "model": model_id,
            "messages": ordered_msgs,
            "n": 1,
            "reasoning_effort": reasoning_effort,
            "temperature": self.cfg.default_temperature if temperature is None else float(temperature),
            "max_tokens": int(max_tokens),
        }
        if seed is not None:
            payload["seed"] = int(seed)

        if json_schema is not None:
            validate_basalt_json_schema(json_schema)
            payload["response_format"] = {
                "type": "json_schema",
                "json_schema": {
                    "name": schema_name,
                    "strict": True,
                    "schema": json_schema,
                },
            }
        if tools:
            for t in tools:
                params = t.get("function", {}).get("parameters")
                if isinstance(params, dict):
                    validate_basalt_json_schema(params)
            payload["tools"] = tools

        return payload

    async def chat_complete_async(
        self,
        messages: list[dict[str, Any]],
        *,
        reasoning_effort: str = "none",
        temperature: float | None = None,
        max_tokens: int = 1024,
        seed: int | None = None,
        json_schema: dict[str, Any] | None = None,
        schema_name: str = "catmenu_response",
        tools: list[dict[str, Any]] | None = None,
        refresh_model: bool = True,
    ) -> BasaltCompletion:
        _, hot_swapped = self.resolve_active_model(force_refresh=refresh_model)
        payload = self.build_chat_payload(
            messages,
            reasoning_effort=reasoning_effort,
            temperature=temperature,
            max_tokens=max_tokens,
            seed=seed,
            json_schema=json_schema,
            schema_name=schema_name,
            tools=tools,
            n=1,
        )
        self.last_payloads.append(payload)

        async with httpx.AsyncClient(transport=self._async_transport, timeout=self.cfg.timeout_sec) as client:
            resp = await client.post(f"{self.base_url}/chat/completions", json=payload)
            if resp.status_code in (404, 422):
                # Transparent mid-run model hot-swap recovery: refresh /v1/models and retry once
                new_model, swapped = self.resolve_active_model(force_refresh=True)
                hot_swapped = hot_swapped or swapped
                payload["model"] = new_model
                resp = await client.post(f"{self.base_url}/chat/completions", json=payload)
            resp.raise_for_status()
            data = resp.json()

        return self._parse_completion_response(data, payload["model"], hot_swapped, seed)

    def chat_complete_sync(
        self,
        messages: list[dict[str, Any]],
        *,
        reasoning_effort: str = "none",
        temperature: float | None = None,
        max_tokens: int = 1024,
        seed: int | None = None,
        json_schema: dict[str, Any] | None = None,
        schema_name: str = "catmenu_response",
    ) -> BasaltCompletion:
        _, hot_swapped = self.resolve_active_model(force_refresh=True)
        payload = self.build_chat_payload(
            messages,
            reasoning_effort=reasoning_effort,
            temperature=temperature,
            max_tokens=max_tokens,
            seed=seed,
            json_schema=json_schema,
            schema_name=schema_name,
            n=1,
        )
        self.last_payloads.append(payload)

        with httpx.Client(transport=self._sync_transport, timeout=self.cfg.timeout_sec) as client:
            resp = client.post(f"{self.base_url}/chat/completions", json=payload)
            resp.raise_for_status()
            data = resp.json()
        return self._parse_completion_response(data, payload["model"], hot_swapped, seed)

    async def generate_candidates(
        self,
        messages: list[dict[str, Any]],
        n_candidates: int = 4,
        *,
        base_seed: int = 1337,
        reasoning_effort: str = "high",
        temperature: float = 0.6,
        max_tokens: int = 1024,
        json_schema: dict[str, Any] | None = None,
        schema_name: str = "catmenu_candidate",
    ) -> list[BasaltCompletion]:
        """Parallel multi-candidate generation obeying `n=1` via `asyncio.Semaphore(max_parallel_slots)` + distinct seeds."""
        sem = asyncio.Semaphore(max(1, self.cfg.max_parallel_slots))
        _, _ = self.resolve_active_model(force_refresh=True)

        async def _one(idx: int) -> BasaltCompletion:
            async with sem:
                return await self.chat_complete_async(
                    messages,
                    reasoning_effort=reasoning_effort,
                    temperature=temperature,
                    max_tokens=max_tokens,
                    seed=base_seed + idx,
                    json_schema=json_schema,
                    schema_name=schema_name,
                    refresh_model=False,
                )

        return list(await asyncio.gather(*[_one(i) for i in range(max(1, n_candidates))]))

    @staticmethod
    def _parse_completion_response(
        data: dict[str, Any],
        fallback_model: str,
        hot_swapped: bool,
        seed: int | None,
    ) -> BasaltCompletion:
        choices = data.get("choices") or [{}]
        msg = choices[0].get("message") or {}
        raw_content = msg.get("content") or ""
        if not raw_content and msg.get("tool_calls"):
            raw_content = json.dumps(msg["tool_calls"])
        raw_reasoning = msg.get("reasoning_content") or msg.get("reasoning") or ""
        clean_content, extracted_reasoning = strip_and_extract_thinking(raw_content, raw_reasoning)
        return BasaltCompletion(
            content=clean_content,
            reasoning_content=extracted_reasoning,
            model_id=str(data.get("model") or fallback_model),
            hot_swapped=hot_swapped,
            seed=seed,
            usage=dict(data.get("usage") or {}),
        )
