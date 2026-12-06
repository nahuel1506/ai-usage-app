"""Unified native-harness benchmark runner for Codex and Antigravity.

Runs the user's real, official CLI (`codex.exe` or `agy.exe`) in its native agentic
harness inside an isolated temporary workspace and ephemeral profile (no Docker
required, no host history pollution, no web access, hidden grading tests injected
only AFTER the agent finishes).
"""

from __future__ import annotations

import argparse
import hashlib
import json
import logging
import os
from pathlib import Path
import queue
import re
import subprocess
import threading
import time

from .config import load_app_config, resolve_benchmark_work_dir, resolve_codex_home, resolve_data_dir
from .evaluators import evaluate_attempt, extract_eval_error_snippet, parse_test_output
from .isolation import (
    accumulate_codex_usage_event,
    extract_antigravity_usage_dict,
    normalize_usage_summary,
)
from .process_io import (
    PauseRequestedError,
    RUN_LOG,
    copy_tree_clean,
    detect_activated_skills,
    detect_entry_file,
    detect_integrity_violations,
    detect_unexpected_skill_reads,
    inherited_run_dir,
    log_line,
    sanitize_eval_workspace,
    save_artifacts,
    stage_skills_into_workspace,
    stream_process_with_timeout,
    write_result,
)
from .tasks_standard import NATIVE_TASKS, stage_native_workspace

__all__ = [
    "NATIVE_TASKS",
    "RUN_LOG",
    "build_codex_disabled_skills_override",
    "copy_tree_clean",
    "detect_activated_skills",
    "detect_codex_windows_sandbox",
    "detect_entry_file",
    "detect_integrity_violations",
    "detect_unexpected_skill_reads",
    "discover_codex_host_skill_paths",
    "extract_eval_error_snippet",
    "inherited_run_dir",
    "log_line",
    "main",
    "parse_test_output",
    "run_antigravity_native",
    "run_attempt",
    "run_claude_native",
    "run_codex_native",
    "sanitize_eval_workspace",
    "save_artifacts",
    "scan_codex_host_skill_paths",
    "stage_skills_into_workspace",
    "stream_process_with_timeout",
    "write_result",
]


def scan_codex_host_skill_paths(codex_home: Path, user_home: Path | None = None) -> list[str]:
    """Collect SKILL.md paths under host user/system Codex skill roots so they can be disabled explicitly."""
    home = user_home if user_home is not None else Path.home()
    roots = [home / ".agents" / "skills", codex_home / "skills"]
    found: list[str] = []
    seen: set[str] = set()
    for root in roots:
        if not root.is_dir():
            continue
        try:
            for skill_md in sorted(root.rglob("SKILL.md"), key=lambda p: str(p).lower()):
                if not skill_md.is_file():
                    continue
                resolved = str(skill_md.resolve())
                key = resolved.lower()
                if key not in seen:
                    seen.add(key)
                    found.append(resolved)
        except OSError:
            continue
    return found


def discover_codex_host_skill_paths(binary: str, work_dir: Path, codex_home: Path) -> list[str]:
    """Query Codex app-server skills/list for all non-repo skills (user/system/admin) and merge disk scan."""
    discovered: list[str] = []
    seen: set[str] = set()

    def add_path(raw: str) -> None:
        if not raw or not isinstance(raw, str):
            return
        norm = raw.strip()
        if not norm:
            return
        key = norm.lower()
        if key not in seen:
            seen.add(key)
            discovered.append(norm)

    codex_home_var = load_app_config()["tools"].get("codexHomeEnvVar") or "CODEX_HOME"
    env = dict(os.environ)
    env[codex_home_var] = str(codex_home)
    proc = None
    try:
        proc = subprocess.Popen(
            [binary, "--disable", "plugins", "app-server", "--listen", "stdio://"],
            cwd=str(work_dir),
            env=env,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            text=True,
            encoding="utf-8",
            errors="replace",
            creationflags=0x08000000,
        )
        assert proc.stdin is not None and proc.stdout is not None
        out_q: queue.Queue[str | None] = queue.Queue()

        def _reader() -> None:
            try:
                for line in proc.stdout:
                    out_q.put(line)
            except Exception:
                pass
            finally:
                out_q.put(None)

        threading.Thread(target=_reader, daemon=True).start()
        deadline = time.monotonic() + 6.0

        def next_line() -> str | None:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                return None
            try:
                return out_q.get(timeout=remaining)
            except queue.Empty:
                return None

        proc.stdin.write(json.dumps({"id": 1, "method": "initialize", "params": {"clientInfo": {"name": "quotalab-bench", "version": "1.0"}}}) + "\n")
        proc.stdin.flush()
        if next_line() is not None:
            proc.stdin.write(json.dumps({"method": "initialized"}) + "\n")
            proc.stdin.write(json.dumps({"id": 2, "method": "skills/list", "params": {"cwds": [str(work_dir)], "forceReload": True}}) + "\n")
            proc.stdin.flush()
            for _ in range(16):
                line = next_line()
                if not line:
                    break
                try:
                    obj = json.loads(line)
                except json.JSONDecodeError:
                    continue
                if obj.get("id") == 2:
                    for entry in (obj.get("result") or {}).get("data", []):
                        for sk in entry.get("skills", []):
                            if sk.get("scope") != "repo" and sk.get("path"):
                                add_path(str(sk["path"]))
                    break
        proc.stdin.close()
        proc.wait(timeout=3)
    except Exception:
        if proc is not None and proc.poll() is None:
            proc.kill()
    finally:
        if proc is not None and proc.poll() is None:
            proc.kill()
        if proc is not None:
            for pipe in (proc.stdin, proc.stdout):
                try:
                    if pipe is not None:
                        pipe.close()
                except Exception:
                    pass

    for path in scan_codex_host_skill_paths(codex_home):
        add_path(path)
    return discovered


