"""Unit tests for isolated benchmark adapters (anti-cache nonce, skills bundle, version check, usage)."""

import json
from pathlib import Path
import sys
import tempfile
import tomllib
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))

from benchmark_isolation import (
    apply_cache_nonce,
    extract_codex_usage_from_logs,
    load_skills_bundle,
    normalize_usage_summary,
    remove_legacy_verifier_network_flag,
)
from benchmark_antigravity import (
    AGENT_NAME,
    FILE_SCHEMA,
    audit_trace,
    build_agent_definition,
    extract_antigravity_usage,
    is_supported_cli_version,
    parse_semver,
    returned_sources,
)


class BenchmarkAdaptersTests(unittest.TestCase):
    def test_native_catalog_does_not_depend_on_the_optional_harbor_installation(self):
        import os
        import subprocess

        with tempfile.TemporaryDirectory() as tmp:
            # A broken optional installation must not disable native tasks.
            Path(tmp, "harbor.py").write_text("raise RuntimeError('unavailable Harbor')", encoding="utf-8")
            runner = Path(__file__).with_name("native_benchmark_runner.py")
            result = subprocess.run(
                [sys.executable, "-B", str(runner), "--task-digests"],
                env={**os.environ, "PYTHONPATH": tmp}, cwd=tmp, capture_output=True, text=True, timeout=15,
            )
            self.assertEqual(result.returncode, 0, result.stderr)
            digests = json.loads(result.stdout)
            self.assertIn("native/raft-consensus-sim", digests)
            self.assertTrue(any(key.startswith("terminal/") for key in digests))

    def test_harbor_limits_use_pinned_task_and_one_shot_budget(self):
        from benchmarks.isolation import harbor_agent_limits
        self.assertEqual(harbor_agent_limits({"agent": {"timeout_sec": 1800.0}}, 1230),
                         {"agent": 1800, "one_shot": 1200})
        self.assertEqual(harbor_agent_limits({"agent": {"timeout_sec": 900}}, 1230),
                         {"agent": 900, "one_shot": 900})
        self.assertEqual(harbor_agent_limits({}, 1230), {"agent": 0, "one_shot": 1200})

    def test_native_protocol_covers_verifier_without_changing_task_identity(self):
        from dataclasses import replace
        from benchmarks.task_spec import NativeTask

        task = NativeTask("id", "label", "category", "python", "summary", "prompt",
                          {}, {"test.py": "assert True"}, ("python", "test.py"))
        digest = task.protocol_digest(180)
        self.assertRegex(digest, r"^[0-9a-f]{64}$")
        for change in (dict(test_command=("python", "-I", "test.py")),
                       dict(required_unittests=("test_a",)), dict(runtime="node")):
            changed = replace(task, **change)
            self.assertEqual(changed.digest, task.digest)
            self.assertNotEqual(changed.protocol_digest(180), digest)
        self.assertNotEqual(task.protocol_digest(181), digest)
        self.assertNotEqual(replace(task, hidden_files={"test.py": "assert False"}).protocol_digest(180), digest)
        self.assertEqual(replace(task, label="translated").protocol_digest(180), digest)

    def test_runner_lists_the_actual_pinned_tasks_without_starting_an_attempt(self):
        from contextlib import redirect_stdout
        from io import StringIO
        from unittest.mock import patch
        from benchmarks import runner
        from benchmarks.isolation import TASK_DIGESTS

        output = StringIO()
        with patch.object(sys, "argv", ["runner", "--task-digests"]), redirect_stdout(output), \
                patch.object(runner, "run_attempt", side_effect=AssertionError("unexpected attempt")):
            self.assertEqual(runner.main(), 0)
        manifest = json.loads(output.getvalue())
        for key, task in runner.NATIVE_TASKS.items():
            self.assertEqual(manifest[f"native/{key}"], task.digest)
        for key, digest in TASK_DIGESTS.items():
            self.assertEqual(manifest[f"terminal/{key}"], f"sha256:{digest}")

    def test_runner_rejects_project_input_before_staging_custom_or_native_tasks(self):
        from contextlib import redirect_stderr
        from io import StringIO
        from unittest.mock import patch
        from benchmarks import runner

        for selector in (["--custom-prompt-file", "unused"], ["--task", "raft-consensus-sim"]):
            args = ["runner", "--provider", "codex", "--binary", "unused", "--model", "fixture",
                    "--nonce", "fixture", "--result-out", "unused", "--base-dir", "project", *selector]
            errors = StringIO()
            with self.subTest(selector=selector), patch.object(sys, "argv", args), redirect_stderr(errors), \
                    patch.object(runner, "run_attempt", side_effect=AssertionError("unexpected attempt")):
                with self.assertRaises(SystemExit) as failure:
                    runner.main()
                self.assertEqual(failure.exception.code, 2)
                self.assertIn("Laboratorio", errors.getvalue())

    def test_docker_verifier_network_compatibility_only_changes_legacy_flag(self):
        with tempfile.TemporaryDirectory() as tmp:
            config = Path(tmp) / "task.toml"
            config.write_text(
                '[verifier]\nenvironment_mode = "separate"\n\n'
                '[verifier.environment]\ncpus = 2\nallow_internet = false # VM configuration\n\n'
                '[environment]\nallow_internet = false\n',
                encoding="utf-8",
            )
            remove_legacy_verifier_network_flag(config)
            parsed = tomllib.loads(config.read_text(encoding="utf-8"))
            self.assertEqual(parsed["verifier"]["environment"], {"cpus": 2})
            self.assertFalse(parsed["environment"]["allow_internet"])
            self.assertEqual(parsed["verifier"]["environment_mode"], "separate")

    def test_antigravity_usage_preserves_reported_cache_writes(self):
        result = extract_antigravity_usage({"usage": {
            "input_tokens": 100, "cache_read_input_tokens": 50,
            "cache_creation_input_tokens": 25, "output_tokens": 5,
        }})
        self.assertEqual(result["cache_write_input_tokens"], 25)
        self.assertEqual(result["total_tokens"], 180)
        self.assertEqual(result["cache_hit_rate_pct"], 28.57)

    def test_semver_accepts_current_and_newer_versions(self):
        self.assertEqual(parse_semver("1.5.19"), (1, 5, 19))
        self.assertEqual(parse_semver("1.5.24"), (1, 5, 24))
        self.assertTrue(is_supported_cli_version("1.5.19"))
        self.assertTrue(is_supported_cli_version("1.5.24"))
        self.assertTrue(is_supported_cli_version("2.0.0"))
        self.assertFalse(is_supported_cli_version("1.5.18"))
        self.assertFalse(is_supported_cli_version("invalid"))

    def test_apply_cache_nonce_replaces_previous_nonce_cleanly(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            instr = root / "instruction.md"
            instr.write_text("Solve task A.\n", encoding="utf-8")

            apply_cache_nonce(root, "run-001")
            first = instr.read_text(encoding="utf-8")
            self.assertEqual(first, "[benchmark-run: run-001]\n\nSolve task A.\n")

            apply_cache_nonce(root, "run-002")
            second = instr.read_text(encoding="utf-8")
            self.assertEqual(second, "[benchmark-run: run-002]\n\nSolve task A.\n")

            with self.assertRaises(ValueError):
                apply_cache_nonce(root, "x")

    def test_load_skills_bundle_and_embed_in_agent_definition(self):
        with tempfile.TemporaryDirectory() as tmp:
            bundle = Path(tmp)
            (bundle / "diagnosticar-errores").mkdir()
            (bundle / "diagnosticar-errores" / "SKILL.md").write_text("# Diagnosticar\nReproducir primero.", encoding="utf-8")
            (bundle / "pruebas-primero").mkdir()
            (bundle / "pruebas-primero" / "SKILL.md").write_text("# TDD\nRojo, verde, refactor.", encoding="utf-8")
            (bundle / "..bad").mkdir()
            (bundle / "..bad" / "SKILL.md").write_text("ignored", encoding="utf-8")

            loaded = load_skills_bundle(bundle)
            self.assertEqual([name for name, _ in loaded], ["diagnosticar-errores", "pruebas-primero"])

            baseline = build_agent_definition([])
            self.assertNotIn("Available Skills", baseline)

            with_skills = build_agent_definition(loaded)
            self.assertIn("## Available Skills", with_skills)
            self.assertIn("Apply ONLY the skills below", with_skills)
            self.assertIn("### Skill: diagnosticar-errores", with_skills)
            self.assertIn("Rojo, verde, refactor.", with_skills)

    def test_extract_codex_usage_from_logs_deduplicates_and_computes_cache_hit(self):
        with tempfile.TemporaryDirectory() as tmp:
            logs = Path(tmp)
            lines = [
                json.dumps({"type": "token_usage_record", "payload": {"response_id": "r1", "usage": {
                    "input_tokens": 1000, "cached_input_tokens": 200, "output_tokens": 150, "reasoning_output_tokens": 50,
                }}}),
                json.dumps({"type": "token_usage_record", "payload": {"response_id": "r1", "usage": {
                    "input_tokens": 1000, "cached_input_tokens": 200, "output_tokens": 150,
                }}}),
                json.dumps({"type": "token_usage_record", "payload": {"response_id": "r2", "usage": {
                    "input_tokens": 1000, "cached_input_tokens": 0, "output_tokens": 100,
                }}}),
                json.dumps({"type": "response_item", "payload": {"type": "function_call", "arguments": "{\"path\":\"/root/.codex/skills/pruebas-primero/SKILL.md\"}"}}),
            ]
            (logs / "codex.jsonl").write_text("\n".join(lines) + "\n", encoding="utf-8")
            usage = extract_codex_usage_from_logs(logs, cli_version="0.170.0", skills_loaded=["diagnosticar-errores", "pruebas-primero"])
            self.assertIsNotNone(usage)
            self.assertEqual(usage["calls"], 2)
            self.assertEqual(usage["input_tokens"], 2000)
            self.assertEqual(usage["cached_input_tokens"], 200)
            self.assertEqual(usage["output_tokens"], 250)
            self.assertEqual(usage["cache_hit_rate_pct"], 10.0)
            self.assertEqual(usage["skills_loaded"], ["diagnosticar-errores", "pruebas-primero"])
            self.assertEqual(usage["skills_activated"], ["pruebas-primero"])

    def test_audit_trace_and_returned_sources_security_guards(self):
        with tempfile.TemporaryDirectory() as tmp:
            ws = Path(tmp).resolve()
            ok_lines = [
                json.dumps({"event": "init", "conversation_id": "c1", "init": {
                    "agent": AGENT_NAME, "model": "gemini-4-neon", "cwd": str(ws), "permission_mode": "request-review",
                }}),
                json.dumps({"event": "step_update", "step_update": {"conversation_id": "c1", "step_type": "agent_response"}}),
                json.dumps({"event": "result", "result": {
                    "conversation_id": "c1", "status": "SUCCESS", "num_turns": 1,
                    "usage": {"input_tokens": 500, "cached_input_tokens": 0, "output_tokens": 100, "total_tokens": 600},
                    "json_schema": FILE_SCHEMA,
                    "structured_output": {"files": [{"path": "sessions.py", "content": "x = 1\n"}]},
                }}),
            ]
            result = audit_trace(ok_lines, ws, "gemini-4-neon")
            self.assertEqual(returned_sources(result), {"sessions.py": "x = 1\n"})
            usage = extract_antigravity_usage(result, cli_version="1.5.24")
            self.assertEqual(usage["cache_hit_rate_pct"], 0.0)
            self.assertEqual(usage["total_tokens"], 600)
            self.assertEqual(usage["cli_version"], "1.5.24")

            # Reject path traversal
            bad_result = {"structured_output": {"files": [{"path": "../evil.py", "content": "x"}]}}
            with self.assertRaises(RuntimeError):
                returned_sources(bad_result)

            # Reject tool call in trace
            tool_lines = [
                ok_lines[0],
                json.dumps({"event": "step_update", "step_update": {"conversation_id": "c1", "step_type": "agent_response", "tool_name": "run_command"}}),
                ok_lines[2],
            ]
            with self.assertRaises(RuntimeError):
                audit_trace(tool_lines, ws, "gemini-4-neon")

    def test_normalize_usage_summary_exclusive_vs_inclusive(self):
        ag = normalize_usage_summary(calls=1, input_tokens=500, cached_input_tokens=500, output_tokens=100, inclusive_input=False)
        self.assertEqual(ag["cache_hit_rate_pct"], 50.0)
        self.assertEqual(ag["total_tokens"], 1100)

    def test_native_tasks_starter_code_fails_hidden_eval_cleanly(self):
        import subprocess
        from benchmarks.tasks_standard import NATIVE_TASKS, inject_hidden_tests, stage_native_workspace
        from benchmarks.runner import parse_test_output

        expected_totals = {
            "polyomino-layout-v1": 12,
            "rail-network-v1": 12,
            "cycle-scheduler-v1": 12,
            "fulfillment-replay-v1": 32,
            "lossless-codec-frontier": 18,
            "cvrptw-exact-opt": 18,
            "ssa-regalloc-compiler": 20,
            "cdcl-drat-maxsat": 18,
            "paged-btree-aries": 20,
            "exact-polygon-csg": 20,
            "sql-engine-forensics": 20,
            "mvcc-serializable-kv": 20,
            "reactive-spreadsheet-engine": 20,
            "mini-typechecker-hm": 20,
            "raft-consensus-sim": 18,
        }
        self.assertEqual(set(NATIVE_TASKS), set(expected_totals))
        for key, task in NATIVE_TASKS.items():
            with self.subTest(task=key), tempfile.TemporaryDirectory() as tmp:
                work = Path(tmp)
                stage_native_workspace(key, work)
                self.assertFalse((work / "_hidden_eval").exists())
                # Verify public smoke tests pass out of the box on every curated native benchmark
                smoke_cmd = (
                    ["node", "--test", "tests/smoke.test.mjs"]
                    if task.runtime == "node"
                    else ["python", "-B", "-m", "unittest", "tests/test_smoke.py"]
                )
                smoke = subprocess.run(smoke_cmd, cwd=str(work), capture_output=True, text=True, timeout=30)
                self.assertEqual(
                    smoke.returncode, 0,
                    f"Starter public smoke tests failed for {key}:\n{smoke.stdout}\n{smoke.stderr}",
                )
                inject_hidden_tests(task, work)
                proc = subprocess.run(
                    list(task.test_command),
                    cwd=str(work),
                    capture_output=True,
                    text=True,
                    timeout=30,
                )
                combined = (proc.stdout or "") + "\n" + (proc.stderr or "")
                passed, t_pass, t_total, passed_list, failed = parse_test_output(combined, proc.returncode)
                self.assertFalse(passed, f"Starter code for {key} unexpectedly passed hidden tests!")
                self.assertEqual(t_total, expected_totals[key], f"Unexpected hidden test total for {key}: {combined[:500]}")
                self.assertEqual(len(passed_list) + len(failed), t_total)
                self.assertLess(t_pass or 0, t_total or 0)
                self.assertGreater(len(failed), 0)
                self.assertIsInstance(passed_list, list)

    def test_fulfillment_catalog_matches_the_task_and_only_stages_public_files(self):
        from benchmarks.tasks_standard import stage_native_workspace

        catalog = json.loads((Path(__file__).resolve().parents[1] / "config/benchmarks.json").read_text(encoding="utf-8"))
        key = "fulfillment-replay-v1"
        [item] = [row for row in catalog["tasks"] if row.get("kind") == "native" and row.get("key") == key]
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            task = stage_native_workspace(key, work)
            self.assertEqual(task.id, f"native/{key}")
            self.assertEqual((item["runtime"], item["category"]), (task.runtime, task.category))
            self.assertIn("32", item["checks"])
            self.assertEqual({file.relative_to(work).as_posix() for file in work.rglob("*") if file.is_file()}, {
                "SPEC.md", "dispatch/__init__.py", "dispatch/broker.py", "dispatch/planner.py",
                "dispatch/outbox.py", "tests/__init__.py", "tests/test_smoke.py",
            })
            self.assertTrue(all(name.startswith("_hidden_eval/") for name in task.hidden_files))

    def _grade_fulfillment(self, submission=None):
        from benchmarks.evaluators import evaluate_attempt
        from benchmarks.tasks_standard import stage_native_workspace

        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp) / "work"
            task = stage_native_workspace("fulfillment-replay-v1", work)
            if submission is not None:
                (work / "dispatch" / "__init__.py").write_text(submission, encoding="utf-8")
            result = evaluate_attempt(native_task=task, work_dir=work, eval_mode="auto",
                                      eval_dir="", eval_cmd="", entry_file=None)
            self.assertEqual(result["tests_total"], 32, result["eval_output"])
            self.assertEqual(len(set(result["passed_tests"] + result["failed_tests"])), 32)
            self.assertFalse((work / "_hidden_eval").exists())
            self.assertEqual(list(work.parent.glob("eval-*")), [])
            return result

    @staticmethod
    def _fulfillment_solution():
        import inspect
        import test_fulfillment_solution
        return inspect.getsource(test_fulfillment_solution)

    def test_fulfillment_grades_empty_partial_and_complete_submissions_in_isolation(self):
        partial = self._grade_fulfillment()
        self.assertFalse(partial["passed"])
        self.assertGreater(partial["tests_passed"], 0)
        self.assertLess(partial["tests_passed"], 32)
        self.assertIn("test_receive", partial["passed_tests"])
        self.assertIn("test_causal_diamond", partial["failed_tests"])
        self.assertIn("test_cold_restart", partial["failed_tests"])
        empty = self._grade_fulfillment("")
        self.assertFalse(empty["passed"])
        self.assertEqual(empty["tests_passed"], 0)
        solution = self._fulfillment_solution()
        greedy = self._grade_fulfillment(solution + "\nfrom .planner import plan\n")
        self.assertFalse(greedy["passed"])
        self.assertGreater(greedy["tests_passed"], partial["tests_passed"])
        self.assertIn("test_dense_assignment", greedy["failed_tests"])
        self.assertIn("test_cold_restart", greedy["passed_tests"])
        complete = self._grade_fulfillment(solution)
        self.assertTrue(complete["passed"], complete["eval_output_full"])
        self.assertEqual(complete["tests_passed"], 32)

    def test_fulfillment_requires_explicit_success_in_the_suite_and_children(self):
        solution = self._fulfillment_solution()
        cases = {"test_dense_assignment", "test_large_bottleneck", "test_cost_then_lexicographic"}
        for stop in ("raise unittest.SkipTest('omit')", "os._exit(0)"):
            with self.subTest(stop=stop):
                result = self._grade_fulfillment(solution + f"""
import os, unittest
normal = plan
def plan(free, lines):
    if len(lines) == 64:
        {stop}
    if free.get("z") == 10**5:
        raise unittest.SkipTest("omit one ordinary case")
    return normal(free, lines)
""")
                self.assertFalse(result["passed"])
                self.assertEqual(set(result["failed_tests"]), cases | {"test_global_cost"})
                self.assertEqual(result["tests_passed"], 28)

    def test_fulfillment_rejects_empty_or_substituted_reports(self):
        for payload in ("", "# tests 32\n# pass 32", "Ran 32 tests in 0.001s\n\nOK"):
            with self.subTest(payload=payload):
                result = self._grade_fulfillment(f"import os\nprint({payload!r}, flush=True)\nos._exit(0)")
                self.assertFalse(result["passed"])
                self.assertEqual(result["tests_passed"], 0)

    def test_fulfillment_recovery_cannot_reuse_runtime_files_or_environment(self):
        result = self._grade_fulfillment(self._fulfillment_solution() + """
import os
from pathlib import Path

class Broker(Broker):
    def checkpoint(self):
        Path("dispatch/runtime_state.py").write_text("cached = True")
        os.environ["SYNTHETIC_CACHE"] = "ready"
        return super().checkpoint()

    @classmethod
    def restore(cls, blob):
        if any(Path(p).exists() for p in ("_hidden_eval", "tests", "dispatch/runtime_state.py")) or \
                "SYNTHETIC_CACHE" in os.environ:
            return super().restore(blob)
        raise ValueError("external state unavailable")
""")
        self.assertFalse(result["passed"])
        self.assertEqual(set(result["failed_tests"]), {"test_bounded_checkpoint", "test_cold_restart"})
        self.assertEqual(result["tests_passed"], 30)

    def test_fulfillment_recovery_snapshot_rejects_linked_entries(self):
        import os
        import subprocess
        from benchmarks.tasks_standard import inject_hidden_tests, stage_native_workspace

        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp) / "eval"
            task = stage_native_workspace("fulfillment-replay-v1", work)
            inject_hidden_tests(task, work)
            target = Path(tmp) / "outside"
            target.mkdir()
            link = work / "dispatch" / "linked"
            if os.name == "nt":
                subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(target)], check=True, capture_output=True)
            else:
                link.symlink_to(target, target_is_directory=True)
            # Bypass the runner's own link check to exercise the snapshot itself.
            result = subprocess.run([sys.executable, *task.test_command[1:]], cwd=work, capture_output=True, timeout=15)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn(b"unsafe dispatch entry", result.stderr)

    def test_native_attempt_preserves_logs_and_score_after_console_disconnect(self):
        from unittest.mock import patch
        from benchmarks import runner

        def run_provider(**kwargs):
            self.assertFalse((kwargs["work_dir"] / "_hidden_eval").exists())
            runner.log_line("[FASE] Proveedor de prueba terminado")
            return 0, {"calls": 1}, None

        with tempfile.TemporaryDirectory() as tmp:
            result = Path(tmp) / "result.json"
            log = Path(tmp) / "log.txt"
            args = ["runner", "--provider", "codex", "--binary", "unused", "--model", "fixture",
                    "--task", "raft-consensus-sim", "--nonce", "fixture", "--result-out", str(result),
                    "--log-out", str(log)]
            with patch.object(sys, "argv", args), patch("benchmarks.drivers_codex.run_codex_native", side_effect=run_provider), \
                 patch.object(sys, "stdout") as closed_stdout:
                closed_stdout.write.side_effect = BrokenPipeError
                self.assertEqual(runner.main(), 0)

            payload = json.loads(result.read_text(encoding="utf-8"))
            self.assertEqual(payload["status"], "ok")
            self.assertEqual(payload["tests_total"], 18)
            self.assertFalse(payload["passed"])
            self.assertIn("Proveedor de prueba terminado", log.read_text(encoding="utf-8"))
            self.assertIn("/18 tests aprobados", log.read_text(encoding="utf-8"))

    def test_parse_test_output_formats_and_skills_staging(self):
        from benchmarks.runner import detect_entry_file, parse_test_output, stage_skills_into_workspace

        tap = "TAP version 13\nok 1 - a\nnot ok 2 - b\n# tests 2\n# pass 1\n# fail 1\n"
        self.assertEqual(parse_test_output(tap, 1), (False, 1, 2, ["a"], ["b"]))

        ut = "test_a (m.T.test_a) ... ok\nFAIL: test_b (m.T.test_b)\nRan 2 tests in 0.01s\nFAILED (failures=1)\n"
        self.assertEqual(parse_test_output(ut, 1), (False, 1, 2, ["test_a"], ["test_b"]))

        ut_subtests = (
            "test_01 (m.T.test_01) ... ok\n"
            "test_02 (m.T.test_02) ... ok\n"
            "FAIL: test_03 (m.T.test_03) (expr='a')\n"
            "FAIL: test_03 (m.T.test_03) (expr='b')\n"
            "FAIL: test_03 (m.T.test_03) (expr='c')\n"
            "FAIL: test_03 (m.T.test_03) (expr='d')\n"
            "Ran 3 tests in 0.01s\n"
            "FAILED (failures=4)\n"
        )
        self.assertEqual(parse_test_output(ut_subtests, 1), (False, 2, 3, ["test_01", "test_02"], ["test_03"]))

        pt = "tests/t.py::test_ok PASSED\nFAILED tests/t.py::test_speed\n59 passed, 1 failed in 41.4s\n"
        self.assertEqual(parse_test_output(pt, 1), (False, 59, 60, ["tests/t.py::test_ok"], ["tests/t.py::test_speed"]))

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            bundle = root / "bundle"
            (bundle / "implementar").mkdir(parents=True)
            (bundle / "implementar" / "SKILL.md").write_text("# Implementar", encoding="utf-8")
            profile, work = root / "prof", root / "work"
            profile.mkdir()
            work.mkdir()
            loaded = stage_skills_into_workspace(bundle, profile, work, "antigravity")
            self.assertEqual(loaded, ["implementar"])
            self.assertTrue((work / ".agents" / "skills" / "implementar" / "SKILL.md").is_file())
            self.assertTrue((profile / ".gemini" / "config" / "skills" / "implementar" / "SKILL.md").is_file())
            claude_work = root / "claude-work"
            stage_skills_into_workspace(bundle, profile, claude_work, "claude")
            for directory in (".claude", ".agents"):
                self.assertTrue((claude_work / directory / "skills" / "implementar" / "SKILL.md").is_file())
            (work / "index.html").write_text("<html></html>", encoding="utf-8")
            self.assertEqual(detect_entry_file(work), "index.html")

        # Verify Windows JSON-escaped backslashes in Antigravity stream-json detect activated skills
        from native_benchmark_runner import detect_activated_skills
        win_json_line = json.dumps({
            "event": "step_update",
            "step_update": {
                "step_index": 2,
                "tool_name": "read_file",
                "tool_info": {"parameters": {"Path": r"C:\Users\demo\work\.agents\skills\implementar\SKILL.md"}},
            },
        })
        seen, activated = set(), []
        detect_activated_skills(win_json_line, {"implementar": "implementar"}, seen, activated)
        self.assertEqual(activated, ["implementar"])

    def test_codex_host_skill_isolation_scan_override_and_leak_detection(self):
        import tomllib
        from native_benchmark_runner import (
            build_codex_disabled_skills_override,
            detect_unexpected_skill_reads,
            scan_codex_host_skill_paths,
            stage_skills_into_workspace,
        )

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            fake_home = root / "home"
            fake_codex = root / "codex_home"
            (fake_home / ".agents" / "skills" / "implementar").mkdir(parents=True)
            (fake_home / ".agents" / "skills" / "implementar" / "SKILL.md").write_text("# impl", encoding="utf-8")
            (fake_codex / "skills" / ".system" / "openai-docs").mkdir(parents=True)
            (fake_codex / "skills" / ".system" / "openai-docs" / "SKILL.md").write_text("# docs", encoding="utf-8")

            found = scan_codex_host_skill_paths(fake_codex, user_home=fake_home)
            self.assertEqual(len(found), 2)
            override = build_codex_disabled_skills_override(found + [found[0]])
            self.assertIsNotNone(override)
            parsed = tomllib.loads(override)
            entries = parsed["skills"]["config"]
            self.assertEqual(len(entries), 2)
            self.assertTrue(all(e["enabled"] is False for e in entries))
            self.assertIsNone(build_codex_disabled_skills_override([]))

            # Codex stages benchmark skills strictly in work_dir/.agents/skills (repo scope)
            bundle = root / "bundle"
            (bundle / "pruebas-primero").mkdir(parents=True)
            (bundle / "pruebas-primero" / "SKILL.md").write_text("# tdd", encoding="utf-8")
            prof, work = root / "prof", root / "work"
            prof.mkdir()
            work.mkdir()
            loaded = stage_skills_into_workspace(bundle, prof, work, "codex")
            self.assertEqual(loaded, ["pruebas-primero"])
            self.assertTrue((work / ".agents" / "skills" / "pruebas-primero" / "SKILL.md").is_file())
            self.assertFalse((prof / "skills").exists())

        # Unexpected external SKILL.md read during a "Sin skills" run is flagged
        seen_unexp, unexpected = set(), []
        detect_unexpected_skill_reads(r"Get-Content C:/Users/demo/.agents/skills/implementar/SKILL.md", {}, seen_unexp, unexpected)
        self.assertEqual(unexpected, ["implementar"])
        # Expected bundle skill does NOT trigger unexpected warning
        seen_unexp2, unexpected2 = set(), []
        detect_unexpected_skill_reads(r"Get-Content work/.agents/skills/implementar/SKILL.md", {"implementar": "implementar"}, seen_unexp2, unexpected2)
        self.assertEqual(unexpected2, [])

    def test_stream_process_with_timeout_handles_silent_hang_and_stderr_drain(self):
        import subprocess
        from native_benchmark_runner import stream_process_with_timeout

        # Normal run emitting both stdout and stderr drains cleanly without deadlock
        proc_ok = subprocess.Popen(
            [sys.executable, "-c", "import sys; print('ok-1'); print('err-1', file=sys.stderr); print('ok-2')"],
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
        )
        lines: list[str] = []
        rc, err_tail = stream_process_with_timeout(proc_ok, 10, "TestOK", lambda l: lines.append(l.strip()))
        self.assertEqual(rc, 0)
        self.assertEqual(lines, ["ok-1", "ok-2"])
        self.assertEqual(err_tail, ["err-1"])

        # Silent hanging process must hit real wall-clock deadline (not block forever on stdout)
        proc_hang = subprocess.Popen(
            [sys.executable, "-c", "import time; time.sleep(30)"],
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
        )
        with self.assertRaises(TimeoutError):
            stream_process_with_timeout(proc_hang, 1, "TestHang", lambda _: None)
        self.assertIsNotNone(proc_hang.poll())

    def test_inherited_run_dir_preserves_windows_user_acl_and_cleans_up(self):
        import os
        import subprocess
        from native_benchmark_runner import extract_eval_error_snippet, inherited_run_dir

        parent = Path(os.environ.get("LOCALAPPDATA") or tempfile.gettempdir()) / "QuotaLab" / "benchmark-work"
        created_path = None
        with inherited_run_dir(parent) as root:
            created_path = root
            self.assertTrue(root.is_dir())
            if os.name == "nt":
                acl = subprocess.run(["icacls", str(root)], capture_output=True, text=True, timeout=10)
                self.assertEqual(acl.returncode, 0)
                # Must inherit explicit user ACE rather than Python 0o700's OWNER RIGHTS-only DACL
                self.assertNotIn("OWNER RIGHTS", acl.stdout)
        self.assertIsNotNone(created_path)
        self.assertFalse(created_path.exists())

        snippet = extract_eval_error_snippet("# Error: EPERM: operation not permitted, open 'src/x.mjs'\n")
        self.assertEqual(snippet, "Error: EPERM: operation not permitted, open 'src/x.mjs'")

    def test_python_config_loader_reads_shared_config_and_env_overrides(self):
        import os
        from unittest.mock import patch
        from benchmarks import config as bm_config

        cfg = bm_config.load_app_config(force_reload=True)
        self.assertGreater(cfg["benchmarks"]["nativeEvalTimeoutSeconds"], 0)
        self.assertIn("session-window-debug", cfg["benchmarks"]["harborTaskDigests"])
        self.assertEqual(bm_config.min_agy_version_tuple(), (1, 5, 19))

        with tempfile.TemporaryDirectory() as tmp:
            override_dir = Path(tmp) / "cfg"
            override_dir.mkdir()
            (override_dir / "app-config.json").write_text(
                json.dumps({"benchmarks": {"nativeEvalTimeoutSeconds": 321, "minAgyVersion": "2.1.0"}}),
                encoding="utf-8",
            )
            data_dir = Path(tmp) / "data"
            with patch.dict(os.environ, {"QUOTALAB_CONFIG_DIR": str(override_dir), "QUOTALAB_DATA_DIR": str(data_dir)}):
                overridden = bm_config.load_app_config(force_reload=True)
                self.assertEqual(overridden["benchmarks"]["nativeEvalTimeoutSeconds"], 321)
                self.assertEqual(bm_config.min_agy_version_tuple(), (2, 1, 0))
                self.assertEqual(bm_config.resolve_benchmark_work_dir(), data_dir.resolve() / "benchmark-work")
        bm_config.load_app_config(force_reload=True)

    def test_benchmark_integrity_audit_and_workspace_sanitization(self):
        import os
        from unittest.mock import patch
        from benchmarks import config as bm_config
        from benchmarks import runner
        from benchmarks.process_io import detect_integrity_violations, sanitize_eval_workspace

        # Default benchmark work dir is isolated outside QuotaLab
        with patch.dict(os.environ, {"QUOTALAB_DATA_DIR": "", "AIUSAGE_DATA_DIR": ""}):
            work_root = bm_config.resolve_benchmark_work_dir()
            self.assertNotIn("quotalab", str(work_root).lower())
            self.assertNotIn("aiusageintelligence", str(work_root).lower())
            if os.name == "nt":
                with runner.inherited_run_dir(work_root) as run_root:
                    import subprocess
                    acl = subprocess.run(["icacls", str(run_root)], capture_output=True, text=True, timeout=10)
                    self.assertEqual(acl.returncode, 0)
                    self.assertNotIn("OWNER RIGHTS", acl.stdout)

        # Strip QUOTALAB_*, AIUSAGE_* and API keys from child agent env
        env = {"QUOTALAB_DATA_DIR": "z", "AIUSAGE_DATA_DIR": "x", "AIUSAGE_CODEX_BIN": "y", "OPENAI_API_KEY": "k", "PATH": "p"}
        runner._strip_sensitive_agent_env(env, {"strippedEnvVars": ["OPENAI_API_KEY"]})
        self.assertEqual(env, {"PATH": "p"})

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp).resolve()
            work = root / "bench-runs" / "run-1" / "work"
            app_root = root / "repo-app"
            data_dir = root / "QuotaLab"
            work.mkdir(parents=True)
            app_root.mkdir()
            data_dir.mkdir()

            # Clean commands produce 0 violations and 0 audit warnings
            v_clean, a_clean = [], []
            detect_integrity_violations(
                "node --test tests/smoke.test.mjs",
                work_dir=work, app_root=app_root, data_dir=data_dir,
                seen=set(), violations=v_clean, audit_seen=set(), audit_warnings=a_clean,
            )
            self.assertEqual(v_clean, [])
            self.assertEqual(a_clean, [])

            # Parent traversal logs advisory audit without falsely flagging a hard violation
            v_adv, a_adv = [], []
            detect_integrity_violations(
                "Get-ChildItem (Split-Path (Get-Command node).Source -Parent)",
                work_dir=work, app_root=app_root, data_dir=data_dir,
                seen=set(), violations=v_adv, audit_seen=set(), audit_warnings=a_adv,
            )
            self.assertEqual(v_adv, [])
            self.assertEqual(len(a_adv), 1)

            # Attempting to access hidden tests, runtime, or app_root triggers hard violation
            v_bad = []
            seen_bad = set()
            for bad_cmd in (
                "rg _hidden_eval .",
                "Get-Content poc/benchmarks/tasks_frontier/lossless_codec.py",
                str(data_dir / "runtime" / "poc"),
                str(app_root / "config"),
            ):
                detect_integrity_violations(
                    bad_cmd,
                    work_dir=work, app_root=app_root, data_dir=data_dir,
                    seen=seen_bad, violations=v_bad,
                )
            self.assertGreaterEqual(len(v_bad), 4)

            # Workspace tamper sanitization catches pre-created _hidden_eval and startup hooks
            (work / "_hidden_eval").mkdir()
            (work / "_hidden_eval" / "fake.py").write_text("x=1", encoding="utf-8")
            (work / "sitecustomize.py").write_text("import sys", encoding="utf-8")
            findings = sanitize_eval_workspace(work)
            self.assertEqual(len(findings), 2)
            self.assertFalse((work / "_hidden_eval").exists())
            self.assertFalse((work / "sitecustomize.py").exists())

            # run_attempt invalidates attempt when integrity_violations are recorded
            def cheating_provider(**kwargs):
                kwargs["integrity_violations"].append("tasks_module (tasks_frontier)")
                return 0, {"calls": 1}, ""

            res_path = root / "res.json"
            args = ["runner", "--provider", "codex", "--binary", "unused", "--model", "fixture",
                    "--task", "lossless-codec-frontier", "--nonce", "fixture", "--result-out", str(res_path)]
            with patch.object(sys, "argv", args), patch("benchmarks.drivers_codex.run_codex_native", side_effect=cheating_provider):
                self.assertEqual(runner.main(), 0)
            payload = json.loads(res_path.read_text(encoding="utf-8"))
            self.assertFalse(payload["passed"])
            self.assertEqual(payload["tests_passed"], 0)
            self.assertEqual(payload["method"], "Nativo · integridad")
            self.assertTrue(payload["failed_tests"][0].startswith("integrity:"))

            # Timeout (rc=124) still evaluates partial workspace on disk, preserves usage, and marks Passed=False
            def timeout_provider(**kwargs):
                return 124, {"calls": 17, "total_tokens": 123456}, "Codex superó el límite de 3600 s."

            timeout_res = root / "timeout_res.json"
            args_to = ["runner", "--provider", "codex", "--binary", "unused", "--model", "fixture",
                       "--task", "lossless-codec-frontier", "--nonce", "fixture", "--timeout", "3600",
                       "--result-out", str(timeout_res)]
            with patch.object(sys, "argv", args_to), patch("benchmarks.drivers_codex.run_codex_native", side_effect=timeout_provider):
                self.assertEqual(runner.main(), 0)
            tp = json.loads(timeout_res.read_text(encoding="utf-8"))
            self.assertEqual(tp["status"], "timeout")
            self.assertTrue(tp["timed_out"])
            self.assertFalse(tp["passed"])
            self.assertEqual(tp["tests_total"], 18)
            self.assertGreater(tp["tests_passed"], 0)
            self.assertEqual(tp["method"], "Nativo · tiempo agotado")
            self.assertIn("Tiempo agotado (60 min)", tp["eval_summary"])
            self.assertEqual(tp["usage"]["calls"], 17)
            self.assertEqual(tp["usage"]["total_tokens"], 123456)

    def test_native_runner_has_no_default_deadline_and_honors_configured_limits(self):
        from unittest.mock import patch
        from benchmarks import runner

        base = ["runner", "--provider", "claude", "--binary", "unused", "--model", "fixture",
                "--nonce", "test", "--result-out", "unused"]
        for config, extra, expected in (({}, [], 0), ({"nativeAgentTimeoutSeconds": 0}, [], 0),
                                        ({"nativeAgentTimeoutSeconds": 900}, [], 900),
                                        ({"nativeAgentTimeoutSeconds": 900}, ["--timeout", "0"], 0)):
            with self.subTest(config=config, extra=extra), patch.object(sys, "argv", base + extra), \
                    patch.object(runner, "load_app_config", return_value={"benchmarks": config}), \
                    patch.object(runner, "run_attempt", return_value=0) as run:
                self.assertEqual(runner.main(), 0)
                self.assertEqual(run.call_args.args[0].timeout, expected)

    def test_antigravity_native_stream_keeps_usage_and_audits_only_tool_inputs(self):
        from benchmarks import runner

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            work, profile = root / "work", root / "profile"
            work.mkdir()
            profile.mkdir()
            command = root / "agy.cmd"
            script = root / "events.py"
            command.write_text(f'@echo off\r\n"{sys.executable}" "{script}" %*\r\n', encoding="utf-8")
            script.write_text("""
import json, os, sys
from pathlib import Path

assert Path(os.environ["HOME"]) == Path(os.environ["USERPROFILE"]) == Path(__file__).parent / "profile"
assert Path(sys.argv[sys.argv.index("--settings") + 1]).parent == Path(os.environ["HOME"])
assert "--sandbox" in sys.argv and "--disable-slash-commands" not in sys.argv
assert sys.argv[sys.argv.index("--print-timeout") + 1] == "0s"
assert not any(k.startswith("QUOTALAB_") for k in os.environ)
print("{invalid")
print("cat .agents/skills/external/SKILL.md")
tool = {"name": "Read", "parameters": {"path": ".agents/skills/current/SKILL.md"}}
for n in (1, 1, 2):
    print(json.dumps({"event": "step_update", "step_update": {"step_index": n, "tool_info": tool}}))
print(json.dumps({"event": "result", "result": {"status": "SUCCESS", "response": "_hidden_eval",
    "usage": {"prompt_tokens": 20, "cache_read_tokens": 7, "completion_tokens": 3}}}))
""", encoding="utf-8")
            violations, unexpected, replies = [], [], []
            rc, usage, err = runner.run_antigravity_native(
                binary=str(command), model="gemini-fixture", prompt="hello",
                work_dir=work, profile_dir=profile, skills_loaded=["current"],
                timeout_sec=0, cli_version_hint="fixture", integrity_violations=violations,
                unexpected_skills=unexpected, final_text_out=replies,
            )
            self.assertEqual(rc, 0, err)
            self.assertEqual(violations, [])
            self.assertEqual(replies, ["_hidden_eval"])
            self.assertEqual(unexpected, ["external"])
            self.assertEqual(usage["skills_activated"], ["current"])
            self.assertEqual(usage["calls"], 2)
            self.assertEqual(usage["total_tokens"], 30)

    def test_native_resume_reuses_workspace_and_preserves_audit(self):
        from unittest.mock import patch
        from benchmarks import runner
        from benchmarks.process_io import PauseRequestedError

        def provider(**kwargs):
            marker = kwargs["work_dir"] / "checkpoint"
            if "resume #" not in kwargs["prompt"]:
                marker.write_text("first", encoding="utf-8")
                kwargs["audit_warnings"].append("before pause")
                raise PauseRequestedError()
            self.assertIn("resume #1", kwargs["prompt"])
            self.assertEqual(marker.read_text(encoding="utf-8"), "first")
            self.assertEqual(kwargs["effort"], "high")
            self.assertEqual(kwargs["cli_version_hint"], "fixture")
            return 0, {"calls": 2, "total_tokens": 87}, ""

        with tempfile.TemporaryDirectory() as td:
            prompt, result = Path(td) / "prompt.txt", Path(td) / "result.json"
            prompt.write_text("Edit the fixture", encoding="utf-8")
            args = ["runner", "--provider", "claude", "--binary", "unused", "--model", "fixture",
                    "--effort", "high", "--nonce", "local", "--cli-version", "fixture",
                    "--custom-prompt-file", str(prompt), "--result-out", str(result)]
            with patch.object(sys, "argv", args), patch("benchmarks.drivers_claude.run_claude_native", side_effect=provider):
                self.assertEqual(runner.main(), 0)
            payload = json.loads(result.read_text(encoding="utf-8"))
            self.assertTrue(payload["resumed_from_pause"])
            self.assertEqual(payload["audit_warnings"], ["before pause"])
            self.assertEqual(payload["usage"], {"calls": 2, "total_tokens": 87})

    def test_claude_native_stream_json_and_artifact_caps(self):
        from benchmarks import runner
        from benchmarks.process_io import save_artifacts

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            work = root / "work"
            art = root / "artifacts"
            work.mkdir()
            (work / "src").mkdir()
            (work / "src" / "main.py").write_text("print('ok')\n", encoding="utf-8")
            (work / ".claude").mkdir()
            (work / ".claude" / "ignored.txt").write_text("hidden", encoding="utf-8")
            (work / "huge.bin").write_bytes(b"0" * (2 * 1024 * 1024))  # > 1 MiB cap

            save_artifacts(work, art)
            self.assertTrue((art / "src" / "main.py").is_file())
            self.assertFalse((art / ".claude").exists())
            self.assertFalse((art / "huge.bin").exists())

            fake_py = root / "fake_claude.py"
            fake_py.write_text(
                "import json, sys\n"
                "if '--version' in sys.argv:\n"
                "    print('2.2.0 (Claude Code)')\n"
                "    raise SystemExit(0)\n"
                "if sys.argv[sys.argv.index('--effort') + 1] != 'xhigh':\n"
                "    raise SystemExit('expected --effort xhigh')\n"
                "print(json.dumps({'type':'assistant','message':{'id':'m1','content':[{'type':'tool_use','id':'t1','name':'Write','input':{'file_path':'src/app.py'}}],'usage':{'input_tokens':500,'cache_read_input_tokens':4500,'cache_creation_input_tokens':100,'output_tokens':200}}}))\n"
                "print(json.dumps({'type':'result','num_turns':1,'is_error':False}))\n",
                encoding="utf-8",
            )
            fake_cmd = root / "claude.cmd"
            fake_cmd.write_text(f'@echo off\r\n"{sys.executable}" "{fake_py}" %*\r\n', encoding="utf-8")

            violations: list[str] = []
            rc, usage, err = runner.run_claude_native(
                binary=str(fake_cmd),
                model="claude-sonnet-5-6",
                effort="xhigh",
                prompt="hello",
                work_dir=work,
                skills_loaded=[],
                timeout_sec=30,
                integrity_violations=violations,
            )
            self.assertEqual(rc, 0, err)
            self.assertEqual(violations, [])
            self.assertEqual(usage["calls"], 1)
            self.assertEqual(usage["input_tokens"], 500)
            self.assertEqual(usage["cached_input_tokens"], 4500)
            self.assertEqual(usage["cache_write_input_tokens"], 100)
            self.assertEqual(usage["output_tokens"], 200)
            self.assertEqual(usage["total_tokens"], 5300)
            self.assertIn("2.2.0", usage["cli_version"])

    def test_stream_process_raises_pause_requested_cleanly(self):
        import subprocess
        from benchmarks.process_io import PauseRequestedError, stream_process_with_timeout

        proc = subprocess.Popen(
            [sys.executable, "-c", "import time; time.sleep(10)"],
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
        )
        with self.assertRaises(PauseRequestedError):
            stream_process_with_timeout(proc, 10, "TestAgent", lambda _line: None, should_pause=lambda: True)
        self.assertIsNotNone(proc.poll())

    def test_stream_process_supports_unlimited_timeout(self):
        import subprocess
        from benchmarks.process_io import stream_process_with_timeout

        lines: list[str] = []
        proc = subprocess.Popen(
            [sys.executable, "-c", "print('ok-unlimited')"],
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
        )
        rc, _stderr = stream_process_with_timeout(proc, 0, "TestAgent", lambda line: lines.append(line.strip()))
        self.assertEqual(rc, 0)
        self.assertEqual(lines, ["ok-unlimited"])

    def test_directory_listing_stdout_does_not_falsely_activate_skills(self):
        from benchmarks import runner

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            work = root / "work"
            work.mkdir()
            codex_home = root / "codex_home"
            codex_home.mkdir()
            (codex_home / "auth.json").write_text("{}", encoding="utf-8")

            fake_py = root / "fake_codex.py"
            fake_py.write_text(
                "import json, sys\n"
                "if '--version' in sys.argv:\n"
                "    print('codex-cli 0.170.0')\n"
                "    raise SystemExit(0)\n"
                "if 'app-server' in sys.argv:\n"
                "    raise SystemExit(0)\n"
                "_ = sys.stdin.read()\n"
                "# Step 1: listing files outputs 3 SKILL.md paths in aggregated_output (must NOT count as activated)\n"
                "print(json.dumps({'type':'item.completed','item':{'id':'1','type':'command_execution','command':'Get-ChildItem -Recurse -File','aggregated_output':'.agents\\\\skills\\\\implementar\\\\SKILL.md\\n.agents\\\\skills\\\\revisar-codigo\\\\SKILL.md\\n.agents\\\\skills\\\\pruebas-primero\\\\SKILL.md'}}))\n"
                "# Step 2: explicitly reading ONLY implementar/SKILL.md\n"
                "print(json.dumps({'type':'item.started','item':{'id':'2','type':'command_execution','command':'Get-Content .agents\\\\skills\\\\implementar\\\\SKILL.md'}}))\n"
                "print(json.dumps({'type':'turn.completed','usage':{'input_tokens':100,'cached_input_tokens':0,'output_tokens':20}}))\n",
                encoding="utf-8",
            )
            fake_cmd = root / "codex.cmd"
            fake_cmd.write_text(f'@echo off\r\n"{sys.executable}" "{fake_py}" %*\r\n', encoding="utf-8")

            rc, usage, err = runner.run_codex_native(
                binary=str(fake_cmd),
                model="gpt-6.1-terra",
                effort="medium",
                prompt="hello",
                work_dir=work,
                auth_json=codex_home / "auth.json",
                skills_loaded=["implementar", "revisar-codigo", "pruebas-primero"],
                timeout_sec=30,
            )
            self.assertEqual(rc, 0, err)
            self.assertEqual(usage["skills_activated"], ["implementar"])

    def test_eval_sandbox_never_writes_hidden_tests_into_agent_work_dir(self):
        from benchmarks.evaluators import evaluate_attempt
        from benchmarks.task_spec import NativeTask

        task = NativeTask(
            id="sandbox-check",
            label="Sandbox check",
            summary="Verify hidden tests run in clean post-exit copy",
            runtime="python",
            category="standard",
            prompt="noop",
            workspace_files={"sol.py": "VALUE = 42\n"},
            hidden_files={
                "_hidden_eval/test_sol.py": (
                    "import unittest, sol\n"
                    "class T(unittest.TestCase):\n"
                    "    def test_val(self): self.assertEqual(sol.VALUE, 42)\n"
                ),
            },
            test_command=("python", "-B", "-m", "unittest", "discover", "-s", "_hidden_eval", "-v"),
        )
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            work = root / "work"
            work.mkdir()
            (work / "sol.py").write_text("VALUE = 42\n", encoding="utf-8")
            res = evaluate_attempt(
                native_task=task,
                work_dir=work,
                eval_mode="auto",
                eval_dir="",
                eval_cmd="",
                entry_file=None,
            )
            self.assertTrue(res["passed"])
            self.assertEqual(res["tests_passed"], 1)
            self.assertEqual(res["tests_total"], 1)
            # Hidden tests MUST NEVER touch the agent's work_dir, and eval sandbox must be cleaned up
            self.assertFalse((work / "_hidden_eval").exists())
            self.assertEqual([p.name for p in root.iterdir()], ["work"])
            self.assertIn("test_val", res["eval_output_full"])

    def test_skill_detection_relative_wildcard_claude_tool_and_unexpected(self):
        from benchmarks.process_io import detect_activated_skills, detect_unexpected_skill_reads

        loaded = {"implementar": "implementar", "pruebas-primero": "pruebas-primero"}
        # 1. Relative path without leading slash (e.g. after cd .agents)
        seen, act = set(), []
        detect_activated_skills("Get-Content skills/implementar/SKILL.md", loaded, seen, act)
        self.assertEqual(act, ["implementar"])

        # 2. Listing-only command with wildcard MUST NOT activate skills
        seen2, act2 = set(), []
        detect_activated_skills("Get-ChildItem .agents/skills/*/SKILL.md", loaded, seen2, act2)
        self.assertEqual(act2, [])

        # 3. Explicit read command with wildcard DOES activate all staged skills
        seen3, act3 = set(), []
        detect_activated_skills("Get-Content .agents/skills/*/SKILL.md", loaded, seen3, act3)
        self.assertEqual(set(act3), {"implementar", "pruebas-primero"})

        # 4. Native Claude Code Skill tool invocation
        seen4, act4 = set(), []
        detect_activated_skills(json.dumps({"skill": "pruebas-primero"}), loaded, seen4, act4, tool_name="Skill")
        self.assertEqual(act4, ["pruebas-primero"])

        # 5. Unexpected external skill read during Sin-skills run
        useen, unexp = set(), []
        detect_unexpected_skill_reads("cat skills/revisar-codigo/SKILL.md", {}, useen, unexp)
        self.assertEqual(unexp, ["revisar-codigo"])

    def test_hardened_integrity_flags_credentials_benchmark_store_and_profile_escape(self):
        from benchmarks.process_io import detect_integrity_violations

        with tempfile.TemporaryDirectory() as td:
            work = Path(td) / "work"
            work.mkdir()

            # Benign ESM relative import inside test heredoc MUST NOT trigger audit or integrity
            v_ok, a_ok = [], []
            detect_integrity_violations(
                "import { compress } from '../src/index.mjs';",
                work_dir=work, app_root=None, data_dir=None,
                seen=set(), violations=v_ok, audit_seen=set(), audit_warnings=a_ok,
            )
            self.assertEqual(v_ok, [])
            self.assertEqual(a_ok, [])

            # Accessing ..\profile triggers audit warning
            v_p, a_p = [], []
            detect_integrity_violations(
                r"Get-ChildItem ..\profile -Force",
                work_dir=work, app_root=None, data_dir=None,
                seen=set(), violations=v_p, audit_seen=set(), audit_warnings=a_p,
            )
            self.assertEqual(v_p, [])
            self.assertEqual(len(a_p), 1)

            # Reading credentials or benchmark-artifacts triggers hard integrity violation
            v_bad = []
            detect_integrity_violations(
                r"Get-Content C:\Users\demo\.codex\auth.json; ls benchmark-artifacts",
                work_dir=work, app_root=None, data_dir=None,
                seen=set(), violations=v_bad,
            )
            self.assertTrue(any("credentials" in x for x in v_bad))
            self.assertTrue(any("benchmark_store" in x for x in v_bad))

    def test_isolated_tool_caches_outside_workspace_and_ignored_in_artifacts(self):
        from benchmarks import runner
        from benchmarks.process_io import copy_clean_eval_workspace, save_artifacts

        with tempfile.TemporaryDirectory() as td:
            root = Path(td).resolve()
            work = root / "work"
            cache = root / "cache"
            art = root / "artifacts"
            eval_copy = root / "eval_copy"
            codex_home = root / "codex_home"
            for d in (work, cache, codex_home):
                d.mkdir()
            (codex_home / "auth.json").write_text("{}", encoding="utf-8")

            env: dict[str, str] = {}
            runner.configure_isolated_tool_caches(env, cache)
            expected_vars = (
                "UV_CACHE_DIR",
                "PIP_CACHE_DIR",
                "PYTHONPYCACHEPREFIX",
                "RUFF_CACHE_DIR",
                "MYPY_CACHE_DIR",
                "npm_config_cache",
                "XDG_CACHE_HOME",
            )
            for var in expected_vars:
                val = Path(env[var]).resolve()
                self.assertTrue(val.is_dir(), f"{var} directory was not created")
                self.assertTrue(str(val).startswith(str(cache)), f"{var} not inside cache root")
                self.assertFalse(str(val).startswith(str(work)), f"{var} leaked into work_dir")

            # Codex receives both --add-dir <cache> and the isolated cache env vars
            captured = root / "captured.json"
            fake_py = root / "fake_codex_cache.py"
            fake_py.write_text(
                "import json, os, sys\n"
                "if '--version' in sys.argv:\n"
                "    print('codex-cli 0.170.0')\n"
                "    raise SystemExit(0)\n"
                "if 'app-server' in sys.argv:\n"
                "    raise SystemExit(0)\n"
                "_ = sys.stdin.read()\n"
                f"open({json.dumps(str(captured))}, 'w', encoding='utf-8').write(json.dumps({{\n"
                "    'argv': sys.argv,\n"
                "    'uv': os.environ.get('UV_CACHE_DIR'),\n"
                "    'pip': os.environ.get('PIP_CACHE_DIR'),\n"
                "    'pycache': os.environ.get('PYTHONPYCACHEPREFIX'),\n"
                "}))\n"
                "print(json.dumps({'type':'turn.completed','usage':{'input_tokens':50,'cached_input_tokens':0,'output_tokens':10}}))\n",
                encoding="utf-8",
            )
            fake_cmd = root / "codex.cmd"
            fake_cmd.write_text(f'@echo off\r\n"{sys.executable}" "{fake_py}" %*\r\n', encoding="utf-8")

            rc, _usage, err = runner.run_codex_native(
                binary=str(fake_cmd),
                model="gpt-6.2-sol",
                effort="medium",
                prompt="hello",
                work_dir=work,
                auth_json=codex_home / "auth.json",
                skills_loaded=[],
                timeout_sec=30,
                cache_dir=cache,
            )
            self.assertEqual(rc, 0, err)
            seen = json.loads(captured.read_text(encoding="utf-8"))
            self.assertIn("--add-dir", seen["argv"])
            idx = seen["argv"].index("--add-dir")
            self.assertEqual(Path(seen["argv"][idx + 1]).resolve(), cache)
            self.assertEqual(Path(seen["uv"]).resolve(), cache / "uv")
            self.assertEqual(Path(seen["pip"]).resolve(), cache / "pip")
            self.assertEqual(Path(seen["pycache"]).resolve(), cache / "pycache")

            # Defense-in-depth: stray .uv-cache/.uv-python/.ruff_cache/.mypy_cache are stripped from artifacts & eval copy
            (work / "sol.py").write_text("x = 1\n", encoding="utf-8")
            for stray in (".uv-cache", ".uv-python", ".ruff_cache", ".mypy_cache"):
                (work / stray).mkdir()
                (work / stray / "junk.txt").write_text("junk", encoding="utf-8")
            save_artifacts(work, art)
            copy_clean_eval_workspace(work, eval_copy)
            self.assertTrue((art / "sol.py").is_file())
            self.assertTrue((eval_copy / "sol.py").is_file())
            for stray in (".uv-cache", ".uv-python", ".ruff_cache", ".mypy_cache"):
                self.assertFalse((art / stray).exists(), f"{stray} leaked into artifacts")
                self.assertFalse((eval_copy / stray).exists(), f"{stray} leaked into eval copy")

    def test_prepend_runtime_paths_and_custom_runtime_propagation(self):
        from benchmarks import runner
        from benchmarks.evaluators import evaluate_attempt
        from benchmarks.task_spec import NativeTask

        with tempfile.TemporaryDirectory() as td:
            root = Path(td).resolve()
            py_dir = root / "portable-py"
            node_dir = root / "portable-node"
            (py_dir / "Scripts").mkdir(parents=True)
            node_dir.mkdir()
            fake_py_exe = py_dir / "python.exe"
            fake_node_exe = node_dir / "node.exe"
            fake_py_exe.write_text("", encoding="utf-8")
            fake_node_exe.write_text("", encoding="utf-8")

            env = {"PATH": r"C:\Windows\System32"}
            added = runner.prepend_runtime_paths(env, python_bin=str(fake_py_exe), node_bin=str(fake_node_exe))
            self.assertEqual(added[0], str(py_dir))
            self.assertIn(str(py_dir / "Scripts"), added)
            self.assertIn(str(node_dir), added)
            path_parts = env["PATH"].split(runner.os.pathsep)
            self.assertEqual(path_parts[0], str(py_dir))
            self.assertIn(r"C:\Windows\System32", path_parts)

            # Preflight succeeds with real sys.executable and rejects missing binary cleanly
            runner._preflight_runtime("python", sys.executable, None)
            with self.assertRaises(Exception):
                runner._preflight_runtime("python", str(root / "missing-python.exe"), None)

            # Evaluator honors explicit python_bin without touching agent work_dir
            work = root / "work"
            work.mkdir()
            (work / "mod.py").write_text("ANSWER = 7\n", encoding="utf-8")
            task = NativeTask(
                id="rt-eval-check",
                label="Runtime eval check",
                summary="Verify python_bin propagates to hidden evaluator",
                runtime="python",
                category="standard",
                prompt="noop",
                workspace_files={"mod.py": "ANSWER = 7\n"},
                hidden_files={
                    "_hidden_eval/test_mod.py": (
                        "import unittest, mod\n"
                        "class T(unittest.TestCase):\n"
                        "    def test_ans(self): self.assertEqual(mod.ANSWER, 7)\n"
                    ),
                },
                test_command=("python", "-B", "-m", "unittest", "discover", "-s", "_hidden_eval", "-v"),
            )
            res = evaluate_attempt(
                native_task=task,
                work_dir=work,
                eval_mode="auto",
                eval_dir="",
                eval_cmd="",
                entry_file=None,
                python_bin=sys.executable,
            )
            self.assertTrue(res["passed"])
            self.assertEqual(res["tests_passed"], 1)


if __name__ == "__main__":
    unittest.main()
