"""Native CLI benchmark driver for OpenAI Codex (`codex exec`)."""

from __future__ import annotations

import json
import os
from pathlib import Path
import subprocess

from .config import load_app_config, resolve_codex_home, resolve_data_dir
from .env_setup import (
    _runner_app_root,
    _strip_sensitive_agent_env,
    build_codex_disabled_skills_override,
    configure_isolated_tool_caches,
    detect_codex_windows_sandbox,
    discover_codex_host_skill_paths,
    prepend_runtime_paths,
    probe_cli_version,
)
from .isolation import accumulate_codex_usage_event, normalize_usage_summary
from .process_io import (
    detect_activated_skills,
    detect_integrity_violations,
    detect_unexpected_skill_reads,
    log_line,
    stream_process_with_timeout,
)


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
    cache_dir: Path | None = None,
    python_bin: str | None = None,
    node_bin: str | None = None,
    cli_version_hint: str | None = None,
    host_skills_cache_file: Path | None = None,
    integrity_violations: list[str] | None = None,
    audit_warnings: list[str] | None = None,
    unexpected_skills: list[str] | None = None,
    should_pause=None,
    final_text_out: list[str] | None = None,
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
    host_skill_paths = discover_codex_host_skill_paths(
        binary,
        work_dir,
        real_codex_home,
        cache_file=host_skills_cache_file,
    )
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
    if cache_dir is not None:
        cmd.extend(["--add-dir", str(cache_dir.resolve())])
    if effort and effort not in {"default", "unspecified"}:
        cmd.extend(["-c", f"model_reasoning_effort={effort}"])
    cmd.append("-")

    env = dict(os.environ)
    _strip_sensitive_agent_env(env, bm_cfg)
    if cache_dir is not None:
        configure_isolated_tool_caches(env, cache_dir)
    prepend_runtime_paths(env, python_bin=python_bin, node_bin=node_bin)
    env[codex_home_var] = str(real_codex_home)

    cli_version = cli_version_hint or probe_cli_version([binary, "--version"], timeout_sec=cli_ver_timeout)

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
    unexpected_skills_list = unexpected_skills if unexpected_skills is not None else []
    unexpected_seen: set[str] = set(s.lower() for s in unexpected_skills_list)
    app_root = _runner_app_root()
    data_dir = resolve_data_dir()
    violations = integrity_violations if integrity_violations is not None else []
    violation_seen: set[str] = set(v.lower() for v in violations)
    audit_warnings_list = audit_warnings if audit_warnings is not None else []
    audit_seen: set[str] = set(audit_warnings_list)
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
            detect_unexpected_skill_reads(line, loaded_map, unexpected_seen, unexpected_skills_list)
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
                    detect_unexpected_skill_reads(full_cmd, loaded_map, unexpected_seen, unexpected_skills_list)
                    detect_integrity_violations(
                        full_cmd,
                        work_dir=work_dir,
                        app_root=app_root,
                        data_dir=data_dir,
                        seen=violation_seen,
                        violations=violations,
                        audit_seen=audit_seen,
                        audit_warnings=audit_warnings_list,
                    )
                    cmd_str = full_cmd[:110]
                    log_line(f"[PASO {step_num}] Comando: {cmd_str}")
                elif itype == "file_change":
                    log_line(f"[PASO {step_num}] Editando archivos...")
                else:
                    mcp_args = json.dumps(item.get("arguments") or item.get("input") or {}, ensure_ascii=False)
                    detect_activated_skills(mcp_args, loaded_map, activated_seen, activated)
                    detect_unexpected_skill_reads(mcp_args, loaded_map, unexpected_seen, unexpected_skills_list)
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
                detect_unexpected_skill_reads(cmd_done, loaded_map, unexpected_seen, unexpected_skills_list)
                detect_integrity_violations(
                    cmd_done,
                    work_dir=work_dir,
                    app_root=app_root,
                    data_dir=data_dir,
                    seen=violation_seen,
                    violations=violations,
                    audit_seen=audit_seen,
                    audit_warnings=audit_warnings_list,
                )
            elif itype == "agent_message":
                full_text = str(item.get("text") or "").strip()
                if full_text:
                    if final_text_out is not None:
                        final_text_out.append(full_text)
                    txt = full_text.splitlines()[0][:140]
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
