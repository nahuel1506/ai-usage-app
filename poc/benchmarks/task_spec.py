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
    required_unittests: tuple[str, ...] = ()
    optimization_cases: int = 0

    def protocol_digest(self, eval_timeout: int) -> str:
        # Bump this policy when changing grading, isolation or tool restrictions.
        # The command uses logical runtime names, never resolved installation paths.
        payload = json.dumps({
            "policy": "native-hidden-v1",
            "runtime": self.runtime,
            "command": self.test_command,
            "required": self.required_unittests,
            **({"quality_mean_v1": self.optimization_cases} if self.optimization_cases else {}),
            "hidden": sorted(self.hidden_files.items()),
            "eval_timeout": eval_timeout,
        }, sort_keys=True, separators=(",", ":")).encode("utf-8")
        return hashlib.sha256(payload).hexdigest()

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
