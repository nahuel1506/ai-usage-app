"""Registry and staging helpers for curated native benchmark tasks."""

from __future__ import annotations

from pathlib import Path

from .task_spec import NativeTask


def _load_native_tasks() -> dict[str, NativeTask]:
    from .optimization import OPTIMIZATION_NATIVE_TASKS
    from .tasks_extreme import EXTREME_NATIVE_TASKS
    from .tasks_frontier import FRONTIER_NATIVE_TASKS

    tasks: dict[str, NativeTask] = {}
    for registry in (FRONTIER_NATIVE_TASKS, EXTREME_NATIVE_TASKS, OPTIMIZATION_NATIVE_TASKS):
        for key, spec in registry.items():
            tasks[key] = spec
    return tasks


NATIVE_TASKS: dict[str, NativeTask] = _load_native_tasks()


def stage_native_workspace(task_key: str, work_dir: Path) -> NativeTask:
    """Write ONLY the agent-visible workspace files for a native task into `work_dir`."""
    if task_key not in NATIVE_TASKS:
        raise ValueError(f"Tarea nativa desconocida: {task_key}")
    task = NATIVE_TASKS[task_key]
    work_dir.mkdir(parents=True, exist_ok=True)
    for rel, content in task.workspace_files.items():
        target = (work_dir / rel).resolve()
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(content, encoding="utf-8", newline="\n")
    return task


def inject_hidden_tests(task: NativeTask, work_dir: Path) -> None:
    """Write the hidden evaluation suite into `work_dir` AFTER the agent has finished."""
    for rel, content in task.hidden_files.items():
        target = (work_dir / rel).resolve()
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(content, encoding="utf-8", newline="\n")


__all__ = ["NATIVE_TASKS", "NativeTask", "inject_hidden_tests", "stage_native_workspace"]
