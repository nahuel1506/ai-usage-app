"""Unified native-harness benchmark orchestrator for Codex, Antigravity, and Claude Code.

Coordinates workspace isolation, skill staging, per-provider CLI drivers, pause/resume,
hidden evaluation, and artifact export. Provider-specific CLI drivers live in
`drivers_codex.py`, `drivers_antigravity.py`, `drivers_claude.py`, and shared environment
setup lives in `env_setup.py`.
"""

from __future__ import annotations

import argparse
from contextlib import ExitStack
import hashlib
import json
import logging
import os
from pathlib import Path
import shutil
import sys
import time

from .config import load_app_config, resolve_benchmark_work_dir
from .drivers_antigravity import run_antigravity_native
from .drivers_claude import _claude_command, run_claude_native
from .drivers_codex import run_codex_native
from .env_setup import (
    _preflight_runtime,
    _runner_app_root,
    _strip_sensitive_agent_env,
    build_codex_disabled_skills_override,
    configure_isolated_tool_caches,
    detect_codex_windows_sandbox,
    discover_codex_host_skill_paths,
    prepend_runtime_paths,
    probe_cli_version,
    scan_codex_host_skill_paths,
)
from .evaluators import evaluate_attempt, extract_eval_error_snippet, parse_test_output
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
    "_claude_command",
    "_preflight_runtime",
    "_runner_app_root",
    "_strip_sensitive_agent_env",
    "build_codex_disabled_skills_override",
    "configure_isolated_tool_caches",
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
    "os",
    "parse_test_output",
    "prepend_runtime_paths",
    "probe_cli_version",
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


def main() -> int:
    config = load_app_config()["benchmarks"]
    if len(sys.argv) == 4 and sys.argv[1] == "--prepare-hard51":
        from . import hard51
        try:
            hard51.stage(hard51.catalog()[sys.argv[2]], Path(sys.argv[3]))
        except (KeyError, RuntimeError, ValueError, OSError) as exc:
            print(f"HARD-51: {exc}")
            return 1
        return 0
    if sys.argv[1:] == ["--task-digests"]:
        # Use exactly the inputs used by stage_native_workspace and isolation.prepare_task.
        digests = {f"native/{key}": task.digest for key, task in NATIVE_TASKS.items()}
        from . import hard51
        if hard51.MANIFEST.is_file():
            digests.update({f"native/{key}": hard51.digest(task) for key, task in hard51.catalog().items()})
        digests.update({f"terminal/{key}": f"sha256:{digest}" for key, digest in config["harborTaskDigests"].items()})
        print(json.dumps(digests))
        return 0

    default_timeout = int(config.get("nativeAgentTimeoutSeconds") or 3600)
    parser = argparse.ArgumentParser()
    parser.add_argument("--provider", required=True, choices=["codex", "antigravity", "claude"])
    parser.add_argument("--binary", required=True)
    parser.add_argument("--model", required=True)
    parser.add_argument("--effort", default="default")
    parser.add_argument("--task", default="")
    parser.add_argument("--hard51-dir", default="", help=argparse.SUPPRESS)
    parser.add_argument("--custom-prompt-file", default="")
    parser.add_argument("--base-dir", help=argparse.SUPPRESS)
    parser.add_argument("--eval-dir", default="")
    parser.add_argument("--eval-cmd", default="")
    parser.add_argument("--eval-mode", default="auto", choices=["auto", "visual"])
    parser.add_argument("--skills-bundle", default="")
    parser.add_argument("--nonce", required=True)
    parser.add_argument("--auth-json", default="")
    parser.add_argument("--artifacts-dir", default="")
    parser.add_argument("--timeout", type=int, default=default_timeout)
    parser.add_argument("--pause-flag", default="")
    parser.add_argument("--python-bin", default="")
    parser.add_argument("--node-bin", default="")
    parser.add_argument("--cli-version", default="")
    parser.add_argument("--codex-host-skills-cache", default="")
    parser.add_argument("--result-out", required=True)
    parser.add_argument("--log-out", default="")
    args = parser.parse_args()
    if args.base_dir is not None:
        parser.error("Para usar una carpeta de proyecto, creá un experimento en Laboratorio.")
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
        if args.artifacts_dir and log_path.is_file():
            art_dir = Path(args.artifacts_dir)
            if art_dir.is_dir():
                try:
                    shutil.copy2(log_path, art_dir / "run.log")
                except OSError:
                    pass


