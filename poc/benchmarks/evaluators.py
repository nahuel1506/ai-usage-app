"""Hidden and custom benchmark test evaluators and test-output parsers (TAP, unittest, pytest)."""

from __future__ import annotations

import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import uuid

from .config import load_app_config
from .process_io import copy_clean_eval_workspace, copy_tree_clean, log_line, sanitize_eval_workspace
from .tasks_standard import inject_hidden_tests


def _clean_eval_env(python_bin: str | None = None, node_bin: str | None = None) -> dict[str, str]:
    env = dict(os.environ)
    for var in ("NODE_OPTIONS", "PYTHONPATH", "PYTHONSTARTUP"):
        env.pop(var, None)
    env["PYTHONNOUSERSITE"] = "1"
    env["PYTHONDONTWRITEBYTECODE"] = "1"
    env["PYTHONUTF8"] = "1"
    env["PYTHONIOENCODING"] = "utf-8"
    extra_dirs: list[str] = []
    for raw in (python_bin, node_bin):
        if not raw:
            continue
        p = Path(raw).resolve()
        parent = p.parent if p.is_file() else p
        if parent.is_dir():
            extra_dirs.append(str(parent))
            scripts = parent / "Scripts"
            if scripts.is_dir():
                extra_dirs.append(str(scripts))
    if extra_dirs:
        existing = env.get("PATH", "")
        parts = [d for d in extra_dirs if d]
        if existing:
            parts.append(existing)
        env["PATH"] = os.pathsep.join(parts)
    return env


def extract_eval_error_snippet(output: str) -> str | None:
    """Extract the most informative error line when a test file crashes before running tests."""
    if not output:
        return None
    patterns = (
        r"(?m)^(?:#\s*)?((?:SyntaxError|ReferenceError|TypeError|Error|ERR_[A-Z0-9_]+|ImportError|ModuleNotFoundError|PermissionError)\b.*)$",
        r"(?m)^(?:#\s*)?(EPERM|EACCES|ENOENT):.*$",
    )
    for pat in patterns:
        m = re.search(pat, output)
        if m:
            return m.group(1).strip()[:240]
    return None


def parse_test_output(
    output: str, return_code: int, *, name_limit: int | None = 40,
) -> tuple[bool, int | None, int | None, list[str], list[str]]:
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
        return (return_code == 0 and passed == total and total > 0), passed, total, passed_names[:name_limit], failed_names[:name_limit]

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
        if failed_names and len(passed_names) + len(failed_names) == total:
            # subTest failures inflate unittest's failures=N counter beyond failed test methods
            bad = len(failed_names)
            passed = len(passed_names)
        else:
            if bad == 0 and failed_names:
                bad = len(failed_names)
            passed = max(0, total - bad)
        return (return_code == 0 and bad == 0 and total > 0), passed, total, passed_names[:name_limit], failed_names[:name_limit]

    # 3. Pytest summary (`14 passed, 2 failed`)
    pt_pass = re.search(r"(?<!\d)(\d+)\s+passed", output)
    pt_fail = re.search(r"(?<!\d)(\d+)\s+failed", output)
    pt_err = re.search(r"(?<!\d)(\d+)\s+errors?", output)
    if pt_pass or pt_fail:
        p = int(pt_pass.group(1)) if pt_pass else 0
        f = (int(pt_fail.group(1)) if pt_fail else 0) + (int(pt_err.group(1)) if pt_err else 0)
        total = p + f
        for m in re.finditer(r"(?m)^([^\s]+::[^\s]+)\s+PASSED\b", output):
            passed_names.append(m.group(1).strip())
        for m in re.finditer(r"(?m)^FAILED\s+([^\s]+)", output):
            failed_names.append(m.group(1).strip())
        return (return_code == 0 and f == 0 and total > 0), p, total, passed_names[:name_limit], failed_names[:name_limit]

    return (return_code == 0), None, None, passed_names, failed_names


def _score_required_unittests(stderr: str, return_code: int, required: tuple[str, ...]):
    """A fixed suite earns points only for explicit successes in one complete verbose report."""
    total = len(required)
    rows = re.findall(r"(?m)^(test_\w+) \([\w.]+\.\1\) \.\.\. ([^\r\n]+)\r?$", stderr)
    counts = re.findall(r"(?m)^Ran (\d+) tests? in\b", stderr)
    if counts != [str(total)] or sorted(name for name, _ in rows) != sorted(required):
        return False, 0, total, [], list(required)
    passed = [name for name, outcome in rows if outcome == "ok"]
    failed = [name for name, outcome in rows if outcome != "ok"]
    complete = return_code == 0 and not failed and stderr.rstrip().endswith("\nOK")
    return complete, len(passed), total, passed, failed


