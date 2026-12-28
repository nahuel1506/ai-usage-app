"""Route catalog attempts and isolated project copies to the same native CLIs."""

from __future__ import annotations

from pathlib import Path

from . import drivers_antigravity, drivers_claude, drivers_codex


def run_native_driver(
    provider: str,
    *,
    effort: str,
    profile_dir: Path,
    auth_json: Path | None = None,
    host_skills_cache_file: Path | None = None,
    isolated_lab: bool = False,
    **common,
) -> tuple[int, dict, str]:
    """Select CLI-specific options for a shared run (binary, model, prompt, workspace,
    skills, timeout and optional audit/runtime settings). Antigravity encodes effort in its model.
    """
    if provider == "codex":
        return drivers_codex.run_codex_native(
            effort=effort,
            auth_json=auth_json,
            host_skills_cache_file=host_skills_cache_file,
            isolated_lab=isolated_lab,
            **common,
        )
    if provider == "claude":
        return drivers_claude.run_claude_native(effort=effort, isolated_lab=isolated_lab, **common)
    if provider == "antigravity":
        return drivers_antigravity.run_antigravity_native(profile_dir=profile_dir, isolated_lab=isolated_lab, **common)
    raise ValueError(f"Proveedor nativo no admitido: {provider}")
