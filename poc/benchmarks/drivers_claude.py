"""Native CLI benchmark driver for Anthropic Claude Code (`claude -p`)."""

from __future__ import annotations

import json
import os
from pathlib import Path
import subprocess

from .config import load_app_config, resolve_data_dir
from .env_setup import (
    _runner_app_root,
    _strip_sensitive_agent_env,
    configure_isolated_tool_caches,
    prepend_runtime_paths,
    probe_cli_version,
)
from .isolation import normalize_usage_summary
from .process_io import (
    detect_activated_skills,
    detect_integrity_violations,
    detect_unexpected_skill_reads,
    log_line,
    stream_process_with_timeout,
)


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
    cache_dir: Path | None = None,
    python_bin: str | None = None,
    node_bin: str | None = None,
    cli_version_hint: str | None = None,
    integrity_violations: list[str] | None = None,
    audit_warnings: list[str] | None = None,
    unexpected_skills: list[str] | None = None,
    should_pause=None,
    isolated_lab: bool = False,
    final_text_out: list[str] | None = None,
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
    if isolated_lab:
        cli_args.extend(["--no-session-persistence", "--strict-mcp-config", "--setting-sources", "project"])
    if not skills_loaded:
        cli_args.append("--disable-slash-commands")
    if effort and effort not in {"default", "unspecified"}:
        cli_args.extend(["--effort", effort])

    env = dict(os.environ)
    _strip_sensitive_agent_env(env, bm_cfg)
    if cache_dir is not None:
        configure_isolated_tool_caches(env, cache_dir)
    prepend_runtime_paths(env, python_bin=python_bin, node_bin=node_bin)

    cli_version = cli_version_hint or probe_cli_version(_claude_command(binary, ["--version"]), timeout_sec=cli_ver_timeout)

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
    unexpected_skills_list = unexpected_skills if unexpected_skills is not None else []
    unexpected_seen: set[str] = set(s.lower() for s in unexpected_skills_list)
    app_root = _runner_app_root()
    data_dir = resolve_data_dir()
    violations = integrity_violations if integrity_violations is not None else []
    violation_seen: set[str] = set(v.lower() for v in violations)
    audit_warnings_list = audit_warnings if audit_warnings is not None else []
    audit_seen: set[str] = set(audit_warnings_list)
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
            detect_unexpected_skill_reads(line, loaded_map, unexpected_seen, unexpected_skills_list)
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
                        detect_activated_skills(tool_input, loaded_map, activated_seen, activated, tool_name=tool_name)
                        detect_unexpected_skill_reads(tool_input, loaded_map, unexpected_seen, unexpected_skills_list)
                        detect_integrity_violations(
                            tool_input,
                            work_dir=work_dir,
                            app_root=app_root,
                            data_dir=data_dir,
                            seen=violation_seen,
                            violations=violations,
                            audit_seen=audit_seen,
                            audit_warnings=audit_warnings_list,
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
            elif final_text_out is not None and isinstance(ev.get("result"), str) and ev["result"].strip():
                final_text_out.append(ev["result"].strip())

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
