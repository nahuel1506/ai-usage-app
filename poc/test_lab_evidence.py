"""Laboratory evidence is independent of the reviewer's vote and the process exit code."""
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).parent))
from benchmarks import lab_measurements as evidence


class EvidenceChecks(unittest.TestCase):
    def test_unverified_is_neither_success_nor_a_test_failure(self):
        for output in ("", "Compilation complete", "3 passed checks during setup",
                       "Ran 4 tests in 0.02s", "Ran 0 tests in 0.02s\nOK",
                       "2 passed, 1 skipped in 0.17s", "# tests 2\n# pass 1\n# skipped 1"):
            with self.subTest(output=output):
                check = evidence.check_result("Proyecto", 0, output, 9)
                self.assertFalse(check["passed"])
                self.assertEqual(check["status"], "unverified")
                self.assertTrue(check["reason"])

    def test_inconsistent_or_multiple_reports_do_not_get_a_score(self):
        for output in ("# tests 1\n# pass 1\n# fail 1", "# tests 1\n# pass 1\n# todo 1",
                       "# tests 1\n# pass 1\n# tests 2\n# pass 0",
                       "not ok 1 - test\n# tests 1\n# pass 1",
                       "Ran 1 test in 0.2s\nOK\n# tests 1\n# pass 1",
                       "2 passed in 0.02s\n1 failed in 0.10s",
                       "test_a (pkg.Tests.test_a) ... FAIL\nRan 1 test in 0.01s\nOK",
                       "item.py::test_a FAILED  [100%]\n1 passed in 0.03s",
                       "ok 1 - smoke # SKIP\n# tests 1\n# pass 1",
                       "Ran 1 test in 0.03s\nOK (skipped=x)",
                       "Ran 3 tests in 0.03s\nFAILED (failures=0)"):
            with self.subTest(output=output):
                result = evidence.check_result("Pruebas ocultas", 0, output, 4)
                self.assertEqual(result["status"], "unverified")
                self.assertIsNone(result["completed"])
                self.assertIsNone(result["total"])
                self.assertFalse(result["passed"])

    def test_process_failure_and_real_test_failure_are_distinct(self):
        for code, log, expected in [
            (-1, "timeout", "error"), (127, "missing runtime", "error"),
            (1, "# tests 2\n# pass 2\n# fail 0", "error"),
            (1, "# tests 2\n# pass 1\n# fail 1", "failed"),
            (1, "1 failed, 2 passed in 0.70s", "failed"),
            (2, "ERROR collecting tests/test_a.py\n1 error in 0.16s", "error"),
            (3, "1 passed, 1 error in 0.16s", "error"),
            (0, "Ran 2 tests in 0.15s\nOK", "passed"),
            (0, "ℹ tests 7\nℹ pass 7\nℹ fail 0\nℹ skipped 0", "passed"),
            (0, "=== 3 passed, 1 warning in 0.12s ===", "passed"),
        ]:
            with self.subTest(log=log):
                result = evidence.check_result("Proyecto", code, log, 3)
                self.assertEqual(result["status"], expected)
                self.assertEqual(result["passed"], expected == "passed")

    def test_subprocess_timeout_during_warmup_is_inconclusive(self):
        def interrupted():
            raise TimeoutError("se agotó el tiempo")

        result = evidence.performance_result(interrupted)
        self.assertEqual(result["status"], "error")
        self.assertIn("calentamiento", result["reason"])
        self.assertFalse(result.get("samplesMs"))

    def test_disappearing_cases_cannot_be_a_success(self):
        baseline = evidence.check_result("Proyecto", 0, "ok 1 - only\n# tests 1\n# pass 1", 4)
        for log in ("ok 1 - replacement\n# tests 1\n# pass 1", "# tests 1\n# pass 1",
                    "# tests 0\n# pass 0"):
            with self.subTest(log=log):
                check = evidence.check_result("Proyecto", 0, log, 4, baseline)
                self.assertFalse(check["passed"])
                self.assertEqual(check["status"], "unverified")

    def test_performance_excludes_warmup_and_keeps_samples_for_dispersion(self):
        times = iter((9200, 15, 17, 13, 340, 19))
        result = evidence.performance_result(lambda: (0, "ok", next(times)))
        self.assertEqual(result["durationMs"], 17)
        self.assertEqual(result["samplesMs"], [15, 17, 13, 340, 19])
        self.assertTrue(result["passed"])
        self.assertIsNone(result["total"])

    def test_performance_stops_on_error_instead_of_discarding_the_outlier(self):
        for steps in [[(127, "missing", 40)], [(0, "warm", 14), (0, "ok", 1), (1, "fail", 4)]]:
            runs = iter(steps)
            result = evidence.performance_result(lambda: next(runs))
            self.assertFalse(result["passed"])
            self.assertEqual(result["status"], "error")
            self.assertEqual(result["log"], steps[-1][1])
            self.assertFalse(result.get("samplesMs"))


if __name__ == "__main__":
    unittest.main()
