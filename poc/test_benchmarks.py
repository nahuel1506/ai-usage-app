"""Unit tests for isolated benchmark adapters (anti-cache nonce, skills bundle, version check, usage)."""

import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))

from benchmark_isolation import (
    apply_cache_nonce,
    extract_codex_usage_from_logs,
    load_skills_bundle,
    normalize_usage_summary,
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


if __name__ == "__main__":
    unittest.main()
