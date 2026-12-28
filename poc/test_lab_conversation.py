"""Project runs expose public CLI messages, never tool payloads or reasoning."""
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
from benchmarks.native_drivers import run_native_driver
from benchmarks.native_stream import NativeStream


class LabConversation(unittest.TestCase):
    def replay(self, provider, events):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            auth = root / "auth.json"
            auth.write_text("{}")
            messages, report = [], []

            def play(*args, on_event, **kwargs):
                for event in events:
                    on_event(event)
                return 0

            with patch.object(NativeStream, "run", side_effect=play), \
                    patch("benchmarks.drivers_codex.discover_codex_host_skill_paths", return_value=[]):
                code, _, detail = run_native_driver(
                    provider, binary="fixture", model="example", effort="medium", work_dir=root,
                    profile_dir=root, prompt="Probá la copia.", skills_loaded=[], auth_json=auth,
                    timeout_sec=0, isolated_lab=True, cli_version_hint="1", final_text_out=report,
                    conversation=lambda kind, text: messages.append((kind, text)),
                )
        return code, detail, messages, report

    def test_claude_denied_tool_is_visible_without_losing_a_successful_copy(self):
        code, _, messages, report = self.replay("claude", [
            {"type": "assistant", "message": {"content": [
                {"type": "thinking", "thinking": "privado"},
                {"type": "text", "text": "Voy a compilar.\nEn esta copia."},
                {"type": "tool_use", "id": "a", "name": "Bash", "input": {"command": "privado"}},
            ]}},
            {"type": "user", "message": {"content": [
                {"type": "tool_result", "tool_use_id": "a", "is_error": True, "content": "EACCES privado"}]}},
            {"type": "assistant", "message": {"content": [{"type": "text", "text": "Listo"}]}},
            {"type": "result", "result": "Listo", "is_error": False,
             "permission_denials": [{"tool_name": "Bash", "tool_use_id": "a", "tool_input": "privado"}]},
        ])
        self.assertEqual(code, 0)
        self.assertEqual(report, ["Listo"])
        self.assertEqual([k for k, _ in messages], ["assistant", "tool", "warning", "assistant"])
        self.assertIn("permiso", messages[2][1].lower())
        self.assertEqual(messages[0][1], "Voy a compilar.\nEn esta copia.")
        self.assertNotIn("privado", str(messages))

    def test_terminal_failure_overrides_zero_process_code(self):
        code, detail, messages, report = self.replay("claude", [
            {"type": "result", "is_error": True, "errors": ["No se pudo compilar"],
             "permission_denials": [{"tool_name": "Bash", "tool_input": "privado"}]},
        ])
        self.assertNotEqual(code, 0)
        self.assertIn("No se pudo compilar", detail)
        self.assertEqual(report, [])
        self.assertIn("Bash", str(messages))
        self.assertNotIn("privado", str(messages))

    def test_codex_keeps_intermediate_messages_out_of_the_report(self):
        shell = {"type": "command_execution", "id": "cmd", "command": "privado"}
        code, _, messages, report = self.replay("codex", [
            {"type": "item.completed", "item": {"type": "agent_message", "text": "Reviso"}},
            {"type": "item.started", "item": shell},
            {"type": "item.completed", "item": shell},
            {"type": "item.completed", "item": {"type": "reasoning", "text": "privado"}},
            {"type": "item.completed", "item": {"type": "agent_message", "text": "Listo"}},
        ])
        self.assertEqual(code, 0)
        self.assertEqual(report, ["Listo"])
        self.assertEqual([k for k, _ in messages], ["assistant", "tool", "assistant"])
        self.assertNotIn("privado", str(messages))

    def test_antigravity_public_steps_and_result(self):
        code, _, messages, report = self.replay("antigravity", [
            {"event": "step_update", "step_update": {"step_type": "agent_response", "state": "DONE",
                                                       "text": "Reviso", "thinking": "privado"}},
            {"event": "step_update", "step_update": {"tool_name": "run_command", "step_index": 0}},
            {"event": "step_update", "step_update": {"tool_name": "run_command", "step_index": 0}},
            {"event": "result", "result": {"response": "Listo", "status": "SUCCESS"}},
        ])
        self.assertEqual(code, 0)
        self.assertEqual(report, ["Listo"])
        self.assertEqual(messages, [("assistant", "Reviso"), ("tool", "run_command"), ("assistant", "Listo")])
