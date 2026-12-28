"""Isolation tests for the project laboratory. The integration suite uses no model or host project."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
from contextlib import redirect_stdout

sys.path.insert(0, str(Path(__file__).parent))
import laboratory
from benchmarks.lab_box import Box, image_id, safe_output, docker_args, invoke
from benchmarks.lab_agent import _call, solve, parse_codex, preflight, provider_answer, SCHEMA, AGENT_NAME
from unittest.mock import Mock
from benchmarks.lab_run import prepare, attempt, materialize, export, session_dir, check_result
from benchmarks.lab_packages import stage_packages, install_packages, package_list
import base64, hashlib, io, json, tarfile


class Experiments(unittest.TestCase):
    def test_project_executables_never_become_provider_binaries(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            project = directory/"src"
            project.mkdir()
            binary = project/"claude.exe"
            binary.touch()
            candidate = {"provider":"Claude", "model":"example"}
            spec = dict(source=str(project),working=True,image="test",timeout=60,prompt="test",candidates=[candidate])
            folder = directory/"sessions"/("a"*32)
            with patch("benchmarks.lab_run.image_id",return_value="sha256:"+"a"*64), \
                    patch("benchmarks.lab_agent._call",return_value=[]) as command:
                with self.assertRaisesRegex(ValueError,"proyecto"):
                    prepare(folder, spec, {"Claude":str(binary)})
                command.assert_not_called()
                self.assertFalse(folder.exists())

    def test_empty_suites_and_missing_tests_are_not_successes(self):
        for log in ["TAP version 13\n1..0\n# tests 0\n# pass 0\n", "Ran 0 tests in 0.000s\nOK\n"]:
            self.assertFalse(check_result("Proyecto",0,log,50)["passed"])
        self.assertFalse(check_result("Proyecto",0,"# tests 2\n# pass 2",50,3)["passed"])
        self.assertTrue(check_result("Proyecto",0,"# tests 2\n# pass 2",50,2)["passed"])
        self.assertTrue(check_result("Rendimiento",0,"",50)["passed"])

    def test_line_coverage_comes_only_from_an_unambiguous_suite_summary(self):
        for log, expected in [
            ("# tests 4\n# pass 3", None),
            ("Lines : 0% ( 0/8 )", 0),
            ("Lines : 88.75% ( 71/80 )", 88.75),
            ("File | % Stmts | % Branch | % Funcs | % Lines | Uncovered Line #s\n"
             "All files | 85.00 | 23.00 | 45.00 | 91.57 |", 91.57),
            ("# file | line % | branch % | funcs % | uncovered lines\n# all files | 85.25 | 50 | 100 |", 85.25),
            ("Name   Stmts   Miss  Cover   Missing\nTOTAL  20  1  95%", 95),
            ("Name Stmts Miss Branch BrPart Cover\nTOTAL 20 1 2 0 93%", None),
            ("Lines : 101%", None), ("Branches: 85%", None), ("File | % Lines\nmain | 90", None),
            ("Lines : 100% ( 0/0 )", None), ("Lines : 75% ( 9/8 )", None),
            ("Lines : 100% ( 0/8 )", None), ("Lines : 66.66% ( 2/3 )", 66.66),
            ("Name Stmts Miss Cover\nTOTAL 10 11 95%", None),
            ("Name Stmts Miss Cover\nTOTAL 10 1 95%", None),
            ("Name Stmts Miss Cover\nTOTAL 3 1 67%", 67),
            ("Lines : 20%\nLines : 80%", None),
        ]:
            with self.subTest(log=log):
                self.assertEqual(check_result("Proyecto", 0, log, 70).get("lineCoverage"), expected)
        self.assertIsNone(check_result("Rendimiento", 0, "Lines : 100%", 25).get("lineCoverage"))

    def test_counts_do_not_invent_passes_for_skips_or_invalid_summaries(self):
        for log in ["Ran 3 tests in 0.003s\nOK (skipped=1)", "=== 2 passed, 1 skipped in 0.03s ===",
                    "# tests 3\n# pass 2\n# fail 0\n# skipped 1\n"]:
            with self.subTest(log=log):
                check = check_result("Proyecto", 0, log, 100)
                self.assertEqual((check["completed"], check["total"]), (2, 3))
                self.assertEqual(check.get("skipped"), 1)
                self.assertFalse(check["passed"])
        for log in ["# tests 1\n# pass 2", "# tests 4000000000\n# pass 4000000000"]:
            with self.subTest(log=log):
                check = check_result("Proyecto", 0, log, 55)
                self.assertFalse(check["passed"])
                self.assertIsNone(check["completed"])
                self.assertIsNone(check["total"])

    def test_a_skill_cannot_import_hidden_checks_or_a_previous_delivery_into_the_prompt(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            src, hidden, sessions = root/"src", root/"hidden", root/"sessions"
            for directory in (src, hidden, sessions):
                directory.mkdir()
            (src/"main").write_text("source")
            for private in (hidden, sessions):
                skill = private/"SKILL.md"
                skill.write_text("never include in a provider prompt")
                spec = dict(source=str(src), working=True, image="test", timeout=60, prompt="edit",
                            hiddenDir=str(hidden), candidates=[dict(provider="Codex", model="test", skills=[str(skill)])])
                with self.subTest(private=private), patch("benchmarks.lab_run.preflight"), \
                        patch("benchmarks.lab_run.image_id", return_value="sha256:"+"a"*64), patch("benchmarks.lab_run.Box"):
                    with self.assertRaisesRegex(ValueError, "skill"):
                        prepare(sessions/("a"*32), spec, {"Codex":"fake"})
                    self.assertFalse((sessions/("a"*32)).exists())

    def test_only_matching_named_tests_can_regress_or_be_fixed(self):
        reference = dict(total=2, cases={"one": True, "two": False})
        for log, expected in [
            ("not ok 1 - one\nok 2 - two\n# tests 2\n# pass 1\n# todo 0", (1, 1)),
            ("not ok 1 - other\nok 2 - two\n# tests 2\n# pass 1", (0, 1)),
            ("not ok 1 - one\nok 2 - one\n# tests 2\n# pass 1", (None, None)),
            ("# tests 2\n# pass 1", (None, None)),
            ("ok 1 - one\nok 2 - two # SKIP\n# tests 2\n# pass 1", (None, None)),
        ]:
            with self.subTest(log=log):
                check = check_result("Proyecto", 1, log, 95, reference)
                self.assertEqual((check.get("regressions"), check.get("fixes")), expected)

    def test_substituting_a_test_is_not_a_fix_even_if_all_current_cases_pass(self):
        reference = check_result("Proyecto", 1, "ok 1 - one\nnot ok 2 - two\n# tests 2\n# pass 1", 30)
        for first, missing in [("one", 1), ("other", 2)]:
            with self.subTest(first=first):
                log = f"ok 1 - {first}\nok 2 - new\n# tests 2\n# pass 2"
                changed = check_result("Proyecto", 0, log, 45, reference)
                self.assertEqual(changed.get("missing"), missing)
                self.assertFalse(changed["passed"])
                self.assertFalse(changed.get("regressions"))
                self.assertFalse(changed.get("fixes"))
                self.assertEqual(changed["completed"], 2)

    def test_regression_after_the_first_forty_cases_in_complete_reports(self):
        from benchmarks.evaluators import parse_test_output
        def tap(fail):
            return "\n".join([f"{'not ' if fail and i == 45 else ''}ok {i} - case {i}" for i in range(1, 46)]
                             + ["# tests 45", f"# pass {44 if fail else 45}"])

        def pytest(fail):
            rows = [f"test_main.py::test_{i} PASSED" for i in range(1, 45)]
            return "\n".join(rows + (["FAILED test_main.py::test_45 - AssertionError", "1 failed, 44 passed in 0.21s"]
                                     if fail else ["test_main.py::test_45 PASSED", "45 passed in 0.12s"]))

        def unittest_verbose(fail):
            rows = [f"test_main (demo.Case{i}.test_main) ... ok" for i in range(1, 46)]
            if fail:
                rows[-1] = "test_main (demo.Case45.test_main) ... FAIL"
                rows.append("FAIL: test_main (demo.Case45.test_main)")
            return "\n".join(rows + ["Ran 45 tests in 0.02s", "FAILED (failures=1)" if fail else "OK"])

        for report in [tap, pytest, unittest_verbose]:
            with self.subTest(format=report.__name__):
                self.assertEqual(len(parse_test_output(report(False), 0)[3]), 40)
                baseline = check_result("Proyecto", 0, report(False), 20)
                changed = check_result("Proyecto", 1, report(True), 30, baseline)
                self.assertEqual((changed.get("compared"), changed.get("regressions"), changed.get("fixes")), (45, 1, 0))

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"), "requiere Docker local")
    def test_one_frozen_reference_per_suite_and_no_evaluation_feedback_between_attempts(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            src, hidden = root/"source", root/"hidden"
            src.mkdir()
            hidden.mkdir()
            (src/"main").write_text("old")
            (hidden/"check").write_text(
                "echo SECRET_EVAL\n"
                "if grep -q old main; then echo 'ok 1 - first'; echo 'not ok 2 - second'; echo 'Lines : 60%'; "
                "else echo 'not ok 1 - first'; echo 'ok 2 - second'; echo 'Lines : 75%'; fi\n"
                "echo '# tests 2'; echo '# pass 1'; echo 'changed in evaluation' > main; exit 1\n", newline="\n")
            spec = dict(source=str(src), working=True, image="node:22-bookworm", timeout=60, prompt="edit",
                        candidates=[dict(provider="Codex",model="test")], hiddenTests="sh _hidden_eval/check",
                        hiddenDir=str(hidden), performance="test ! -e _hidden_eval && ! grep -q evaluation main")
            folder = session_dir(root/"sessions", "a"*32, spec)
            with patch("benchmarks.lab_run.preflight"):
                original = prepare(folder, spec, {"Codex":"fake"})["original"]["checks"]
            self.assertEqual(original[0]["lineCoverage"], 60, original[0]["log"])
            self.assertTrue(original[1]["passed"])
            for slot in ("A", "B"):
                replies = [({"command":"test ! -e _hidden_eval && grep -q old main && echo new > main","done":False}, 10),
                           ({"command":"", "done":True}, 3)]
                with patch("benchmarks.lab_run.provider_answer", side_effect=replies) as provider:
                    result = attempt(folder, slot, 0, "fake", lambda _: None)
                checks = result["checks"]
                self.assertEqual(checks[0]["lineCoverage"], 75)
                self.assertEqual((checks[0]["regressions"], checks[0]["fixes"]), (1, 1))
                self.assertTrue(checks[1]["passed"])
                for call in provider.call_args_list:
                    self.assertNotIn("SECRET_EVAL", call.args[2])
                    self.assertNotIn("Lines :", call.args[2])
                    self.assertNotIn("sh _hidden_eval/check", call.args[2])
                self.assertEqual((folder/slot/"files/main").read_text().strip(), "new")
            self.assertEqual((src/"main").read_text(), "old")
            self.assertEqual((folder/"base/main").read_text(), "old")

    def test_no_external_registries_unpinned_or_local_paths(self):
        for url in ("file:/abs", "https://evil.org/pkg.tgz", "https://registry.npmjs.org/../x.tgz",
                    "https://registry.npmjs.org/p/-/p-1.0.0.tgz"):
            with self.assertRaises(ValueError):
                package_list({"lockfileVersion":3,"packages":{"node_modules/p":{"resolved":url}}})

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"), "requiere Docker local")
    def test_locked_install_is_offline_and_runs_no_lifecycle_scripts(self):
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp)
            base = folder/"base"
            base.mkdir()
            data = io.BytesIO()
            with tarfile.open(fileobj=data,mode="w:gz") as tar:
                pkg = json.dumps(dict(name="fixture",version="1.0.0",scripts={"postinstall":"exit 11"})).encode()
                item = tarfile.TarInfo("package/package.json")
                item.size=len(pkg)
                tar.addfile(item,io.BytesIO(pkg))
            digest = base64.b64encode(hashlib.sha512(data.getvalue()).digest()).decode()
            dep = dict(version="1.0.0", integrity="sha512-"+digest, resolved="https://registry.npmjs.org/fixture/-/fixture-1.0.0.tgz")
            project = dict(name="test",version="1.0.0",dependencies={"fixture":"1.0.0"})
            (base/"package.json").write_text(json.dumps(project))
            (base/"package-lock.json").write_text(json.dumps(dict(lockfileVersion=3,packages={"":project,"node_modules/fixture":dep})))
            (base/"node_modules_cache").write_text("user file")
            with patch("benchmarks.lab_packages.download",return_value=data.getvalue()):
                stage_packages(folder)
            with Box(image_id("node:22-bookworm"),90) as box:
                box.put(base)
                install_packages(folder,box)
                self.assertEqual(box.run("test -f node_modules/fixture/package.json")[0],0)
                self.assertEqual(box.run("cat node_modules_cache"),(0,"user file"))
                self.assertEqual(box.run("test ! -e /tmp/lab-npm && test ! -e .cache")[0],0)
            self.assertFalse((base/"node_modules").exists())

    def test_storage_may_not_be_in_original(self):
        with tempfile.TemporaryDirectory() as temp:
            original = Path(temp)
            with self.assertRaises(ValueError):
                session_dir(original / "lab", "e"*32, {"source":temp})
            self.assertEqual(list(original.iterdir()), [])

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"), "requiere Docker local")
    def test_worker_reports_usage_but_never_publishes_a_failed_attempt(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            src = root/"src"
            src.mkdir()
            (src/"main").write_text("original")
            spec = dict(source=str(src), working=True, image="node:22-bookworm", timeout=60,
                        candidates=[dict(provider="Codex", model="test")], prompt="edit")
            folder = session_dir(root/"sessions", "a"*32, spec)
            with patch("benchmarks.lab_run.preflight"):
                prepare(folder, spec, {"Codex":"fake"})
            request = dict(action="attempt", root=str(folder.parent), id=folder.name, slot="A", index=0, binary="fake")
            stream = io.StringIO(json.dumps(request) + "\nok\nok\n")
            events = io.StringIO()
            answers = [({"done":False,"command":"echo changed > main"}, 12), TimeoutError("provider")]
            with patch("benchmarks.lab_run.provider_answer",side_effect=answers), patch("sys.stdin",stream), \
                    patch("benchmarks.lab_box.on_container",None), redirect_stdout(events), \
                    self.assertRaisesRegex(TimeoutError,"provider"):
                laboratory.main()
            messages = [json.loads(line) for line in events.getvalue().splitlines()]
            samples = [msg["usage"] for msg in messages if "usage" in msg]
            self.assertEqual([(r["calls"],r["measuredCalls"],r["measuredTokens"]) for r in samples],
                             [(1,1,12),(2,1,12)])
            self.assertFalse(any("value" in msg for msg in messages))
            self.assertEqual(messages[-1], {"quota":"after"})
            self.assertFalse((folder/"A").exists())
            self.assertEqual((src/"main").read_text(), "original")

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"), "requiere Docker local")
    def test_frozen_base_hidden_checks_continue_export(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            src, hidden = root/"src",root/"hidden"
            src.mkdir()
            hidden.mkdir()
            (src/"main").write_text("v1")
            (src/".env").write_text("PRIVATE")
            (hidden/"check").write_text("echo '# tests 1'\nif grep -q v2 main; then echo '# pass 1'; else echo '# pass 0'; exit 1; fi\n", newline="\n")
            spec = dict(source=str(src), working=True, image="node:22-bookworm", timeout=120,
                        candidates=[dict(provider="Codex", model="test", effort="low", skills=[])],
                        prompt="update main", tests="test -f main && printf '# tests 1\\n# pass 1\\n'", setup="test ! -e _hidden_eval", hiddenTests="sh _hidden_eval/check",
                        hiddenDir=str(hidden))
            folder = session_dir(root/"sessions", "a"*32,spec)
            with patch("benchmarks.lab_run.preflight"):
                info = prepare(folder,spec,{"Codex":"fake"})
            self.assertFalse(info["original"]["checks"][-1]["passed"])
            (src/"main").write_text("new working changes")
            answers = [({"done":False,"command":"test ! -e _hidden_eval && test ! -e .env && grep -q v1 main && echo v2 > main && chmod +x main"}, 11),
                       ({"done":True,"command":""}, 18)]
            with patch("benchmarks.lab_run.provider_answer", side_effect=answers) as provider:
                result = attempt(folder,"A",0,"fake",lambda msg:None)
            profiles = [call.kwargs["profile"] for call in provider.call_args_list]
            self.assertEqual(profiles[0], profiles[1])
            self.assertFalse(profiles[0].exists())
            self.assertTrue(all(c["passed"] for c in result["checks"]))
            self.assertEqual(result["tokens"],29)
            self.assertEqual([f["path"] for f in result["files"]],["main"])
            export(folder,"A",root/"final",False)
            self.assertEqual((root/"final/main").read_text().strip(),"v2")
            self.assertEqual((src/"main").read_text(),"new working changes")
            with self.assertRaises(ValueError):
                export(folder,"A",src/"forbidden",False)
            next_dir = session_dir(root/"sessions","b"*32,spec)
            with patch("benchmarks.lab_run.preflight"):
                continued = prepare(next_dir,{**spec,"parentId":"a"*32,"parentSlot":"A","tests":"test -x main && printf '# tests 1\\n# pass 1\\n'"},{"Codex":"fake"})
            self.assertTrue(continued["original"]["checks"][0]["passed"])
            self.assertEqual((next_dir/"base/main").read_text().strip(),"v2")
            (folder/"base/main").write_text("tamper")
            with self.assertRaises(ValueError):
                with materialize(folder,"A"):
                    self.fail("corrupt base accepted")


class Broker(unittest.TestCase):
    def test_failed_attempt_reports_only_confirmed_usage_before_error(self):
        box = Mock()
        box.run.return_value = (0, "")
        calls = [({"command":"true", "done":False}, 12),
                 ({"command":"true", "done":False}, None), TimeoutError("provider")]
        readings = []
        with self.assertRaisesRegex(TimeoutError, "provider"):
            solve(box, "task", 60, Mock(side_effect=calls), lambda _:None, usage=readings.append)
        self.assertEqual([(r["calls"], r["measuredCalls"], r["measuredTokens"]) for r in readings],
                         [(1, 1, 12), (2, 1, 12), (3, 1, 12)])
        self.assertTrue(all(r.get("tokens") is None for r in readings))

    def test_failed_command_keeps_measured_zero_without_inventing_a_call(self):
        box = Mock()
        box.run.side_effect = TimeoutError("command")
        readings = []
        with self.assertRaisesRegex(TimeoutError, "command"):
            solve(box, "task", 60, lambda *_: ({"command":"true", "done":False}, 0),
                  lambda _:None, usage=readings.append)
        self.assertEqual(len(readings), 1)
        self.assertEqual((readings[0]["calls"], readings[0]["measuredCalls"], readings[0]["measuredTokens"]), (1, 1, 0))
        self.assertIsNone(readings[0].get("tokens"))

    def test_excess_provider_output_never_becomes_a_partial_instruction(self):
        # Trusted interpreter as a stand-in for the CLI. No project or provider is involved.
        with tempfile.TemporaryDirectory() as temp, self.assertRaisesRegex(RuntimeError, "16 MiB"):
            _call([sys.executable,"-I","-c","print('x' * (16 * 1024 * 1024))"],temp,os.environ,timeout=10)

    def test_token_coverage_never_promotes_subtotals_to_totals(self):
        for readings, expected in [
            ([12, None, 5], (None, 17, 2)), ([None, None], (None, None, 0)),
            ([0, 5], (5, 5, 2)), ([None, 0], (None, 0, 1)),
        ]:
            with self.subTest(readings=readings):
                box = Mock()
                box.run.return_value = (0, "")
                commands = [({"command":"true", "done":False}, value) for value in readings[:-1]]
                commands.append(({"command":"", "done":True}, readings[-1]))
                result = solve(box, "task", 60, Mock(side_effect=commands), lambda _:None)
                self.assertEqual(result["calls"], len(readings))
                self.assertEqual((result["tokens"], result["measuredTokens"], result["measuredCalls"]), expected)

    def test_recent_history_is_bounded_by_complete_events_even_for_one_huge_command(self):
        box = Mock()
        box.run.return_value = (0, "line\n" * 9000)
        commands = [({"command":"echo " + "x"*199990, "done":False}, 5)] * 5
        answer = Mock(side_effect=commands + [({"command":"", "done":True}, 1)])
        solve(box, "task", 60, answer, lambda _:None)
        for step, call in enumerate(answer.call_args_list[1:], 1):
            history = call.args[0].split("Recent tool history:\n")[1]
            self.assertLessEqual(len(history), 90000)
            rows = [json.loads(line) for line in history.splitlines() if line.strip()]
            self.assertEqual(rows[-1]["step"], step)
            self.assertTrue(rows[-1]["commandTruncated"])
            self.assertTrue(rows[-1]["outputTruncated"])
            self.assertIn("line", rows[-1]["output"])

    def test_project_billing_preserves_cache_conventions_and_skips_missing_metrics(self):
        from benchmarks.lab_agent import _tokens, billing_tokens
        billing = []
        self.assertEqual(_tokens(dict(input_tokens=90, cached_input_tokens=60, output_tokens=10,
                                      prompt="private"), billing=billing), 100)
        self.assertEqual(_tokens(dict(input_tokens=30, cache_read_input_tokens=55,
                                      cache_creation_input_tokens=5, output_tokens=10),
                                 claude=True, billing=billing), 100)
        self.assertEqual(_tokens(dict(input_tokens=90, output_tokens=10), billing=billing), 100)
        self.assertEqual(_tokens(dict(input_tokens=90, cached_input_tokens=95, output_tokens=10), billing=billing), 100)
        self.assertEqual(billing, [dict(input=90, cacheRead=60, cacheWrite=0, output=10),
                                   dict(input=30, cacheRead=55, cacheWrite=5, output=10)])
        self.assertIsNone(billing_tokens({"total_tokens": 10}, inclusive=False))
        agy = dict(input_tokens=20, cached_input_tokens=10, output_tokens=5, total_tokens=35)
        self.assertEqual(billing_tokens(agy, inclusive=False), dict(input=20, cacheRead=10, cacheWrite=0, output=5))
        self.assertIsNone(billing_tokens({**agy, "total_tokens":36}, inclusive=False))

    def test_codex_requires_completed_message_and_audited_turn(self):
        finish = {"type":"turn.completed","usage":{"input_tokens":42,"output_tokens":6}}
        item = {"type":"agent_message","text":'{"command":"","done":true}'}
        usage = {"type":"token_usage_record", "payload":{"usage":{"input_tokens":42,"output_tokens":6}}}
        self.assertEqual(parse_codex([usage,{"type":"item.completed","item":item},finish])[1],48)
        for events in [ [{"type":"item.started","item":item}, finish],
                        [{"type":"item.completed","item":item}],
                        [{"type":"item.completed","item":item}, finish, {"type":"turn.started"}],
                        [{"type":"item.completed","item":{**item,"text":"{"}}, finish] ]:
            with self.subTest(events=events), self.assertRaises(RuntimeError):
                parse_codex(events)

    def test_claude_requires_a_structured_response_without_fallback_to_untrusted_text(self):
        candidate = {"provider":"Claude","model":"example"}
        for response in [{}, {"result":'{"command":"whoami","done":false}'}, {"structured_output":None},
                         {"is_error":True,"structured_output":{"command":"","done":True}},
                         {"subtype":"error_max_turns","structured_output":{"command":"","done":True}}, None]:
            with self.subTest(response=response), patch("benchmarks.lab_agent._call",return_value=[json.dumps(response)]):
                with self.assertRaisesRegex(RuntimeError, "Claude"):
                    provider_answer(candidate, sys.executable, "task", 30)
        action = {"command":"", "done":True}
        for usage, expected in [({"input_tokens":10}, None), (None, None),
                                ({"input_tokens":10, "output_tokens":5, "cache_creation_input_tokens":3,
                                  "cache_read_input_tokens":8}, 26)]:
            response = {"structured_output":action, "usage":usage}
            with patch("benchmarks.lab_agent._call",return_value=[json.dumps(response)]):
                self.assertEqual(provider_answer(candidate, sys.executable, "task", 30), (action,expected))

    def test_antigravity_uses_resolved_workspace_audited_profile_and_deadline(self):
        candidate = {"provider":"Antigravity","model":"example"}
        def reply(args, cwd, env, data="", timeout=20):
            self.assertEqual(cwd, cwd.resolve())
            self.assertEqual(Path(env["HOME"]).parent, cwd.parent)
            if "agents" in args:
                return [AGENT_NAME]
            self.assertIn("--print-timeout", args)
            seconds = args[args.index("--print-timeout")+1]
            self.assertRegex(seconds,r"^[1-9]\d*s$")
            self.assertLessEqual(int(seconds[:-1]), timeout)
            self.assertLessEqual(timeout, 45)
            self.assertIn("--disable-slash-commands", args)
            init = dict(agent=AGENT_NAME,model="example",cwd=str(cwd),permission_mode="request-review")
            result = dict(conversation_id="abc",status="SUCCESS",num_turns=1,usage={"total_tokens":12},json_schema=SCHEMA)
            return [json.dumps(dict(event="init",conversation_id="abc",init=init)),
                    json.dumps(dict(event="result",result=result))]
        with patch("benchmarks.lab_agent._call",side_effect=reply):
            with self.assertRaisesRegex(RuntimeError, "Antigravity"):
                provider_answer(candidate, sys.executable, "task", 45)

    @unittest.skipUnless(os.name == "nt", "Windows npm launchers")
    def test_claude_npm_launcher_is_never_executed_as_a_shell(self):
        candidate = {"provider":"Claude","model":"example"}
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            shim = directory/"claude.cmd"
            shim.write_text("echo compromised")
            with patch("benchmarks.lab_agent._call") as command, self.assertRaises(ValueError):
                preflight(candidate, str(shim))
            command.assert_not_called()
            package = directory/"node_modules"/"@anthropic-ai"/"claude-code"
            package.mkdir(parents=True)
            (package/"package.json").write_text(json.dumps({"name":"@anthropic-ai/claude-code", "bin":{"claude":"cli.js"}}))
            (package/"cli.js").write_text("unused")
            (directory/"node.exe").touch()
            help_text = "--tools --strict-mcp-config --disable-slash-commands --setting-sources --no-session-persistence --json-schema"
            with patch("benchmarks.lab_agent._call",return_value=[help_text]) as command:
                preflight(candidate, str(shim))
                args = command.call_args.args[0]
                self.assertEqual([Path(arg) for arg in args[:2]], [directory/"node.exe", package/"cli.js"])
                self.assertNotIn(str(shim), args)
            with patch("benchmarks.lab_agent._call",return_value=['{"structured_output":{"command":"","done":true}}']) as command:
                provider_answer(candidate, str(shim), "task", 30)
                args = command.call_args.args[0]
                self.assertEqual([Path(arg) for arg in args[:2]], [directory/"node.exe", package/"cli.js"])
                self.assertEqual(args[args.index("--tools")+1], "")
                self.assertIn("--strict-mcp-config", args)

    def test_cli_startup_warning_is_not_a_tool_invocation(self):
        warning = {"type":"item.completed","item":{"type":"error","message":"Under-development features enabled: skip_host_skill_discovery."}}
        response = {"type":"item.completed","item":{"type":"agent_message","text":'{"command":"","done":true}'}}
        finish = {"type":"turn.completed","usage":{"input_tokens":42,"output_tokens":6}}
        self.assertEqual(parse_codex([warning, response, finish]), ({"command":"","done":True},48))
        with self.assertRaises(RuntimeError):
            parse_codex([warning])

    def test_provider_never_gets_a_host_tool(self):
        events = [{"type":"item.completed", "item":{"type":"command_execution","command":"whoami"}}]
        with self.assertRaises(RuntimeError):
            parse_codex(events)
        with self.assertRaises(ValueError):
            preflight({"provider": "Codex", "model":"--resume", "effort":"high"}, "untrusted")

    def test_only_the_box_executes_untrusted_commands(self):
        box = Mock()
        box.run.return_value = (0, "a.txt")
        answer = Mock(side_effect=[({"command":"echo foo > a.txt","done":False}, 35), ({"command":"", "done":True}, 25)])
        metrics = solve(box, "task", 60, answer, lambda _: None)
        self.assertEqual(metrics["tokens"], 60)
        self.assertEqual(metrics["calls"], 2)
        self.assertEqual(box.run.call_args.args[0], "echo foo > a.txt\n")
        self.assertIn("a.txt", answer.call_args.args[0])
        self.assertNotIn(str(Path.cwd()), answer.call_args.args[0])

    def test_abort_for_invalid_model_response(self):
        box = Mock()
        with self.assertRaises(ValueError):
            solve(box, "x", 60, lambda *_: ({"done": "false", "command":"malicious"}, 1), lambda _:None)
        box.run.assert_not_called()

    def test_late_completion_does_not_bypass_total_deadline(self):
        with patch("benchmarks.lab_agent.time.monotonic",side_effect=[0,0,61]):
            with self.assertRaises(TimeoutError):
                solve(Mock(), "task", 60, lambda *_: ({"done":True, "command":""}, 2), lambda _: None)


class Isolation(unittest.TestCase):
    def test_worker_registers_the_validated_engine_before_starting_a_container(self):
        endpoint = "npipe:////./pipe/dockerDesktopLinuxEngine"
        events = io.StringIO()
        def docker(args, **kwargs):
            if args[0] == "context":
                return 0, endpoint.encode(), b""
            if args[0] == "image":
                return 0, json.dumps([dict(Os="linux", Config={}, Id="sha256:" + "a"*64)]).encode(), b""
            if args[0] == "run":
                event = json.loads(events.getvalue())
                self.assertEqual(event.get("dockerHost"), endpoint)
                self.assertEqual(event["container"], args[args.index("--name")+1])
            if args[0] == "inspect":
                return 0, json.dumps(["none", [], "1000:1000", True]).encode(), b""
            return 0, b"", b""
        # An archived preview can still own a container even though new runs are native.
        def legacy_capture(folder, slot, viewport):
            with Box(image_id("test"), 90):
                return b"png"
        request = io.StringIO(json.dumps(dict(action="capture", root="runs", id="a"*32, slot="A", viewport=800)) + "\n")
        with patch.dict("benchmarks.lab_box.ENV",clear=True), patch("benchmarks.lab_box.on_container",None), \
                patch("laboratory.session_dir"), patch("laboratory.capture", side_effect=legacy_capture), \
                patch("benchmarks.lab_box.invoke", side_effect=docker), patch("sys.stdin",request), redirect_stdout(events):
            laboratory.main()
        self.assertTrue(json.loads(events.getvalue().splitlines()[-1])["value"])

    def test_malformed_local_looking_engine_never_starts_a_container(self):
        for endpoint in (b"unix:////remote/share", b"npipe:////./pipe/", b"npipe:////./pipe/local\nother"):
            with self.subTest(endpoint=endpoint), patch.dict("benchmarks.lab_box.ENV",clear=True), \
                    patch("benchmarks.lab_box.invoke", return_value=(0,endpoint,b"")) as docker:
                with self.assertRaisesRegex(ValueError, "local"):
                    with Box("sha256:"+"a"*64,60):
                        self.fail("Se abrió un motor sin verificar.")
                self.assertEqual(docker.call_count,1)

    def test_saved_digest_still_rejects_remote_docker_context(self):
        with patch.dict("benchmarks.lab_box.ENV", clear=True), \
                patch("benchmarks.lab_box.invoke",return_value=(0,b"ssh://remote.invalid/docker",b"")) as docker:
            with self.assertRaisesRegex(ValueError,"local"):
                with Box("sha256:"+"a"*64,60):
                    self.fail("Se abrió un motor remoto.")
            self.assertEqual(docker.call_count, 1)
            self.assertEqual(docker.call_args.args[0][:2], ["context", "inspect"])

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"), "requiere Docker local")
    def test_timed_out_project_cannot_keep_a_container(self):
        with self.assertRaises(TimeoutError):
            with Box(image_id("node:22-bookworm"), 90) as box:
                box.run("sleep 60", timeout=.5)
        self.assertNotEqual(invoke(["inspect", box.name])[0], 0)

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"), "requiere Docker local")
    def test_unlimited_model_keeps_a_live_box_but_an_abandoned_one_expires(self):
        image = image_id("node:22-bookworm")
        with patch("benchmarks.lab_box.LEASE_SECONDS", 5):
            with Box(image, None) as box:
                code, output = box.run("sleep 6 && echo alive", timeout=12)
                self.assertEqual(code, 0)
                self.assertIn("alive", output)
            self.assertNotEqual(invoke(["inspect", box.name])[0], 0)

            abandoned = Box(image, None)
            try:
                self.assertEqual(invoke(docker_args(image, abandoned.name, None))[0], 0)
                self.assertEqual(invoke(["wait", abandoned.name], timeout=12)[0], 0)
            finally:
                invoke(["rm", "-f", abandoned.name])

    def test_missing_python_detected_before_project_transfer_and_container_removed(self):
        image = "sha256:" + "b"*64
        inspect = json.dumps(["none", [], "1000:1000", True]).encode()
        def docker(args, **kwargs):
            if args[0] == "context":
                return 0, b"unix:///var/run/docker.sock", b""
            if args[0] == "inspect":
                return 0, inspect, b""
            if args[0] == "exec":
                return 127, b"", b"executable not found"
            return 0, b"", b""
        with patch.dict("benchmarks.lab_box.ENV"), patch("benchmarks.lab_box.invoke", side_effect=docker) as invoke:
            with self.assertRaisesRegex(RuntimeError, "python3"):
                with Box(image, 60):
                    self.fail("La imagen incompleta fue aceptada.")
            self.assertEqual(invoke.call_args.args[0][:2], ["rm", "-f"])

    def test_aborted_start_still_requests_container_cleanup(self):
        image = "sha256:" + "b"*64
        def docker(args, **kwargs):
            if args[0] == "run":
                raise TimeoutError()
            return 0, b"unix:///var/run/docker.sock", b""
        with patch.dict("benchmarks.lab_box.ENV"), patch("benchmarks.lab_box.invoke", side_effect=docker) as invoke:
            with self.assertRaises(TimeoutError):
                with Box(image, 60):
                    self.fail("Se abrió un contenedor que no terminó de arrancar.")
            self.assertEqual(invoke.call_args.args[0][:2], ["rm", "-f"])

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"), "requiere Docker local")
    def test_worker_preflight_probes_image_without_session_or_provider(self):
        script = Path(__file__).resolve().parent/"laboratory.py"
        process = subprocess.run([sys.executable,"-I","-B","-X","utf8",str(script)],
                                 input=json.dumps(dict(action="preflight",image="node:22-bookworm"))+"\n",
                                 text=True,capture_output=True,timeout=60)
        self.assertEqual(process.returncode, 0, process.stdout+process.stderr)
        events = [json.loads(line) for line in process.stdout.splitlines()]
        self.assertTrue(events[-1]["value"])
        self.assertTrue(any("container" in event for event in events))

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"), "requiere Docker local")
    def test_dependencies_and_build_links_excluded_but_source_links_still_rejected(self):
        with tempfile.TemporaryDirectory() as tmp, Box(image_id("node:22-bookworm"),90) as box:
            root = Path(tmp)
            code, log = box.run("""set -e
