"""Native CLI benchmark driver for Google Antigravity (`agy`)."""

from __future__ import annotations

import json
from pathlib import Path

from .config import load_app_config
from .env_setup import native_agent_env, probe_cli_version
from .native_stream import NativeStream
from .process_io import log_line
from .usage import extract_antigravity_usage_dict


def run_antigravity_native(
    *,
    binary: str,
    model: str,
    prompt: str,
    work_dir: Path,
    profile_dir: Path,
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
    conversation=None,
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
        *(["--input-format", "stream-json"] if isolated_lab else ["-p", prompt]),
        "--model", model,
        "--sandbox",
        "--dangerously-skip-permissions",
        "--settings", str(settings_path),
        "--output-format", "stream-json",
        "--print-timeout", "0s" if timeout_sec == 0 else f"{max(60, timeout_sec - 30)}s",
    ]
    if not skills_loaded:
        cmd.append("--disable-slash-commands")

    env = native_agent_env(bm_cfg, cache_dir, python_bin=python_bin, node_bin=node_bin, isolated_lab=isolated_lab)
    env["HOME"] = str(profile_dir)
    env["USERPROFILE"] = str(profile_dir)

    cli_version = cli_version_hint or probe_cli_version([binary, "--version"], timeout_sec=cli_ver_timeout)

    log_line(f"[FASE] Ejecutando Antigravity nativo ({model})...")
    stream = NativeStream(
        work_dir, skills_loaded, integrity_violations=integrity_violations,
        audit_warnings=audit_warnings, unexpected_skills=unexpected_skills,
        conversation=conversation if isolated_lab else None,
    )
    seen_ag_steps: set[str] = set()
    step_num = 0
    result_obj: dict | None = None

    def on_event(ev: dict) -> None:
        nonlocal step_num, result_obj
        kind = ev.get("event") or ev.get("type") or ""
        if kind == "step_update":
            step = ev.get("step_update") or {}
            st = step.get("step_type", "")
            tool_name = step.get("tool_name") or (step.get("tool_info") or {}).get("name")
            if tool_name:
                tool_info = step.get("tool_info") or {}
                tool_payload = json.dumps(tool_info, ensure_ascii=False)
                params = tool_info.get("parameters")
                tool_params = json.dumps(params, ensure_ascii=False) if params else tool_payload
                stream.inspect_skills(tool_params, tool_name=str(tool_name))
                stream.inspect_integrity(tool_payload)
                step_key = step.get("step_index")
                if step_key is None:
                    step_key = step.get("id") or step.get("tool_call_id") or step.get("call_id")
                key_str = f"{step_key}:{tool_name}" if step_key is not None else None
                if key_str is None or key_str not in seen_ag_steps:
                    if key_str is not None:
                        seen_ag_steps.add(key_str)
                    step_num += 1
                    stream.publish("tool", str(tool_name))
                    log_line(f"[PASO {step_num}] Herramienta: {tool_name}")
            elif st in {"agent_response", "finish"} and step.get("state") == "DONE":
                response = step.get("agent_response") or step
                if isinstance(response, dict):
                    response = response.get("text") or response.get("response") or response.get("content")
                stream.reply(response, final=st == "finish")
                log_line(f"[PASO] {st}")
        elif kind == "message":
            message = ev.get("message") if isinstance(ev.get("message"), dict) else ev
            if message.get("role") in {"assistant", "model"}:
                stream.reply(message.get("content") or message.get("text"))
        elif kind == "result":
            result_obj = ev.get("result") if isinstance(ev.get("result"), dict) else ev
            stream.reply(result_obj.get("response") or result_obj.get("text")
                         or result_obj.get("output") or result_obj.get("result"), final=True)
        elif "status" in ev and "usage" in ev and result_obj is None:
            result_obj = ev

    rc = stream.run(
        "Antigravity", cmd, env=env, timeout_sec=timeout_sec,
        on_event=on_event, should_pause=should_pause,
        stdin_text=json.dumps({"event": "user", "message": {"content": prompt}}) + "\n" if isolated_lab else None,
    )

    if final_text_out is not None and stream.last_reply:
        final_text_out.append(stream.last_reply)
    if result_obj and result_obj.get("status") not in {None, "SUCCESS"}:
        stream.errors.append(f"Antigravity terminó con estado {result_obj.get('status')}")
        rc = rc or 1

    usage = extract_antigravity_usage_dict(
        result_obj,
        cli_version=cli_version,
        mode="Agéntico",
        skills_loaded=skills_loaded,
        skills_activated=stream.activated,
        min_calls=step_num,
    )
    return rc, usage, "\n".join(stream.errors)
