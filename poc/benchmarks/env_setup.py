"""Environment preparation, host skill discovery, isolated caches, and runtime preflight for native benchmarks."""

from __future__ import annotations

import json
import os
from pathlib import Path
import queue
import re
import shutil
import subprocess
import threading
import time

from .config import load_app_config

_CLI_VERSION_CACHE: dict[tuple[str, float, int], str | None] = {}
_HOST_SKILLS_CACHE: dict[tuple[str, str], list[str]] = {}


def probe_cli_version(cmd: list[str], timeout_sec: int = 15) -> str | None:
    """Probe a CLI's `--version` output with in-process mtime+size caching."""
    binary = cmd[0] if cmd else ""
    cache_key: tuple[str, float, int] | None = None
    try:
        st = os.stat(binary)
        cache_key = (os.path.normcase(os.path.abspath(binary)), st.st_mtime, st.st_size)
        if cache_key in _CLI_VERSION_CACHE:
            return _CLI_VERSION_CACHE[cache_key]
    except OSError:
        pass

    version: str | None = None
    try:
        ver_out = subprocess.run(
            cmd,
            capture_output=True,
            text=True,
            timeout=timeout_sec,
            creationflags=0x08000000,
        )
        if ver_out.stdout and ver_out.stdout.strip():
            version = ver_out.stdout.strip().splitlines()[0]
    except Exception:
        version = None

    if cache_key is not None:
        _CLI_VERSION_CACHE[cache_key] = version
    return version


def scan_codex_host_skill_paths(codex_home: Path, user_home: Path | None = None) -> list[str]:
    """Collect SKILL.md paths under host user/system Codex skill roots so they can be disabled explicitly."""
    home = user_home if user_home is not None else Path.home()
    roots = [home / ".agents" / "skills", codex_home / "skills"]
    found: list[str] = []
    seen: set[str] = set()
    for root in roots:
        if not root.is_dir():
            continue
        try:
            for skill_md in sorted(root.rglob("SKILL.md"), key=lambda p: str(p).lower()):
                if not skill_md.is_file():
                    continue
                resolved = str(skill_md.resolve())
                key = resolved.lower()
                if key not in seen:
                    seen.add(key)
                    found.append(resolved)
        except OSError:
            continue
    return found


def discover_codex_host_skill_paths(
    binary: str,
    work_dir: Path,
    codex_home: Path,
    *,
    cache_file: Path | None = None,
) -> list[str]:
    """Query Codex app-server skills/list for all non-repo skills (user/system/admin) and merge disk scan.

    When `cache_file` is provided (shared across attempts in the same suite), reads or populates the
    JSON cache so multi-attempt suites only probe `codex app-server` once.
    """
    if cache_file is not None and cache_file.is_file():
        try:
            raw = json.loads(cache_file.read_text(encoding="utf-8"))
            if isinstance(raw, list) and all(isinstance(x, str) for x in raw):
                return raw
        except (OSError, json.JSONDecodeError):
            pass

    mem_key = (os.path.normcase(binary), os.path.normcase(str(codex_home)))
    if cache_file is None and mem_key in _HOST_SKILLS_CACHE:
        return list(_HOST_SKILLS_CACHE[mem_key])

    discovered: list[str] = []
    seen: set[str] = set()

    def add_path(raw: str) -> None:
        if not raw or not isinstance(raw, str):
            return
        norm = raw.strip()
        if not norm:
            return
        key = norm.lower()
        if key not in seen:
            seen.add(key)
            discovered.append(norm)

    codex_home_var = load_app_config()["tools"].get("codexHomeEnvVar") or "CODEX_HOME"
    env = dict(os.environ)
    env[codex_home_var] = str(codex_home)
    proc = None
    try:
        proc = subprocess.Popen(
            [binary, "--disable", "plugins", "app-server", "--listen", "stdio://"],
            cwd=str(work_dir),
            env=env,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            text=True,
            encoding="utf-8",
            errors="replace",
            creationflags=0x08000000,
        )
        assert proc.stdin is not None and proc.stdout is not None
        out_q: queue.Queue[str | None] = queue.Queue()

        def _reader() -> None:
            try:
                for line in proc.stdout:
                    out_q.put(line)
            except Exception:
                pass
            finally:
                out_q.put(None)

        threading.Thread(target=_reader, daemon=True).start()
        deadline = time.monotonic() + 6.0

        def next_line() -> str | None:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                return None
            try:
                return out_q.get(timeout=remaining)
            except queue.Empty:
                return None

        proc.stdin.write(json.dumps({"id": 1, "method": "initialize", "params": {"clientInfo": {"name": "quotalab-bench", "version": "1.0"}}}) + "\n")
        proc.stdin.flush()
        if next_line() is not None:
            proc.stdin.write(json.dumps({"method": "initialized"}) + "\n")
            proc.stdin.write(json.dumps({"id": 2, "method": "skills/list", "params": {"cwds": [str(work_dir)], "forceReload": True}}) + "\n")
            proc.stdin.flush()
            for _ in range(16):
                line = next_line()
                if not line:
                    break
                try:
                    obj = json.loads(line)
                except json.JSONDecodeError:
                    continue
                if obj.get("id") == 2:
                    for entry in (obj.get("result") or {}).get("data", []):
                        for sk in entry.get("skills", []):
                            if sk.get("scope") != "repo" and sk.get("path"):
                                add_path(str(sk["path"]))
                    break
        proc.stdin.close()
        proc.wait(timeout=3)
    except Exception:
        if proc is not None and proc.poll() is None:
            proc.kill()
    finally:
        if proc is not None and proc.poll() is None:
            proc.kill()
        if proc is not None:
            for pipe in (proc.stdin, proc.stdout):
                try:
                    if pipe is not None:
                        pipe.close()
                except Exception:
                    pass

    for path in scan_codex_host_skill_paths(codex_home):
        add_path(path)

    _HOST_SKILLS_CACHE[mem_key] = list(discovered)
    if cache_file is not None:
        try:
            cache_file.parent.mkdir(parents=True, exist_ok=True)
            tmp = cache_file.with_suffix(".tmp")
            tmp.write_text(json.dumps(discovered), encoding="utf-8")
            tmp.replace(cache_file)
        except OSError:
            pass
    return discovered


