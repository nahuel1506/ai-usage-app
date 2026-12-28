"""Protocol integration. Synthetic projects, real isolation, never call an AI service."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
from benchmarks.lab_run import attempt, prepare, session_dir, materialize, export, export_copies



class Method(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.src = self.root / "demo"
        self.src.mkdir()
        (self.src/"app.py").write_text("old")
        (self.src/"test_app.py").write_text("pass")
        (self.src/".env").write_text("do-not-expose")
        self.spec = dict(source=str(self.src), working=True, prompt="fix", image="node:22-bookworm", timeout=60,
                         candidates=[dict(provider="Codex", model="test")])
        self.folder = session_dir(self.root/"data", "a"*32, self.spec)

    def inspect(self, **changes):
        script = Path(__file__).resolve().parent / "laboratory.py"
        data = json.dumps(dict(action="inspect", root=str(self.folder.parent), id=self.folder.name,
                               spec={**self.spec, **changes}))
        proc = subprocess.run([sys.executable,"-I","-B","-X","utf8",str(script)], input=data+"\n", text=True,
                              capture_output=True, timeout=30)
        result = json.loads(proc.stdout.strip())
        self.assertEqual(proc.returncode, 0, result)
        return result["value"]

    def test_inspect_is_read_only_before_docker_or_login(self):
        before = [(p.name,p.read_bytes(),p.stat().st_mtime_ns) for p in sorted(self.src.iterdir())]
        data = self.inspect(image="not-an-image", candidates=[], prompt="")
        self.assertEqual(data["files"], 2)
        self.assertIn("Python",data["technologies"])
        self.assertIn("unittest", data["suggestedTests"])
        self.assertNotIn(str(self.src), str(data))
        self.assertNotIn("do-not-expose", str(data))
        self.assertFalse(self.folder.exists())
        self.assertFalse((self.folder.parent/("inspect-"+self.folder.name)).exists())
        self.assertEqual(before, [(p.name,p.read_bytes(),p.stat().st_mtime_ns) for p in sorted(self.src.iterdir())])
        (self.src/"app.py").write_text("new")
        self.assertNotEqual(self.inspect()["hash"], data["hash"])

    def test_invalid_project_deadlines_are_rejected_before_starting(self):
        for mode, seconds in (("controlled", -1), ("session", 29), ("native", -1),
                              ("native", 1), ("native", 7201), ("native", False),
                              ("native", "0"), ("native", 60.5)):
            with self.subTest(mode=mode, seconds=seconds), self.assertRaisesRegex(ValueError, "tiempo"):
                prepare(self.folder, dict(self.spec, mode=mode, timeout=seconds), {})
        self.assertFalse(self.folder.exists())

    def test_unlimited_docker_drafts_preserve_the_time_and_step_budgets(self):
        for mode, key in (("controlled", "b"), ("session", "c")):
            folder = session_dir(self.folder.parent, key * 32, self.spec)
            with self.subTest(mode=mode), patch("benchmarks.lab_run.image_id", return_value="image"), \
                    patch("benchmarks.lab_run.preflight"), patch("benchmarks.lab_run.Box"):
                prepare(folder, dict(self.spec, mode=mode, timeout=0, maxSteps=27), {"Codex":"fake"})
                draft = json.loads((folder/"manifest.json").read_text(encoding="utf-8"))["spec"]
                self.assertEqual((draft["timeout"], draft["maxSteps"]), (0, 27))

    def test_empty_project_starts_each_native_proposal_from_scratch(self):
        source = self.root/"juego"
        source.mkdir()
        binary = self.root/"claude.exe"
        binary.touch()
        spec = dict(self.spec, source=str(source), mode="native", timeout=0, prompt="Haceme un juego",
                    candidates=[dict(provider="Claude", model=name) for name in ("demo-a", "demo-b")])
        profile = self.inspect(**spec)
        self.assertEqual((profile["level"], profile["files"], profile["warnings"]), ("ready", 0, []))
        self.assertTrue(profile["hash"])
        spec["inspectedHash"] = profile["hash"]
        original = prepare(self.folder, spec, {"Claude": str(binary)})
        self.assertEqual((original["hash"], original["files"], original["excluded"]), (profile["hash"], 0, 0))

        def create_game(*, work_dir, model, **kwargs):
            self.assertEqual(kwargs["timeout_sec"], 0)
            self.assertNotEqual(work_dir.resolve(), source.resolve())
            self.assertEqual(list(work_dir.iterdir()), [])
            (work_dir/"index.html").write_text(model)
            return 0, {"calls": 1}, ""

        with patch("benchmarks.drivers_claude.run_claude_native", side_effect=create_game):
            for index, slot in enumerate(("A", "B")):
                result = attempt(self.folder, slot, index, str(binary), lambda _: None)
                self.assertEqual([(f["path"], f["status"]) for f in result["files"]], [("index.html", "added")])
        output = self.root/"copias"
        export_copies(self.folder, ["A", "B"], output)
        self.assertEqual((output/"A/index.html").read_text(), "demo-a")
        self.assertEqual((output/"B/index.html").read_text(), "demo-b")
        self.assertEqual(list(source.iterdir()), [])
        self.assertEqual(list((self.folder/"base").iterdir()), [])

    def test_native_proposals_beyond_eight_and_beyond_z_can_be_saved_and_continued(self):
        slots = [*"ABCDEFGHIJKLMNOPQRSTUVWXYZ", "27", "28"]
        binary = self.root/"claude.exe"
        binary.touch()
        binaries = {"Claude": str(binary)}
        candidates = [dict(provider="Claude", model=f"demo-{n}") for n in range(1, 29)]
        spec = dict(self.spec, mode="native", candidates=candidates)
        prepare(self.folder, spec, binaries)

        def edit(*, work_dir, model, **kwargs):
            self.assertEqual((work_dir/"app.py").read_text(), "old")
            (work_dir/"app.py").write_text(model)
            return 0, {}, ""

        with patch("benchmarks.drivers_claude.run_claude_native", side_effect=edit):
            for index, slot in enumerate(slots):
                result = attempt(self.folder, slot, index, str(binary), lambda _: None)
                self.assertEqual((result["slot"], result["candidate"]), (slot, candidates[index]))

        output = self.root/"copies"
        export_copies(self.folder, slots, output)
        self.assertEqual({p.name for p in output.iterdir()}, set(slots))
        for slot, candidate in zip(slots, candidates):
            self.assertEqual((output/slot/"app.py").read_text(), candidate["model"])
        self.assertEqual((self.src/"app.py").read_text(), "old")

        (output/"27/app.py").write_text("local edit")
        export(self.folder, "28", self.root/"single", patch=False)
        self.assertEqual((self.root/"single/app.py").read_text(), "demo-28")
        child = self.folder.with_name("b"*32)
        continued = prepare(child, dict(spec, parentId=self.folder.name, parentSlot="27"), binaries)
        self.assertEqual(continued["revision"], "Propuesta 27")
        self.assertEqual((child/"base/app.py").read_text(), "demo-27")

    def test_only_canonical_proposal_names_are_allowed_as_folders(self):
        binary = self.root/"claude.exe"
        binary.touch()
        spec = dict(self.spec, mode="native", candidates=[dict(provider="Claude", model="demo")])
        prepare(self.folder, spec, {"Claude": str(binary)})
        with patch("benchmarks.drivers_claude.run_claude_native", return_value=(0, {}, "")) as driver:
            for name in ("", "Original", "a", "AA", "0", "26", "027", "+27", "２７", "27\n",
                         "27.", "../27", r"27\A", "2147483648", "9"*5000, 27):
                with self.subTest(name=str(name)[:20]), self.assertRaisesRegex(ValueError, "Propuesta desconocida"):
                    attempt(self.folder, name, 0, str(binary), lambda _: None)
            driver.assert_not_called()
            attempt(self.folder, "2147483647", 0, str(binary), lambda _: None)
        with materialize(self.folder, "2147483647") as saved:
            self.assertEqual((saved/"app.py").read_text(), "old")
        for slots in ([], ["2147483647"]*2, ["Original"], ["027"]):
            with self.subTest(slots=slots), self.assertRaises(ValueError):
                export_copies(self.folder, slots, self.root/"invalid")
        self.assertFalse((self.root/"invalid").exists())

    def test_rounds_reuse_the_candidate_and_frozen_project(self):
        binary = self.root/"claude.exe"
        binary.touch()
        spec = dict(self.spec, mode="native", rounds=2, candidates=[dict(provider="Claude", model="demo")])
        prepare(self.folder, spec, {"Claude": str(binary)})
        saved = json.loads((self.folder/"experiment.json").read_text(encoding="utf-8"))["spec"]
        self.assertEqual((saved["rounds"], saved["candidates"]), (2, spec["candidates"]))

        def edit(*, work_dir, **kwargs):
            self.assertEqual((work_dir/"app.py").read_text(), "old")
            (work_dir/"app.py").write_text("edited")
            return 0, {}, ""

        with patch("benchmarks.drivers_claude.run_claude_native", side_effect=edit):
            for slot in ("A", "B"):
                attempt(self.folder, slot, 0, str(binary), lambda _: None)
                self.assertEqual((self.folder/slot/"files/app.py").read_text(), "edited")

    def test_empty_hidden_suite_is_rejected_before_evaluation(self):
        hidden = self.root/"hidden"
        hidden.mkdir()
        with patch("benchmarks.lab_run.image_id", return_value="image"), patch("benchmarks.lab_run.Box") as box:
            with self.assertRaisesRegex(ValueError, "archivos|vacía"):
                self.start(hiddenDir=str(hidden), hiddenTests="node --test _hidden_eval/*.test.js")
            box.assert_not_called()
        self.assertFalse(self.folder.exists())

    def test_native_inspection_does_not_suggest_an_environment_or_execute_project_code(self):
        (self.src/"package.json").write_text('{"dependencies":{"react":"latest"},"scripts":{"test":"never"}}')
        (self.src/"app.csproj").write_text("<Project><UseWPF>true</UseWPF></Project>")
        (self.src/"requirements.txt").write_text("pytest")
        profile = self.inspect(mode="native")
        self.assertEqual(profile["files"], 5)
        self.assertTrue(profile["hash"])
        self.assertEqual(profile["warnings"], [])
        self.assertNotIn("suggestedTests", profile)
        self.assertNotIn("suggestedImage", profile)
        self.assertNotIn("never", str(profile))

    def test_profile_does_not_execute_or_publish_scripts(self):
        (self.src/"package.json").write_text(json.dumps({"scripts":{"test":"echo never-show-script && exit 1",
            "start":"echo never-show-script"},"dependencies":{"react":"latest"}}))
        (self.src/"ui.csproj").write_text("<Project><UseWPF>true</UseWPF></Project>")
        (self.src/"compose.yaml").write_text("services:\n  db:\n    image: postgres:17\n")
        data = self.inspect()
        self.assertEqual(data["level"],"partial")
        self.assertTrue(any("Windows" in x for x in data["warnings"]))
        self.assertIn("React",data["technologies"])
        self.assertTrue(data["services"])
        self.assertNotIn("never-show-script", str(data))
        self.assertNotIn("never-show-script",str(self.inspect(reviewOnly=True)))
        self.assertEqual(self.inspect(reviewOnly=True)["level"],"review")

    def test_invalid_scope_rejected_before_prepare(self):
        (self.root/"hidden").mkdir()
        for extra in [dict(candidates=[]),dict(maxSteps=0),dict(maxSteps=241),dict(maxSteps=True),dict(mode="unknown"),
                      dict(rounds=0),dict(rounds=-1),dict(rounds=True),dict(rounds=1.5),
                      dict(rounds=1_073_741_824,candidates=self.spec["candidates"]*2),
                      dict(parallelism=-1),dict(parallelism=True),dict(parallelism=1.5),dict(parallelism=2_147_483_648),
                      dict(reviewOnly=True,tests="bad"),dict(reviewOnly=True,setup="touch bad"),
                      dict(hiddenDir=str(self.root/"hidden"),hiddenTests="python3 -m unittest discover"),
                      dict(reviewOnly=True,npm=True),dict(mode="session", candidates=[dict(provider="Claude",model="test")])]:
            with self.subTest(extra=extra), patch("benchmarks.lab_run.image_id",side_effect=AssertionError("docker")):
                with self.assertRaises(ValueError):
                    prepare(self.folder,{**self.spec,**extra},{})

    def test_changed_inspected_snapshot_stops_before_provider(self):
        previous=self.inspect()["hash"]
        (self.src/"app.py").write_text("changed")
        with patch("benchmarks.lab_run.image_id",return_value="image"), patch("benchmarks.lab_run.preflight"):
            with self.assertRaisesRegex(ValueError,"cambió"):
                prepare(self.folder,{**self.spec,"inspectedHash":previous},{})
        self.assertFalse(self.folder.exists())

    def start(self,**extra):
        with patch("benchmarks.lab_run.preflight"):
            return prepare(self.folder,{**self.spec, **extra},{"Codex":"fake"})

    def run_fake(self, slot, command="", report=""):
        replies = [({"command":command,"done":True,"report":report},40)]
        with patch("benchmarks.lab_run.provider_answer",side_effect=replies) as provider:
            result=attempt(self.folder,slot,0,"fake",lambda _:None)
        prompt=provider.call_args.args[2]
        self.assertIn("app.py",prompt)
        self.assertNotIn(str(self.src),prompt)
        self.assertNotIn("do-not-expose",prompt)
        return result

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"),"requiere Docker local")
    def test_unlimited_docker_proposal_can_deliver_without_a_model_timeout(self):
        self.start(mode="controlled", timeout=0, maxSteps=1)
        def complete(candidate, binary, prompt, remaining, **kwargs):
            self.assertIsNone(remaining)
            return {"command":"echo fixed > app.py","done":True,"report":""}, 40
        with patch("benchmarks.lab_run.provider_answer", side_effect=complete):
            result = attempt(self.folder, "A", 0, "fake", lambda _: None)
        self.assertEqual([f["path"] for f in result["files"]], ["app.py"])
        self.assertEqual((self.src / "app.py").read_text(), "old")

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"),"requiere Docker local")
    def test_setup_artifacts_are_not_authored_edits(self):
        self.start(setup="echo fixture > generated.txt; echo data > other.txt; rm test_app.py")
        result=self.run_fake("A")
        self.assertEqual(result["files"],[])
        edit=self.run_fake("B","echo fixed > app.py; echo fresh > new.txt")
        self.assertEqual([f["path"] for f in edit["files"]],["app.py","new.txt"])
        with materialize(self.folder,"A") as a:
            self.assertEqual((a/"app.py").read_text(),"old")
            self.assertTrue((a/"test_app.py").is_file())
            self.assertFalse((a/"generated.txt").exists())
        export(self.folder,"B",self.root/"output",False)
        self.assertTrue((self.root/"output/test_app.py").is_file())
        self.assertFalse((self.root/"output/generated.txt").exists())
        self.assertEqual((self.src/"app.py").read_text(),"old")
        self.assertEqual((self.root/"output/app.py").read_text().strip(),"fixed")
        with self.assertRaisesRegex(ValueError,"preparación"):
            self.run_fake("C","echo append >> other.txt")
        self.assertFalse((self.folder/"C").exists())

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"),"requiere Docker local")
    def test_review_cannot_edit_code_or_deliver_a_patch(self):
        self.start(reviewOnly=True)
        result=self.run_fake("A","! touch new && ! rm app.py && ! echo changed > app.py && grep -q old app.py","Finding")
        self.assertEqual(result["files"],[])
        self.assertEqual(result["report"],"Finding")
        self.assertEqual((self.src/"app.py").read_text(),"old")
        with self.assertRaises(ValueError):
            export(self.folder,"A",self.root/"output",False)

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"),"requiere Docker local")
    def test_unverifiable_base_cannot_silently_spend_quota(self):
        with self.assertRaisesRegex(ValueError,"[Vv]erific|[Pp]ruebas"):
            self.start(tests="echo success")
        self.assertFalse(self.folder.exists())

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"),"requiere Docker local")
    def test_unusable_preview_and_all_skipped_stop_before_inference(self):
        for settings in [dict(preview="exit 42",port=3000),
                         dict(tests="printf 'Ran 4 tests in 0.01s\nOK (skipped=4)\n'")]:
            with self.subTest(settings=settings), self.assertRaisesRegex(ValueError, "vista previa|verificar"):
                self.start(**settings)
            self.assertFalse(self.folder.exists())

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"),"requiere Docker local")
    def test_setup_cannot_rewrite_proposal_before_scoring_or_preview(self):
        from benchmarks.lab_run import _preview_box
        self.start(setup="if [ -f new.txt ]; then echo fake > new.txt; fi",
                   tests="printf '# tests 1\n# pass 1\n'",preview="python3 -m http.server 3124",port=3124)
        edit=self.run_fake("A","echo real > new.txt")
        self.assertEqual(edit["checks"][0]["status"],"error")
        with self.assertRaisesRegex(ValueError,"preparación"):
            with _preview_box(self.folder, "A"):
                self.fail("La vista previa mostró una entrega distinta")
        with materialize(self.folder,"A") as a:
            self.assertEqual((a/"new.txt").read_text().strip(),"real")
        self.assertFalse((self.src/"new.txt").exists())

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"),"requiere Docker local")
    def test_setup_must_not_hide_an_intermediate_error(self):
        with self.assertRaisesRegex(RuntimeError, "preparación"):
            self.start(setup="false\necho done")
        self.assertFalse(self.folder.exists())

    def test_inspection_removes_only_its_own_private_workspace(self):
        from benchmarks.lab_run import inspect_project
        scratch = self.folder.parent / ("inspect-"+self.folder.name)
        scratch.mkdir(parents=True)
        (scratch/"keep").write_text("existing")
        with self.assertRaises(FileExistsError):
            inspect_project(self.folder,self.spec)
        self.assertTrue((scratch/"keep").exists())

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"),"requiere Docker local")
    def test_measurement_excludes_host_delay_and_captures_command_failure(self):
        from benchmarks import lab_box
        import time
        invoke = lab_box.invoke
        def delayed(*args,**kwargs):
            time.sleep(.3)
            return invoke(*args,**kwargs)
        with lab_box.Box(lab_box.image_id(self.spec["image"]),90) as box:
            with patch.object(lab_box, "invoke", side_effect=delayed):
                start = time.monotonic()
                code, log, elapsed = box.timed_run("sleep 0.05; echo ok; echo err >&2")
                outer = (time.monotonic()-start)*1000
            self.assertEqual(code,0)
            self.assertIn("ok",log)
            self.assertIn("err",log)
            self.assertGreaterEqual(elapsed,45)
            self.assertGreater(outer-elapsed,250)
            self.assertEqual(box.timed_run("exit 4")[0],4)
            self.assertFalse(box.run("test ! -e _hidden_eval")[0])

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"),"requiere Docker local")
    def test_manual_review_exports_both_proposals_without_mixing_or_overwriting(self):
        private = self.root/"private-tests"
        private.mkdir()
        (private/"test_hidden.py").write_text("leave private")
        self.start(blind=True, hiddenDir=str(private))
        self.run_fake("A", "echo alpha > app.py")
        self.run_fake("B", "echo beta > app.py")

        def export_pair(path, slots=("A", "B")):
            runner = Path(__file__).resolve().parent/"laboratory.py"
            request = dict(action="export-copies", root=str(self.folder.parent), id=self.folder.name,
                           dest=str(path), slots=list(slots))
            process = subprocess.run([sys.executable, "-I", "-B", "-X", "utf8", str(runner)],
                                     input=json.dumps(request)+"\n", text=True, capture_output=True, timeout=30)
            return json.loads(process.stdout.strip())

        work = self.root/"copias"
        self.assertEqual(export_pair(work), {"value":True})
        self.assertEqual(sorted(p.name for p in work.iterdir()),["A","B"])
        self.assertEqual((work/"A/app.py").read_text().strip(),"alpha")
        self.assertEqual((work/"B/app.py").read_text().strip(),"beta")
        for name in ("A","B"):
            self.assertEqual(sorted(p.name for p in (work/name).iterdir()),["app.py","test_app.py"])
        (work/"A/app.py").write_text("my local edit")
        self.assertIn("error",export_pair(work))
        self.assertEqual((work/"A/app.py").read_text(),"my local edit")
        self.assertEqual((work/"B/app.py").read_text().strip(),"beta")
        self.assertEqual((self.src/"app.py").read_text(),"old")
        with materialize(self.folder,"A") as a:
            self.assertEqual((a/"app.py").read_text().strip(),"alpha")

        for dest, slots in [(self.src/"copias", ("A","B")), (private/"copias", ("A","B")),
                            (self.folder/"copias", ("A","B")), (self.root/"invalid", ("A","Original")),
                            (self.root/"repeated", ("A","A"))]:
            with self.subTest(dest=dest.name, slots=slots):
                self.assertIn("error",export_pair(dest,slots))
                self.assertFalse(dest.exists())
        moved = self.src.rename(self.root/"renamed")
        restored = self.root/"restored"
        self.assertEqual(export_pair(restored), {"value":True})
        self.assertEqual((restored/"B/app.py").read_text().strip(), "beta")
        self.assertEqual((moved/"app.py").read_text(), "old")

        (self.folder/"B/files/app.py").write_text("altered")
        self.assertIn("error",export_pair(self.root/"invalid"))
        self.assertFalse((self.root/"invalid").exists())
