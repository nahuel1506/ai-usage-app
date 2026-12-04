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
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time

from benchmark_isolation import (
    ACTIVATED_SKILL_RE,
    load_skills_bundle,
    normalize_usage_summary,
)
from native_tasks import NATIVE_TASKS, inject_hidden_tests, stage_native_workspace

SKILL_NAME_RE = re.compile(r"(?:^|[/\\]+)skills[/\\]+([a-zA-Z0-9][a-zA-Z0-9._-]{0,79})(?:[/\\]+SKILL\.md)?", re.IGNORECASE)
IGNORED_COPY_NAMES = {".git", "node_modules", "__pycache__", ".venv", "venv", ".pytest_cache", "_hidden_eval"}


def log_line(msg: str) -> None:
    print(msg, flush=True)


def parse_test_output(output: str, return_code: int) -> tuple[bool, int | None, int | None, list[str], list[str]]:
    """Parse Python unittest -v, Node TAP, or pytest output into (passed, passed_count, total_count, passed_names, failed_names)."""
    passed_names: list[str] = []
    failed_names: list[str] = []

    # 1. Node TAP (`# tests N`, `# pass M`, `# fail K`)
    tap_tests = re.search(r"(?m)^#\s+tests\s+(\d+)\s*$", output)
    tap_pass = re.search(r"(?m)^#\s+pass\s+(\d+)\s*$", output)
    if tap_tests and tap_pass:
        total = int(tap_tests.group(1))
        passed = int(tap_pass.group(1))
        for m in re.finditer(r"(?m)^ok\s+\d+\s+-\s+(.+)$", output):
            name = m.group(1).strip()
            if name and not name.startswith("#"):
                passed_names.append(name)
        for m in re.finditer(r"(?m)^not ok\s+\d+\s+-\s+(.+)$", output):
            failed_names.append(m.group(1).strip())
        return (return_code == 0 and passed == total and total > 0), passed, total, passed_names[:40], failed_names[:40]

    # 2. Python unittest -v (`test_foo (mod.Cls.test_foo) ... ok` + `Ran N tests in ...` + `FAIL:` / `ERROR:`)
    ran_m = re.search(r"(?m)^Ran\s+(\d+)\s+tests?\s+in\b", output)
    if ran_m:
        total = int(ran_m.group(1))
        for m in re.finditer(r"(?m)^([^\s(]+)\s+\([^)]+\)\s+\.\.\.\s+ok\s*$", output):
            passed_names.append(m.group(1).strip())
        for m in re.finditer(r"(?m)^(?:FAIL|ERROR):\s+([^\s]+)", output):
            name = m.group(1).strip()
            if name not in failed_names:
                failed_names.append(name)
        fail_m = re.search(r"failures=(\d+)", output)
        err_m = re.search(r"errors=(\d+)", output)
        bad = (int(fail_m.group(1)) if fail_m else 0) + (int(err_m.group(1)) if err_m else 0)
        if bad == 0 and failed_names:
            bad = len(failed_names)
        passed = max(0, total - bad)
        return (return_code == 0 and bad == 0 and total > 0), passed, total, passed_names[:40], failed_names[:40]

    # 3. Pytest summary (`14 passed, 2 failed`)
    pt_pass = re.search(r"(\d+)\s+passed", output)
    pt_fail = re.search(r"(\d+)\s+failed", output)
    pt_err = re.search(r"(\d+)\s+errors?", output)
    if pt_pass or pt_fail:
        p = int(pt_pass.group(1)) if pt_pass else 0
        f = (int(pt_fail.group(1)) if pt_fail else 0) + (int(pt_err.group(1)) if pt_err else 0)
        total = p + f
        for m in re.finditer(r"(?m)^([^\s]+::[^\s]+)\s+PASSED\b", output):
            passed_names.append(m.group(1).strip())
        for m in re.finditer(r"(?m)^FAILED\s+([^\s]+)", output):
            failed_names.append(m.group(1).strip())
        return (return_code == 0 and f == 0 and total > 0), p, total, passed_names[:40], failed_names[:40]

    return (return_code == 0), None, None, passed_names, failed_names


