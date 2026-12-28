"""Native CLI benchmark driver for OpenAI Codex (`codex exec`)."""

from __future__ import annotations

import json
from pathlib import Path

from .config import load_app_config, resolve_codex_home
from .env_setup import (
    build_codex_disabled_skills_override,
    detect_codex_windows_sandbox,
    discover_codex_host_skill_paths,
    explicit_effort,
    native_agent_env,
    probe_cli_version,
)
from .native_stream import NativeStream
from .process_io import log_line
from .usage import CodexUsage


def run_codex_native(
    *,
    binary: str,
    model: str,
    effort: str,
    prompt: str,
    work_dir: Path,
    auth_json: Path | None,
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
    isolated_lab: bool = False,
    final_text_out: list[str] | None = None,
    conversation=None,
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
    if explicit_effort(effort):
        cmd.extend(["-c", f"model_reasoning_effort={effort}"])
    cmd.append("-")

    env = native_agent_env(bm_cfg, cache_dir, python_bin=python_bin, node_bin=node_bin, isolated_lab=isolated_lab)
    env[codex_home_var] = str(real_codex_home)

    cli_version = cli_version_hint or probe_cli_version([binary, "--version"], timeout_sec=cli_ver_timeout)

    log_line(f"[FASE] Ejecutando Codex nativo ({model} · {effort or 'default'})...")
    stream = NativeStream(
        work_dir, skills_loaded, integrity_violations=integrity_violations,
        audit_warnings=audit_warnings, unexpected_skills=unexpected_skills,
        conversation=conversation if isolated_lab else None,
    )
    usage = CodexUsage()
    seen_items: set[str] = set()
    step_num = 0

    def on_event(ev: dict) -> None:
        nonlocal step_num
        ev_type = ev.get("type", "")
        if ev_type == "error":
            msg = ev.get("message") or str(ev)
            stream.errors.append(msg)
            log_line(f"[ERROR] {msg[:200]}")
        elif ev_type in ("item.started", "item.completed"):
            item = ev.get("item") or {}
            itype = item.get("type", "")
            item_id = str(item.get("id") or "")
            started = ev_type == "item.started"
            if itype in {"command_execution", "file_change", "mcp_tool_call"}:
                # A completion can be the only event for a step.
                if not item_id or item_id not in seen_items:
                    step_num += 1
                    stream.publish("tool", {"command_execution": "Terminal", "file_change": "Edición de archivos",
                                            "mcp_tool_call": "Herramienta MCP"}[itype])
                    if item_id:
                        seen_items.add(item_id)
            if itype == "command_execution":
                command = str(item.get("command") or "")
                stream.inspect_skills(command)
                stream.inspect_integrity(command)
                if started:
                    log_line(f"[PASO {step_num}] Comando: {command[:110]}")
            elif itype == "file_change":
                if started:
                    log_line(f"[PASO {step_num}] Editando archivos...")
                    return
                paths = [c.get("path", "") for c in item.get("changes") or [] if isinstance(c, dict)]
                if paths:
                    stream.inspect_integrity("\n".join(paths), warn=False)
                    log_line(f"[ARCHIVO] {', '.join(paths[:5])}")
            elif started and itype == "mcp_tool_call":
                stream.inspect_skills(json.dumps(item.get("arguments") or item.get("input") or {}, ensure_ascii=False))
                log_line(f"[PASO {step_num}] Herramienta: {item.get('name') or itype}")
            elif not started and itype == "agent_message":
                full_text = str(item.get("text") or "").strip()
                if full_text:
                    stream.reply(full_text)
                    if final_text_out is not None and not isolated_lab:
                        final_text_out.append(full_text)
                    log_line(f"[CODEX] {full_text.splitlines()[0][:140]}")
        else:
            counted = usage.add(ev)
            if counted is not None and ev_type == "turn.completed":
                log_line(
                    f"[TURNO {usage.calls}] tokens entrada={counted.get('input_tokens', 0)} "
                    f"(caché={counted.get('cached_input_tokens', 0)}) salida={counted.get('output_tokens', 0)}"
                )

    rc = stream.run(
        "Codex", cmd, env=env, timeout_sec=timeout_sec,
        on_event=on_event, should_pause=should_pause, stdin_text=prompt, preserve_newlines=isolated_lab,
    )
    if isolated_lab and final_text_out is not None and stream.last_reply:
        final_text_out.append(stream.last_reply)

    summary = usage.summary(
        min_calls=step_num, cli_version=cli_version, mode="Agéntico",
        skills_loaded=skills_loaded, skills_activated=stream.activated,
    )
    return rc, summary, "\n".join(stream.errors)