def build_codex_disabled_skills_override(paths: list[str]) -> str | None:
    """Build a valid TOML inline-array `-c skills.config=[...]` override disabling every listed SKILL.md."""
    clean: list[str] = []
    seen: set[str] = set()
    for p in paths:
        norm = (p or "").strip()
        if not norm:
            continue
        key = norm.lower()
        if key not in seen:
            seen.add(key)
            clean.append(norm)
    if not clean:
        return None
    entries = ", ".join(f"{{path = {json.dumps(path)}, enabled = false}}" for path in clean)
    return f"skills.config=[{entries}]"


def detect_codex_windows_sandbox(codex_home: Path) -> str:
    """Read [windows] sandbox = '...' from user's ~/.codex/config.toml without loading any other settings."""
    cfg = codex_home / "config.toml"
    if cfg.is_file():
        try:
            text = cfg.read_text(encoding="utf-8", errors="ignore")
            m = re.search(r'(?ms)^\[windows\]\s*(?:[^\[]*?)^sandbox\s*=\s*"([^"]+)"', text)
            if m and m.group(1) in {"elevated", "unelevated"}:
                return m.group(1)
        except OSError:
            pass
    return "elevated"


def _strip_sensitive_agent_env(env: dict[str, str], bm_cfg: dict) -> None:
    """Remove API/override and QUOTALAB_*/AIUSAGE_* host path variables so isolated agents cannot discover runner/test paths."""
    for k in bm_cfg.get("strippedEnvVars", ("OPENAI_API_KEY", "CODEX_API_KEY", "OPENAI_BASE_URL")):
        env.pop(k, None)
    for k in [key for key in env if key.upper().startswith(("QUOTALAB_", "AIUSAGE_"))]:
        env.pop(k, None)


def _runner_app_root() -> Path:
    return Path(__file__).resolve().parents[2]


