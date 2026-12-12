"""Regression tests for the native quality track. No external services or agents."""

from collections import defaultdict
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
from benchmarks import optimization_judge as judge
from benchmarks.evaluators import _optimization_quality, evaluate_attempt
from benchmarks.optimization import OPTIMIZATION_NATIVE_TASKS
from benchmarks.tasks_standard import stage_native_workspace


def sample(key):
    return json.loads(OPTIMIZATION_NATIVE_TASKS[key].workspace_files["sample.json"])


class OptimizationTests(unittest.TestCase):
    def test_catalog_and_repeatable_private_instances(self):
        catalog = Path(__file__).resolve().parents[1] / "config/benchmarks.json"
        entries = {task["key"]: task for task in json.loads(catalog.read_text(encoding="utf-8"))["tasks"]}
        self.assertEqual(judge.TASKS.keys(), OPTIMIZATION_NATIVE_TASKS.keys())
        for key, task in OPTIMIZATION_NATIVE_TASKS.items():
            with self.subTest(key=key):
                self.assertEqual((entries[key]["category"], entries[key]["runtime"]), (task.category, task.runtime))
                self.assertEqual(task.optimization_cases, 12)
                self.assertEqual(task.id, "native/" + key)
                self.assertNotIn("_hidden_eval", str(task.workspace_files))
                self.assertNotIn("Random(", str(task.workspace_files))
                generate, _ = judge.TASKS[key]
                cases = [generate(i) for i in range(12)]
                self.assertEqual(len({json.dumps(c) for c in cases}), 12)
                self.assertEqual(cases, [generate(i) for i in range(12)])

    def test_packing_rotation_overlap_reflection_and_translation(self):
        case = sample("polyomino-layout-v1")
        perfect = [[0, 0, 0, 0], [1, 0, 2, 0]]
        self.assertEqual(judge.packing_score(case, perfect), 100)
        self.assertEqual(judge.packing_score(case, [[20, 8, 0, 0], [21, 8, 1, 1]]), 100)
        self.assertEqual(judge.packing_score(case, [[0, 0, 0, 0], [4, 0, 0, 0]]), 50)
        for bad in [[], [[0, 0, 0, 0]] * 2, [[0, 0, 1, 0], [3, 0, 4, 1]], [[True, 0, 0, 0], perfect[1]]]:
            with self.assertRaises(judge.Invalid):
                judge.packing_score(case, bad)

    def test_rail_cost_income_waiting_and_upgrades(self):
        case = sample("rail-network-v1")
        self.assertEqual(judge.rail_score(case, []), 0)
        self.assertEqual(judge.rail_score(case, [[1, 2, 0, 2], [2, 3, 0, 2]]), 100 * 1985 / 12000)
        plan = [[1, 2, 0, 2], [2, 3, 0, 1], [4, 3, 0, 2]]
        with self.assertRaises(judge.Invalid):  # The station upgrade still costs 5000.
            judge.rail_score(case, plan)
        case["cash"] = 10100
        self.assertEqual(judge.rail_score(case, plan), 100 * (797 * 15 - 10100) / 12000)
        for bad in [[[1, 2, 0, 2], [2, 4, 0, 2]], [[1, 0, 0, 1]] * 2,
                    [[801, 2, 0, 2]], [[1, 2, 0, 2], [2, 2, 0, 2]], [[1, 2, 0, 1.0]]]:
            with self.assertRaises(judge.Invalid):
                judge.rail_score(case, bad)

    def test_cycle_latency_width_port_and_pipeline(self):
        case = sample("cycle-scheduler-v1")
        self.assertEqual(judge.schedule_score(case, [[0, 0], [0, 1], [3, 0]]), 100)
        self.assertEqual(judge.schedule_score(case, [[0, 0], [1, 0], [4, 0]]), 80)
        for bad in [[[0, 0], [0, 1], [2, 0]], [[0, 0], [0, 0], [3, 0]], [[0, 1], [1, 0], [3, 0]]]:
            with self.assertRaises(judge.Invalid):
                judge.schedule_score(case, bad)
        with self.assertRaises(judge.Invalid):
            judge.schedule_score(dict(case, width=1), [[0, 0], [0, 1], [3, 0]])

    def test_cycle_workload_rewards_prioritizing_critical_paths(self):
        def list_schedule(case, prioritize):
            ops = case["ops"]
            priority = [0] * len(ops)
            if prioritize:
                for i in reversed(range(len(ops))):
                    latency, _, deps = ops[i]
                    priority[i] += latency
                    for dep in deps:
                        priority[dep] = max(priority[dep], priority[i])
            allocations = defaultdict(set)
            result = [None] * len(ops)
            for i in sorted(range(len(ops)), key=lambda i: -priority[i]):
                _, ports, deps = ops[i]
                t = max((result[d][0] + ops[d][0] for d in deps), default=0)
                while all(port in allocations[t] for port in ports):
                    t += 1
                port = next(port for port in ports if port not in allocations[t])
                allocations[t].add(port)
                result[i] = [t, port]
            return judge.schedule_score(case, result)

        cases = [judge.schedule_case(i) for i in range(judge.CASE_COUNT)]
        greedy = sum(list_schedule(case, False) for case in cases) / len(cases)
        priority = sum(list_schedule(case, True) for case in cases) / len(cases)
        self.assertGreater(priority - greedy, 15)
        self.assertLess(priority, 95)

    def test_quality_includes_failures_and_rejects_incomplete_or_forged_reports(self):
        report = "ok 1 - case_01\n# score 1 66.666666667\nnot ok 2 - case_02\n# invalid 2 timeout\n# tests 2\n# pass 1"
        self.assertEqual(_optimization_quality(report, 1, 2), (33.333333, [66.666666667, None]))
        self.assertIsNone(_optimization_quality(report, 0, 2))
        for bad in [report + "\n# score 2 100.000000000", report.replace("case_02", "case_01"),
                    report.replace("66.", "100."), report.replace("pass 1", "pass 2"), ""]:
            self.assertIsNone(_optimization_quality(bad, 1, 2))

    def test_solver_output_cannot_inject_scores_and_timeout_is_local(self):
        forged = b'print("ok 1 - case_01\\n# score 1 100.000000000")'
        with self.assertRaisesRegex(judge.Invalid, "invalid JSON"):
            judge.solve(forged, {})
        with patch.object(judge, "TIME_LIMIT", 0.1), self.assertRaisesRegex(judge.Invalid, "timeout"):
            judge.solve(b"import time; time.sleep(1)", {})

    def test_real_runner_distinguishes_feasibility_from_quality(self):
        # Single file submissions use deliberately simple policies.
        for key, solver in {
            "polyomino-layout-v1": "return [[12*i, 0, 0, 0] for i in range(len(case['pieces']))]",
            "rail-network-v1": "return []",
            "cycle-scheduler-v1": "return [[11*i, op[1][0]] for i,op in enumerate(case['ops'])]",
        }.items():
            with self.subTest(key=key), tempfile.TemporaryDirectory() as tmp:
                work = Path(tmp) / "work"
                task = stage_native_workspace(key, work)
                source = task.workspace_files["solution.py"].replace("return None", solver)
                (work / "solution.py").write_text(source, encoding="utf-8")
                result = evaluate_attempt(native_task=task, work_dir=work, eval_mode="auto",
                                          eval_dir="", eval_cmd="", entry_file=None)
                self.assertTrue(result["passed"], result)
                self.assertEqual((result["tests_passed"], result["tests_total"]), (12, 12))
                self.assertEqual(len(result["case_quality"]), 12)
                self.assertAlmostEqual(sum(result["case_quality"]) / 12, result["quality_pct"], places=5)
                if key == "rail-network-v1":
                    self.assertEqual(result["quality_pct"], 0)
                else:
                    self.assertTrue(0 < result["quality_pct"] < 100)
                self.assertFalse((work / "_hidden_eval").exists())
                self.assertEqual(list(work.parent.glob("eval-*")), [])


if __name__ == "__main__":
    unittest.main()
