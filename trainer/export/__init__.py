"""ONNX Single-Step Policy & HL-Gauss Critic Exporter (`<2.0 ms` inference)."""

from __future__ import annotations

import importlib
from typing import Any

__all__ = ["OnnxExportMetrics", "export_catmenu_brain_onnx", "train_and_export_onnx"]


def __getattr__(name: str) -> Any:
    if name in __all__:
        mod = importlib.import_module("trainer.export.export_onnx")
        return getattr(mod, name)
    raise AttributeError(f"module {__name__!r} has no attribute {name!r}")
