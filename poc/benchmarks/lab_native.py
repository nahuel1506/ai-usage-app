"""Native isolated copy runner for Laboratory experiments (no Docker required).

Each model runs sequentially in its own fresh temporary copy of the frozen base snapshot,
completely outside the original repository, outside the final copies output folder, and
outside QuotaLab's data directory. Integrity auditing blocks cross-copy peeking or reads
of the original repo, credentials, or app internals.
"""
from __future__ import annotations

import os
from pathlib import Path
import re
import shutil
import tempfile
import time

from .config import resolve_codex_home
from .drivers_antigravity import run_antigravity_native
from .drivers_claude import run_claude_native
from .drivers_codex import run_codex_native
from .lab_snapshot import _copy_files, _manifest, _path
from .process_io import capture_log_lines, extra_integrity_roots, inherited_run_dir

MAX_REPORT = 32_000
TRANSIENT_NOISE_DIRS = {"__pycache__", ".pytest_cache", ".ruff_cache", ".mypy_cache"}
NATIVE_ISOLATION_PREAMBLE = """Trabajás únicamente dentro de esta copia aislada del proyecto (directorio de trabajo actual).
Reglas obligatorias:
- No leas, escribas ni inspecciones carpetas fuera del directorio actual (ni el repositorio original, ni copias de otros modelos, ni archivos del sistema).
- No menciones qué modelo, arquitectura ni proveedor sos.
- Aplicá los cambios directamente sobre los archivos de esta copia y, al terminar, dejá un resumen breve en español de lo que hiciste.
"""
NATIVE_REVIEW_PREAMBLE = """Trabajás en modo solo lectura dentro de esta copia aislada del proyecto (directorio de trabajo actual).
Reglas obligatorias:
- No modifiques, crees ni elimines ningún archivo del proyecto.
- No accedas a carpetas fuera del directorio actual ni menciones qué modelo o proveedor sos.
- Devolvé únicamente tu análisis/informe en español.
"""


def preflight_native(candidate: dict, binary: str | None, *, protected: tuple[Path, ...] = ()) -> Path:
    provider = candidate.get("provider")
    if (provider not in ("Codex", "Claude", "Antigravity")
            or not re.fullmatch(r"[\w][\w./:+ -]{0,160}", candidate.get("model", ""))
            or not re.fullmatch(r"[a-zA-Z0-9_]{0,30}", candidate.get("effort", ""))):
        raise ValueError("Modelo o esfuerzo inválido.")
    executable = Path(binary or "")
    if not executable.is_absolute() or not executable.is_file():
        raise ValueError(f"Revisá la instalación de {provider} y la ruta de su ejecutable.")
    resolved = executable.resolve(strict=True)
    if any(resolved.is_relative_to(root) for root in protected):
        raise ValueError("El proveedor debe estar instalado fuera del proyecto, las copias y los datos del Laboratorio.")
    if provider == "Codex":
        codex_home = resolve_codex_home(None)
        if not (codex_home / "auth.json").is_file():
            raise ValueError("Iniciá sesión en Codex antes de ejecutar.")
    return resolved


def _skill_slug(path: Path, index: int) -> str:
    stem = path.parent.name if path.name.lower() == "skill.md" else path.stem
    slug = re.sub(r"[^a-zA-Z0-9._-]+", "-", stem).strip("-._")
    return slug[:64] or f"skill-{index + 1}"


