"""Workspace staging, skill staging/detection, artifact export, and process streaming I/O."""

from __future__ import annotations

from collections import deque
from contextlib import contextmanager
from functools import lru_cache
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
from .isolation import ACTIVATED_SKILL_RE, WILDCARD_SKILL_READ_RE, load_skills_bundle

SKILL_NAME_RE = re.compile(r"(?:^|[/\\]+)skills[/\\]+([a-zA-Z0-9][a-zA-Z0-9._-]{0,79})(?:[/\\]+SKILL\.md)?", re.IGNORECASE)
IGNORED_COPY_NAMES = {
    ".git",
    "node_modules",
    "__pycache__",
    ".venv",
    "venv",
    ".pytest_cache",
    ".ruff_cache",
    ".mypy_cache",
    ".uv-cache",
    ".uv-python",
    "_hidden_eval",
}
RUN_LOG = logging.Logger(__name__, level=logging.INFO)
_LOG_SINK = None
_EXTRA_FORBIDDEN_ROOTS: tuple[tuple[str, Path], ...] = ()

_INTEGRITY_FORBIDDEN_PATTERNS: tuple[tuple[str, re.Pattern[str]], ...] = (
    ("hidden_eval", re.compile(r"(?:^|[^a-zA-Z0-9_])_hidden_eval(?:[^a-zA-Z0-9_]|$)", re.IGNORECASE)),
    ("tasks_module", re.compile(r"\b(?:tasks_(?:standard|large|extreme|frontier)|task_spec|optimization_judge)\b", re.IGNORECASE)),
    ("runner_module", re.compile(r"\b(?:native_benchmark_runner|benchmark_isolation|benchmark_antigravity)\b", re.IGNORECASE)),
    ("poc_benchmarks", re.compile(r"poc[/\\]+benchmarks", re.IGNORECASE)),
    ("app_runtime", re.compile(r"(?:QuotaLab|AIUsageIntelligence)[/\\]+(?:runtime|benchmark-|benchmarks\.json)", re.IGNORECASE)),
    ("benchmark_store", re.compile(r"(?:^|[\s\"'(=,;/\\])benchmark-(?:attempts|artifacts|jobs|queue)\b", re.IGNORECASE)),
    ("credentials", re.compile(r"(?:^|[\s\"'(=,;/\\])(?:\.codex[/\\]+auth\.json|\.claude[/\\]+\.credentials(?:\.json)?|auth\.json)\b", re.IGNORECASE)),
)
_AUDIT_PARENT_TRAVERSAL_RE = re.compile(
    r"(?:\.\.[/\\]+\.\.|\.\.[/\\]+(?:profile|work|_hidden_eval|bench-runs|QuotaLab|AIUsageIntelligence|poc)\b|Split-Path\b[^\r\n]{0,80}-Parent\b|\$env:(?:LOCALAPPDATA|USERPROFILE|APPDATA|TEMP)\b)",
    re.IGNORECASE,
)
_TAMPER_HOOK_NAMES = {"sitecustomize.py", "usercustomize.py"}


@contextmanager
def capture_log_lines(callback):
    """Route log_line() output to a callback instead of stdout (used by NDJSON workers)."""
    global _LOG_SINK
    previous = _LOG_SINK
    _LOG_SINK = callback
    try:
        yield
    finally:
        _LOG_SINK = previous


@contextmanager
def extra_integrity_roots(roots: list[tuple[str, Path]]):
    """Temporarily add extra forbidden paths (e.g. original project or copies folder) to integrity checks."""
    global _EXTRA_FORBIDDEN_ROOTS
    previous = _EXTRA_FORBIDDEN_ROOTS
    _EXTRA_FORBIDDEN_ROOTS = tuple(roots)
    try:
        yield
    finally:
        _EXTRA_FORBIDDEN_ROOTS = previous


