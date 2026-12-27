"""Validate staged skill bundles shared by native tasks and isolated adapters."""

from pathlib import Path
import re
import shutil

SAFE_SKILL_NAME = re.compile(r"^[a-zA-Z0-9][a-zA-Z0-9._-]{0,79}$")
MAX_SKILL_BYTES = 128 * 1024
MAX_SKILLS_COUNT = 64
ACTIVATED_SKILL_RE = re.compile(
    r"(?:^|[\s\"'`(=,;:/\\])skills[/\\]+([a-zA-Z0-9][a-zA-Z0-9._-]{0,79})[/\\]+SKILL\.md\b",
    re.IGNORECASE,
)
WILDCARD_SKILL_READ_RE = re.compile(
    r"(?:^|[\s\"'`(=,;:/\\])skills[/\\]+\*[/\\]+SKILL\.md\b",
    re.IGNORECASE,
)


def load_skills_bundle(bundle_dir: Path) -> list[tuple[str, str]]:
    """Load validated SKILL.md files from an isolated staged bundle directory."""
    if not bundle_dir or not bundle_dir.is_dir():
        return []
    root = bundle_dir.resolve()
    loaded: list[tuple[str, str]] = []
    for child in sorted(root.iterdir(), key=lambda p: p.name.lower()):
        if child.is_symlink() or not child.is_dir() or not SAFE_SKILL_NAME.fullmatch(child.name):
            continue
        skill_md = child / "SKILL.md"
        if not skill_md.is_file() or skill_md.is_symlink():
            continue
        raw = skill_md.read_bytes()
        if len(raw) == 0 or len(raw) > MAX_SKILL_BYTES or b"\0" in raw:
            raise ValueError(f"La skill '{child.name}' supera el tamaño máximo o contiene bytes inválidos.")
        loaded.append((child.name, raw.decode("utf-8-sig")))
        if len(loaded) > MAX_SKILLS_COUNT:
            raise ValueError(f"Se admiten como máximo {MAX_SKILLS_COUNT} skills por corrida.")
    return loaded


def skill_directories(provider: str, work_dir: Path, profile_dir: Path, *, isolated_lab: bool) -> tuple[Path, ...]:
    """Keep project copies free of the extra discovery paths used by catalog tasks."""
    workspace = work_dir / ".agents" / "skills"
    if provider == "codex":
        return (workspace,)
    if provider == "claude":
        claude = work_dir / ".claude" / "skills"
        return (claude,) if isolated_lab else (claude, workspace)
    if provider == "antigravity":
        shared = (profile_dir / ".agents" / "skills", workspace)
        return shared if isolated_lab else (profile_dir / ".gemini" / "config" / "skills", *shared)
    raise ValueError(f"Proveedor nativo no admitido: {provider}")


def stage_skills_into_workspace(skills_bundle: Path | None, profile_dir: Path, work_dir: Path, provider: str) -> list[str]:
    """Copy selected SKILL.md folders into native discovery directories for Codex, Antigravity, or Claude Code."""
    if not skills_bundle or not skills_bundle.is_dir():
        return []
    skills = load_skills_bundle(skills_bundle)
    loaded: list[str] = []
    targets = skill_directories(provider, work_dir, profile_dir, isolated_lab=False)
    for name, _ in skills:
        loaded.append(name)
        src = skills_bundle / name / "SKILL.md"
        for base in targets:
            dest_dir = base / name
            dest_dir.mkdir(parents=True, exist_ok=True)
            shutil.copy2(src, dest_dir / "SKILL.md")
    return loaded