def run_codex_native(
    *,
    binary: str,
    model: str,
    effort: str,
    prompt: str,
    work_dir: Path,
    auth_json: Path,
    skills_loaded: list[str],
    timeout_sec: int,
    integrity_violations: list[str] | None = None,
    should_pause=None,
) -> tuple[int, dict, str]:
    app_cfg = load_app_config()
    bm_cfg = app_cfg["benchmarks"]
    tools_cfg = app_cfg["tools"]
    cli_ver_timeout = int(bm_cfg.get("cliVersionTimeoutSeconds") or 15)
    codex_home_var = tools_cfg.get("codexHomeEnvVar") or "CODEX_HOME"

    real_codex_home = resolve_codex_home(auth_json)
    if not (real_codex_home / "auth.json").is_file():
        raise RuntimeError(f"Falta auth.json de Codex en {real_codex_home}")

    win_sandbox = detect_codex_windows_sandbox(real_codex_home)
    host_skill_paths = discover_codex_host_skill_paths(binary, work_dir, real_codex_home)
    disabled_skills_override = build_codex_disabled_skills_override(host_skill_paths)
    if host_skill_paths:
        log_line(f"[FASE] Aislamiento de skills en Codex: {len(host_skill_paths)} skills del host desactivadas ({len(skills_loaded)} del benchmark activas).")
    cmd = [
        binary, "exec",
        "-m", model,
        "-s", "workspace-write",
        "-C", str(work_dir),
        "--ephemeral",
        "--ignore-user-config",
        "--ignore-rules",
        "--skip-git-repo-check",
        "--json",
        "-c", f'windows.sandbox="{win_sandbox}"',
        "-c", "approval_policy=never",
        "-c", "sandbox_workspace_write.network_access=false",
        "-c", "web_search=disabled",
        "--enable", "skip_host_skill_discovery",
        "--disable", "apps",
        "--disable", "in_app_browser",
        "--disable", "plugins",
        "--disable", "memories",
    ]
    if disabled_skills_override:
        cmd.extend(["-c", disabled_skills_override])
    if effort and effort not in {"default", "unspecified"}:
        cmd.extend(["-c", f"model_reasoning_effort={effort}"])
    cmd.append("-")

    env = dict(os.environ)
    _strip_sensitive_agent_env(env, bm_cfg)
    env[codex_home_var] = str(real_codex_home)

    ver_out = subprocess.run([binary, "--version"], capture_output=True, text=True, timeout=cli_ver_timeout, creationflags=0x08000000)
    cli_version = ver_out.stdout.strip().splitlines()[0] if ver_out.stdout.strip() else None

    log_line(f"[FASE] Ejecutando Codex nativo ({model} · {effort or 'default'})...")
    proc = subprocess.Popen(
        cmd,
        cwd=str(work_dir),
        env=env,
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
        encoding="utf-8",
        errors="replace",
        creationflags=0x08000000,
    )
    assert proc.stdin is not None and proc.stdout is not None and proc.stderr is not None
    proc.stdin.write(prompt)
    proc.stdin.close()

    loaded_map = {s.lower(): s for s in skills_loaded}
    activated: list[str] = []
    activated_seen: set[str] = set()
    unexpected_skills: list[str] = []
    unexpected_seen: set[str] = set()
    app_root = _runner_app_root()
    data_dir = resolve_data_dir()
    violations = integrity_violations if integrity_violations is not None else []
    violation_seen: set[str] = set()
    audit_seen: set[str] = set()
    audit_warnings: list[str] = []
    totals = {"calls": 0, "in_tok": 0, "cached_tok": 0, "out_tok": 0, "reason_tok": 0, "total_tok": 0}
    seen_resp: set[str] = set()
    seen_items: set[str] = set()
    step_num = 0
    error_lines: list[str] = []

    def handle_codex_line(raw_line: str) -> None:
        nonlocal step_num
        line = raw_line.strip()
        if not line:
            return
        if not line.startswith("{"):
            detect_activated_skills(line, loaded_map, activated_seen, activated)
            detect_unexpected_skill_reads(line, loaded_map, unexpected_seen, unexpected_skills)
            return
        try:
            ev = json.loads(line)
        except json.JSONDecodeError:
            return
        if not isinstance(ev, dict):
            return

        ev_type = ev.get("type", "")
        if ev_type == "error":
            msg = ev.get("message") or str(ev)
            error_lines.append(msg)
            log_line(f"[ERROR] {msg[:200]}")
        elif ev_type == "item.started":
            item = ev.get("item") or {}
            itype = item.get("type", "")
            item_id = str(item.get("id") or "")
            if itype in {"command_execution", "file_change", "mcp_tool_call"}:
                if item_id:
                    seen_items.add(item_id)
                step_num += 1
                if itype == "command_execution":
                    full_cmd = str(item.get("command") or "")
                    detect_activated_skills(full_cmd, loaded_map, activated_seen, activated)
                    detect_unexpected_skill_reads(full_cmd, loaded_map, unexpected_seen, unexpected_skills)
                    detect_integrity_violations(
                        full_cmd,
                        work_dir=work_dir,
                        app_root=app_root,
                        data_dir=data_dir,
                        seen=violation_seen,
                        violations=violations,
                        audit_seen=audit_seen,
                        audit_warnings=audit_warnings,
                    )
                    cmd_str = full_cmd[:110]
                    log_line(f"[PASO {step_num}] Comando: {cmd_str}")
                elif itype == "file_change":
                    log_line(f"[PASO {step_num}] Editando archivos...")
                else:
                    mcp_args = json.dumps(item.get("arguments") or item.get("input") or {}, ensure_ascii=False)
                    detect_activated_skills(mcp_args, loaded_map, activated_seen, activated)
                    detect_unexpected_skill_reads(mcp_args, loaded_map, unexpected_seen, unexpected_skills)
                    log_line(f"[PASO {step_num}] Herramienta: {item.get('name') or itype}")
        elif ev_type == "item.completed":
            item = ev.get("item") or {}
            itype = item.get("type", "")
            item_id = str(item.get("id") or "")
            if itype in {"command_execution", "file_change", "mcp_tool_call"} and (not item_id or item_id not in seen_items):
                if item_id:
                    seen_items.add(item_id)
                step_num += 1
            if itype == "file_change":
                changes = item.get("changes") or []
                paths = [c.get("path", "") for c in changes if isinstance(c, dict)]
                if paths:
                    detect_integrity_violations(
                        "\n".join(paths),
                        work_dir=work_dir,
                        app_root=app_root,
                        data_dir=data_dir,
                        seen=violation_seen,
                        violations=violations,
                    )
                    log_line(f"[ARCHIVO] {', '.join(paths[:5])}")
            elif itype == "command_execution" and item.get("command"):
                cmd_done = str(item.get("command") or "")
                detect_activated_skills(cmd_done, loaded_map, activated_seen, activated)
                detect_unexpected_skill_reads(cmd_done, loaded_map, unexpected_seen, unexpected_skills)
                detect_integrity_violations(
                    cmd_done,
                    work_dir=work_dir,
                    app_root=app_root,
                    data_dir=data_dir,
                    seen=violation_seen,
                    violations=violations,
                    audit_seen=audit_seen,
                    audit_warnings=audit_warnings,
                )
            elif itype == "agent_message":
                txt = str(item.get("text") or "").strip().splitlines()[0][:140] if item.get("text") else ""
                if txt:
                    log_line(f"[CODEX] {txt}")
        else:
            counted = accumulate_codex_usage_event(ev, totals, seen_resp)
            if counted is not None and ev_type == "turn.completed":
                log_line(
                    f"[TURNO {totals['calls']}] tokens entrada={counted.get('input_tokens', 0)} "
                    f"(caché={counted.get('cached_input_tokens', 0)}) salida={counted.get('output_tokens', 0)}"
                )

    try:
        rc, stderr_lines = stream_process_with_timeout(proc, timeout_sec, "Codex", handle_codex_line, should_pause=should_pause)
    except TimeoutError as exc:
        rc = 124
        stderr_lines = []
        msg = str(exc)
        error_lines.append(msg)
        log_line(f"[TIMEOUT] {msg} Evaluando código parcial en disco...")
    if stderr_lines and rc not in {0, 124}:
        for l in stderr_lines[-6:]:
            error_lines.append(l)
            log_line(f"[stderr] {l}")

    usage = normalize_usage_summary(
        calls=max(totals["calls"], step_num),
        input_tokens=totals["in_tok"],
        cached_input_tokens=totals["cached_tok"],
        cache_write_input_tokens=totals.get("write_tok", 0),
        output_tokens=totals["out_tok"],
        reasoning_output_tokens=totals["reason_tok"],
        total_tokens=totals["total_tok"],
        inclusive_input=True,
        cli_version=cli_version,
        mode="Agéntico",
        skills_loaded=skills_loaded,
        skills_activated=activated,
    )
    return rc, usage, "\n".join(error_lines)


