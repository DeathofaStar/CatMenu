"""Verification tests for `basalt-start` multi-model discovery, v0.7+ client & `opencode` 8-tool MCP server."""

from __future__ import annotations

import asyncio
import json
from pathlib import Path
import threading
import urllib.request

import httpx
import pytest

from trainer.basalt.client import BasaltClient, BasaltClientConfig
from trainer.basalt.fish_discovery import discover_basalt_from_fish
from trainer.basalt.model_registry import BasaltModelRegistry
from trainer.basalt.schema_guard import BasaltSchemaGrammarError, validate_basalt_json_schema
from trainer.opencode.catmenu_mcp_server import CatMenuMcpDispatcher, create_http_server
from trainer.opencode.chat_bridge import CatMenuChatBridge
from trainer.opencode.sync_opencode_config import write_opencode_config

SAMPLE_BASALT_FISH_FUNCTION = """
function basalt-start --description "Launch Blackwell Basalt inference engine"
    set -l mode "think"
    if test (count $argv) -ge 1
        set mode $argv[1]
    end
    switch $mode
        case fast flash
            basalt serve /mnt/models/Qwen4-35B-A3B-Flash-NVFP4.basalt --ctx 131072 --parallel 8 --vram-reserve-mib 10240
        case deep rco
            basalt serve /mnt/models/Qwen3.8-FN-GSQ-RCO-IQ3_S.basalt --ctx 262144 --parallel 4 --vram-reserve-mib 10240
        case '*'
            basalt serve /mnt/models/Qwen4-35B-A3B-NVFP4.basalt --ctx 262144 --parallel 4 --vram-reserve-mib 10240
    end
end
"""


def test_basalt_fish_function_multi_model_discovery() -> None:
    packs = discover_basalt_from_fish(SAMPLE_BASALT_FISH_FUNCTION)
    assert len(packs) == 3
    by_id = {p.model_id: p for p in packs}

    assert "Qwen4-35B-A3B-Flash-NVFP4" in by_id
    assert by_id["Qwen4-35B-A3B-Flash-NVFP4"].alias == "fast"
    assert by_id["Qwen4-35B-A3B-Flash-NVFP4"].context_length == 131072
    assert by_id["Qwen4-35B-A3B-Flash-NVFP4"].parallel_slots == 8
    assert by_id["Qwen4-35B-A3B-Flash-NVFP4"].supports_thinking is False

    assert "Qwen3.8-FN-GSQ-RCO-IQ3_S" in by_id
    assert by_id["Qwen3.8-FN-GSQ-RCO-IQ3_S"].context_length == 262144
    assert by_id["Qwen3.8-FN-GSQ-RCO-IQ3_S"].vram_reserve_mib == 10240
    assert by_id["Qwen3.8-FN-GSQ-RCO-IQ3_S"].supports_thinking is True


def test_basalt_json_schema_grammar_validator() -> None:
    valid = {
        "type": "object",
        "properties": {
            "role": {"type": "string", "pattern": r"^[a-z_]{2,20}$"},
            "command": {"type": "string", "pattern": r"^(pause|resume|step_once)$"},
        },
    }
    assert validate_basalt_json_schema(valid) == valid

    with pytest.raises(BasaltSchemaGrammarError, match="word-boundary"):
        validate_basalt_json_schema({"type": "string", "pattern": r"\bword\b"})

    with pytest.raises(BasaltSchemaGrammarError, match="lookarounds"):
        validate_basalt_json_schema({"type": "string", "pattern": r"^(?=foo)bar$"})

    with pytest.raises(BasaltSchemaGrammarError, match="negated shorthand"):
        validate_basalt_json_schema({"type": "string", "pattern": r"^[\D]+$"})


def test_basalt_client_hotswap_n1_reasoning_effort_and_parallel_fanout() -> None:
    state = {"active_model": "Qwen4-35B-A3B-NVFP4"}
    captured_payloads: list[dict] = []

    def _sync_handler(request: httpx.Request) -> httpx.Response:
        if request.url.path.endswith("/models"):
            return httpx.Response(
                200,
                json={"data": [{"id": state["active_model"], "context_length": 262144}]},
            )
        body = json.loads(request.content.decode("utf-8"))
        captured_payloads.append(body)
        return httpx.Response(
            200,
            json={
                "model": body["model"],
                "choices": [
                    {
                        "message": {
                            "content": "<think>evaluating column 4 haste</think>{\"move\":\"Yard(4,2)\"}",
                            "reasoning_content": "accord delta +0.12",
                        }
                    }
                ],
            },
        )

    async def _async_handler(request: httpx.Request) -> httpx.Response:
        return _sync_handler(request)

    sync_tx = httpx.MockTransport(_sync_handler)
    async_tx = httpx.MockTransport(_async_handler)
    reg = BasaltModelRegistry(
        base_url="http://127.0.0.1:8080/v1",
        fish_source=SAMPLE_BASALT_FISH_FUNCTION,
        transport=sync_tx,
    )
    client = BasaltClient(
        cfg=BasaltClientConfig(max_parallel_slots=3),
        registry=reg,
        async_transport=async_tx,
        sync_transport=sync_tx,
    )

    # Hard ban on n > 1
    with pytest.raises(ValueError, match="refuses n > 1"):
        client.build_chat_payload([{"role": "user", "content": "hi"}], n=2)

    c1 = client.chat_complete_sync([{"role": "user", "content": "plan"}], reasoning_effort="none")
    assert c1.model_id == "Qwen4-35B-A3B-NVFP4"
    assert c1.content == '{"move":"Yard(4,2)"}'
    assert "evaluating column 4 haste" in c1.reasoning_content
    assert "accord delta +0.12" in c1.reasoning_content
    assert captured_payloads[-1]["n"] == 1
    assert captured_payloads[-1]["reasoning_effort"] == "none"

    # Simulate user restarting basalt-start with a different model mid-run (hot-swap!)
    state["active_model"] = "Qwen3.8-FN-GSQ-RCO-IQ3_S"
    c2 = client.chat_complete_sync([{"role": "user", "content": "why?"}], reasoning_effort="xhigh")
    assert c2.model_id == "Qwen3.8-FN-GSQ-RCO-IQ3_S"
    assert c2.hot_swapped is True
    assert captured_payloads[-1]["reasoning_effort"] == "xhigh"

    # Multi-candidate parallel fan-out via Semaphore + distinct seeds, strictly n=1 per request
    captured_payloads.clear()
    cands = asyncio.run(
        client.generate_candidates(
            [{"role": "user", "content": "synthesize phi"}],
            n_candidates=4,
            base_seed=500,
            reasoning_effort="high",
        )
    )
    assert len(cands) == 4
    assert all(p["n"] == 1 for p in captured_payloads)
    assert {p["seed"] for p in captured_payloads} == {500, 501, 502, 503}


