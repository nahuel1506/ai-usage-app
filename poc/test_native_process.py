"""Regression tests for the native CLI transport. No provider or Docker required."""

import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from benchmarks.native_stream import NativeStream
from benchmarks.process_io import PauseRequestedError, stream_process_with_timeout


class NativeProcessChecks(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.stream = NativeStream(Path(folder.name), [], integrity_violations=None,
                                   audit_warnings=None, unexpected_skills=None)
        self.events = []

    def run_agent(self, script, *, pause=None, timeout=10):
        return self.stream.run(
            "Fixture", [sys.executable, "-c", script], env=os.environ.copy(),
            timeout_sec=timeout, on_event=self.events.append, should_pause=pause,
            stdin_text="x" * 1_000_000,
        )

    def test_full_pipes_allow_prompt_and_response_in_both_directions(self):
        # The watchdog also bounds the test if a regression deadlocks both writers.
        rc = self.run_agent("""
import json, os, sys, threading
watchdog = threading.Timer(6, os._exit, args=(3,))
watchdog.daemon = True
watchdog.start()
print(json.dumps({"banner": "y" * 200000}), flush=True)
print(json.dumps({"read": len(sys.stdin.read())}))
""")
        self.assertEqual(rc, 0)
        self.assertEqual(len(self.events[0]["banner"]), 200_000)
        self.assertEqual(self.events[1], {"read": 1_000_000})

    def test_timeout_covers_an_agent_that_does_not_read_input(self):
        rc = self.run_agent("import time; time.sleep(3)", timeout=1)
        self.assertEqual(rc, 124)
        self.assertTrue(self.stream.errors)

    def test_pending_pause_does_not_start_the_cli(self):
        with patch("benchmarks.native_stream.subprocess.Popen", side_effect=AssertionError("CLI started")):
            with self.assertRaises(PauseRequestedError):
                self.run_agent("", pause=lambda: True)

    def test_stdout_eof_does_not_extend_the_attempt_deadline(self):
        with subprocess.Popen(
            [sys.executable, "-c", "import os,time; os.close(1); time.sleep(3)"],
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
        ) as proc:
            with self.assertRaises(TimeoutError):
                stream_process_with_timeout(proc, 1, "Fixture", self.events.append)
            self.assertIsNotNone(proc.poll())