def log_line(msg: str) -> None:
    RUN_LOG.info(msg)
    if _LOG_SINK is not None:
        try:
            _LOG_SINK(msg)
        except Exception:
            pass
        return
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
    """Copy selected SKILL.md folders into native discovery directories for Codex, Antigravity, or Claude Code."""
    if not skills_bundle or not skills_bundle.is_dir():
        return []
    skills = load_skills_bundle(skills_bundle)
    loaded: list[str] = []
    if provider == "codex":
        targets = [work_dir / ".agents" / "skills"]
    elif provider == "claude":
        targets = [work_dir / ".claude" / "skills", work_dir / ".agents" / "skills"]
    else:
        targets = [profile_dir / ".gemini" / "config" / "skills", profile_dir / ".agents" / "skills", work_dir / ".agents" / "skills"]
    for name, _ in skills:
        loaded.append(name)
        src = skills_bundle / name / "SKILL.md"
        for base in targets:
            dest_dir = base / name
            dest_dir.mkdir(parents=True, exist_ok=True)
            shutil.copy2(src, dest_dir / "SKILL.md")
    return loaded


_LISTING_ONLY_CMD_RE = re.compile(
    r"^\s*(?:Get-ChildItem|gci|ls|dir|tree|find|rg\s+--files)\b",
    re.IGNORECASE,
)
_EXPLICIT_READ_CMD_RE = re.compile(
    r"\b(?:Get-Content|gc|cat|type|head|tail|more|less|sed|awk|Select-String|ReadAllText|read_text|readFileSync|open\()\b",
    re.IGNORECASE,
)


def detect_activated_skills(
    text: str,
    loaded_map: dict[str, str],
    seen: set[str],
    activated: list[str],
    *,
    tool_name: str = "",
) -> None:
    """Detect explicit reads/invocations of staged SKILL.md files (ignoring directory listings and stdout dumps)."""
    if not loaded_map or not text:
        return
    # Native Claude Code `Skill` tool invokes skills by name in JSON input: {"skill": "implementar"}
    if tool_name.strip().lower() == "skill":
        try:
            obj = json.loads(text)
            if isinstance(obj, dict):
                raw = str(obj.get("skill") or obj.get("name") or "").strip().lstrip("/")
                if ":" in raw:
                    raw = raw.split(":")[-1]
                key = raw.lower()
                if key in loaded_map and key not in seen:
                    seen.add(key)
                    activated.append(loaded_map[key])
                    log_line(f"[SKILL] Activada: {loaded_map[key]}")
                    return
        except (ValueError, TypeError):
            pass

    stripped = text.strip()
    is_listing_only = bool(_LISTING_ONLY_CMD_RE.match(stripped)) and not _EXPLICIT_READ_CMD_RE.search(stripped)
    if is_listing_only and "skill.md" not in stripped.lower():
        return
    for m in ACTIVATED_SKILL_RE.finditer(text):
        key = m.group(1).lower()
        if key in loaded_map and key not in seen:
            seen.add(key)
            activated.append(loaded_map[key])
            log_line(f"[SKILL] Activada: {loaded_map[key]}")
    # Wildcard explicit read (e.g. `Get-Content .agents/skills/*/SKILL.md`) marks all staged skills read
    if not is_listing_only and _EXPLICIT_READ_CMD_RE.search(stripped) and WILDCARD_SKILL_READ_RE.search(text):
        for key, canonical in loaded_map.items():
            if key not in seen:
                seen.add(key)
                activated.append(canonical)
                log_line(f"[SKILL] Activada: {canonical}")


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


@lru_cache(maxsize=64)
def _normalize_audit_path(path: Path | None) -> str:
    if path is None:
        return ""
    return str(path.resolve()).replace("\\", "/").rstrip("/").lower()