def build_codex_disabled_skills_override(paths: list[str]) -> str | None:
    """Build a valid TOML inline-array `-c skills.config=[...]` override disabling every listed SKILL.md."""
    clean: list[str] = []
    seen: set[str] = set()
    for p in paths:
        norm = (p or "").strip()
        if not norm:
            continue
        key = norm.lower()
        if key not in seen:
            seen.add(key)
            clean.append(norm)
    if not clean:
        return None
    entries = ", ".join(f"{{path = {json.dumps(path)}, enabled = false}}" for path in clean)
    return f"skills.config=[{entries}]"


def detect_codex_windows_sandbox(codex_home: Path) -> str:
    """Read [windows] sandbox = '...' from user's ~/.codex/config.toml without loading any other settings."""
    cfg = codex_home / "config.toml"
    if cfg.is_file():
        try:
            text = cfg.read_text(encoding="utf-8", errors="ignore")
            m = re.search(r'(?ms)^\[windows\]\s*(?:[^\[]*?)^sandbox\s*=\s*"([^"]+)"', text)
            if m and m.group(1) in {"elevated", "unelevated"}:
                return m.group(1)
        except OSError:
            pass
    return "elevated"


def _strip_sensitive_agent_env(env: dict[str, str], bm_cfg: dict) -> None:
    """Remove API/override and QUOTALAB_*/AIUSAGE_* host path variables so isolated agents cannot discover runner/test paths."""
    for k in bm_cfg.get("strippedEnvVars", ("OPENAI_API_KEY", "CODEX_API_KEY", "OPENAI_BASE_URL")):
        env.pop(k, None)
    for k in [key for key in env if key.upper().startswith(("QUOTALAB_", "AIUSAGE_"))]:
        env.pop(k, None)


