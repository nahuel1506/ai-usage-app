"""Workspace staging, skill staging/detection, artifact export, and process streaming I/O."""

from __future__ import annotations

from collections import deque
from contextlib import contextmanager
import json
import logging
import os
from pathlib import Path
import queue
import re
import shutil
import subprocess
import sys
import threading
import time
import uuid

from .config import load_app_config
from .isolation import ACTIVATED_SKILL_RE, load_skills_bundle

SKILL_NAME_RE = re.compile(r"(?:^|[/\\]+)skills[/\\]+([a-zA-Z0-9][a-zA-Z0-9._-]{0,79})(?:[/\\]+SKILL\.md)?", re.IGNORECASE)
IGNORED_COPY_NAMES = {".git", "node_modules", "__pycache__", ".venv", "venv", ".pytest_cache", "_hidden_eval"}
RUN_LOG = logging.Logger(__name__, level=logging.INFO)


def log_line(msg: str) -> None:
    RUN_LOG.info(msg)
    try:
        print(msg, flush=True)
    except OSError:
        if not RUN_LOG.handlers:
            raise
        # The desktop pipe is gone. Keep the file log and avoid flushing the broken pipe at exit.
        sys.stdout = None


def write_result(path: Path, payload: dict) -> None:
    staged = path.with_suffix(".tmp")
    staged.write_text(json.dumps(payload, indent=2), encoding="utf-8")
    staged.replace(path)


@contextmanager
def inherited_run_dir(parent: Path):
    """Create a per-run workspace inheriting the parent's explicit user-SID ACL.

    Python 3.12's tempfile.TemporaryDirectory uses mode 0o700 on Windows, which
    replaces the inherited explicit user ACE with OWNER RIGHTS. When Codex's
    elevated Windows sandbox creates new files under its own sandbox user, the
    host user then loses read permission (EPERM) on those files during hidden
    test evaluation and artifact export. Inheriting the per-user data root's
    ACL preserves host-user read/write access on sandbox-created files while
    staying private to the current user profile.
    """
    parent.mkdir(parents=True, exist_ok=True)
    root = (parent / f"run-{uuid.uuid4().hex[:12]}").resolve()
    os.mkdir(root)
    try:
        yield root
    finally:
        shutil.rmtree(root, ignore_errors=True)


def stage_skills_into_workspace(skills_bundle: Path | None, profile_dir: Path, work_dir: Path, provider: str) -> list[str]:
    """Copy selected SKILL.md folders into native discovery directories for Codex or Antigravity."""
    if not skills_bundle or not skills_bundle.is_dir():
        return []
    skills = load_skills_bundle(skills_bundle)
    loaded: list[str] = []
    targets = (
        [work_dir / ".agents" / "skills"]
        if provider == "codex"
        else [profile_dir / ".gemini" / "config" / "skills", profile_dir / ".agents" / "skills", work_dir / ".agents" / "skills"]
    )
    for name, _ in skills:
        loaded.append(name)
        src = skills_bundle / name / "SKILL.md"
        for base in targets:
            dest_dir = base / name
            dest_dir.mkdir(parents=True, exist_ok=True)
            shutil.copy2(src, dest_dir / "SKILL.md")
    return loaded


def detect_activated_skills(text: str, loaded_map: dict[str, str], seen: set[str], activated: list[str]) -> None:
    if not loaded_map or not text:
        return
    for pattern in (ACTIVATED_SKILL_RE, SKILL_NAME_RE):
        for m in pattern.finditer(text):
            key = m.group(1).lower()
            if key in loaded_map and key not in seen:
                seen.add(key)
                activated.append(loaded_map[key])
                log_line(f"[SKILL] Activada: {loaded_map[key]}")


