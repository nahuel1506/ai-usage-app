"""Native project attempts must survive a local build without shipping its caches."""

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
from benchmarks.env_setup import native_agent_env
from benchmarks.lab_run import attempt, export_copies, prepare
from benchmarks.lab_snapshot import tree_hash


class NativeBuildTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.project = self.root / "app"
        self.project.mkdir()
        (self.project / "index.js").write_text("original")
        self.binary = self.root / "fixture.cmd"
        self.binary.write_text("fixture")
        self.folder = self.root / "runs" / ("d" * 32)
        self.models = ("claude-opus-5-6", "claude-sonnet-5-6")
        self.spec = dict(source=str(self.project), working=True, mode="native", timeout=60,
                         prompt="Actualizá el proyecto y verificá la compilación.",
                         candidates=[dict(provider="Claude", model=model) for model in self.models])
        prepare(self.folder, self.spec, {"Claude": str(self.binary)})

    def test_compiling_a_copy_preserves_source_changes_without_exporting_generated_folders(self):
        def build(*, work_dir, model, **kwargs):
            self.assertEqual((work_dir / "index.js").read_text(), "original")
            (work_dir / "index.js").write_text(model)
            for name in ("frontend/dist", "node_modules", "app/obj", "build", "target", ".pytest_cache"):
                generated = work_dir / name
                generated.mkdir(parents=True)
                (generated / "generated.json").write_text("temporary")
            return 0, {}, ""

        with patch("benchmarks.drivers_claude.run_claude_native", side_effect=build):
            for index, slot in enumerate("AB"):
                result = attempt(self.folder, slot, index, str(self.binary), lambda _: None)
                self.assertEqual([entry["path"] for entry in result["files"]], ["index.js"])
        copies = self.root / "copies"
        export_copies(self.folder, ["A", "B"], copies)
        for model, slot in zip(self.models, "AB"):
            self.assertEqual([p.name for p in (copies / slot).iterdir()], ["index.js"])
            self.assertEqual((copies / slot / "index.js").read_text(), model)
        self.assertEqual((self.project / "index.js").read_text(), "original")

        (self.folder / "B" / "files" / "index.js").write_text("tampered")
        with self.assertRaisesRegex(ValueError, "modificada fuera"):
            export_copies(self.folder, ["A", "B"], self.root / "retry")
        self.assertFalse((self.root / "retry").exists())

    @unittest.skipUnless(os.getenv("QUOTALAB_TEST_LARGE_COPIES"), "writes large project copies")
    def test_large_claude_delivery_survives_validation_and_export(self):
        sizes = {"video.bin": 129 << 20, "audio.bin": 128 << 20}

        def build(*, work_dir, **kwargs):
            for name, size in sizes.items():
                with (work_dir / name).open("wb") as stream:
                    stream.seek(size - 1)
                    stream.write(b"!")
            return 0, {"calls": 372}, ""

        with patch("benchmarks.drivers_claude.run_claude_native", side_effect=build):
            result = attempt(self.folder, "E", 0, str(self.binary), lambda _: None)
        self.assertEqual(result["calls"], 372)
        self.assertEqual({item["path"] for item in result["files"]}, set(sizes))
        self.assertTrue(all("Archivo grande" in item["patch"] for item in result["files"]))
        copies = self.root / "copies"
        export_copies(self.folder, ["E"], copies)
        for name, size in sizes.items():
            self.assertFalse((self.project / name).exists())
            with (copies / "E" / name).open("rb") as stream:
                self.assertEqual(stream.seek(-1, os.SEEK_END), size - 1)
                self.assertEqual(stream.read(), b"!")

    def test_non_generated_files_and_links_still_fail_delivery(self):
        def run_with(change):
            def run(*, work_dir, **kwargs):
                change(work_dir)
                return 0, {}, ""

            with patch("benchmarks.drivers_claude.run_claude_native", side_effect=run):
                with self.assertRaisesRegex(ValueError, "enlace o un archivo no permitido"):
                    attempt(self.folder, "A", 0, str(self.binary), lambda _: None)
            self.assertFalse((self.folder / "A").exists())

        for name in (".env", "credentials.json", "obj"):
            with self.subTest(rejected=name):
                run_with(lambda work: (work / name).write_text("fixture"))

        def link(work):
            if os.name == "nt":
                subprocess.run(["cmd", "/d", "/c", "mklink", "/J", str(work / "dist"), str(self.project)],
                               check=True, capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW)
            else:
                (work / "dist").symlink_to(self.project, target_is_directory=True)
        run_with(link)
        self.assertEqual((self.project / "index.js").read_text(), "original")
        (self.folder / "base" / "dist").mkdir()
        with self.assertRaisesRegex(ValueError, "enlace o un archivo no permitido"):
            tree_hash(self.folder / "base")

    def test_read_only_review_still_rejects_generated_build_outputs(self):
        review = self.folder.with_name("e" * 32)
        prepare(review, self.spec | {"reviewOnly": True}, {"Claude": str(self.binary)})

        def run(*, work_dir, **kwargs):
            (work_dir / "dist").mkdir()
            (work_dir / "dist" / "out.js").write_text("generated")
            return 0, {}, ""

        with patch("benchmarks.drivers_claude.run_claude_native", side_effect=run):
            with self.assertRaisesRegex(ValueError, "enlace o un archivo no permitido"):
                attempt(review, "A", 0, str(self.binary), lambda _: None)
        self.assertFalse((review / "A").exists())

    def test_build_temp_is_writable_and_distinct_without_changing_package_resolution(self):
        host = self.root / "host"
        host.mkdir()
        package_store = self.root / "dependencies"
        package_store.mkdir()
        (package_store / "installed.txt").write_text("fixture")
        names = ("TMP", "TEMP", "TMPDIR", "NUGET_HTTP_CACHE_PATH", "GOCACHE", "NPM_CONFIG_CACHE")
        with patch.dict(os.environ, dict.fromkeys(names, str(host)) | {"NUGET_PACKAGES": str(package_store)}):
            for slot in "AB":
                cache = self.root / slot
                env = native_agent_env({}, cache, python_bin=None, node_bin=None, isolated_lab=True)
                result = subprocess.run([sys.executable, "-I", "-B", "-c", """
import json, os, tempfile, pathlib, sys
paths = {key.upper(): value for key, value in os.environ.items()}
assert (pathlib.Path(paths['NUGET_PACKAGES']) / "installed.txt").read_text() == "fixture"
paths['TEMPFILE'] = tempfile.gettempdir()
out = {}
for key in (*sys.argv[2:], 'TEMPFILE'):
    target = pathlib.Path(paths[key])
    assert target.resolve().is_relative_to(pathlib.Path(sys.argv[1])), key
    (target / (key + '.txt')).write_text('fixture')
    out[key] = str(target.resolve())
print(json.dumps(out))
""", str(cache), *names], env=env, capture_output=True, text=True, check=True, timeout=15)
                for key, value in json.loads(result.stdout).items():
                    self.assertTrue(Path(value).is_relative_to(cache), key)
                self.assertEqual(env["NUGET_PACKAGES"], str(package_store))
                self.assertEqual(os.environ["TMP"], str(host))
            self.assertFalse(list(host.iterdir()))
            for cache in (None, self.root / "library"):
                env = native_agent_env({}, cache, python_bin=None, node_bin=None)
                self.assertEqual(env["TMP"], str(host))
            env = native_agent_env({}, None, python_bin=None, node_bin=None, isolated_lab=True)
            self.assertEqual(env["TMP"], str(host))

    def test_dotnet_uses_the_existing_profile_for_implicit_package_resolution(self):
        with patch.dict(os.environ, {"DOTNET_CLI_HOME": str(self.root / "profile")}):
            os.environ.pop("NUGET_PACKAGES", None)
            env = native_agent_env({}, self.root / "A", python_bin=None, node_bin=None, isolated_lab=True)
            self.assertEqual(env["DOTNET_CLI_HOME"], os.environ["DOTNET_CLI_HOME"])
            self.assertNotIn("NUGET_PACKAGES", env)
            del os.environ["DOTNET_CLI_HOME"]
            env = native_agent_env({}, self.root / "B", python_bin=None, node_bin=None, isolated_lab=True)
            self.assertNotIn("DOTNET_CLI_HOME", env)
            self.assertNotIn("NUGET_PACKAGES", env)