def _optimization_quality(stdout: str, return_code: int, count: int) -> tuple[float, list[float | None]] | None:
    """Require exactly one trusted result for every case, including failures."""
    rows = stdout.splitlines()
    if len(rows) != count * 2 + 2:
        return None
    scores = []
    for i in range(1, count + 1):
        status, detail = rows[2*i-2:2*i]
        if status == f"not ok {i} - case_{i:02}" and detail.startswith(f"# invalid {i} "):
            scores.append(None)
            continue
        score = re.fullmatch(rf"# score {i} ([0-9]{{1,3}}\.[0-9]{{9}})", detail)
        if status != f"ok {i} - case_{i:02}" or not score or float(score[1]) > 100:
            return None
        scores.append(float(score[1]))
    valid = [value for value in scores if value is not None]
    if rows[-2:] != [f"# tests {count}", f"# pass {len(valid)}"] or return_code != int(len(valid) != count):
        return None
    return round(sum(valid) / count, 6), scores


def _run_sandboxed_eval(
    work_dir: Path,
    *,
    eval_timeout: int,
    python_bin: str | None,
    node_bin: str | None,
    integrity_method: str,
    eval_method: str,
    prepare_cmd,
    shell: bool,
    timeout_log: str,
    timeout_summary: str,
    timeout_hint: str,
    fallback_summary,
    log_failed_names: bool = False,
    required_unittests: tuple[str, ...] = (),
    optimization_cases: int = 0,
) -> dict:
    tampered = sanitize_eval_workspace(work_dir)
    if tampered:
        detail = ", ".join(tampered)
        log_line(f"[INTEGRIDAD] Manipulación detectada en workspace antes de evaluar: {detail}")
        return {
            "passed": False,
            "tests_passed": 0,
            "tests_total": None,
            "passed_tests": [],
            "failed_tests": [f"integrity: {t}" for t in tampered],
            "eval_summary": f"Invalidado · manipulación detectada ({detail})",
            "eval_hint": f"El agente modificó rutas reservadas de evaluación: {detail}",
            "eval_output": "",
            "eval_output_full": "",
            "method": integrity_method,
        }

    # Evaluate inside a brand-new post-exit sibling directory so `_hidden_eval` is never written to `work_dir`.
    eval_sandbox = work_dir.parent / f"eval-{uuid.uuid4().hex[:8]}"
    try:
        copy_clean_eval_workspace(work_dir, eval_sandbox)
        cmd = prepare_cmd(eval_sandbox)
        try:
            ev_proc = subprocess.run(
                cmd,
                shell=shell,
                cwd=str(eval_sandbox),
                env=_clean_eval_env(python_bin=python_bin, node_bin=node_bin),
                capture_output=True,
                text=True,
                encoding="utf-8",
                errors="replace",
                timeout=eval_timeout,
                creationflags=0x08000000,
            )
        except subprocess.TimeoutExpired:
            log_line(timeout_log)
            return {
                "passed": False,
                "tests_passed": 0,
                "tests_total": None,
                "passed_tests": [],
                "failed_tests": ["eval_timeout"],
                "eval_summary": timeout_summary,
                "eval_hint": timeout_hint,
                "eval_output": "",
                "eval_output_full": "",
                "method": eval_method,
            }
    finally:
        shutil.rmtree(eval_sandbox, ignore_errors=True)

    combined_out = (ev_proc.stdout or "") + "\n" + (ev_proc.stderr or "")
    quality = None
    if optimization_cases:
        report = _optimization_quality(ev_proc.stdout, ev_proc.returncode, optimization_cases)
        quality, cases = report if report is not None else (None, None)
        verdict = (parse_test_output(ev_proc.stdout, ev_proc.returncode) if quality is not None
                   else (False, None, None, [], []))
    elif required_unittests:
        # unittest writes its own report to stderr. Ignore TAP/pytest-like output from the submission.
        verdict = _score_required_unittests(ev_proc.stderr or "", ev_proc.returncode, required_unittests)
    else:
        verdict = parse_test_output(combined_out, ev_proc.returncode)
    passed, t_pass, t_total, passed_names, failed_names = verdict
    summary = (
        f"{t_pass}/{t_total} tests aprobados"
        if t_pass is not None and t_total is not None
        else fallback_summary(passed, ev_proc.returncode)
    )
    if optimization_cases:
        summary = (f"{t_pass}/{t_total} instancias válidas · calidad {quality:.2f} %"
                   if quality is not None else "Evaluación de calidad incompleta")
    suffix = f" · fallaron: {', '.join(failed_names[:4])}" if (log_failed_names and failed_names) else ""
    log_line(f"[EVAL] {summary}{suffix}")
    eval_hint = extract_eval_error_snippet(combined_out) if (not passed and (t_total is None or t_total <= 1)) else None
    if eval_hint:
        log_line(f"[EVAL] Detalle del error: {eval_hint}")
    return {
        "passed": passed,
        "tests_passed": t_pass,
        "tests_total": t_total,
        **({"quality_pct": quality, "case_quality": cases} if quality is not None else {}),
        "passed_tests": passed_names,
        "failed_tests": failed_names,
        "eval_summary": summary,
        "eval_hint": eval_hint,
        "eval_output": combined_out[-4000:] if combined_out else "",
        "eval_output_full": combined_out[-65536:] if combined_out else "",
        "method": eval_method,
    }


