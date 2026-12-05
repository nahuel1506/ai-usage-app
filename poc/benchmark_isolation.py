"""Thin Harbor adapter & CLI shim delegating to poc/benchmarks/isolation.py."""
from benchmarks.isolation import *  # noqa: F401, F403
from benchmarks.isolation import main

if __name__ == "__main__":
    main()