def _stage_selected_skills(
    work_dir: Path,
    profile_dir: Path,
    provider: str,
    skill_paths: list[str],
) -> tuple[list[str], list[Path], dict[Path, bytes]]:
    """Stage selected skills into the agent's discovery folder and track exact paths for cleanup."""
    if not skill_paths:
        return [], [], {}

    if provider == "Codex":
        targets = [work_dir / ".agents" / "skills"]
    elif provider == "Claude":
        targets = [work_dir / ".claude" / "skills"]
    else:
        targets = [profile_dir / ".agents" / "skills", work_dir / ".agents" / "skills"]

    loaded: list[str] = []
    created_files: list[Path] = []
    overwritten_backups: dict[Path, bytes] = {}
    used_slugs: set[str] = set()

    for idx, raw in enumerate(skill_paths):
        src = _path(Path(raw))
        base_slug = _skill_slug(src, idx)
        slug = base_slug
        suffix = 2
        while slug.lower() in used_slugs:
            slug = f"{base_slug}-{suffix}"
            suffix += 1
        used_slugs.add(slug.lower())
        loaded.append(slug)
        content = src.read_bytes()
        for base in targets:
            dest = base / slug / "SKILL.md"
            dest.parent.mkdir(parents=True, exist_ok=True)
            if dest.exists():
                overwritten_backups[dest] = dest.read_bytes()
            else:
                created_files.append(dest)
            dest.write_bytes(content)

    return loaded, created_files, overwritten_backups


def _cleanup_staged_skills(work_dir: Path, created_files: list[Path], overwritten_backups: dict[Path, bytes]) -> None:
    work_resolved = work_dir.resolve()
    for path, original in overwritten_backups.items():
        if path.resolve().is_relative_to(work_resolved):
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(original)
    for path in created_files:
        try:
            resolved = path.resolve()
        except OSError:
            continue
        if not resolved.is_relative_to(work_resolved):
            continue
        if path.exists():
            path.unlink()
        parent = path.parent
        while parent != work_dir and parent.resolve().is_relative_to(work_resolved):
            try:
                parent.rmdir()
            except OSError:
                break
            parent = parent.parent


def _strip_transient_noise(work_dir: Path, base_paths: set[str]) -> None:
    """Remove transient cache folders created during execution that were not in the base snapshot."""
    for root, dirs, _ in os.walk(work_dir, topdown=True):
        root_path = Path(root)
        for name in list(dirs):
            if name in TRANSIENT_NOISE_DIRS or name == ".git":
                rel_prefix = (root_path / name).relative_to(work_dir).as_posix() + "/"
                if not any(p.startswith(rel_prefix) for p in base_paths):
                    shutil.rmtree(root_path / name, ignore_errors=True)
                    dirs.remove(name)


