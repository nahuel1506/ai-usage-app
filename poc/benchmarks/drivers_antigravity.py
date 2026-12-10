"""Native CLI benchmark driver for Google Antigravity (`agy`)."""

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
from .isolation import extract_antigravity_usage_dict
from .process_io import (
    detect_activated_skills,
    detect_integrity_violations,
    detect_unexpected_skill_reads,
    log_line,
    stream_process_with_timeout,
)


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
    final_text_out: list[str] | None = None,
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
    if cache_dir is not None:
        configure_isolated_tool_caches(env, cache_dir)
    prepend_runtime_paths(env, python_bin=python_bin, node_bin=node_bin)
    env["HOME"] = str(profile_dir)
    env["USERPROFILE"] = str(profile_dir)

    cli_version = cli_version_hint or probe_cli_version([binary, "--version"], timeout_sec=cli_ver_timeout)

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
    unexpected_skills_list = unexpected_skills if unexpected_skills is not None else []
    unexpected_seen: set[str] = set(s.lower() for s in unexpected_skills_list)
    app_root = _runner_app_root()
    data_dir = resolve_data_dir()
    violations = integrity_violations if integrity_violations is not None else []
    violation_seen: set[str] = set(v.lower() for v in violations)
    audit_warnings_list = audit_warnings if audit_warnings is not None else []
    audit_seen: set[str] = set(audit_warnings_list)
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
            detect_unexpected_skill_reads(line, loaded_map, unexpected_seen, unexpected_skills_list)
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
                detect_activated_skills(tool_params, loaded_map, activated_seen, activated, tool_name=str(tool_name))
                detect_unexpected_skill_reads(tool_params, loaded_map, unexpected_seen, unexpected_skills_list)
                tool_payload = json.dumps(tool_info, ensure_ascii=False)
                detect_integrity_violations(
                    tool_payload,
                    work_dir=work_dir,
                    app_root=app_root,
                    data_dir=data_dir,
                    seen=violation_seen,
                    violations=violations,
                    audit_seen=audit_seen,
                    audit_warnings=audit_warnings_list,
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
            if final_text_out is not None and isinstance(result_obj, dict):
                txt = result_obj.get("response") or result_obj.get("text") or result_obj.get("output")
                if isinstance(txt, str) and txt.strip():
                    final_text_out.append(txt.strip())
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
