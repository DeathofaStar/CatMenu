"""Live OpenCode MCP Server, Dynamic `opencode.jsonc` Sync & Unified Chat Bridge."""

from trainer.opencode.catmenu_mcp_server import CatMenuMcpDispatcher, create_mcp_tool_definitions
from trainer.opencode.chat_bridge import CatMenuChatBridge
from trainer.opencode.sync_opencode_config import build_opencode_config, write_opencode_config

__all__ = [
    "CatMenuChatBridge",
    "CatMenuMcpDispatcher",
    "build_opencode_config",
    "create_mcp_tool_definitions",
    "write_opencode_config",
]