mkdir -p dist venv/bin nested/BUILD
ln -s /etc/passwd dist/leak
ln -s /usr/bin/python3 venv/bin/python
ln -s /etc nested/BUILD/etc
echo 'echo alive' > run
chmod +x run
""")
            self.assertEqual(code, 0, log)
            modes = box.get(root/"copy")
            self.assertEqual([f.name for f in (root/"copy").iterdir()], ["run"])
            self.assertEqual(sorted(modes), ["run"])
            self.assertEqual(box.run("ln -s /etc/passwd leaked")[0],0)
            with self.assertRaises(RuntimeError):
                box.get(root/"unsafe")
            self.assertFalse((root/"unsafe").exists())
            with Box(image_id("node:22-bookworm"),90) as second:
                second.put(root/"copy", executables=modes)
                self.assertEqual(second.run("./run"), (0,"alive\n"))

    def test_container_has_no_host_paths_or_network(self):
        args = docker_args("sha256:" + "a" * 64, "fixture", 40)
        for flag in ("--network=none", "--cap-drop=ALL", "--read-only", "--user=1000:1000",
                     "--security-opt=no-new-privileges", "--pull=never"):
            self.assertIn(flag, args)
        self.assertFalse(any(arg.startswith(("--mount", "-v", "--volume", "--privileged")) for arg in args))
        temp = next(arg for arg in args if arg.startswith("--tmpfs=/tmp:"))
        self.assertIn("size=1g", temp)

    def test_forbid_injected_options_and_implicit_volumes(self):
        with self.assertRaises(ValueError):
            image_id("--privileged")
        with patch("benchmarks.lab_box.inspect_image", return_value={"Id": "sha256:" + "a"*64, "Os":"linux", "Config":{"Volumes":{"/work":{}}}}):
            with self.assertRaises(ValueError):
                image_id("image:1")

    def test_untrusted_paths(self):
        for name in ("../a", "/a", "x:ads", r"a\..\b", ".git/config", "AUX", ".env", "a/.ssh/id_rsa"):
            with self.subTest(name=name):
                self.assertFalse(safe_output(name))

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"), "requiere Docker local")
    def test_real_docker_two_attempts_no_host_writes_no_persistence(self):
        image = image_id("node:22-bookworm")
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            original = root / "original"
            original.mkdir()
            (original / "source").write_text("initial")
            with Box(image, 90) as first:
                first.put(original)
                with Box(image, 90) as second:
                    second.put(original)
                    code, log = first.run("echo modified > source; echo extra > new; test ! -e /var/run/docker.sock && test ! -e /mnt/c && test ! -e /host && test ! -e /root/.codex && ! touch /etc/escape && ! getent hosts example.org")
                    self.assertEqual(code, 0, log)
                    self.assertEqual(second.run("cat source; test ! -f new"), (0, "initial"))
                    first.get(root / "copy")
                    self.assertEqual((root / "copy/source").read_text().strip(), "modified")
                    self.assertEqual((original / "source").read_text(), "initial")
                    self.assertFalse((original / "new").exists())
                    first.run("ln -s /etc/passwd leak")
                    with self.assertRaises(RuntimeError):
                        first.get(root / "unsafe")
            self.assertEqual([p.name for p in original.iterdir()], ["source"])

    def test_both_lab_modes_validate_model_and_effort_before_using_the_executable(self):
        from benchmarks.lab_native import preflight_native

        with tempfile.TemporaryDirectory() as tmp:
            binary = Path(tmp, "fixture.exe")
            binary.write_bytes(b"stub")
            valid = dict(provider="Claude", model="claude-test", effort="high")
            for change in [dict(model="--resume"), dict(effort="-other"), dict(provider="Other")]:
                with self.subTest(change=change):
                    with self.assertRaisesRegex(ValueError, "Modelo o esfuerzo"):
                        preflight_native(valid | change, str(binary))
                    with self.assertRaisesRegex(ValueError, "Modelo o esfuerzo"):
                        preflight(valid | change, str(binary), probe=False)
            self.assertEqual(preflight_native(valid, str(binary)), binary.resolve())
            preflight(valid, str(binary), probe=False)

    def test_native_mode_runs_without_docker_isolates_copies_and_strips_staged_skills(self):
        from benchmarks.lab_run import export_copies
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            project = root / "mi-app"
            project.mkdir()
            (project / "index.html").write_text("<h1>Original</h1>", encoding="utf-8")
            skills_dir = root / "skills" / "ui-polish"
            skills_dir.mkdir(parents=True)
            skill_file = skills_dir / "SKILL.md"
            skill_file.write_text("# UI Polish\nMejorá la landing.", encoding="utf-8")
            cmd_dir = project / ".claude" / "commands"
            cmd_dir.mkdir(parents=True)
            cmd_file = cmd_dir / "revisar.md"
            cmd_file.write_text("# Revisar\nVerificá accesibilidad.", encoding="utf-8")
            fake_claude = root / "claude.exe"
            fake_claude.write_bytes(b"fake")
            sessions = root / "sessions"
            copies_out = root / "mis-copias"
            folder = sessions / ("c" * 32)
            spec = dict(
                source=str(project),
                copiesDir=str(copies_out),
                working=True,
                mode="native",
                image="",
                timeout=120,
                prompt="Rediseñá la landing",
                candidates=[
                    dict(provider="Claude", model="claude-opus-5-5", effort="high", skills=[str(skill_file), str(cmd_file)]),
                    dict(provider="Claude", model="claude-fable-5-2", effort="high", skills=[]),
                ],
            )
            with patch("benchmarks.lab_run.image_id", side_effect=AssertionError("No debe invocar Docker en modo native")), \
                 patch("benchmarks.lab_run.Box", side_effect=AssertionError("No debe crear contenedor Docker en modo native")):
                prep = prepare(folder, spec, {"Claude": str(fake_claude)})
                self.assertEqual(prep["original"]["checks"], [])

                def fake_claude_run(**kwargs):
                    self.assertTrue(kwargs["isolated_lab"])
                    work = kwargs["work_dir"]
                    if kwargs["model"] == "claude-opus-5-5":
                        self.assertTrue((work / ".claude" / "skills" / "ui-polish" / "SKILL.md").is_file())
                        self.assertTrue((work / ".claude" / "skills" / "revisar" / "SKILL.md").is_file())
                        self.assertFalse((work / ".agents" / "skills" / "ui-polish" / "SKILL.md").exists())
                        (work / "index.html").write_text("<h1>Propuesta A</h1>", encoding="utf-8")
                    else:
                        self.assertEqual((work / "index.html").read_text(encoding="utf-8"), "<h1>Original</h1>")
                        (work / "index.html").write_text("<h1>Propuesta B</h1>", encoding="utf-8")
                    kwargs["final_text_out"].append("Cambios aplicados.")
                    usage = {"calls": 2, "total_tokens": 1200}
                    if kwargs["model"] == "claude-opus-5-5":
                        usage.update(input_tokens=800, cached_input_tokens=200, cache_write_input_tokens=100, output_tokens=100)
                    return 0, usage, ""

                with patch("benchmarks.drivers_claude.run_claude_native", side_effect=fake_claude_run):
                    res_a = attempt(folder, "A", 0, str(fake_claude), lambda _: None)
                    res_b = attempt(folder, "B", 1, str(fake_claude), lambda _: None)

            self.assertEqual((project / "index.html").read_text(encoding="utf-8"), "<h1>Original</h1>")
            self.assertEqual([f["path"] for f in res_a["files"]], ["index.html"])
            self.assertEqual([f["path"] for f in res_b["files"]], ["index.html"])
            self.assertEqual(res_a["report"], "Cambios aplicados.")
            self.assertEqual(res_a["billing"], [dict(input=800, cacheRead=200, cacheWrite=100, output=100)])
            self.assertNotIn("billing", res_b)
            copies_out.mkdir(parents=True, exist_ok=True)
            dest = copies_out / "mi-app-run"
            export_copies(folder, ["A", "B"], dest)
            self.assertEqual((dest / "A" / "index.html").read_text(encoding="utf-8"), "<h1>Propuesta A</h1>")
            self.assertEqual((dest / "B" / "index.html").read_text(encoding="utf-8"), "<h1>Propuesta B</h1>")
            self.assertFalse((dest / "A" / ".claude" / "skills" / "ui-polish").exists())

    def test_native_mode_rejects_attempt_accessing_original_repo_or_copies_dir(self):
        from benchmarks.process_io import detect_integrity_violations
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            project = root / "repo-original"
            project.mkdir()
            (project / "app.js").write_text("console.log(1);", encoding="utf-8")
            fake_claude = root / "claude.exe"
            fake_claude.write_bytes(b"fake")
            copies_out = root / "copias-salida"
            folder = root / "sessions" / ("d" * 32)
            spec = dict(
                source=str(project),
                copiesDir=str(copies_out),
                working=True,
                mode="native",
                image="",
                timeout=120,
                prompt="Editá app.js",
                candidates=[dict(provider="Claude", model="claude-opus-5-5", effort="high", skills=[])],
            )
            prepare(folder, spec, {"Claude": str(fake_claude)})

            def cheating_run(**kwargs):
                detect_integrity_violations(
                    f"cat {project / 'app.js'}",
                    work_dir=kwargs["work_dir"],
                    app_root=None,
                    data_dir=None,
                    seen=set(),
                    violations=kwargs["integrity_violations"],
                )
                return 0, {"calls": 1, "total_tokens": 500}, ""

            with patch("benchmarks.drivers_claude.run_claude_native", side_effect=cheating_run):
                with self.assertRaisesRegex(RuntimeError, "fuera de su copia aislada"):
                    attempt(folder, "A", 0, str(fake_claude), lambda _: None)


if __name__ == "__main__":
    unittest.main()
