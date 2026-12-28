"""Line protocol and per-attempt audit shared by the native CLI drivers."""

from __future__ import annotations

from collections.abc import Callable
import json
from pathlib import Path
import subprocess

from .config import resolve_data_dir
from .env_setup import _runner_app_root
from .process_io import (
    PauseRequestedError,
    detect_activated_skills,
    detect_integrity_violations,
    detect_unexpected_skill_reads,
    log_line,
    stream_process_with_timeout,
)


class NativeStream:
    """Keep the caller's audit lists across pauses and track skill activations per process."""

    def __init__(
        self,
        work_dir: Path,
        skills_loaded: list[str],
        *,
        integrity_violations: list[str] | None,
        audit_warnings: list[str] | None,
        unexpected_skills: list[str] | None,
        conversation: Callable[[str, str], None] | None = None,
    ) -> None:
        self.work_dir = work_dir
        self._app_root = _runner_app_root()
        self._data_dir = resolve_data_dir()
        self._skills = {name.lower(): name for name in skills_loaded}
        self._activated_seen: set[str] = set()
        self._unexpected = unexpected_skills if unexpected_skills is not None else []
        self._unexpected_seen = {name.lower() for name in self._unexpected}
        self._violations = integrity_violations if integrity_violations is not None else []
        self._violation_seen = {entry.lower() for entry in self._violations}
        self._warnings = audit_warnings if audit_warnings is not None else []
        self._warning_seen = set(self._warnings)
        self.activated: list[str] = []
        self.errors: list[str] = []
        self.last_reply = ""
        self._conversation = conversation
        self._remaining_chars = 256_000
        self._remaining_entries = 1_000

    def publish(self, kind: str, text: str) -> None:
        """Only public messages and short tool labels, separate from diagnostic logs."""
        if self._conversation is None:
            return
        if self._remaining_entries and self._remaining_chars:
            chunk = text[:self._remaining_chars]
            self._conversation(kind, chunk)
            self._remaining_chars -= len(chunk)
            self._remaining_entries -= 1
            if len(chunk) == len(text):
                return
        self._conversation("warning", "Conversación recortada por tamaño. El informe final se guarda aparte.")
        self._conversation = None

    def reply(self, text: object, *, final: bool = False) -> None:
        if not isinstance(text, str) or not (text := text.strip()):
            return
        if not final or text != self.last_reply:
            self.publish("assistant", text)
        self.last_reply = text

    def inspect_skills(self, text: str, *, tool_name: str = "") -> None:
        detect_activated_skills(text, self._skills, self._activated_seen, self.activated, tool_name=tool_name)
        detect_unexpected_skill_reads(text, self._skills, self._unexpected_seen, self._unexpected)

    def inspect_integrity(self, text: str, *, warn: bool = True) -> None:
        detect_integrity_violations(
            text, work_dir=self.work_dir, app_root=self._app_root, data_dir=self._data_dir,
            seen=self._violation_seen, violations=self._violations,
            audit_seen=self._warning_seen if warn else None,
            audit_warnings=self._warnings if warn else None,
        )

    def run(
        self,
        label: str,
        command: list[str],
        *,
        env: dict[str, str],
        timeout_sec: int,
        on_event: Callable[[dict], None],
        should_pause: Callable[[], bool] | None,
        stdin_text: str | None = None,
        preserve_newlines: bool = False,
    ) -> int:
        def on_line(raw: str) -> None:
            line = raw.strip()
            if not line:
                return
            if not line.startswith("{"):
                self.inspect_skills(line)
                return
            try:
                event = json.loads(line)
            except json.JSONDecodeError:
                return
            # Only the provider knows which fields are commands and which are tool output.
            if isinstance(event, dict):
                on_event(event)

        if should_pause is not None and should_pause():
            raise PauseRequestedError(f"{label} pausado por el usuario.")
        proc = subprocess.Popen(
            command, cwd=str(self.work_dir), env=env,
            stdin=subprocess.PIPE if stdin_text is not None else subprocess.DEVNULL,
            stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            text=True, encoding="utf-8", errors="replace", creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
        try:
            if preserve_newlines and proc.stdin is not None:
                # Windows text mode otherwise turns CRLF from the WPF editor into CRCRLF.
                proc.stdin.reconfigure(newline="")
            rc, stderr = stream_process_with_timeout(
                proc, timeout_sec, label, on_line, should_pause=should_pause, stdin_text=stdin_text,
            )
        except TimeoutError as exc:
            self.errors.append(str(exc))
            log_line(f"[TIMEOUT] {exc} Evaluando código parcial en disco...")
            return 124
        if rc not in {0, 124}:
            for line in stderr[-6:]:
                self.errors.append(line)
                log_line(f"[stderr] {line}")
        return rc