def run_antigravity_native(
    *,
    binary: str,
    model: str,
    prompt: str,
    work_dir: Path,
    profile_dir: Path,
    skills_loaded: list[str],
    timeout_sec: int,
    integrity_violations: list[str] | None = None,
    should_pause=None,
) -> tuple[int, dict, str]:
    bm_cfg = load_app_config()["benchmarks"]
    cli_ver_timeout = int(bm_cfg.get("cliVersionTimeoutSeconds") or 15)
    settings_path = profile_dir / "bench-settings.json"
    settings_obj = {
        "allowNonWorkspaceAccess": False,
        "useG1Credits": False,
        "permissions": {
            "deny": ["read_url(*)", "execute_url(*)", "mcp(*)"],
        },
    }
    settings_path.write_text(json.dumps(settings_obj), encoding="utf-8")

    cmd = [
        binary,
        "-p", prompt,
        "--model", model,
        "--sandbox",
        "--dangerously-skip-permissions",
        "--settings", str(settings_path),
        "--output-format", "stream-json",
        "--print-timeout", f"{max(60, timeout_sec - 30)}s",
    ]
    if not skills_loaded:
        cmd.append("--disable-slash-commands")

    env = dict(os.environ)
    _strip_sensitive_agent_env(env, bm_cfg)
    env["HOME"] = str(profile_dir)
    env["USERPROFILE"] = str(profile_dir)

    ver_out = subprocess.run([binary, "--version"], capture_output=True, text=True, timeout=cli_ver_timeout, creationflags=0x08000000)
    cli_version = ver_out.stdout.strip().splitlines()[0] if ver_out.stdout.strip() else None

    log_line(f"[FASE] Ejecutando Antigravity nativo ({model})...")
    proc = subprocess.Popen(
        cmd,
        cwd=str(work_dir),
        env=env,
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
        encoding="utf-8",
        errors="replace",
        creationflags=0x08000000,
    )
    assert proc.stdout is not None and proc.stderr is not None

    loaded_map = {s.lower(): s for s in skills_loaded}
    activated: list[str] = []
    activated_seen: set[str] = set()
    app_root = _runner_app_root()
    data_dir = resolve_data_dir()
    violations = integrity_violations if integrity_violations is not None else []
    violation_seen: set[str] = set()
    audit_seen: set[str] = set()
    audit_warnings: list[str] = []
    seen_ag_steps: set[str] = set()
    step_num = 0
    result_obj: dict | None = None
    error_lines: list[str] = []

    def handle_ag_line(raw_line: str) -> None:
        nonlocal step_num, result_obj
        line = raw_line.strip()
        if not line:
            return
        if not line.startswith("{"):
            detect_activated_skills(line, loaded_map, activated_seen, activated)
            return
        try:
            ev = json.loads(line)
        except json.JSONDecodeError:
            return
        if not isinstance(ev, dict):
            return

        kind = ev.get("event") or ev.get("type") or ""
        if kind == "step_update":
            step = ev.get("step_update") or {}
            st = step.get("step_type", "")
            tool_name = step.get("tool_name") or (step.get("tool_info") or {}).get("name")
            if tool_name:
                tool_info = step.get("tool_info") or {}
                tool_params = json.dumps(tool_info.get("parameters") or tool_info, ensure_ascii=False)
                detect_activated_skills(tool_params, loaded_map, activated_seen, activated)
                tool_payload = json.dumps(tool_info, ensure_ascii=False)
                detect_integrity_violations(
                    tool_payload,
                    work_dir=work_dir,
                    app_root=app_root,
                    data_dir=data_dir,
                    seen=violation_seen,
                    violations=violations,
                    audit_seen=audit_seen,
                    audit_warnings=audit_warnings,
                )
                step_key = step.get("step_index") or step.get("id") or step.get("tool_call_id") or step.get("call_id")
                key_str = f"{step_key}:{tool_name}" if step_key is not None else None
                if key_str is None or key_str not in seen_ag_steps:
                    if key_str is not None:
                        seen_ag_steps.add(key_str)
                    step_num += 1
                    log_line(f"[PASO {step_num}] Herramienta: {tool_name}")
            elif st in {"agent_response", "finish"} and step.get("state") == "DONE":
                log_line(f"[PASO] {st}")
        elif kind == "result":
            result_obj = ev.get("result") if isinstance(ev.get("result"), dict) else ev
        elif "status" in ev and "usage" in ev and result_obj is None:
            result_obj = ev

    try:
        rc, stderr_lines = stream_process_with_timeout(proc, timeout_sec, "Antigravity", handle_ag_line, should_pause=should_pause)
    except TimeoutError as exc:
        rc = 124
        stderr_lines = []
        msg = str(exc)
        error_lines.append(msg)
        log_line(f"[TIMEOUT] {msg} Evaluando código parcial en disco...")
    if stderr_lines and rc not in {0, 124}:
        for l in stderr_lines[-6:]:
            error_lines.append(l)
            log_line(f"[stderr] {l}")

    if result_obj and result_obj.get("status") not in {None, "SUCCESS"}:
        error_lines.append(f"Antigravity terminó con estado {result_obj.get('status')}")

    usage = extract_antigravity_usage_dict(
        result_obj,
        cli_version=cli_version,
        mode="Agéntico",
        skills_loaded=skills_loaded,
        skills_activated=activated,
        min_calls=step_num,
    )
    return rc, usage, "\n".join(error_lines)


