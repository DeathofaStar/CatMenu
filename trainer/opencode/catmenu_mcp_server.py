"""CatMenu Live Cognitive Copilot MCP Server (`stdio` + Streamable HTTP `127.0.0.1:8766/mcp`).

Connects `opencode` and the in-game Pastel Noir Coach Chat Drawer directly to the running CatMenu AI:
- Live `/dev/shm/catmenu_cognitive_<id>.json` ring history (last 32 decision frames)
- Bidirectional `/dev/shm/catmenu_ctrl_<id>.json` steering & pilot control channel
- Isolated `CatMenu_AI_Vault` DuckDB, `ai_chronicle.jsonl`, and `macro_plan.json`
- Dynamic `basalt-start` multi-model registry
"""

from __future__ import annotations

import argparse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import sys
from typing import Any

import numpy as np

from trainer.basalt.macro_planner import MacroPlanner
from trainer.basalt.model_registry import BasaltModelRegistry
from trainer.basalt.schema_guard import validate_basalt_json_schema
from trainer.env.shm_bridge import CognitiveTelemetryChannel, resolve_shm_dir
from trainer.env.synthetic_pe_env import SyntheticProcessionEnv
from trainer.muzero.gumbel_mcts import (
    GumbelMuZeroPlanner,
    GumbelSearchConfig,
    SteeringDirective,
    VERB_NAMES,
)
from trainer.muzero.world_model import MuZeroWorldModel
from trainer.telemetry.duckdb_store import DuckDbTelemetryStore

MCP_PROTOCOL_VERSION = "2024-11-05"

VALID_PILOT_COMMANDS = {
    "pause",
    "resume",
    "step_once",
    "mode_overdrive",
    "mode_onnx",
    "mode_heuristic",
    "mode_coach_only",
}