def run_native_attempt(
    folder: Path,
    candidate: dict,
    binary: str,
    info: dict,
    result_dir: Path,
    progress,
    quota,
    *,
    usage=None,
) -> tuple[dict, list[str]]:
    """Run one candidate natively on an isolated temp copy and write cleaned files to result_dir."""
    spec = info["spec"]
    provider = candidate["provider"]
    model = candidate["model"]
    effort = candidate.get("effort") or "default"
    timeout_sec = int(spec.get("timeout", 900))
    review = bool(spec.get("reviewOnly", False))

    base_dir = folder / "base"
    base_manifest = _manifest(base_dir)
    base_modes = list(info.get("executables", ()))

    forbidden_roots: list[tuple[str, Path]] = [("lab_root", folder.parent)]
    if spec.get("source"):
        forbidden_roots.append(("original_project", Path(spec["source"])))
    if spec.get("copiesDir"):
        forbidden_roots.append(("copies_dir", Path(spec["copiesDir"])))
    if spec.get("hiddenDir"):
        forbidden_roots.append(("hidden_dir", Path(spec["hiddenDir"])))

    preamble = NATIVE_REVIEW_PREAMBLE if review else NATIVE_ISOLATION_PREAMBLE
    full_prompt = f"{preamble}\nConsigna:\n{spec['prompt'].strip()}"

    work_parent = Path(tempfile.gettempdir()) / "quotalab-lab-work"
    integrity_violations: list[str] = []
    audit_warnings: list[str] = []
    final_texts: list[str] = []
    started = time.monotonic()

    with inherited_run_dir(work_parent) as run_root:
        work_dir = run_root / "workspace"
        cache_dir = run_root / "cache"
        profile_dir = run_root / "profile"
        cache_dir.mkdir()
        profile_dir.mkdir()

        progress("Copiando el proyecto a una carpeta temporal aislada…")
        _copy_files(base_dir, work_dir, base_manifest, base_modes)

        loaded_skills, staged_created, staged_backups = _stage_selected_skills(
            work_dir, profile_dir, provider, list(candidate.get("skills") or []),
        )

        rc = 1
        driver_usage: dict = {}
        err_text = ""

        quota("before")
        try:
            with capture_log_lines(progress), extra_integrity_roots(forbidden_roots):
                if provider == "Codex":
                    auth_json = resolve_codex_home(None) / "auth.json"
                    rc, driver_usage, err_text = run_codex_native(
                        binary=binary,
                        model=model,
                        effort=effort,
                        prompt=full_prompt,
                        work_dir=work_dir,
                        auth_json=auth_json,
                        skills_loaded=loaded_skills,
                        timeout_sec=timeout_sec,
                        cache_dir=cache_dir,
                        integrity_violations=integrity_violations,
                        audit_warnings=audit_warnings,
                        final_text_out=final_texts,
                    )
                elif provider == "Claude":
                    rc, driver_usage, err_text = run_claude_native(
                        binary=binary,
                        model=model,
                        effort=effort,
                        prompt=full_prompt,
                        work_dir=work_dir,
                        skills_loaded=loaded_skills,
                        timeout_sec=timeout_sec,
                        cache_dir=cache_dir,
                        integrity_violations=integrity_violations,
                        audit_warnings=audit_warnings,
                        isolated_lab=True,
                        final_text_out=final_texts,
                    )
                else:
                    rc, driver_usage, err_text = run_antigravity_native(
                        binary=binary,
                        model=model,
                        prompt=full_prompt,
                        work_dir=work_dir,
                        profile_dir=profile_dir,
                        skills_loaded=loaded_skills,
                        timeout_sec=timeout_sec,
                        cache_dir=cache_dir,
                        integrity_violations=integrity_violations,
                        audit_warnings=audit_warnings,
                        final_text_out=final_texts,
                    )
        finally:
            quota("after")

        duration_ms = round((time.monotonic() - started) * 1000)
        calls = int(driver_usage.get("calls") or 0)
        tokens = driver_usage.get("total_tokens")
        if usage is not None:
            usage({
                "calls": calls,
                "measuredCalls": calls if tokens is not None else 0,
                "measuredTokens": tokens,
                "durationMs": duration_ms,
            })

        _cleanup_staged_skills(work_dir, staged_created, staged_backups)
        _strip_transient_noise(work_dir, set(base_manifest.keys()))

        if integrity_violations:
            sample = ", ".join(integrity_violations[:3])
            raise RuntimeError(
                f"La propuesta intentó acceder fuera de su copia aislada y fue descartada ({sample})."
            )

        if rc not in (0, 124):
            detail = (err_text or "").strip().splitlines()
            short = detail[-1][:220] if detail else f"código {rc}"
            raise RuntimeError(f"{provider} terminó con error ({short}).")

        after_manifest = _manifest(work_dir)
        if review and after_manifest != base_manifest:
            raise RuntimeError("La revisión de solo lectura modificó archivos. Se descartó la entrega.")

        # Copy cleaned workspace into result_dir for diff & delta persistence
        _copy_files(work_dir, result_dir, after_manifest, base_modes)

        report_body = "\n\n".join(t for t in final_texts if t.strip()).strip()
        if rc == 124:
            note = "Se alcanzó el tiempo máximo; se conservó el estado actual de la copia."
            report_body = f"{note}\n\n{report_body}".strip() if report_body else note

        metrics = {
            "durationMs": duration_ms,
            "tokens": tokens,
            "measuredTokens": tokens,
            "measuredCalls": calls if tokens is not None else 0,
            "calls": calls,
            "operations": calls,
            "report": report_body[:MAX_REPORT],
        }
        return metrics, base_modes