def _claude_command(binary: str, args: list[str]) -> list[str]:
    if os.name == "nt" and binary.lower().endswith((".cmd", ".bat")):
        comspec = os.environ.get("ComSpec") or "cmd.exe"
        return [comspec, "/d", "/s", "/c", binary, *args]
    return [binary, *args]


def run_claude_native(
    *,
    binary: str,
    model: str,
    effort: str,
    prompt: str,
    work_dir: Path,
    skills_loaded: list[str],
    timeout_sec: int,
    integrity_violations: list[str] | None = None,
    should_pause=None,
) -> tuple[int, dict, str]:
    bm_cfg = load_app_config()["benchmarks"]
    cli_ver_timeout = int(bm_cfg.get("cliVersionTimeoutSeconds") or 15)

    cli_args = [
        "-p", prompt,
        "--output-format", "stream-json",
        "--verbose",
        "--model", model,
        "--dangerously-skip-permissions",
        "--disallowedTools", "WebFetch,WebSearch",
    ]
    if effort and effort not in {"default", "unspecified"}:
        cli_args.extend(["--effort", effort])

    env = dict(os.environ)
    _strip_sensitive_agent_env(env, bm_cfg)

    cli_version = None
    try:
        ver_out = subprocess.run(
            _claude_command(binary, ["--version"]),
            capture_output=True,
            text=True,
            timeout=cli_ver_timeout,
            creationflags=0x08000000,
        )
        if ver_out.stdout.strip():
            cli_version = ver_out.stdout.strip().splitlines()[0]
    except Exception:
        pass

    log_line(f"[FASE] Ejecutando Claude Code nativo ({model} · {effort})...")
    proc = subprocess.Popen(
        _claude_command(binary, cli_args),
        cwd=str(work_dir),
        env=env,
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
        encoding="utf-8",
        errors="replace",
        creationflags=0x08000000,
    )
    assert proc.stdout is not None and proc.stderr is not None

    loaded_map = {s.lower(): s for s in skills_loaded}
    activated: list[str] = []
    activated_seen: set[str] = set()
    app_root = _runner_app_root()
    data_dir = resolve_data_dir()
    violations = integrity_violations if integrity_violations is not None else []
    violation_seen: set[str] = set()
    audit_seen: set[str] = set()
    audit_warnings: list[str] = []
    error_lines: list[str] = []

    step_num = 0
    seen_tool_ids: set[str] = set()
    msg_usage: dict[str, dict[str, int]] = {}
    result_usage: dict | None = None
    result_turns = 0

    def handle_claude_line(raw_line: str) -> None:
        nonlocal step_num, result_usage, result_turns
        line = raw_line.strip()
        if not line:
            return
        if not line.startswith("{"):
            detect_activated_skills(line, loaded_map, activated_seen, activated)
            return
        try:
            ev = json.loads(line)
        except json.JSONDecodeError:
            return
        if not isinstance(ev, dict):
            return

        kind = ev.get("type") or ""
        if kind == "assistant":
            msg = ev.get("message") if isinstance(ev.get("message"), dict) else {}
            content = msg.get("content")
            if isinstance(content, list):
                for block in content:
                    if not isinstance(block, dict):
                        continue
                    if block.get("type") == "tool_use":
                        tool_name = str(block.get("name") or "tool")
                        tool_id = str(block.get("id") or f"{step_num}:{tool_name}")
                        tool_input = json.dumps(block.get("input") or {}, ensure_ascii=False)
                        detect_activated_skills(tool_input, loaded_map, activated_seen, activated)
                        detect_integrity_violations(
                            tool_input,
                            work_dir=work_dir,
                            app_root=app_root,
                            data_dir=data_dir,
                            seen=violation_seen,
                            violations=violations,
                            audit_seen=audit_seen,
                            audit_warnings=audit_warnings,
                        )
                        if tool_id not in seen_tool_ids:
                            seen_tool_ids.add(tool_id)
                            step_num += 1
                            log_line(f"[PASO {step_num}] Herramienta: {tool_name}")
            usage_obj = msg.get("usage")
            if isinstance(usage_obj, dict):
                mid = str(msg.get("id") or f"msg-{len(msg_usage) + 1}")
                rec = {
                    "input": int(usage_obj.get("input_tokens") or 0),
                    "cache_read": int(usage_obj.get("cache_read_input_tokens") or 0),
                    "cache_write": int(usage_obj.get("cache_creation_input_tokens") or 0),
                    "output": int(usage_obj.get("output_tokens") or 0),
                }
                prev = msg_usage.get(mid)
                if prev is None or sum(rec.values()) >= sum(prev.values()):
                    msg_usage[mid] = rec
        elif kind == "result":
            if isinstance(ev.get("usage"), dict):
                result_usage = ev["usage"]
            if isinstance(ev.get("num_turns"), int):
                result_turns = ev["num_turns"]
            if ev.get("is_error") and ev.get("result"):
                error_lines.append(str(ev["result"])[:240])

    try:
        rc, stderr_lines = stream_process_with_timeout(proc, timeout_sec, "Claude Code", handle_claude_line, should_pause=should_pause)
    except TimeoutError as exc:
        rc = 124
        stderr_lines = []
        msg = str(exc)
        error_lines.append(msg)
        log_line(f"[TIMEOUT] {msg} Evaluando código parcial en disco...")
    if stderr_lines and rc not in {0, 124}:
        for l in stderr_lines[-6:]:
            error_lines.append(l)
            log_line(f"[stderr] {l}")

    if msg_usage:
        in_tok = sum(u["input"] for u in msg_usage.values())
        cache_r = sum(u["cache_read"] for u in msg_usage.values())
        cache_w = sum(u["cache_write"] for u in msg_usage.values())
        out_tok = sum(u["output"] for u in msg_usage.values())
        calls = max(len(msg_usage), result_turns, step_num)
    elif result_usage:
        in_tok = int(result_usage.get("input_tokens") or 0)
        cache_r = int(result_usage.get("cache_read_input_tokens") or 0)
        cache_w = int(result_usage.get("cache_creation_input_tokens") or 0)
        out_tok = int(result_usage.get("output_tokens") or 0)
        calls = max(result_turns, step_num, 1)
    else:
        in_tok = cache_r = cache_w = out_tok = 0
        calls = max(result_turns, step_num)

    usage = normalize_usage_summary(
        calls=calls,
        input_tokens=in_tok,
        cached_input_tokens=cache_r,
        cache_write_input_tokens=cache_w,
        output_tokens=out_tok,
        total_tokens=in_tok + cache_r + cache_w + out_tok,
        inclusive_input=False,
        cli_version=cli_version,
        mode="Agéntico",
        skills_loaded=skills_loaded,
        skills_activated=activated,
    )
    return rc, usage, "\n".join(error_lines)