def create_mcp_tool_definitions() -> list[dict[str, Any]]:
    """Returns all 8 MCP tool definitions with Basalt-grammar-safe strict JSON schemas."""
    tools = [
        {
            "name": "catmenu_get_live_thoughts",
            "description": (
                "Fetch CatMenu's real-time tactical monologue, active SaveRealm status, Yard/Lane/Pile card-counting "
                "digest, Critic P(Win Fight), P(Win Run), CVaR KeepHP, ClearTime, and Top-5 MuZero candidate moves."
            ),
            "inputSchema": {
                "type": "object",
                "properties": {
                    "history_ticks": {
                        "type": "integer",
                        "minimum": 1,
                        "maximum": 32,
                        "default": 5,
                        "description": "Number of recent cognitive decision ticks to include.",
                    }
                },
                "additionalProperties": False,
            },
        },
        {
            "name": "catmenu_explain_decision",
            "description": (
                "Answer 'Why did you do X instead of Y?' grounded in exact MuZero completed Q-value deltas, "
                "visit counts, Accord/Permanent-Column scores, and +3s/+10s Keep-damage forecasts."
            ),
            "inputSchema": {
                "type": "object",
                "properties": {
                    "tick_offset": {
                        "type": "integer",
                        "minimum": 0,
                        "maximum": 31,
                        "default": 0,
                        "description": "0 for latest decision tick, >0 for earlier ticks in ring history.",
                    },
                    "alternative_query": {
                        "type": "string",
                        "description": "Optional move substring (e.g. 'PlaceWall', 'Lane1', 'Yard(4,2)') to compare against.",
                    },
                },
                "additionalProperties": False,
            },
        },
        {
            "name": "catmenu_what_if",
            "description": (
                "Evaluate a hypothetical user-proposed action against the live/forked observation using the "
                "MuZero planner and report predicted Delta P(Win), Accord/Haste synergy delta, and Keep HP risk."
            ),
            "inputSchema": {
                "type": "object",
                "properties": {
                    "proposed_action_text": {
                        "type": "string",
                        "minLength": 1,
                        "description": "Proposed move (e.g. 'build spire on haste column x=4' or 'play card on lane 2').",
                    }
                },
                "required": ["proposed_action_text"],
                "additionalProperties": False,
            },
        },
        {
            "name": "catmenu_get_macro_plan",
            "description": "Return current System-2 run build thesis, target Accords/cards, Trial 0..13 prep, and active human directives.",
            "inputSchema": {
                "type": "object",
                "properties": {},
                "additionalProperties": False,
            },
        },
        {
            "name": "catmenu_steer_ai",
            "description": (
                "Push a live conversational coaching directive to the running CatMenu AI planner, biasing Gumbel MCTS "
                "search priors and displaying instant confirmation in the Pastel Noir HUD."
            ),
            "inputSchema": {
                "type": "object",
                "properties": {
                    "directive_text": {
                        "type": "string",
                        "minLength": 1,
                        "description": "Natural-language coaching instruction.",
                    },
                    "boost_verbs": {
                        "type": "array",
                        "items": {"type": "integer", "minimum": 0, "maximum": 15},
                    },
                    "boost_keywords": {
                        "type": "array",
                        "items": {"type": "string"},
                    },
                    "forbid_keywords": {
                        "type": "array",
                        "items": {"type": "string"},
                    },
                    "ttl_seconds": {
                        "type": "integer",
                        "minimum": 5,
                        "maximum": 3600,
                        "default": 180,
                    },
                    "ttl_nodes": {
                        "type": "integer",
                        "minimum": 1,
                        "maximum": 20,
                        "default": 1,
                    },
                },
                "required": ["directive_text"],
                "additionalProperties": False,
            },
        },
        {
            "name": "catmenu_control_pilot",
            "description": (
                "Control live AI Pilot execution mode (pause, resume, step_once, mode_overdrive, mode_onnx, "
                "mode_heuristic, mode_coach_only) and smart conditional breakpoints."
            ),
            "inputSchema": {
                "type": "object",
                "properties": {
                    "command": {
                        "type": "string",
                        "pattern": r"^(pause|resume|step_once|mode_overdrive|mode_onnx|mode_heuristic|mode_coach_only)$",
                    },
                    "breakpoints": {
                        "type": "array",
                        "items": {"type": "string"},
                        "description": "Optional breakpoints such as AnomalyScreen, BazaarScreen, BossFight, WinProbBelow:0.35.",
                    },
                },
                "required": ["command"],
                "additionalProperties": False,
            },
        },
        {
            "name": "catmenu_query_ai_vault",
            "description": "Inspect isolated CatMenu_AI_Vault run history and top counterfactual blunders (never touches human saves).",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "limit": {
                        "type": "integer",
                        "minimum": 1,
                        "maximum": 100,
                        "default": 10,
                    },
                    "blunders_only": {
                        "type": "boolean",
                        "default": False,
                    },
                },
                "additionalProperties": False,
            },
        },
        {
            "name": "catmenu_basalt_models",
            "description": "List the active /v1/models Blackwell model and all presets discovered in the user's basalt-start fish function.",
            "inputSchema": {
                "type": "object",
                "properties": {},
                "additionalProperties": False,
            },
        },
    ]
    for t in tools:
        validate_basalt_json_schema(t["inputSchema"], path=f"$.tools[{t['name']}]")
    return tools


