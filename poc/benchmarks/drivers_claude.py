"""Native CLI benchmark driver for Anthropic Claude Code (`claude -p`)."""

from __future__ import annotations

import json
import os
from pathlib import Path

from .config import load_app_config
from .env_setup import explicit_effort, native_agent_env, probe_cli_version
from .native_stream import NativeStream
from .process_io import log_line
from .usage import normalize_usage_summary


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
    if explicit_effort(effort):
        cli_args.extend(["--effort", effort])

    env = native_agent_env(bm_cfg, cache_dir, python_bin=python_bin, node_bin=node_bin)

    cli_version = cli_version_hint or probe_cli_version(_claude_command(binary, ["--version"]), timeout_sec=cli_ver_timeout)

    log_line(f"[FASE] Ejecutando Claude Code nativo ({model} · {effort})...")
    stream = NativeStream(
        work_dir, skills_loaded, integrity_violations=integrity_violations,
        audit_warnings=audit_warnings, unexpected_skills=unexpected_skills,
    )
    step_num = 0
    seen_tool_ids: set[str] = set()
    msg_usage: dict[str, dict[str, int]] = {}
    result_usage: dict | None = None
    result_turns = 0

    def on_event(ev: dict) -> None:
        nonlocal step_num, result_usage, result_turns
        kind = ev.get("type") or ""
        if kind == "assistant":
            msg = ev.get("message") if isinstance(ev.get("message"), dict) else {}
            content = msg.get("content")
            for block in content if isinstance(content, list) else ():
                if not isinstance(block, dict) or block.get("type") != "tool_use":
                    continue
                tool_name = str(block.get("name") or "tool")
                tool_id = str(block.get("id") or f"{step_num}:{tool_name}")
                tool_input = json.dumps(block.get("input") or {}, ensure_ascii=False)
                stream.inspect_skills(tool_input, tool_name=tool_name)
                stream.inspect_integrity(tool_input)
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
                stream.errors.append(str(ev["result"])[:240])
            elif final_text_out is not None and isinstance(ev.get("result"), str) and ev["result"].strip():
                final_text_out.append(ev["result"].strip())

    rc = stream.run(
        "Claude Code", _claude_command(binary, cli_args), env=env, timeout_sec=timeout_sec,
        on_event=on_event, should_pause=should_pause,
    )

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
        skills_activated=stream.activated,
    )
    return rc, usage, "\n".join(stream.errors)