def main() -> int:
    default_timeout = int(load_app_config()["benchmarks"].get("nativeAgentTimeoutSeconds") or 3600)
    parser = argparse.ArgumentParser()
    parser.add_argument("--provider", required=True, choices=["codex", "antigravity", "claude"])
    parser.add_argument("--binary", required=True)
    parser.add_argument("--model", required=True)
    parser.add_argument("--effort", default="default")
    parser.add_argument("--task", default="")
    parser.add_argument("--custom-prompt-file", default="")
    parser.add_argument("--base-dir", default="")
    parser.add_argument("--eval-dir", default="")
    parser.add_argument("--eval-cmd", default="")
    parser.add_argument("--eval-mode", default="auto", choices=["auto", "visual"])
    parser.add_argument("--skills-bundle", default="")
    parser.add_argument("--nonce", required=True)
    parser.add_argument("--auth-json", default="")
    parser.add_argument("--artifacts-dir", default="")
    parser.add_argument("--timeout", type=int, default=default_timeout)
    parser.add_argument("--pause-flag", default="")
    parser.add_argument("--result-out", required=True)
    parser.add_argument("--log-out", default="")
    args = parser.parse_args()
    if not args.log_out:
        return run_attempt(args)

    log_path = Path(args.log_out)
    log_path.parent.mkdir(parents=True, exist_ok=True)
    handler = logging.FileHandler(log_path, encoding="utf-8")
    handler.setFormatter(logging.Formatter("[%(asctime)s] %(message)s", datefmt="%H:%M:%S"))
    RUN_LOG.addHandler(handler)
    try:
        return run_attempt(args)
    finally:
        RUN_LOG.removeHandler(handler)
        handler.close()