def configure_isolated_tool_caches(env: dict[str, str], cache_root: Path, *, isolated_lab: bool = False) -> Path:
    """Keep transient tool output outside the workspace without relocating installed packages."""
    root = cache_root.resolve()
    targets = {
        "UV_CACHE_DIR": root / "uv",
        "PIP_CACHE_DIR": root / "pip",
        "PYTHONPYCACHEPREFIX": root / "pycache",
        "RUFF_CACHE_DIR": root / "ruff",
        "MYPY_CACHE_DIR": root / "mypy",
        "npm_config_cache": root / "npm",
        "XDG_CACHE_HOME": root / "xdg",
    }
    if isolated_lab:
        # Changing DOTNET_CLI_HOME also moves NuGet's implicit global packages folder.
        targets.update({
            "TEMP": root / "tmp",
            "TMP": root / "tmp",
            "TMPDIR": root / "tmp",
            "NUGET_HTTP_CACHE_PATH": root / "nuget-http",
            "GOCACHE": root / "go-build",
        })
    # Windows can pass both spellings to npm when the host has an uppercase override.
    env.pop("NPM_CONFIG_CACHE", None)
    for var, target in targets.items():
        target.mkdir(parents=True, exist_ok=True)
        env[var] = str(target)
    return root


def prepend_runtime_paths(
    env: dict[str, str],
    *,
    python_bin: str | None = None,
    node_bin: str | None = None,
) -> list[str]:
    """Prepend verified runtime directories (Python / Node) to PATH so sandboxed agents find them immediately."""
    added: list[str] = []
    seen: set[str] = set()
    for raw in (python_bin, node_bin):
        if not raw or not str(raw).strip():
            continue
        p = Path(str(raw).strip()).resolve()
        parent = p.parent if p.is_file() else p
        for candidate in (parent, parent / "Scripts"):
            if candidate.is_dir():
                norm = str(candidate)
                key = norm.lower()
                if key not in seen:
                    seen.add(key)
                    added.append(norm)
    if not added:
        return []
    existing_raw = env.get("PATH") or env.get("Path") or ""
    existing_parts = [part for part in existing_raw.split(os.pathsep) if part and part.lower() not in seen]
    combined = os.pathsep.join([*added, *existing_parts])
    env["PATH"] = combined
    if "Path" in env and "Path" != "PATH":
        env["Path"] = combined
    return added


def explicit_effort(effort: str) -> bool:
    """Keep automatic catalog choices out of model-specific CLI flags."""
    return bool(effort) and effort not in ("default", "unspecified")


def lab_executable(provider: str, model: str, effort: str, binary: str | None) -> Path:
    """Check the shared input contract before applying each lab mode's path and tool policy."""
    if (provider not in ("Codex", "Claude", "Antigravity")
            or not re.fullmatch(r"[\w][\w./:+ -]{0,160}", model)
            or not re.fullmatch(r"[a-zA-Z0-9_]{0,30}", effort)):
        raise ValueError("Modelo o esfuerzo inválido.")
    executable = Path(binary or "")
    if not executable.is_absolute() or not executable.is_file():
        raise ValueError(f"Revisá la instalación de {provider} y la ruta de su ejecutable.")
    return executable


def native_agent_env(
    bm_cfg: dict,
    cache_dir: Path | None,
    *,
    python_bin: str | None,
    node_bin: str | None,
    isolated_lab: bool = False,
) -> dict[str, str]:
    """Apply the same isolation and runtime search path to all native CLIs."""
    env = dict(os.environ)
    _strip_sensitive_agent_env(env, bm_cfg)
    if cache_dir is not None:
        configure_isolated_tool_caches(env, cache_dir, isolated_lab=isolated_lab)
    prepend_runtime_paths(env, python_bin=python_bin, node_bin=node_bin)
    return env


def _preflight_runtime(runtime: str, python_bin: str | None, node_bin: str | None) -> None:
    """Fast 0-token verification that the required task runtime executes cleanly before invoking any LLM."""
    if runtime == "python":
        exe = python_bin or shutil.which("python")
        if not exe:
            raise RuntimeError("Falta Python 3 para ejecutar esta tarea. Instalalo desde Configuración → Agentes.")
        res = subprocess.run([exe, "--version"], capture_output=True, text=True, timeout=10, creationflags=0x08000000)
        if res.returncode != 0:
            raise RuntimeError(f"Python ({exe}) falló en la comprobación previa (--version).")
    elif runtime == "node":
        exe = node_bin or shutil.which("node")
        if not exe:
            raise RuntimeError("Falta Node.js para ejecutar esta tarea. Instalalo desde Configuración → Agentes.")
        res = subprocess.run([exe, "--version"], capture_output=True, text=True, timeout=10, creationflags=0x08000000)
        if res.returncode != 0:
            raise RuntimeError(f"Node.js ({exe}) falló en la comprobación previa (--version).")


def _runner_app_root() -> Path:
    return Path(__file__).resolve().parents[2]
