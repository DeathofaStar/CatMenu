"""Live OpenCode MCP Server, Dynamic `opencode.jsonc` Sync & Unified Chat Bridge."""

from __future__ import annotations

import importlib
from typing import Any

_EXPORTS: dict[str, str] = {
    "CatMenuChatBridge": "trainer.opencode.chat_bridge",
    "CatMenuMcpDispatcher": "trainer.opencode.catmenu_mcp_server",
    "build_opencode_config": "trainer.opencode.sync_opencode_config",
    "create_mcp_tool_definitions": "trainer.opencode.catmenu_mcp_server",
    "write_opencode_config": "trainer.opencode.sync_opencode_config",
}

__all__ = list(_EXPORTS)


def __getattr__(name: str) -> Any:
    target = _EXPORTS.get(name)
    if target is not None:
        mod = importlib.import_module(target)
        return getattr(mod, name)
    raise AttributeError(f"module {__name__!r} has no attribute {name!r}")
