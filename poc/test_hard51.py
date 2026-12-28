"""Local HARD-51 protocol. Real Docker smoke is opt-in and does not contact an agent."""
import base64
import os
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
from benchmarks import hard51, lab_agent


class Hard51Tests(unittest.TestCase):
    def test_pinned_catalog(self):
        tasks = hard51.catalog()
        self.assertEqual(51, len(tasks))
        self.assertEqual(11, len({t["repo"] for t in tasks.values()}))
        self.assertEqual(51, len({hard51.digest(t) for t in tasks.values()}))
        for task in tasks.values():
            self.assertRegex(task["sha256"], r"^[0-9a-f]{64}$")
            self.assertNotEqual(hard51.digest(task), hard51.digest(dict(task, revision="other")))

    def test_tampered_cache_rejected(self):
        with tempfile.TemporaryDirectory() as root:
            folder = Path(root)
            (folder/"SHA256SUMS").write_bytes(b"corrupt")
            with self.assertRaises(ValueError):
                hard51.resources(hard51.catalog()["hard51-01"], folder)

    def test_infrastructure_never_returns_a_score(self):
        good = "Required tests: 2\nPassed tests: 5\nRequired tests that passed: 2\n\nRESULT: PASSED"
        self.assertTrue(hard51.verdict(0, good, "1")[0])
        bad = good.replace("passed: 2", "passed: 1").replace("PASSED", "FAILED")
        self.assertFalse(hard51.verdict(1, bad, "0")[0])
        for args in [(1, "missing module", "0"), (0, good, "0"), (1, good, "1"),
                     (0, good.replace(": 2", ": 0"), "1"), (0, bad, "1")]:
            with self.assertRaises(RuntimeError):
                hard51.verdict(*args)

    def test_isolated_container_removed_on_exception(self):
        with patch.object(hard51.docker, "checked", return_value=b"/app\n") as checked, \
                patch.object(hard51.docker, "invoke") as invoke:
            with self.assertRaises(TimeoutError):
                with hard51.container("image") as work:
                    raise TimeoutError()
            flags = checked.call_args_list[0].args[0]
            self.assertIn("--network=none", flags)
            self.assertIn("--cap-drop=ALL", flags)
            self.assertFalse(set(flags) & {"-v", "--mount", "--privileged"})
            invoke.assert_called_once_with(["rm", "-f", work.name])

    def test_cancel_marker_belongs_to_the_active_attempt_only(self):
        host = "unix:///var/run/docker.sock"
        with tempfile.TemporaryDirectory() as base, patch.dict(hard51.docker.ENV, DOCKER_HOST=host), \
                patch.object(hard51.docker, "checked", return_value=b"/app\n"), \
                patch.object(hard51.docker, "invoke", return_value=(0, b"", b"")):
            first, second = Path(base) / "one", Path(base) / "two"
            with hard51.container("image", first) as a:
                with hard51.container("image", second) as b:
                    self.assertNotEqual(a.name, b.name)
                    self.assertEqual(first.read_text().splitlines(), [host, a.name])
                    self.assertEqual(second.read_text().splitlines(), [host, b.name])
                self.assertFalse(second.exists())
                self.assertTrue(first.exists())
            self.assertFalse(first.exists())

    @unittest.skipUnless(os.getenv("QUOTALAB_HARD51_SMOKE") == "1", "requires Docker and GitHub")
    def test_local_reference_without_provider(self):
        key = "hard51-01"
        task = hard51.catalog()[key]
        with tempfile.TemporaryDirectory() as root:
            hard51.stage(task, Path(root))
            reference = hard51.resources(task, Path(root))("solution/gold_patch.diff")
            cmd = "echo " + base64.b64encode(reference).decode() + " | base64 -d | git apply -"
            args = SimpleNamespace(task=key, provider="codex", binary="unused", effort="default",
                                   hard51_dir=root, model="fixture", skills_bundle="", timeout=200,
                                   artifacts_dir=str(Path(root)/"artifacts"))
            with patch.object(lab_agent, "preflight"), patch.object(lab_agent, "provider_answer") as answer:
                answer.return_value = (dict(command=cmd, done=True), 0)
                result = hard51.run(args, print)
            self.assertTrue(result["passed"], result)
            self.assertEqual(result["tests_total"], 1)
            self.assertEqual(result["task_ref"], hard51.digest(task))
            self.assertGreater((Path(args.artifacts_dir)/"solution.patch").stat().st_size, 0)
