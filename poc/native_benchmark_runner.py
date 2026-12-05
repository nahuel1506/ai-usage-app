"""Thin CLI entrypoint delegating to poc/benchmarks/runner.py."""
from benchmarks.runner import *  # noqa: F401, F403
from benchmarks.runner import main

if __name__ == "__main__":
    raise SystemExit(main())
