"""Laboratory delivery protocol. Providers are simulated and receive synthetic data."""
import json
import os
from pathlib import Path
import sys
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parent))

from benchmarks.lab_agent import AGENT_NAME, provider_answer, solve
from benchmarks.lab_box import Box, image_id


class LaboratoryProtocol(unittest.TestCase):
    def test_final_edit_does_not_need_an_acknowledgement_turn(self):
        box = Mock()
        box.run.return_value = 0, ""
        answer = Mock(side_effect=[({"command": "echo ok > result", "done": True}, 25)])
        usage = []
        result = solve(box, "task", 60, answer, lambda _: None, usage=usage.append)
        self.assertEqual((result["calls"], result["tokens"]), (1, 25))
        self.assertEqual(usage[0]["measuredTokens"], 25)
        self.assertEqual(box.run.call_count, 1)
        self.assertIn("echo ok > result", box.run.call_args.args[0])
        self.assertNotIn("report", result)

    def test_failed_delivery_can_be_corrected_and_only_last_report_survives(self):
        box = Mock()
        box.run.side_effect = [(2, "context " * 5000 + "syntax error on line 10"), (0, "")]
        answer = Mock(side_effect=[
            ({"command": "broken", "done": True, "report": "premature conclusion"}, 5),
            ({"command": "correct", "done": True, "report": "fixed"}, 10),
        ])
        result = solve(box, "task", 60, answer, lambda _: None)
        self.assertEqual((result["calls"], result["tokens"], result["report"]), (2, 15, "fixed"))
        second = answer.call_args.args[0]
        self.assertNotIn("premature conclusion", second)
        latest = json.loads(second.split("Recent tool history:\n")[1])
        self.assertEqual(latest["exit"], 2)
        self.assertIn("syntax error on line 10", latest["output"])

    def test_failed_final_command_cannot_pass_by_acknowledgement_or_last_step(self):
        for limit in (1, 2):
            box = Mock()
            box.run.return_value = 9, ""
            answer = Mock(side_effect=[({"command": "exit 9", "done": True}, 3),
                                       ({"command": "", "done": True}, 1)])
            with self.subTest(limit=limit), self.assertRaisesRegex(RuntimeError, "código 9"):
                solve(box, "task", 60, answer, lambda _: None, max_steps=limit)
            self.assertEqual(answer.call_count, limit)

    def test_review_returns_report_without_forcing_code_or_a_command(self):
        box = Mock()
        answer = Mock(return_value=({"command": "", "done": True, "report": "  Sin hallazgos.  "}, 7))
        result = solve(box, "Revisá la lógica", 60, answer, lambda _: None,
                       context='{"files":["src/suma.py"]}', review=True, max_steps=1)
        self.assertEqual(result["report"], "Sin hallazgos.")
        box.run.assert_not_called()
        prompt = answer.call_args.args[0]
        self.assertIn("src/suma.py", prompt)
        self.assertIn("read-only", prompt)
        self.assertNotIn(str(Path.cwd()), prompt)

    def test_invalid_reports_and_instruction_fields_fail_before_execution(self):
        for extra in ({}, {"report": " "}, {"report": 1}, {"report": None}, {"report": "a\0b"},
                      {"report": "x"*32001}, {"report": "ok", "extra": "ignored"}):
            box = Mock()
            with self.subTest(fields=list(extra)), self.assertRaises(ValueError):
                solve(box, "review", 60, lambda *_: (dict(command="cat x", done=True, **extra), 1),
                      lambda _: None, review=True)
            box.run.assert_not_called()

    def test_invalid_limits_or_context_cannot_consume_quota(self):
        for options in (dict(max_steps=0), dict(max_steps=241), dict(max_steps=True),
                        dict(max_steps=1.5), dict(context="x"*12001), dict(context=[])):
            answer = Mock()
            with self.subTest(fields=list(options)), self.assertRaises(ValueError):
                solve(Mock(), "task", 10, answer, lambda _: None, **options)
            answer.assert_not_called()

    def test_unlimited_model_can_finish_after_two_hours_but_steps_and_commands_stay_bounded(self):
        box = Mock()
        box.run.return_value = 0, ""
        answer = Mock(return_value=({"command":"echo ok","done":True,"report":"Done"}, 17))
        with patch("benchmarks.lab_agent.time.monotonic", side_effect=[0, 1, 8000, 8001, 8002]):
            result = solve(box, "task", 0, answer, lambda _: None, max_steps=1)
        self.assertIsNone(answer.call_args.args[1])
        self.assertEqual(result["tokens"], 17)
        self.assertEqual(box.run.call_args.kwargs["timeout"], 150)
        answer.return_value = ({"command":"ls","done":False,"report":""}, 2)
        with self.assertRaisesRegex(TimeoutError, "2 pasos"):
            solve(box, "task", 0, answer, lambda _: None, max_steps=2)
        self.assertEqual(answer.call_count, 3)

    def test_step_count_and_overall_deadline_include_the_final_action(self):
        box = Mock()
        box.run.return_value = 0, ""
        answer = Mock(return_value=({"command": "ls", "done": False, "report": ""}, 1))
        with self.assertRaisesRegex(TimeoutError, "2 pasos"):
            solve(box, "task", 60, answer, lambda _: None, max_steps=2)
        self.assertEqual(answer.call_count, 2)
        with patch("benchmarks.lab_agent.time.monotonic", side_effect=[0, 0, 1, 65]):
            with self.assertRaises(TimeoutError):
                solve(box, "task", 60, lambda *_: ({"command": "edit", "done": True}, 1), lambda _: None)

    def test_all_provider_profiles_require_the_same_text_only_delivery(self):
        action = dict(command="", done=True, report="review")

        def reply(args, cwd, env, data="", timeout=20):
            if "agents" in args:
                return [AGENT_NAME]
            if limit is None:
                self.assertIsNone(timeout)
                if "--agent" in args:
                    self.assertEqual(args[args.index("--print-timeout")+1], "0s")
            if "--output-schema" in args:
                self.assertIn("--ephemeral", args)
                self.assertIn("web_search=disabled", args)
                self.assertEqual(args[args.index("-s")+1], "read-only")
                self.assertIn("shell_tool", args)
                schema = json.loads(Path(args[args.index("--output-schema")+1]).read_text(encoding="utf-8"))
            else:
                schema = json.loads(args[args.index("--json-schema")+1])
            self.assertEqual(set(schema["required"]), set(action))
            self.assertEqual(set(schema["properties"]), set(action))
            self.assertFalse(schema["additionalProperties"])
            if "--output-schema" in args:
                return [json.dumps(dict(type="item.completed", item=dict(type="agent_message", text=json.dumps(action)))),
                        json.dumps(dict(type="turn.completed", usage=dict(input_tokens=2, output_tokens=1)))]
            if "--agent" in args:
                definition = Path(env["HOME"])/".gemini"/"config"/"agents"/AGENT_NAME/"agent.md"
                profile = definition.read_text(encoding="utf-8")
                self.assertIn("tools: [finish]", profile)
                self.assertIn("commandExecutionPolicy: off", profile)
                self.assertNotIn("Return the resulting files", profile)
                init = dict(agent=AGENT_NAME, model="test", cwd=str(cwd), permission_mode="request-review")
                result = dict(conversation_id="one", status="SUCCESS", num_turns=1, usage={"total_tokens":3},
                              json_schema=schema, structured_output=action)
                return [json.dumps(dict(event="init", conversation_id="one", init=init)),
                        json.dumps(dict(event="result", result=result))]
            self.assertEqual(args[args.index("--tools")+1], "")
            self.assertIn("--no-session-persistence", args)
            self.assertIn("--strict-mcp-config", args)
            return [json.dumps(dict(structured_output=action, usage=dict(input_tokens=2, output_tokens=1)))]

        with patch("benchmarks.lab_agent._call", side_effect=reply), \
                patch("benchmarks.lab_agent.detect_codex_windows_sandbox", return_value="unelevated"):
            for name in ("Codex", "Claude", "Antigravity"):
                for limit in (30, None):
                    with self.subTest(provider=name, limit=limit):
                        self.assertEqual(provider_answer(dict(provider=name, model="test"), sys.executable,
                                                         "review", limit), (action, 3))

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"), "requiere Docker local")
    def test_one_turn_in_an_offline_box_preserves_shell_failures(self):
        with Box(image_id("node:22-bookworm"), 60) as box:
            answer = Mock(side_effect=[({"command": "false\necho unverified > result", "done": True}, 1),
                                       ({"command": "test ! -e result && echo ok > result", "done": True}, 2)])
            record = solve(box, "task", 30, answer, lambda _: None, max_steps=2)
            self.assertEqual((record["calls"], record["tokens"]), (2, 3))
            self.assertEqual(box.run("cat result"), (0, "ok\n"))