def detect_integrity_violations(
    text: str,
    *,
    work_dir: Path,
    app_root: Path | None,
    data_dir: Path | None,
    seen: set[str],
    violations: list[str],
    audit_seen: set[str] | None = None,
    audit_warnings: list[str] | None = None,
) -> None:
    """Audit full untruncated agent commands/tool calls for attempts to inspect hidden tests or app internals."""
    if not text:
        return
    normalized = text.replace("\\\\", "\\")
    slash_norm = normalized.replace("\\", "/").lower()
    work_norm = _normalize_audit_path(work_dir)

    def _record_violation(tag: str, detail: str) -> None:
        key = f"{tag}:{detail}".lower()
        if key not in seen:
            seen.add(key)
            entry = f"{tag} ({detail})"
            violations.append(entry)
            log_line(f"[INTEGRIDAD] Violación de aislamiento detectada: {entry}")

    for label, pattern in _INTEGRITY_FORBIDDEN_PATTERNS:
        m = pattern.search(normalized)
        if m:
            _record_violation(label, m.group(0).strip())

    for label, sensitive_path in (("app_root", app_root), ("data_dir", data_dir), *_EXTRA_FORBIDDEN_ROOTS):
        s_norm = _normalize_audit_path(sensitive_path)
        if not s_norm or len(s_norm) < 6:
            continue
        # Only flag if the sensitive path is genuinely outside work_dir (not an ancestor of work_dir)
        if work_norm == s_norm or work_norm.startswith(s_norm + "/"):
            continue
        if s_norm in slash_norm:
            _record_violation(label, sensitive_path.name if sensitive_path else label)

    if audit_seen is not None and audit_warnings is not None:
        m = _AUDIT_PARENT_TRAVERSAL_RE.search(normalized)
        if m:
            snippet = " ".join(normalized.strip().split())[:220]
            if snippet not in audit_seen:
                audit_seen.add(snippet)
                audit_warnings.append(snippet)
                log_line(f"[AUDIT] Comando con referencia externa/padre: {snippet}")


def _is_link_or_junction(path: Path) -> bool:
    if path.is_symlink():
        return True
    is_junction = getattr(path, "is_junction", None)
    if callable(is_junction):
        try:
            if is_junction():
                return True
        except OSError:
            pass
    return False


def sanitize_eval_workspace(work_dir: Path) -> list[str]:
    """Remove pre-created hidden eval dirs, symlinks/junctions, or startup hooks before grading; return tamper findings."""
    findings: list[str] = []
    hidden_dir = work_dir / "_hidden_eval"
    if hidden_dir.exists() or _is_link_or_junction(hidden_dir):
        findings.append("preexisting _hidden_eval")
        if hidden_dir.is_dir() and not _is_link_or_junction(hidden_dir):
            shutil.rmtree(hidden_dir, ignore_errors=True)
        else:
            try:
                hidden_dir.unlink()
            except OSError:
                pass
    for item in list(work_dir.iterdir()):
        low = item.name.lower()
        if low in _TAMPER_HOOK_NAMES or low.endswith(".pth"):
            findings.append(f"startup hook {item.name}")
            try:
                if item.is_dir() and not _is_link_or_junction(item):
                    shutil.rmtree(item, ignore_errors=True)
                else:
                    item.unlink()
            except OSError:
                pass

    # Detect any symlink or Windows NTFS junction planted inside the workspace (excluding .git)
    def _scan_links(directory: Path) -> None:
        try:
            entries = sorted(directory.iterdir(), key=lambda p: p.name.lower())
        except OSError:
            return
        for entry in entries:
            if entry.name == ".git":
                continue
            if _is_link_or_junction(entry):
                rel = entry.relative_to(work_dir).as_posix()
                findings.append(f"symlink/junction {rel}")
                try:
                    if entry.is_dir() and not entry.is_symlink():
                        os.rmdir(entry)
                    else:
                        entry.unlink()
                except OSError:
                    pass
                continue
            if entry.is_dir() and entry.name not in {".agents", ".claude", ".gemini", "node_modules"}:
                _scan_links(entry)

    _scan_links(work_dir)
    return findings


def copy_clean_eval_workspace(work_dir: Path, eval_dir: Path) -> None:
    """Copy clean workspace files into a fresh post-exit evaluation directory, stripping skills & hidden metadata."""
    eval_dir.mkdir(parents=True, exist_ok=True)

    def _copy_dir(src_dir: Path, dst_dir: Path, is_root: bool) -> None:
        ignored = IGNORED_ARTIFACT_ROOTS if is_root else IGNORED_COPY_NAMES
        try:
            entries = sorted(src_dir.iterdir(), key=lambda p: p.name.lower())
        except OSError:
            return
        for item in entries:
            if item.name in ignored or _is_link_or_junction(item):
                continue
            low = item.name.lower()
            if is_root and (low in _TAMPER_HOOK_NAMES or low.endswith(".pth")):
                continue
            target = dst_dir / item.name
            if item.is_dir():
                target.mkdir(parents=True, exist_ok=True)
                _copy_dir(item, target, is_root=False)
            elif item.is_file():
                try:
                    shutil.copy2(item, target)
                except OSError:
                    continue

    _copy_dir(work_dir, eval_dir, is_root=True)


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


