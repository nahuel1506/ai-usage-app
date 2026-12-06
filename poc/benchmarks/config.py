"""Shared runtime configuration loader for Python benchmark runners and adapters.

Reads the same `config/app-config.json` used by the WPF desktop app and Node.js
collectors, plus optional user overrides under `<data_dir>/config/app-config.json`
and `AIUSAGE_*` environment variables. Pure stdlib with zero external dependencies.
"""

from __future__ import annotations

from copy import deepcopy
import json
import os
from pathlib import Path
import re
import tempfile

_DEFAULTS: dict = {
    "benchmarks": {
        "minAgyVersion": "1.5.19",
        "nativeAgentTimeoutSeconds": 3600,
        "nativeEvalTimeoutSeconds": 180,
        "harborAntigravityTimeoutSeconds": 1230,
        "cliVersionTimeoutSeconds": 15,
        "processStopWaitSeconds": 15,
        "strippedEnvVars": [
            "OPENAI_API_KEY",
            "CODEX_API_KEY",
            "OPENAI_BASE_URL",
            "CODEX_AUTH_JSON_PATH",
            "CODEX_FORCE_AUTH_JSON",
            "ANTHROPIC_API_KEY",
            "ANTHROPIC_BASE_URL",
            "CLAUDE_CODE_USE_BEDROCK",
            "CLAUDE_CODE_USE_VERTEX",
            "DOCKER_HOST",
            "DOCKER_CONTEXT",
        ],
        "harborTaskDigests": {
            "session-window-debug": "2f1a6389c24ab58d0ca4765031fe7c8799ba31284f0af9c7fcd203ad652bfa45",
            "vf2-speedup-networkx": "180215f27a59c91af95176c47c9cd41a158b5709f75a62ab519482a90123b527",
            "mvcc-lsm-compaction": "a72c20ba467d6cd8e855ca0cfb00512dc53464ea02d26042e9eb4adc1cb276ce",
            "risk-scorer-replay": "8817c0b4a542b3f6802a8e4fa72d450a5ae5fb22b15f4cdc9d95b7128af9a955",
            "wal-recovery-ordering": "79ba48ef2fcf2a9f06243b66ae332eafa93b929a2475a2c6203e71708b41c6e5",
            "batched-eval-parity": "75aa17c7ae108855cf6fc86387a5e1c05ce2fd32625af39535b6390e258b12fe",
            "production-planning": "7f7237a15a5a8a677a9ddee8d13e5c1576839f3a06202c45f745d1ffada447da",
        },
        "harborTaskAreas": {
            "session-window-debug": "app",
            "vf2-speedup-networkx": "fast_networkx",
            "mvcc-lsm-compaction": "",
            "risk-scorer-replay": "",
            "wal-recovery-ordering": "",
            "batched-eval-parity": "",
        },
        "harborRequiredSources": {
            "session-window-debug": "sessions.py",
            "wal-recovery-ordering": "app.py",
            "batched-eval-parity": "evalbench/evaluate.py",
        },
    },
    "tools": {
        "codexHomeEnvVar": "CODEX_HOME",
        "codexDefaultHomeDir": ".codex",
        "claudeHomeEnvVar": "CLAUDE_CONFIG_DIR",
        "claudeDefaultHomeDir": ".claude",
    },
}

_CACHED_CONFIG: dict | None = None


def expand_env_path(raw: str | None) -> str:
    if not raw or not isinstance(raw, str):
        return ""
    return os.path.expandvars(os.path.expanduser(raw.strip()))


def resolve_data_dir() -> Path:
    env_dir = (os.environ.get("QUOTALAB_DATA_DIR") or os.environ.get("AIUSAGE_DATA_DIR") or "").strip()
    if env_dir:
        return Path(expand_env_path(env_dir)).resolve()
    base = os.environ.get("LOCALAPPDATA") or tempfile.gettempdir()
    canonical = (Path(base) / "QuotaLab").resolve()
    pointer = canonical / "data-location.txt"
    try:
        if pointer.is_file():
            custom = pointer.read_text(encoding="utf-8-sig").strip()
            if custom:
                return Path(expand_env_path(custom)).resolve()
    except OSError:
        pass
    return canonical


def resolve_benchmark_work_dir() -> Path:
    """Return a per-user workspace root isolated from app/runtime files while keeping explicit user-SID ACLs."""
    if (os.environ.get("QUOTALAB_DATA_DIR") or os.environ.get("AIUSAGE_DATA_DIR") or "").strip():
        return resolve_data_dir() / "benchmark-work"
    return (Path(tempfile.gettempdir()) / "bench-runs").resolve()


def _read_json_safe(path: Path) -> dict | None:
    try:
        if not path.is_file():
            return None
        parsed = json.loads(path.read_text(encoding="utf-8-sig"))
        return parsed if isinstance(parsed, dict) else None
    except (OSError, json.JSONDecodeError, ValueError):
        return None


def _merge_dict(base: dict, incoming: object) -> dict:
    if not isinstance(incoming, dict):
        return base
    out = dict(base)
    for key, value in incoming.items():
        if isinstance(out.get(key), dict) and isinstance(value, dict):
            merged = dict(out[key])
            merged.update(value)
            out[key] = merged
        else:
            out[key] = value
    return out


def parse_semver(raw: str | None) -> tuple[int, int, int] | None:
    """Parse a semantic version string such as '1.5.24' or 'agy 1.5.24-beta'."""
    if not isinstance(raw, str):
        return None
    match = re.search(r"(\d+)\.(\d+)\.(\d+)", raw.strip())
    if not match:
        return None
    return int(match.group(1)), int(match.group(2)), int(match.group(3))


def load_app_config(force_reload: bool = False) -> dict:
    global _CACHED_CONFIG
    if _CACHED_CONFIG is not None and not force_reload:
        return _CACHED_CONFIG

    cfg = deepcopy(_DEFAULTS)
    bundled = Path(__file__).resolve().parents[2] / "config" / "app-config.json"
    user_override = resolve_data_dir() / "config" / "app-config.json"
    env_cfg_dir = (os.environ.get("QUOTALAB_CONFIG_DIR") or os.environ.get("AIUSAGE_CONFIG_DIR") or "").strip()
    env_override = (Path(expand_env_path(env_cfg_dir)) / "app-config.json") if env_cfg_dir else None

    for candidate in (bundled, user_override, env_override):
        if candidate is None:
            continue
        raw = _read_json_safe(candidate)
        if not raw:
            continue
        cfg["benchmarks"] = _merge_dict(cfg["benchmarks"], raw.get("benchmarks"))
        cfg["tools"] = _merge_dict(cfg["tools"], raw.get("tools"))

    _CACHED_CONFIG = cfg
    return cfg


def resolve_codex_home(auth_json: Path | None = None) -> Path:
    if auth_json and auth_json.is_file():
        return auth_json.parent
    tools = load_app_config()["tools"]
    env_var = tools.get("codexHomeEnvVar") or "CODEX_HOME"
    default_rel = tools.get("codexDefaultHomeDir") or ".codex"
    env_val = (os.environ.get(env_var) or "").strip()
    if env_val:
        return Path(expand_env_path(env_val))
    return Path.home() / Path(default_rel)


def min_agy_version_tuple() -> tuple[int, int, int]:
    raw = load_app_config()["benchmarks"].get("minAgyVersion")
    return parse_semver(raw) or (1, 5, 19)
