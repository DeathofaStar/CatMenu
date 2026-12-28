"""Unified In-Game & Terminal Conversational Copilot Bridge (`chat_bridge.py`).

Routes messages from the Pastel Noir `LiveCoachChatDrawer` (or `cm-opencode chat` fallback)
through the exact 8 `CatMenuMcpDispatcher` tools and active `basalt-start` `/v1/chat/completions`
(or `opencode serve`), with a zero-latency grounded local tactical response if `:8080` is offline.
"""

from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
from typing import Any

from trainer.basalt.client import BasaltClient
from trainer.opencode.catmenu_mcp_server import CatMenuMcpDispatcher


class CatMenuChatBridge:
    """Shared brain connecting in-game Coach Chat Drawer and terminal OpenCode to `CatMenuMcpDispatcher`."""

    def __init__(
        self,
        dispatcher: CatMenuMcpDispatcher | None = None,
        basalt_client: BasaltClient | None = None,
    ) -> None:
        self.dispatcher = dispatcher or CatMenuMcpDispatcher()
        self.basalt_client = basalt_client or BasaltClient()

    def ask(self, user_message: str, reasoning_effort: str = "low") -> dict[str, Any]:
        msg = (user_message or "").strip()
        low = msg.lower()

        # Detect live steering commands directly ("steer:", "prioritize ...", "save supply ...", "focus ...")
        steered_result: dict[str, Any] | None = None
        if any(low.startswith(prefix) for prefix in ("steer:", "coach:", "prioritize ", "focus ", "save ", "avoid ")):
            clean_dir = msg.split(":", 1)[1].strip() if ":" in msg[:8] else msg
            boost_v: list[int] = []
            if "rubble" in low:
                boost_v.append(4)
            if "wall" in low:
                boost_v.append(3)
            if "build" in low or "column" in low or "haste" in low:
                boost_v.append(2)
            steered_result = self.dispatcher.call_tool(
                "catmenu_steer_ai",
                {"directive_text": clean_dir, "boost_verbs": boost_v},
            )

        thoughts = self.dispatcher.call_tool("catmenu_get_live_thoughts", {"history_ticks": 3})
        explanation = self.dispatcher.call_tool("catmenu_explain_decision", {"tick_offset": 0})
        what_if = (
            self.dispatcher.call_tool("catmenu_what_if", {"proposed_action_text": msg})
            if ("what if" in low or "instead" in low or "column" in low)
            else None
        )

        context_blob = {
            "liveThoughts": thoughts,
            "decisionDelta": explanation,
            "whatIf": what_if,
            "appliedSteering": steered_result,
        }

        reply_text = ""
        model_used = "local-grounded-copilot"
        try:
            comp = self.basalt_client.chat_complete_sync(
                [
                    {
                        "role": "user",
                        "content": (
                            f"Player message: {msg}\n"
                            f"Grounded CatMenu MCP telemetry JSON:\n{json.dumps(context_blob)}\n"
                            "Reply concisely in 2-4 sentences as CatMenu Copilot (=^･^=) citing exact Q/P(Win) numbers."
                        ),
                    }
                ],
                reasoning_effort=reasoning_effort,
                max_tokens=320,
            )
            reply_text = comp.content
            model_used = comp.model_id
        except Exception:
            reply_text = self._format_offline_grounded_reply(thoughts, explanation, what_if, steered_result)

        # Publish reply back to control channel so Pastel Noir LiveCoachChatDrawer renders it live
        self.dispatcher.channel.send_control(assistant_reply=reply_text)
        return {
            "reply": reply_text,
            "model": model_used,
            "saveRealm": thoughts.get("saveRealm", "AiIsolated"),
            "steered": steered_result,
        }

    @staticmethod
    def _format_offline_grounded_reply(
        thoughts: dict[str, Any],
        explanation: dict[str, Any],
        what_if: dict[str, Any] | None,
        steered: dict[str, Any] | None,
    ) -> str:
        parts = [
            f"=^･^= [{thoughts.get('saveRealm', 'AiIsolated')}] "
            f"P(Win Fight)={float(thoughts.get('pWinFight', 0.5)) * 100.0:.1f}%, "
            f"CVaR KeepHP={float(thoughts.get('cvarKeepHp', 100.0)):.0f}. "
            f"{explanation.get('summary', '')}"
        ]
        if what_if is not None:
            parts.append(
                f"What-If `{what_if['matchedAction']}`: {what_if['deltaWinPct']:+.2f}% Delta Win ({what_if['synergyNote']})."
            )
        if steered is not None:
            parts.append(f"Applied HUD directive: `{steered['directiveText']}` (TTL {steered['ttlSeconds']}s).")
        return " ".join(parts)


def _main() -> int:
    parser = argparse.ArgumentParser(description="CatMenu Live Conversational Copilot Chat Bridge")
    parser.add_argument("--ask", default=None, help="Single question/directive to send to CatMenu Copilot")
    parser.add_argument("--interactive", action="store_true", help="Interactive REPL chat loop")
    parser.add_argument("--vault-dir", default=os.environ.get("CATMENU_AI_VAULT_DIR", "CatMenu_AI_Vault"))
    args = parser.parse_args()

    disp = CatMenuMcpDispatcher(vault_dir=Path(args.vault_dir))
    bridge = CatMenuChatBridge(dispatcher=disp)

    if args.ask:
        out = bridge.ask(args.ask)
        print(out["reply"])
        return 0

    if args.interactive:
        print("=^･^= CatMenu Live Copilot ready (type 'exit' to quit):")
        while True:
            try:
                line = input("you> ").strip()
            except EOFError:
                break
            if not line or line.lower() in ("exit", "quit"):
                break
            res = bridge.ask(line)
            print(f"catmenu ({res['model']})> {res['reply']}")
    return 0


if __name__ == "__main__":
    raise SystemExit(_main())