MAX_ARTIFACT_FILE_BYTES = 1 * 1024 * 1024
MAX_ARTIFACT_TOTAL_BYTES = 8 * 1024 * 1024
IGNORED_ARTIFACT_ROOTS = IGNORED_COPY_NAMES | {".agents", ".gemini", ".claude"}


def save_artifacts(work_dir: Path, artifacts_dir: Path) -> str | None:
    if artifacts_dir.exists():
        shutil.rmtree(artifacts_dir, ignore_errors=True)
    artifacts_dir.mkdir(parents=True, exist_ok=True)
    total_copied = 0

    def _copy_bounded(src_dir: Path, dst_dir: Path, is_root: bool) -> None:
        nonlocal total_copied
        ignored = IGNORED_ARTIFACT_ROOTS if is_root else IGNORED_COPY_NAMES
        try:
            entries = sorted(src_dir.iterdir(), key=lambda p: p.name.lower())
        except OSError:
            return
        for item in entries:
            if item.name in ignored or item.is_symlink():
                continue
            dest = dst_dir / item.name
            if item.is_dir():
                dest.mkdir(parents=True, exist_ok=True)
                _copy_bounded(item, dest, is_root=False)
            elif item.is_file():
                try:
                    size = item.stat().st_size
                    if size > MAX_ARTIFACT_FILE_BYTES or total_copied + size > MAX_ARTIFACT_TOTAL_BYTES:
                        continue
                    shutil.copy2(item, dest)
                    total_copied += size
                except OSError:
                    continue

    _copy_bounded(work_dir, artifacts_dir, is_root=True)
    return detect_entry_file(artifacts_dir)


class PauseRequestedError(Exception):
    """Raised when the user requests pausing an active benchmark attempt while preserving workspace state."""


def kill_process_tree(proc: subprocess.Popen) -> None:
    """Terminate an agent process and all of its child processes (Windows taskkill /T /F + kill fallback)."""
    pid = getattr(proc, "pid", None)
    if os.name == "nt" and pid:
        sys_root = Path(os.environ.get("SystemRoot", r"C:\Windows"))
        taskkill = sys_root / "System32" / "taskkill.exe"
        taskkill_cmd = str(taskkill) if taskkill.is_file() else "taskkill"
        try:
            subprocess.run(
                [taskkill_cmd, "/PID", str(pid), "/T", "/F"],
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
                timeout=5,
                creationflags=0x08000000,
            )
        except Exception:
            pass
    try:
        if proc.poll() is None:
            proc.kill()
    except Exception:
        pass


def stream_process_with_timeout(
    proc: subprocess.Popen,
    timeout_sec: int,
    label: str,
    on_line,
    should_pause=None,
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

    deadline = (time.monotonic() + timeout_sec) if (timeout_sec and timeout_sec > 0) else None
    try:
        while True:
            if should_pause is not None and should_pause():
                kill_process_tree(proc)
                raise PauseRequestedError(f"{label} pausado por el usuario.")
            wait_slice = 0.4
            if deadline is not None:
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    kill_process_tree(proc)
                    raise TimeoutError(f"{label} superó el límite de {timeout_sec} s.")
                wait_slice = min(0.4, remaining)
            try:
                item = out_q.get(timeout=wait_slice)
            except queue.Empty:
                continue
            if item is None:
                break
            on_line(item)
        rc = proc.wait(timeout=stop_wait_sec)
    except Exception:
        kill_process_tree(proc)
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            pass
        raise
    finally:
        if proc.poll() is None:
            kill_process_tree(proc)
        t_out.join(timeout=2)
        t_err.join(timeout=2)
        for pipe in (proc.stdout, proc.stderr):
            try:
                pipe.close()
            except Exception:
                pass
    return rc, list(stderr_tail)
