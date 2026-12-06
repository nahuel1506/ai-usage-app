"""Shared dataclass specification for self-contained native benchmark tasks."""

from __future__ import annotations

from dataclasses import dataclass
import hashlib
import json


@dataclass(frozen=True)
class NativeTask:
    id: str
    label: str
    category: str
    runtime: str  # "python" | "node"
    summary: str
    prompt: str
    workspace_files: dict[str, str]
    hidden_files: dict[str, str]
    test_command: tuple[str, ...]

    @property
    def digest(self) -> str:
        payload = json.dumps(
            {
                "id": self.id,
                "prompt": self.prompt,
                "workspace": sorted(self.workspace_files.items()),
                "hidden": sorted(self.hidden_files.items()),
            },
            sort_keys=True,
        ).encode("utf-8")
        return "sha256:" + hashlib.sha256(payload).hexdigest()