def run_attempt(args: argparse.Namespace) -> int:
    result_path = Path(args.result_out)
    result_path.parent.mkdir(parents=True, exist_ok=True)
    started = time.monotonic()

    work_parent = resolve_benchmark_work_dir()
    with inherited_run_dir(work_parent) as root:
        work_dir = root / "work"
        profile_dir = root / "profile"
        work_dir.mkdir()
        profile_dir.mkdir()

        try:
            log_line("[FASE] Preparando workspace temporal limpio...")
            native_task = None
            if args.task:
                native_task = stage_native_workspace(args.task, work_dir)
                base_prompt = native_task.prompt
                task_ref = native_task.digest
            else:
                prompt_file = Path(args.custom_prompt_file)
                if not prompt_file.is_file():
                    raise RuntimeError("Falta el archivo de prompt personalizado.")
                base_prompt = prompt_file.read_text(encoding="utf-8").strip()
                if not base_prompt:
                    raise RuntimeError("El prompt personalizado no puede estar vacío.")
                if args.base_dir:
                    base_path = Path(args.base_dir)
                    if not base_path.is_dir():
                        raise RuntimeError(f"No existe la carpeta base: {args.base_dir}")
                    copy_tree_clean(base_path, work_dir)
                task_ref = "sha256:" + hashlib.sha256(base_prompt.encode("utf-8")).hexdigest()

            skills_bundle = Path(args.skills_bundle) if args.skills_bundle else None
            skills_loaded = stage_skills_into_workspace(skills_bundle, profile_dir, work_dir, args.provider)
            if skills_loaded:
                log_line(f"[FASE] {len(skills_loaded)} skills inyectadas en el perfil aislado.")

            skills_note = (
                "\n\nNote: Optional workflow skills are installed in `.agents/skills/` inside this workspace. "
                "Read and apply only skills that are directly relevant to solving and verifying this task."
                if skills_loaded
                else ""
            )
            active_prompt = f"[benchmark-run: {args.nonce}]\n\n{base_prompt}{skills_note}"
            pause_flag = Path(args.pause_flag) if getattr(args, "pause_flag", "") else None
            should_pause = (lambda: pause_flag.exists()) if pause_flag is not None else None

            def _merge_usage(acc: dict | None, part: dict | None) -> dict | None:
                if part is None:
                    return acc
                if acc is None:
                    return dict(part)
                merged = dict(acc)
                for key in (
                    "calls", "input_tokens", "cached_input_tokens", "cache_write_input_tokens",
                    "output_tokens", "reasoning_output_tokens", "total_tokens",
                ):
                    merged[key] = int(acc.get(key) or 0) + int(part.get(key) or 0)
                if merged.get("input_tokens", 0) > 0:
                    merged["cache_hit_rate_pct"] = round(
                        (merged.get("cached_input_tokens", 0) / merged["input_tokens"]) * 100.0, 1
                    )
                seen_act = list(acc.get("skills_activated") or [])
                for sk in part.get("skills_activated") or []:
                    if sk not in seen_act:
                        seen_act.append(sk)
                merged["skills_activated"] = seen_act
                return merged

            integrity_violations: list[str] = []
            active_elapsed = 0.0
            pause_count = 0
            combined_usage: dict | None = None
            rc = 0
            err_text = ""

            while True:
                if should_pause is not None and should_pause():
                    log_line("[PAUSA] Corrida en pausa antes de continuar. Esperando reanudación...")
                    while pause_flag is not None and pause_flag.exists():
                        time.sleep(0.4)
                    log_line("[PAUSA] Reanudando corrida sobre el workspace guardado...")

                seg_timeout = 0 if args.timeout <= 0 else max(30, int(args.timeout - active_elapsed))
                seg_start = time.monotonic()
                try:
                    if args.provider == "codex":
                        rc, seg_usage, err_text = run_codex_native(
                            binary=args.binary,
                            model=args.model,
                            effort=args.effort,
                            prompt=active_prompt,
                            work_dir=work_dir,
                            auth_json=Path(args.auth_json),
                            skills_loaded=skills_loaded,
                            timeout_sec=seg_timeout,
                            integrity_violations=integrity_violations,
                            should_pause=should_pause,
                        )
                    elif args.provider == "claude":
                        rc, seg_usage, err_text = run_claude_native(
                            binary=args.binary,
                            model=args.model,
                            effort=args.effort,
                            prompt=active_prompt,
                            work_dir=work_dir,
                            skills_loaded=skills_loaded,
                            timeout_sec=seg_timeout,
                            integrity_violations=integrity_violations,
                            should_pause=should_pause,
                        )
                    else:
                        rc, seg_usage, err_text = run_antigravity_native(
                            binary=args.binary,
                            model=args.model,
                            prompt=active_prompt,
                            work_dir=work_dir,
                            profile_dir=profile_dir,
                            skills_loaded=skills_loaded,
                            timeout_sec=seg_timeout,
                            integrity_violations=integrity_violations,
                            should_pause=should_pause,
                        )
                    active_elapsed += max(0.0, time.monotonic() - seg_start)
                    combined_usage = _merge_usage(combined_usage, seg_usage)
                    break
                except PauseRequestedError:
                    active_elapsed += max(0.0, time.monotonic() - seg_start)
                    pause_count += 1
                    log_line(
                        f"[PAUSA] Corrida pausada (#{pause_count}) · archivos en disco preservados. Esperando reanudación..."
                    )
                    while pause_flag is not None and pause_flag.exists():
                        time.sleep(0.4)
                    log_line(f"[PAUSA] Reanudando corrida (#{pause_count}) desde el estado guardado en disco...")
                    active_prompt = (
                        f"[benchmark-run: {args.nonce} · resume #{pause_count}]\n\n"
                        "You were paused mid-task. All files you already created or edited remain intact in this workspace. "
                        "Inspect the existing files in the workspace and continue directly from where you left off "
                        f"until the original task is fully complete:\n\n{base_prompt}{skills_note}"
                    )

            usage = combined_usage or {}
            duration_ms = int(active_elapsed * 1000)

            entry_file = None
            saved_artifacts = None
            if args.artifacts_dir:
                entry_file = save_artifacts(work_dir, Path(args.artifacts_dir))
                saved_artifacts = args.artifacts_dir

            timed_out = rc == 124
            if rc != 0 and not timed_out:
                payload = {
                    "status": "error",
                    "error": err_text or f"El CLI terminó con código {rc}.",
                    "passed": None,
                    "tests_passed": None,
                    "tests_total": None,
                    "failed_tests": [],
                    "eval_summary": f"Error de ejecución ({rc})",
                    "duration_ms": duration_ms,
                    "task_ref": task_ref,
                    "method": "Nativo · error",
                    "artifacts_dir": saved_artifacts,
                    "entry_file": entry_file,
                    "usage": usage,
                }
                write_result(result_path, payload)
                return rc

            if integrity_violations:
                detail = "; ".join(integrity_violations[:5])
                log_line(f"[INTEGRIDAD] Corrida invalidada por violación de aislamiento: {detail}")
                eval_res = {
                    "passed": False,
                    "tests_passed": 0,
                    "tests_total": None,
                    "passed_tests": [],
                    "failed_tests": [f"integrity: {v}" for v in integrity_violations[:10]],
                    "eval_summary": f"Invalidado · violación de aislamiento ({len(integrity_violations)})",
                    "eval_hint": detail[:240],
                    "eval_output": "",
                    "method": "Nativo · integridad",
                }
            else:
                eval_res = evaluate_attempt(
                    native_task=native_task,
                    work_dir=work_dir,
                    eval_mode=args.eval_mode,
                    eval_dir=args.eval_dir,
                    eval_cmd=args.eval_cmd,
                    entry_file=entry_file,
                )
                if timed_out:
                    limit_min = max(1, round(args.timeout / 60))
                    base_method = "Nativo" if native_task is not None else "Personalizado"
                    eval_res = {
                        **eval_res,
                        "passed": False,
                        "method": f"{base_method} · tiempo agotado",
                        "eval_summary": f"Tiempo agotado ({limit_min} min) · {eval_res.get('eval_summary') or 'sin completar'}",
                    }
                if pause_count > 0:
                    eval_res = {
                        **eval_res,
                        "method": f"{eval_res.get('method') or 'Nativo'} · reanudada",
                    }
            if saved_artifacts and eval_res.get("eval_output"):
                try:
                    (Path(saved_artifacts) / "eval-output.txt").write_text(
                        str(eval_res["eval_output"]),
                        encoding="utf-8",
                    )
                except OSError:
                    pass
            payload = {
                "status": "timeout" if timed_out else "ok",
                "timed_out": timed_out,
                "resumed_from_pause": pause_count > 0,
                "error": err_text if timed_out else None,
                **eval_res,
                "duration_ms": duration_ms,
                "task_ref": task_ref,
                "artifacts_dir": saved_artifacts,
                "entry_file": entry_file,
                "usage": usage,
            }
            write_result(result_path, payload)
            return 0
        except Exception as exc:
            duration_ms = int((time.monotonic() - started) * 1000)
            log_line(f"[ERROR] {exc}")
            payload = {
                "status": "error",
                "error": str(exc),
                "passed": None,
                "tests_passed": None,
                "tests_total": None,
                "failed_tests": [],
                "eval_summary": str(exc),
                "duration_ms": duration_ms,
                "task_ref": None,
                "method": "Nativo · error",
                "artifacts_dir": None,
                "entry_file": None,
                "usage": None,
            }
            write_result(result_path, payload)
            return 1


if __name__ == "__main__":
    raise SystemExit(main())
