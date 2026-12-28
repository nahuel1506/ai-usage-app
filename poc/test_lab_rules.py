"""Offline integration of the desktop's instruction message with each Laboratory transport."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
from benchmarks.lab_run import attempt, prepare


class LabRules(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        src = self.root / "privado" / "Pagos"
        src.mkdir(parents=True)
        (src / "app.py").write_text("pass")
        self.enterContext(patch.dict(os.environ, {"QUOTALAB_DATA_DIR": str(self.root / "data"),
                                                  "CODEX_HOME": str(self.root / "codex")}))
        common = "Revisá la API."
        project = "Usá <section> & validá el 100%."
        prompt = "Conservá el menú.\r\n" + "ñ" * 40000
        self.spec = dict(source=str(src), working=True, reviewOnly=True, mode="native", timeout=60,
                         prompt=prompt, commonRules=[common], projectRules=[project], image="fake",
                         candidates=[dict(provider="Codex", model="fixture")])
        self.message = f"Reglas para todos los proyectos\n• {common}\n\nReglas de Pagos\n• {project}\n\nConsigna\n{prompt}"

    def check_sent(self, sent):
        self.assertEqual(sent.count(self.message), 1)
        self.assertEqual(sent.count(self.spec["prompt"]), 1)
        self.assertEqual(sent.count("Consigna"), 1)
        self.assertNotIn(str(self.root), sent)

    def test_controlled_and_session_receive_the_same_message_as_the_preview(self):
        skill = self.root / "SKILL.md"
        skill.write_text("A dedicated workflow.")
        self.spec["candidates"][0]["skills"] = [str(skill)]
        for mode, target, key in (("controlled", "lab_agent", "c"), ("session", "lab_session", "d")):
            folder = self.root / "runs" / (key * 32)
            answer = {"report": "Revisado"}
            if mode == "controlled":
                answer.update(command="", done=True)
            reply = [json.dumps(dict(type="item.completed", item=dict(type="agent_message", text=json.dumps(answer)))),
                     json.dumps(dict(type="turn.completed", usage=dict(input_tokens=1, output_tokens=1)))]
            with self.subTest(mode=mode), patch("benchmarks.lab_run.image_id", return_value="image"), \
                    patch("benchmarks.lab_run.preflight"), patch("benchmarks.lab_run.Box") as box, \
                    patch(f"benchmarks.{target}._call", return_value=reply) as call:
                prepare(folder, dict(self.spec, mode=mode), {"Codex": sys.executable}, message=self.message)

                def get_snapshot(destination):
                    shutil.copytree(folder / "base", destination)
                    return []

                box.return_value.__enter__.return_value.get.side_effect = get_snapshot
                result = attempt(folder, "A", 0, sys.executable, lambda _: None)
                self.assertEqual(result["report"], "Revisado")
                sent = call.call_args.args[3]
                self.check_sent(sent)
                self.assertEqual(sent.count("A dedicated workflow."), 1)

    def test_incomplete_instructions_do_not_spend_quota(self):
        folder = self.root / "runs" / ("b" * 32)
        for message in (None, "", self.spec["prompt"], self.message[:-1], "\0" + self.message):
            with self.subTest(message_length=len(message or "")), patch("benchmarks.lab_native.preflight_native") as probe:
                with self.assertRaisesRegex(ValueError, "mensaje"):
                    prepare(folder, self.spec, {}, message=message)
                probe.assert_not_called()
                self.assertFalse(folder.exists())

    @unittest.skipUnless(os.name == "nt", "Windows CLI transport")
    def test_native_temporary_clis_receive_complete_utf8_messages_over_stdin(self):
        # Read the actual pipe, including CRLF and a payload longer than Windows command lines allow.
        self.enterContext(patch.dict("benchmarks.env_setup._CLI_VERSION_CACHE", clear=True))
        script = self.root / "fixture.py"
        script.write_text("""
import json, sys
from pathlib import Path
if '--version' in sys.argv:
    print('fixture')
    raise SystemExit
payload = sys.stdin.buffer.read().decode('utf-8')
Path(__file__).with_suffix('.json').write_text(json.dumps([sys.argv[1:], payload]))
print(json.dumps({'type':'assistant', 'message':{'content':[{'type':'text', 'text':'Primera respuesta.'}]}}))
print(json.dumps({'event':'result', 'type':'result', 'result':'Revisado', 'is_error':False}))
""", encoding="utf-8")
        binary = self.root / "fixture.cmd"
        binary.write_text(f'@echo off\n"{sys.executable}" -I -B "{script}" %*\n', encoding="utf-8")
        home = self.root / "codex"
        home.mkdir()
        (home / "auth.json").write_text("{}")
        providers = ("Claude", "Antigravity", "Codex")
        self.spec["candidates"] = [dict(provider=name, model="fixture") for name in providers]
        self.spec["candidates"][0].update(model="claude-opus-5-6", effort="xhigh")
        folder = self.root / "runs" / ("a" * 32)
        request = dict(action="prepare", root=str(folder.parent), id=folder.name, spec=self.spec,
                       message=self.message, binaries={p: str(binary) for p in providers})
        worker = Path(__file__).resolve().with_name("laboratory.py")
        proc = subprocess.run([sys.executable, "-I", "-B", "-X", "utf8", str(worker)],
                              input=json.dumps(request) + "\n", capture_output=True, text=True, timeout=30)
        self.assertEqual(proc.returncode, 0, proc.stdout + proc.stderr)
        saved = json.loads((folder / "experiment.json").read_text(encoding="utf-8"))["spec"]
        self.assertEqual(saved, self.spec)
        for i, provider in enumerate(providers):
            with self.subTest(provider=provider), patch("benchmarks.drivers_codex.discover_codex_host_skill_paths", return_value=[]):
                result = attempt(folder, "ABC"[i], i, str(binary), lambda _: None)
                self.assertEqual(result["files"], [])
                args, payload = json.loads(script.with_suffix(".json").read_text())
                self.assertNotIn("Conservá el menú", " ".join(args))
                if provider == "Antigravity":
                    self.assertIn("--sandbox", args)
                    self.assertEqual(args[args.index("--input-format") + 1], "stream-json")
                    event = json.loads(payload)
                    self.assertEqual(event["event"], "user")
                    payload = event["message"]["content"]
                elif provider == "Claude":
                    self.assertEqual(args[args.index("--effort") + 1], "xhigh")
                    self.assertIn("--strict-mcp-config", args)
                    self.assertIn("--no-session-persistence", args)
                else:
                    self.assertIn("--ephemeral", args)
                self.assertIn("modo solo lectura", payload)
                self.check_sent(payload)

        # A real worker must deliver separate public entries before it returns the final proposal.
        request = dict(action="attempt", root=str(folder.parent), id=folder.name, slot="D", index=0, binary=str(binary))
        proc = subprocess.run([sys.executable, "-I", "-B", "-X", "utf8", str(worker)],
                              input=json.dumps(request) + "\nok\nok\n", capture_output=True, text=True, timeout=30)
        self.assertEqual(proc.returncode, 0, proc.stdout + proc.stderr)
        events = [json.loads(line) for line in proc.stdout.splitlines()]
        self.assertEqual([event["conversation"] for event in events if "conversation" in event], [
            {"kind": "assistant", "text": "Primera respuesta."}, {"kind": "assistant", "text": "Revisado"}])
        self.assertEqual([event["quota"] for event in events if "quota" in event], ["before", "after"])
        self.assertEqual(events[-1]["value"]["report"], "Revisado")