def test_opencode_8_mcp_tools_jsonrpc_http_and_config_sync(tmp_path: Path) -> None:
    sync_tx = httpx.MockTransport(
        lambda req: httpx.Response(200, json={"data": [{"id": "Qwen4-35B-A3B-NVFP4", "context_length": 262144}]})
    )
    reg = BasaltModelRegistry(
        base_url="http://127.0.0.1:8080/v1",
        fish_source=SAMPLE_BASALT_FISH_FUNCTION,
        transport=sync_tx,
    )

    # 1. Verify opencode.jsonc generation with encoding: "none", 262144 context, and catmenu-live MCP
    cfg_file = write_opencode_config(target_path=tmp_path / "opencode.jsonc", registry=reg)
    raw_txt = cfg_file.read_text(encoding="utf-8")
    json_body = "\n".join(line for line in raw_txt.splitlines() if not line.strip().startswith("//"))
    cfg = json.loads(json_body)
    assert cfg["provider"]["basalt"]["npm"] == "@opencode/ai/providers/openai-compatible"
    assert cfg["provider"]["basalt"]["options"]["encoding"] == "none"
    assert cfg["provider"]["basalt"]["models"]["Qwen4-35B-A3B-NVFP4"]["limit"]["context"] == 262144
    assert cfg["mcp"]["catmenu-live"]["enabled"] is True

    # 2. Exercise all 8 MCP tools over JSON-RPC 2.0 + Streamable HTTP
    disp = CatMenuMcpDispatcher(vault_dir=tmp_path / "vault", shm_dir=tmp_path / "shm", basalt_registry=reg)

    init_resp = disp.handle_jsonrpc({"jsonrpc": "2.0", "id": 1, "method": "initialize"})
    assert init_resp is not None and init_resp["result"]["serverInfo"]["name"] == "catmenu-live"

    list_resp = disp.handle_jsonrpc({"jsonrpc": "2.0", "id": 2, "method": "tools/list"})
    assert list_resp is not None
    tool_names = {t["name"] for t in list_resp["result"]["tools"]}
    assert tool_names == {
        "catmenu_get_live_thoughts",
        "catmenu_explain_decision",
        "catmenu_what_if",
        "catmenu_get_macro_plan",
        "catmenu_steer_ai",
        "catmenu_control_pilot",
        "catmenu_query_ai_vault",
        "catmenu_basalt_models",
    }

    assert disp.call_tool("catmenu_get_live_thoughts", {"history_ticks": 3})["saveRealm"] == "AiIsolated"
    assert "chosen_action" in disp.call_tool("catmenu_explain_decision", {"tick_offset": 0})
    assert "deltaWinPct" in disp.call_tool("catmenu_what_if", {"proposed_action_text": "build on haste column x=4"})
    assert "thesis" in disp.call_tool("catmenu_get_macro_plan")
    steer = disp.call_tool(
        "catmenu_steer_ai",
        {"directive_text": "Prioritize clearing rubble", "boost_verbs": [4], "ttl_seconds": 120},
    )
    assert steer["status"] == "applied"
    ctrl = disp.call_tool("catmenu_control_pilot", {"command": "pause", "breakpoints": ["BazaarScreen"]})
    assert ctrl["command"] == "pause"
    vault_q = disp.call_tool("catmenu_query_ai_vault", {"limit": 5})
    assert vault_q["humanChronicleTouched"] is False
    models_q = disp.call_tool("catmenu_basalt_models")
    assert models_q["activeModelId"] == "Qwen4-35B-A3B-NVFP4"

    # Streamable HTTP /mcp check
    srv = create_http_server(disp, host="127.0.0.1", port=0)
    port = srv.server_address[1]
    th = threading.Thread(target=srv.handle_request)
    th.start()
    req_data = json.dumps(
        {"jsonrpc": "2.0", "id": 9, "method": "tools/call", "params": {"name": "catmenu_basalt_models", "arguments": {}}}
    ).encode("utf-8")
    http_req = urllib.request.Request(
        f"http://127.0.0.1:{port}/mcp", data=req_data, headers={"Content-Type": "application/json"}, method="POST"
    )
    with urllib.request.urlopen(http_req, timeout=3) as http_resp:
        http_json = json.loads(http_resp.read().decode("utf-8"))
    th.join(timeout=2)
    srv.server_close()
    assert http_json["result"]["isError"] is False

    # Chat bridge offline grounded fallback + steering integration
    bridge = CatMenuChatBridge(dispatcher=disp)
    chat_out = bridge.ask("Steer: save supply for walls")
    assert "=^･^=" in chat_out["reply"]
    assert chat_out["steered"] is not None