def evaluate_attempt(
    *,
    native_task,
    work_dir: Path,
    eval_mode: str,
    eval_dir: str,
    eval_cmd: str,
    entry_file: str | None,
    python_bin: str | None = None,
    node_bin: str | None = None,
) -> dict:
    """Run hidden or custom evaluation after an agent finishes, or mark visual review."""
    eval_timeout = int(load_app_config()["benchmarks"].get("nativeEvalTimeoutSeconds") or 180)

    if native_task is not None:
        def _prepare_native(eval_sandbox: Path) -> list[str]:
            log_line("[FASE] Inyectando y ejecutando tests ocultos en copia limpia post-ejecución...")
            inject_hidden_tests(native_task, eval_sandbox)
            test_cmd = list(native_task.test_command)
            if test_cmd and test_cmd[0] == "python":
                test_cmd[0] = python_bin or sys.executable
            elif test_cmd and test_cmd[0] == "node" and node_bin:
                test_cmd[0] = node_bin
            return test_cmd

        return _run_sandboxed_eval(
            work_dir,
            eval_timeout=eval_timeout,
            python_bin=python_bin,
            node_bin=node_bin,
            integrity_method="Nativo · integridad",
            eval_method="Nativo · tests ocultos",
            prepare_cmd=_prepare_native,
            shell=False,
            timeout_log=f"[EVAL] Los tests ocultos superaron el límite de {eval_timeout} s.",
            timeout_summary=f"Tests ocultos excedieron {eval_timeout} s",
            timeout_hint="Posible bucle infinito o rendimiento insuficiente en la evaluación.",
            fallback_summary=lambda passed, _rc: "Aprobado" if passed else "Falló la evaluación",
            log_failed_names=True,
            required_unittests=native_task.required_unittests,
            optimization_cases=native_task.optimization_cases,
        )

    if eval_mode == "auto" and (eval_cmd or eval_dir):
        def _prepare_custom(eval_sandbox: Path) -> str:
            log_line("[FASE] Ejecutando evaluación personalizada en copia limpia post-ejecución...")
            if eval_dir:
                eval_src = Path(eval_dir)
                if eval_src.is_dir():
                    copy_tree_clean(eval_src, eval_sandbox / "_hidden_eval")
                elif eval_src.is_file():
                    (eval_sandbox / "_hidden_eval").mkdir(exist_ok=True)
                    shutil.copy2(eval_src, eval_sandbox / "_hidden_eval" / eval_src.name)
            cmd = eval_cmd.strip()
            if not cmd:
                has_mjs = any((eval_sandbox / "_hidden_eval").rglob("*.mjs")) or any((eval_sandbox / "_hidden_eval").rglob("*.js"))
                cmd = "node --test --test-reporter=tap _hidden_eval" if has_mjs else "python -B -m unittest discover -s _hidden_eval -v"
            return cmd

        return _run_sandboxed_eval(
            work_dir,
            eval_timeout=eval_timeout,
            python_bin=python_bin,
            node_bin=node_bin,
            integrity_method="Personalizado · integridad",
            eval_method="Personalizado · tests",
            prepare_cmd=_prepare_custom,
            shell=True,
            timeout_log=f"[EVAL] La evaluación personalizada superó el límite de {eval_timeout} s.",
            timeout_summary=f"Evaluación excedió {eval_timeout} s",
            timeout_hint="El comando de evaluación superó el límite de tiempo.",
            fallback_summary=lambda passed, rc: "Aprobado (exit 0)" if passed else f"Falló (exit {rc})",
            log_failed_names=False,
        )

    summary = "Pendiente de revisión visual" + (f" ({entry_file})" if entry_file else "")
    log_line(f"[EVAL] {summary} · artefactos guardados.")
    return {
        "passed": None,
        "tests_passed": None,
        "tests_total": None,
        "passed_tests": [],
        "failed_tests": [],
        "eval_summary": summary,
        "eval_hint": None,
        "eval_output": "",
        "method": "Personalizado · visual",
    }