def run_attempt(args: argparse.Namespace) -> int:
    result_path = Path(args.result_out)
    result_path.parent.mkdir(parents=True, exist_ok=True)
    started = time.monotonic()

    work_parent = resolve_benchmark_work_dir()
    with ExitStack() as stack:
        root = stack.enter_context(inherited_run_dir(work_parent))
        work_dir = root / "work"
        work_dir.mkdir()
        # Keep Antigravity's ephemeral profile and isolated tool caches in separate non-sibling dirs outside `work/`.
        profile_dir = stack.enter_context(inherited_run_dir(work_parent)) if args.provider == "antigravity" else work_dir
        cache_dir = stack.enter_context(inherited_run_dir(work_parent))

        try:
            log_line("[FASE] Preparando workspace temporal limpio...")
            native_task = None
            python_bin = (getattr(args, "python_bin", "") or "").strip() or None
            node_bin = (getattr(args, "node_bin", "") or "").strip() or None
            cli_version_hint = (getattr(args, "cli_version", "") or "").strip() or None
            host_skills_cache_raw = (getattr(args, "codex_host_skills_cache", "") or "").strip()
            host_skills_cache_file = Path(host_skills_cache_raw) if host_skills_cache_raw else None

            if args.task.startswith("hard51-"):
                from . import hard51
                write_result(result_path, hard51.run(args, log_line))
                return 0
            if args.task:
                native_task = stage_native_workspace(args.task, work_dir)
                _preflight_runtime(native_task.runtime, python_bin, node_bin)
                base_prompt = native_task.prompt
                task_ref = native_task.digest
            else:
                prompt_file = Path(args.custom_prompt_file)
                if not prompt_file.is_file():
                    raise RuntimeError("Falta el archivo de prompt personalizado.")
                base_prompt = prompt_file.read_text(encoding="utf-8").strip()
                if not base_prompt:
                    raise RuntimeError("El prompt personalizado no puede estar vacío.")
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

            integrity_violations: list[str] = []
            audit_warnings: list[str] = []
            unexpected_skills: list[str] = []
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
                            cache_dir=cache_dir,
                            python_bin=python_bin,
                            node_bin=node_bin,
                            cli_version_hint=cli_version_hint,
                            host_skills_cache_file=host_skills_cache_file,
                            integrity_violations=integrity_violations,
                            audit_warnings=audit_warnings,
                            unexpected_skills=unexpected_skills,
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
                            cache_dir=cache_dir,
                            python_bin=python_bin,
                            node_bin=node_bin,
                            cli_version_hint=cli_version_hint,
                            integrity_violations=integrity_violations,
                            audit_warnings=audit_warnings,
                            unexpected_skills=unexpected_skills,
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
                            cache_dir=cache_dir,
                            python_bin=python_bin,
                            node_bin=node_bin,
                            cli_version_hint=cli_version_hint,
                            integrity_violations=integrity_violations,
                            audit_warnings=audit_warnings,
                            unexpected_skills=unexpected_skills,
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
                    python_bin=python_bin,
                    node_bin=node_bin,
                )
                # A timeout can replace the method below. Preserve an independent
                # indication of evaluator tampering for the protocol audit.
                if eval_res.get("method") == "Nativo · integridad":
                    integrity_violations.append("evaluation_workspace")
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
            full_eval_output = eval_res.pop("eval_output_full", None) or eval_res.get("eval_output")
            if saved_artifacts and full_eval_output:
                try:
                    (Path(saved_artifacts) / "eval-output.txt").write_text(
                        str(full_eval_output),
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
                **({"protocol_version": native_task.protocol_digest(
                    int(load_app_config()["benchmarks"].get("nativeEvalTimeoutSeconds") or 180)
                )} if native_task is not None else {}),
                "artifacts_dir": saved_artifacts,
                "entry_file": entry_file,
                "usage": usage,
                "integrity_violations": integrity_violations,
                "audit_warnings": audit_warnings,
                "unexpected_skills": unexpected_skills,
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