class CatMenuMcpDispatcher:
    """Stateless/shared-memory-backed MCP JSON-RPC 2.0 dispatcher implementing all 8 live cognitive tools."""

    def __init__(
        self,
        vault_dir: str | Path | None = None,
        shm_dir: str | Path | None = None,
        instance_id: str = "0",
        basalt_registry: BasaltModelRegistry | None = None,
    ) -> None:
        self.vault_dir = Path(vault_dir or os.environ.get("CATMENU_AI_VAULT_DIR", "CatMenu_AI_Vault"))
        self.vault_dir.mkdir(parents=True, exist_ok=True)
        self.shm_dir = resolve_shm_dir(shm_dir)
        self.channel = CognitiveTelemetryChannel(instance_id=instance_id, shm_dir=self.shm_dir)
        self.macro_planner = MacroPlanner(self.vault_dir)
        self.registry = basalt_registry or BasaltModelRegistry()
        self._what_if_model: MuZeroWorldModel | None = None
        self._what_if_planner: GumbelMuZeroPlanner | None = None

    def _ensure_what_if_planner(self) -> GumbelMuZeroPlanner:
        if self._what_if_planner is None:
            self._what_if_model = MuZeroWorldModel()
            self._what_if_planner = GumbelMuZeroPlanner(
                self._what_if_model,
                GumbelSearchConfig(combat_simulations=12, campaign_simulations=12, hybrid_exact_fork=True),
            )
        return self._what_if_planner

    def _load_or_synthesize_frame(self) -> dict[str, Any]:
        frame = self.channel.read_cognitive_frame()
        if frame:
            return frame
        # Synthesize grounded baseline snapshot from isolated SyntheticProcessionEnv if game is idle
        env = SyntheticProcessionEnv(seed=42, trial_level=10)
        obs = env.observe()
        planner = self._ensure_what_if_planner()
        res = planner.search(obs, env_for_fork=env, seed=42)
        order = np.argsort(-res.improved_policy)[:5].tolist()
        top_cands = [
            {
                "action": res.candidates[i].label,
                "verb": res.candidates[i].verb,
                "src": res.candidates[i].src,
                "tgt": res.candidates[i].tgt,
                "prior": round(float(res.improved_policy[i]), 4),
                "pi": round(float(res.improved_policy[i]), 4),
                "visits": float(res.visit_counts[i]),
                "q_value": round(float(res.completed_q[i]), 4),
                "delta_win_pct": round(float((res.completed_q[i] - res.root_v_fight) * 100.0), 2),
            }
            for i in order
        ]
        return {
            "saveRealm": "AiIsolated",
            "humanSavesUntouched": True,
            "phase": "Combat",
            "tick": env.state.tick,
            "seed": env.state.seed,
            "trialLevel": env.state.trial_level,
            "keepHp": env.state.keep_hp,
            "keepMaxHp": env.state.keep_max_hp,
            "gold": env.state.gold,
            "supply": env.state.supply,
            "pWinFight": round(res.root_v_fight, 4),
            "pWinRun": round(res.root_v_run, 4),
            "cvarKeepHp": round(res.root_cvar_keep_hp, 1),
            "predClearSec": round(res.root_clear_time_sec, 1),
            "chosenAction": res.chosen.label,
            "rationale": res.rationale,
            "topCandidates": top_cands,
            "forecast3s": {"keepDmg": round(float(res.aux_3s[4]), 2), "supplyVel": round(float(res.aux_3s[5]), 2)},
            "forecast10s": {"keepDmg": round(float(res.aux_10s[4]), 2), "supplyVel": round(float(res.aux_10s[5]), 2)},
            "pileDigest": {
                "drawCount": len(env.state.draw_pile),
                "discardCount": len(env.state.discard_pile),
                "beltCount": len(env.state.belt),
            },
            "history": [],
        }

    def call_tool(self, name: str, arguments: dict[str, Any] | None = None) -> dict[str, Any]:
        args = arguments or {}
        if name == "catmenu_get_live_thoughts":
            history_ticks = int(np.clip(int(args.get("history_ticks", 5)), 1, 32))
            frame = self._load_or_synthesize_frame()
            ctrl = self.channel.read_control()
            hist = list(frame.get("history") or [])[-history_ticks:]
            return {
                "saveRealm": frame.get("saveRealm", "AiIsolated"),
                "humanSavesUntouched": True,
                "phase": frame.get("phase", "Combat"),
                "tick": frame.get("tick", 0),
                "pWinFight": frame.get("pWinFight", 0.5),
                "pWinRun": frame.get("pWinRun", 0.5),
                "cvarKeepHp": frame.get("cvarKeepHp", 100.0),
                "predClearSec": frame.get("predClearSec", 45.0),
                "chosenAction": frame.get("chosenAction", ""),
                "rationale": frame.get("rationale", ""),
                "topCandidates": frame.get("topCandidates", [])[:5],
                "forecast3s": frame.get("forecast3s", {}),
                "forecast10s": frame.get("forecast10s", {}),
                "pileDigest": frame.get("pileDigest", {}),
                "activeDirective": ctrl.get("directiveText", ""),
                "recentHistory": hist,
            }

        if name == "catmenu_explain_decision":
            tick_offset = int(np.clip(int(args.get("tick_offset", 0)), 0, 31))
            alt_query = args.get("alternative_query")
            frame = self._load_or_synthesize_frame()
            hist = list(frame.get("history") or [])
            if tick_offset > 0 and len(hist) >= tick_offset:
                frame = hist[-tick_offset]

            cands = list(frame.get("topCandidates") or [])
            if not cands:
                planner = self._ensure_what_if_planner()
                env = SyntheticProcessionEnv(seed=int(frame.get("seed", 42)), trial_level=int(frame.get("trialLevel", 10)))
                res = planner.search(env.observe(), env_for_fork=env, seed=42)
                return planner.explain_action_delta(res, alternative_query=alt_query)

            chosen = cands[0]
            alt = None
            if alt_query:
                ql = str(alt_query).lower()
                for c in cands[1:]:
                    if ql in str(c.get("action", "")).lower():
                        alt = c
                        break
            if alt is None and len(cands) > 1:
                alt = cands[1]

            dq = float(chosen.get("q_value", 0.5)) - float(alt.get("q_value", 0.5) if alt else 0.5)
            alt_name = alt.get("action") if alt else None
            return {
                "chosen_action": chosen.get("action"),
                "chosen_q": float(chosen.get("q_value", 0.5)),
                "chosen_visits": float(chosen.get("visits", 1.0)),
                "alternative_action": alt_name,
                "alternative_q": float(alt.get("q_value", 0.5)) if alt else None,
                "delta_q": round(dq, 4),
                "delta_win_pct": round(dq * 100.0, 2),
                "forecast3s": frame.get("forecast3s", {}),
                "forecast10s": frame.get("forecast10s", {}),
                "rationale": frame.get("rationale", ""),
                "summary": (
                    f"Chose {chosen.get('action')} (Q={chosen.get('q_value', 0.5):.3f}) over "
                    f"{alt_name or 'no alternative'} (Delta Win {dq * 100.0:+.2f}%): {frame.get('rationale', '')}"
                ),
            }

        if name == "catmenu_what_if":
            prop_txt = str(args.get("proposed_action_text", "")).strip()
            frame = self._load_or_synthesize_frame()
            env = SyntheticProcessionEnv(seed=int(frame.get("seed", 42)), trial_level=int(frame.get("trialLevel", 10)))
            obs = env.observe()
            planner = self._ensure_what_if_planner()

            base_res = planner.search(obs, env_for_fork=env, seed=77)
            low_p = prop_txt.lower()
            boost_v: list[int] = []
            boost_kw: list[str] = []
            if any(w in low_p for w in ("build", "spire", "foundry", "reliquary", "column", "haste")):
                boost_v.append(2)
            if any(w in low_p for w in ("wall", "shield")):
                boost_v.append(3)
            if any(w in low_p for w in ("rubble", "clear")):
                boost_v.append(4)
            if any(w in low_p for w in ("card", "spell", "volley", "miasma", "lane")):
                boost_v.append(1)
            if "haste" in low_p or "column 4" in low_p or "x=4" in low_p:
                boost_kw.append("haste")

            steered_res = planner.search(
                obs,
                steering=SteeringDirective(
                    directive_text=prop_txt,
                    boost_verbs=boost_v,
                    boost_keywords=boost_kw,
                    beta_steer=3.0,
                ),
                env_for_fork=env,
                seed=77,
            )
            base_q = float(base_res.completed_q[base_res.candidates.index(base_res.chosen)])
            prop_q = float(steered_res.completed_q[steered_res.candidates.index(steered_res.chosen)])
            delta_pct = (prop_q - base_q) * 100.0
            synergy_note = (
                "Triggers Permanent +15% Haste column (x=4) bonus"
                if (steered_res.chosen.verb == 2 and (steered_res.chosen.tgt % 12) == 4)
                else "Standard tactical positioning"
            )
            return {
                "proposedQuery": prop_txt,
                "matchedAction": steered_res.chosen.label,
                "baselineAction": base_res.chosen.label,
                "predictedQ": round(prop_q, 4),
                "baselineQ": round(base_q, 4),
                "deltaWinPct": round(delta_pct, 2),
                "cvarKeepHp": round(steered_res.root_cvar_keep_hp, 1),
                "synergyNote": synergy_note,
            }

        if name == "catmenu_get_macro_plan":
            plan = self.macro_planner.read_current_plan()
            ctrl = self.channel.read_control()
            if ctrl.get("directiveText"):
                plan["activeDirectives"] = [ctrl["directiveText"]]
            plan["saveRealm"] = "AiIsolated"
            return plan

        if name == "catmenu_steer_ai":
            directive = str(args["directive_text"]).strip()
            boost_verbs = [int(v) for v in (args.get("boost_verbs") or []) if 0 <= int(v) < len(VERB_NAMES)]
            boost_kw = [str(x) for x in (args.get("boost_keywords") or [])]
            forbid_kw = [str(x) for x in (args.get("forbid_keywords") or [])]
            ttl_sec = int(args.get("ttl_seconds", 180))
            ttl_nodes = int(args.get("ttl_nodes", 1))

            low_d = directive.lower()
            s_vec = [
                1.0 if any(w in low_d for w in ("attack", "aggressive", "rush", "tempo")) else 0.0,
                1.0 if any(w in low_d for w in ("wall", "defend", "save", "shield", "safe")) else 0.0,
                1.0 if any(w in low_d for w in ("haste", "accord", "economy", "rubble", "build")) else 0.0,
            ]
            ctrl_pkt = self.channel.send_control(
                command="steer",
                directive_text=directive,
                boost_verbs=boost_verbs,
                boost_keywords=boost_kw,
                forbid_keywords=forbid_kw,
                steering_vector3=s_vec,
                ttl_seconds=ttl_sec,
                ttl_nodes=ttl_nodes,
            )
            return {
                "status": "applied",
                "saveRealm": "AiIsolated",
                "commandSeq": ctrl_pkt["commandSeq"],
                "directiveText": directive,
                "boostVerbs": boost_verbs,
                "steeringVector3": s_vec,
                "ttlSeconds": ttl_sec,
                "ttlNodes": ttl_nodes,
                "hudBadge": f"=^･^= Steered: {directive[:48]}",
            }

        if name == "catmenu_control_pilot":
            cmd = str(args["command"])
            if cmd not in VALID_PILOT_COMMANDS:
                raise ValueError(f"Unsupported pilot command: {cmd}")
            bps = [str(b) for b in (args.get("breakpoints") or [])]
            ctrl_pkt = self.channel.send_control(command=cmd, breakpoints=bps)
            return {
                "status": "ok",
                "command": cmd,
                "commandSeq": ctrl_pkt["commandSeq"],
                "breakpoints": ctrl_pkt["breakpoints"],
                "saveRealm": "AiIsolated" if cmd != "mode_coach_only" else "HumanReadOnly",
            }

        if name == "catmenu_query_ai_vault":
            limit = int(np.clip(int(args.get("limit", 10)), 1, 100))
            blunders_only = bool(args.get("blunders_only", False))
            store = DuckDbTelemetryStore(self.vault_dir)
            try:
                if blunders_only:
                    summary = store.query_failure_summary()
                    return {
                        "saveRealm": "AiIsolated",
                        "humanChronicleTouched": False,
                        "blunders": summary.get("top_blunders", [])[:limit],
                        "winRate": summary.get("win_rate", 0.0),
                    }
                eps = store.query_recent_episodes(limit=limit)
            finally:
                store.close()

            chronicle_jsonl = self.vault_dir / "ai_chronicle.jsonl"
            jsonl_count = 0
            if chronicle_jsonl.is_file():
                jsonl_count = len(chronicle_jsonl.read_text(encoding="utf-8").splitlines())
            return {
                "saveRealm": "AiIsolated",
                "humanChronicleTouched": False,
                "vaultDir": str(self.vault_dir),
                "aiChronicleJsonlEntries": jsonl_count,
                "episodes": eps,
            }

        if name == "catmenu_basalt_models":
            st = self.registry.probe()
            return {
                "endpoint": st.base_url,
                "online": st.online,
                "activeModelId": st.active_model_id,
                "activeContextLength": st.active_context_length,
                "models": self.registry.all_known_models(),
            }

        raise KeyError(f"Unknown CatMenu MCP tool: {name}")

    def handle_jsonrpc(self, req: dict[str, Any]) -> dict[str, Any] | None:
        method = req.get("method", "")
        req_id = req.get("id")

        if method == "notifications/initialized":
            return None

        if method == "initialize":
            return {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": {
                    "protocolVersion": MCP_PROTOCOL_VERSION,
                    "capabilities": {"tools": {"listChanged": False}},
                    "serverInfo": {"name": "catmenu-live", "version": "1.0.0"},
                },
            }

        if method == "ping":
            return {"jsonrpc": "2.0", "id": req_id, "result": {}}

        if method == "tools/list":
            return {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": {"tools": create_mcp_tool_definitions()},
            }

        if method == "tools/call":
            params = req.get("params") or {}
            tool_name = str(params.get("name", ""))
            tool_args = params.get("arguments") or {}
            try:
                payload = self.call_tool(tool_name, tool_args)
                return {
                    "jsonrpc": "2.0",
                    "id": req_id,
                    "result": {
                        "content": [{"type": "text", "text": json.dumps(payload, indent=2)}],
                        "structuredContent": payload,
                        "isError": False,
                    },
                }
            except Exception as exc:
                return {
                    "jsonrpc": "2.0",
                    "id": req_id,
                    "result": {
                        "content": [{"type": "text", "text": f"Tool error ({tool_name}): {exc}"}],
                        "isError": True,
                    },
                }

        return {
            "jsonrpc": "2.0",
            "id": req_id,
            "error": {"code": -32601, "message": f"Method not found: {method}"},
        }