def stage_skills_into_workspace(skills_bundle: Path | None, profile_dir: Path, work_dir: Path, provider: str) -> list[str]:
    """Copy selected SKILL.md folders into native discovery directories for Codex or Antigravity."""
    if not skills_bundle or not skills_bundle.is_dir():
        return []
    skills = load_skills_bundle(skills_bundle)
    loaded: list[str] = []
    targets = (
        [profile_dir / "skills", work_dir / ".agents" / "skills"]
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


def run_codex_native(
    *,
    binary: str,
    model: str,
    effort: str,
    prompt: str,
    work_dir: Path,
    profile_dir: Path,
    auth_json: Path,
    skills_loaded: list[str],
    timeout_sec: int,
) -> tuple[int, dict, str]:
    real_codex_home = auth_json.parent if auth_json and auth_json.is_file() else (
        Path(os.environ.get("CODEX_HOME") or (Path.home() / ".codex"))
    )
    if not (real_codex_home / "auth.json").is_file():
        raise RuntimeError(f"Falta auth.json de Codex en {real_codex_home}")

    win_sandbox = detect_codex_windows_sandbox(real_codex_home)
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
    if effort and effort not in {"default", "unspecified"}:
        cmd.extend(["-c", f"model_reasoning_effort={effort}"])
    cmd.append("-")

    env = dict(os.environ)
    for k in ("OPENAI_API_KEY", "CODEX_API_KEY", "OPENAI_BASE_URL"):
        env.pop(k, None)
    env["CODEX_HOME"] = str(real_codex_home)

    ver_out = subprocess.run([binary, "--version"], capture_output=True, text=True, timeout=15, creationflags=0x08000000)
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
    calls = 0
    in_tok = cached_tok = out_tok = reason_tok = total_tok = 0
    seen_resp: set[str] = set()
    seen_items: set[str] = set()
    step_num = 0
    error_lines: list[str] = []

    deadline = time.monotonic() + timeout_sec
    for raw_line in proc.stdout:
        if time.monotonic() > deadline:
            proc.kill()
            raise TimeoutError(f"Codex superó el límite de {timeout_sec} s.")
        line = raw_line.strip()
        if not line:
            continue
        detect_activated_skills(line, loaded_map, activated_seen, activated)
        if not line.startswith("{"):
            continue
        try:
            ev = json.loads(line)
        except json.JSONDecodeError:
            continue
        if not isinstance(ev, dict):
            continue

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
                    cmd_str = str(item.get("command") or "")[:110]
                    log_line(f"[PASO {step_num}] Comando: {cmd_str}")
                elif itype == "file_change":
                    log_line(f"[PASO {step_num}] Editando archivos...")
                else:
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
                    log_line(f"[ARCHIVO] {', '.join(paths[:5])}")
            elif itype == "agent_message":
                txt = str(item.get("text") or "").strip().splitlines()[0][:140] if item.get("text") else ""
                if txt:
                    log_line(f"[CODEX] {txt}")
        elif ev_type == "turn.completed" and isinstance(ev.get("usage"), dict):
            u = ev["usage"]
            key = f"turn:{calls}:{u.get('input_tokens')}:{u.get('output_tokens')}"
            if key not in seen_resp:
                seen_resp.add(key)
                calls += 1
                in_tok += int(u.get("input_tokens") or 0)
                cached_tok += int(u.get("cached_input_tokens") or 0)
                out_tok += int(u.get("output_tokens") or 0)
                reason_tok += int(u.get("reasoning_output_tokens") or 0)
                log_line(f"[TURNO {calls}] tokens entrada={u.get('input_tokens', 0)} (caché={u.get('cached_input_tokens', 0)}) salida={u.get('output_tokens', 0)}")
        elif ev_type == "token_usage_record":
            payload = ev.get("payload") or {}
            resp_id = payload.get("response_id")
            u = payload.get("usage")
            if isinstance(u, dict) and (not resp_id or resp_id not in seen_resp):
                if resp_id:
                    seen_resp.add(str(resp_id))
                calls += 1
                in_tok += int(u.get("input_tokens") or 0)
                cached_tok += int(u.get("cached_input_tokens") or 0)
                out_tok += int(u.get("output_tokens") or 0)
                reason_tok += int(u.get("reasoning_output_tokens") or 0)
                total_tok += int(u.get("total_tokens") or 0)

    stderr_text = proc.stderr.read().strip()
    rc = proc.wait(timeout=15)
    if stderr_text and rc != 0:
        for l in stderr_text.splitlines()[-6:]:
            error_lines.append(l)
            log_line(f"[stderr] {l}")

    usage = normalize_usage_summary(
        calls=max(calls, step_num),
        input_tokens=in_tok,
        cached_input_tokens=cached_tok,
        output_tokens=out_tok,
        reasoning_output_tokens=reason_tok,
        total_tokens=total_tok,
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
) -> tuple[int, dict, str]:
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
    env["HOME"] = str(profile_dir)
    env["USERPROFILE"] = str(profile_dir)

    ver_out = subprocess.run([binary, "--version"], capture_output=True, text=True, timeout=15, creationflags=0x08000000)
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
    seen_ag_steps: set[str] = set()
    step_num = 0
    result_obj: dict | None = None
    error_lines: list[str] = []

    deadline = time.monotonic() + timeout_sec
    for raw_line in proc.stdout:
        if time.monotonic() > deadline:
            proc.kill()
            raise TimeoutError(f"Antigravity superó el límite de {timeout_sec} s.")
        line = raw_line.strip()
        if not line:
            continue
        detect_activated_skills(line, loaded_map, activated_seen, activated)
        if not line.startswith("{"):
            continue
        try:
            ev = json.loads(line)
        except json.JSONDecodeError:
            continue
        if not isinstance(ev, dict):
            continue

        kind = ev.get("event") or ev.get("type") or ""
        if kind == "step_update":
            step = ev.get("step_update") or {}
            st = step.get("step_type", "")
            tool_name = step.get("tool_name") or (step.get("tool_info") or {}).get("name")
            if tool_name:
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

    stderr_text = proc.stderr.read().strip()
    rc = proc.wait(timeout=15)
    if stderr_text and rc != 0:
        for l in stderr_text.splitlines()[-6:]:
            error_lines.append(l)
            log_line(f"[stderr] {l}")

    u = (result_obj or {}).get("usage") or {}
    in_tok = int(u.get("input_tokens") or u.get("prompt_tokens") or 0)
    cached_tok = int(u.get("cache_read_tokens") or u.get("cached_input_tokens") or u.get("cache_read_input_tokens") or 0)
    out_tok = int(u.get("output_tokens") or u.get("completion_tokens") or 0)
    reason_tok = int(u.get("thinking_tokens") or u.get("reasoning_output_tokens") or 0)
    total_tok = int(u.get("total_tokens") or 0)
    num_turns = max(int((result_obj or {}).get("num_turns") or 1), step_num)

    if result_obj and result_obj.get("status") not in {None, "SUCCESS"}:
        error_lines.append(f"Antigravity terminó con estado {result_obj.get('status')}")

    usage = normalize_usage_summary(
        calls=num_turns,
        input_tokens=in_tok,
        cached_input_tokens=cached_tok,
        output_tokens=out_tok,
        reasoning_output_tokens=reason_tok,
        total_tokens=total_tok,
        inclusive_input=False,
        cli_version=cli_version,
        mode="Agéntico",
        skills_loaded=skills_loaded,
        skills_activated=activated,
    )
    return rc, usage, "\n".join(error_lines)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--provider", required=True, choices=["codex", "antigravity"])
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
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--result-out", required=True)
    args = parser.parse_args()

    result_path = Path(args.result_out)
    result_path.parent.mkdir(parents=True, exist_ok=True)
    started = time.monotonic()

    # Place workspaces under %LOCALAPPDATA%\AIUsageIntelligence\benchmark-work (NOT %TEMP%,
    # because Codex Windows sandbox refuses helper binaries under %TEMP%).
    work_parent = Path(os.environ.get("LOCALAPPDATA") or tempfile.gettempdir()) / "AIUsageIntelligence" / "benchmark-work"
    work_parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="run-", dir=str(work_parent)) as tmp:
        root = Path(tmp).resolve()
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

            full_prompt = f"[benchmark-run: {args.nonce}]\n\n{base_prompt}"
            if skills_loaded:
                full_prompt += (
                    "\n\nNote: Optional workflow skills are installed in `.agents/skills/` inside this workspace. "
                    "Read and apply only skills that are directly relevant to solving and verifying this task."
                )

            if args.provider == "codex":
                rc, usage, err_text = run_codex_native(
                    binary=args.binary,
                    model=args.model,
                    effort=args.effort,
                    prompt=full_prompt,
                    work_dir=work_dir,
                    profile_dir=profile_dir,
                    auth_json=Path(args.auth_json),
                    skills_loaded=skills_loaded,
                    timeout_sec=args.timeout,
                )
            else:
                rc, usage, err_text = run_antigravity_native(
                    binary=args.binary,
                    model=args.model,
                    prompt=full_prompt,
                    work_dir=work_dir,
                    profile_dir=profile_dir,
                    skills_loaded=skills_loaded,
                    timeout_sec=args.timeout,
                )

            duration_ms = int((time.monotonic() - started) * 1000)

            entry_file = None
            saved_artifacts = None
            if args.artifacts_dir:
                entry_file = save_artifacts(work_dir, Path(args.artifacts_dir))
                saved_artifacts = args.artifacts_dir

            if rc != 0:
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
                result_path.write_text(json.dumps(payload, indent=2), encoding="utf-8")
                return rc

            # Evaluation phase
            if native_task is not None:
                log_line("[FASE] Inyectando y ejecutando tests ocultos...")
                inject_hidden_tests(native_task, work_dir)
                ev_proc = subprocess.run(
                    list(native_task.test_command),
                    cwd=str(work_dir),
                    capture_output=True,
                    text=True,
                    encoding="utf-8",
                    errors="replace",
                    timeout=180,
                    creationflags=0x08000000,
                )
                combined_out = (ev_proc.stdout or "") + "\n" + (ev_proc.stderr or "")
                passed, t_pass, t_total, passed_names, failed_names = parse_test_output(combined_out, ev_proc.returncode)
                summary = (
                    f"{t_pass}/{t_total} tests aprobados"
                    if t_pass is not None and t_total is not None
                    else ("Aprobado" if passed else "Falló la evaluación")
                )
                log_line(f"[EVAL] {summary}" + (f" · fallaron: {', '.join(failed_names[:4])}" if failed_names else ""))
                method = "Nativo · tests ocultos"
            elif args.eval_mode == "auto" and (args.eval_cmd or args.eval_dir):
                log_line("[FASE] Ejecutando evaluación personalizada...")
                if args.eval_dir:
                    eval_src = Path(args.eval_dir)
                    if eval_src.is_dir():
                        copy_tree_clean(eval_src, work_dir / "_hidden_eval")
                    elif eval_src.is_file():
                        (work_dir / "_hidden_eval").mkdir(exist_ok=True)
                        shutil.copy2(eval_src, work_dir / "_hidden_eval" / eval_src.name)
                eval_cmd = args.eval_cmd.strip()
                if not eval_cmd:
                    # Auto-detect python or node tests in _hidden_eval
                    has_mjs = any((work_dir / "_hidden_eval").rglob("*.mjs")) or any((work_dir / "_hidden_eval").rglob("*.js"))
                    eval_cmd = "node --test --test-reporter=tap _hidden_eval" if has_mjs else "python -B -m unittest discover -s _hidden_eval -v"
                ev_proc = subprocess.run(
                    eval_cmd,
                    shell=True,
                    cwd=str(work_dir),
                    capture_output=True,
                    text=True,
                    encoding="utf-8",
                    errors="replace",
                    timeout=180,
                    creationflags=0x08000000,
                )
                combined_out = (ev_proc.stdout or "") + "\n" + (ev_proc.stderr or "")
                passed, t_pass, t_total, passed_names, failed_names = parse_test_output(combined_out, ev_proc.returncode)
                summary = (
                    f"{t_pass}/{t_total} tests aprobados"
                    if t_pass is not None and t_total is not None
                    else ("Aprobado (exit 0)" if passed else f"Falló (exit {ev_proc.returncode})")
                )
                log_line(f"[EVAL] {summary}")
                method = "Personalizado · tests"
            else:
                # Visual / manual review mode (e.g., frontend, 3D, UI, creative)
                passed = None
                t_pass = None
                t_total = None
                passed_names = []
                failed_names = []
                combined_out = ""
                summary = f"Pendiente de revisión visual" + (f" ({entry_file})" if entry_file else "")
                log_line(f"[EVAL] {summary} · artefactos guardados.")
                method = "Personalizado · visual"

            payload = {
                "status": "ok",
                "error": None,
                "passed": passed,
                "tests_passed": t_pass,
                "tests_total": t_total,
                "passed_tests": passed_names,
                "failed_tests": failed_names,
                "eval_summary": summary,
                "eval_output": combined_out[-4000:] if combined_out else "",
                "duration_ms": duration_ms,
                "task_ref": task_ref,
                "method": method,
                "artifacts_dir": saved_artifacts,
                "entry_file": entry_file,
                "usage": usage,
            }
            result_path.write_text(json.dumps(payload, indent=2), encoding="utf-8")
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
            result_path.write_text(json.dumps(payload, indent=2), encoding="utf-8")
            return 1


if __name__ == "__main__":
    raise SystemExit(main())