def detect_unexpected_skill_reads(text: str, loaded_map: dict[str, str], seen: set[str], unexpected: list[str]) -> None:
    """Detect if an agent unexpectedly reads a host SKILL.md outside the staged benchmark bundle."""
    if not text:
        return
    for m in ACTIVATED_SKILL_RE.finditer(text):
        raw_name = m.group(1)
        key = raw_name.lower()
        if key not in loaded_map and key not in seen:
            seen.add(key)
            unexpected.append(raw_name)
            log_line(f"[WARN] Lectura inesperada de skill externa fuera del bundle: {raw_name}")


def copy_tree_clean(src: Path, dst: Path) -> None:
    dst.mkdir(parents=True, exist_ok=True)
    for item in src.iterdir():
        if item.name in IGNORED_COPY_NAMES or item.is_symlink():
            continue
        target = dst / item.name
        if item.is_dir():
            copy_tree_clean(item, target)
        elif item.is_file():
            shutil.copy2(item, target)


def detect_entry_file(artifacts_dir: Path) -> str | None:
    candidates = ["index.html", "dist/index.html", "build/index.html", "public/index.html", "preview.html", "app.html"]
    for rel in candidates:
        if (artifacts_dir / rel).is_file():
            return rel
    htmls = sorted(p.relative_to(artifacts_dir).as_posix() for p in artifacts_dir.rglob("*.html") if ".agents" not in p.parts)
    if htmls:
        return htmls[0]
    return None


def save_artifacts(work_dir: Path, artifacts_dir: Path) -> str | None:
    if artifacts_dir.exists():
        shutil.rmtree(artifacts_dir, ignore_errors=True)
    artifacts_dir.mkdir(parents=True, exist_ok=True)
    for item in work_dir.iterdir():
        if item.name in IGNORED_COPY_NAMES or item.name in {".agents", ".gemini"} or item.is_symlink():
            continue
        dest = artifacts_dir / item.name
        if item.is_dir():
            shutil.copytree(item, dest, symlinks=False, ignore=shutil.ignore_patterns(*IGNORED_COPY_NAMES))
        elif item.is_file():
            shutil.copy2(item, dest)
    return detect_entry_file(artifacts_dir)


def stream_process_with_timeout(
    proc: subprocess.Popen,
    timeout_sec: int,
    label: str,
    on_line,
) -> tuple[int, list[str]]:
    """Drain stderr concurrently (preventing OS pipe deadlock) and stream stdout with a real wall-clock deadline."""
    assert proc.stdout is not None and proc.stderr is not None
    stop_wait_sec = int(load_app_config()["benchmarks"].get("processStopWaitSeconds") or 15)
    out_q: queue.Queue[str | None] = queue.Queue()
    stderr_tail: deque[str] = deque(maxlen=32)

    def _read_stdout() -> None:
        try:
            for line in proc.stdout:
                out_q.put(line)
        except Exception:
            pass
        finally:
            out_q.put(None)

    def _drain_stderr() -> None:
        try:
            for line in proc.stderr:
                stripped = line.rstrip("\r\n")
                if stripped:
                    stderr_tail.append(stripped)
        except Exception:
            pass

    t_out = threading.Thread(target=_read_stdout, daemon=True)
    t_err = threading.Thread(target=_drain_stderr, daemon=True)
    t_out.start()
    t_err.start()

    deadline = time.monotonic() + timeout_sec
    try:
        while True:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                proc.kill()
                raise TimeoutError(f"{label} superó el límite de {timeout_sec} s.")
            try:
                item = out_q.get(timeout=min(0.5, remaining))
            except queue.Empty:
                continue
            if item is None:
                break
            on_line(item)
        rc = proc.wait(timeout=stop_wait_sec)
    except Exception:
        if proc.poll() is None:
            proc.kill()
            try:
                proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                pass
        raise
    finally:
        t_out.join(timeout=2)
        t_err.join(timeout=2)
        for pipe in (proc.stdout, proc.stderr):
            try:
                pipe.close()
            except Exception:
                pass
    return rc, list(stderr_tail)