def serve_stdio(dispatcher: CatMenuMcpDispatcher) -> int:
    """Runs MCP JSON-RPC 2.0 over stdin/stdout (newline-delimited JSON)."""
    for raw_line in sys.stdin:
        line = raw_line.strip()
        if not line or line.lower().startswith("content-length:"):
            continue
        try:
            req = json.loads(line)
        except json.JSONDecodeError:
            continue
        resp = dispatcher.handle_jsonrpc(req)
        if resp is not None:
            sys.stdout.write(json.dumps(resp) + "\n")
            sys.stdout.flush()
    return 0


def create_http_server(dispatcher: CatMenuMcpDispatcher, host: str = "127.0.0.1", port: int = 8766) -> ThreadingHTTPServer:
    class _McpHttpHandler(BaseHTTPRequestHandler):
        def do_GET(self) -> None:  # noqa: N802
            if self.path.startswith("/health"):
                body = json.dumps({"status": "ok", "server": "catmenu-live"}).encode("utf-8")
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)
            else:
                self.send_error(404)

        def do_POST(self) -> None:  # noqa: N802
            if not self.path.startswith("/mcp"):
                self.send_error(404)
                return
            length = int(self.headers.get("Content-Length", "0"))
            raw = self.rfile.read(length).decode("utf-8")
            req = json.loads(raw)
            resp = dispatcher.handle_jsonrpc(req)
            if resp is None:
                self.send_response(202)
                self.end_headers()
                return
            body = json.dumps(resp).encode("utf-8")
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, fmt: str, *args: Any) -> None:
            return

    return ThreadingHTTPServer((host, port), _McpHttpHandler)


def _main() -> int:
    parser = argparse.ArgumentParser(description="CatMenu Live Cognitive Copilot MCP Server")
    parser.add_argument("--http", action="store_true", help="Serve Streamable HTTP on 127.0.0.1:8766/mcp")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=8766)
    parser.add_argument("--vault-dir", default=os.environ.get("CATMENU_AI_VAULT_DIR", "CatMenu_AI_Vault"))
    args = parser.parse_args()

    dispatcher = CatMenuMcpDispatcher(vault_dir=args.vault_dir)
    if args.http:
        srv = create_http_server(dispatcher, host=args.host, port=args.port)
        print(f"[catmenu-live] Streamable HTTP MCP listening on http://{args.host}:{args.port}/mcp", file=sys.stderr)
        try:
            srv.serve_forever()
        except KeyboardInterrupt:
            srv.server_close()
        return 0
    return serve_stdio(dispatcher)


if __name__ == "__main__":
    raise SystemExit(_main())
