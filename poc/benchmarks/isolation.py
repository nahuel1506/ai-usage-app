"""Prepare pinned Terminal-Bench / local tasks, isolate Codex execution, and capture usage telemetry."""

import asyncio
import json
from pathlib import Path
import re
import shlex
import shutil
import sys
import tomllib

from .config import load_app_config

try:
    from harbor.agents.installed.codex import Codex, CodexOptions
    from harbor.models.task.id import PackageTaskId
    from harbor.tasks.client import TaskClient
except ImportError:  # Allows running unit tests without Harbor installed globally
    Codex = object
    CodexOptions = None
    PackageTaskId = None
    TaskClient = None


if CodexOptions is not None:
    class IsolatedCodexOptions(CodexOptions):
        skills_bundle: str | None = None
else:
    IsolatedCodexOptions = None


TASK_DIGESTS = dict(load_app_config()["benchmarks"]["harborTaskDigests"])

NONCE_PATTERN = re.compile(r"^\[benchmark-run: [a-zA-Z0-9._-]{4,80}\]\r?\n\r?\n")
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

SANDBOX_PROBE = """
const connection = require('node:net').connect(9, '127.0.0.1');
connection.on('connect', () => process.exit(1));
connection.on('error', error => process.exit(['EPERM', 'EACCES'].includes(error.code) ? 0 : 1));
setTimeout(() => process.exit(1), 3000).unref();
"""


def apply_cache_nonce(task_dir: Path, nonce: str) -> None:
    """Prepend a unique per-attempt nonce to instruction.md to invalidate prefix prompt caches."""
    clean = re.sub(r"[^a-zA-Z0-9._-]", "", (nonce or "").strip())[:80]
    if len(clean) < 4:
        raise ValueError("El nonce anti-caché debe tener al menos 4 caracteres alfanuméricos.")
    instruction = task_dir / "instruction.md"
    if not instruction.is_file():
        return
    text = instruction.read_text(encoding="utf-8")
    stripped = NONCE_PATTERN.sub("", text, count=1)
    instruction.write_text(f"[benchmark-run: {clean}]\n\n{stripped}", encoding="utf-8", newline="\n")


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


def normalize_usage_summary(
    *,
    calls: int = 0,
    input_tokens: int = 0,
    cached_input_tokens: int = 0,
    cache_write_input_tokens: int = 0,
    output_tokens: int = 0,
    reasoning_output_tokens: int = 0,
    total_tokens: int = 0,
    inclusive_input: bool = True,
    cli_version: str | None = None,
    mode: str = "agentic",
    skills_loaded: list[str] | None = None,
    skills_activated: list[str] | None = None,
) -> dict:
    """Compute a consistent, provider-aware telemetry summary including cache hit rate."""
    input_pool = input_tokens if inclusive_input else (input_tokens + cached_input_tokens + cache_write_input_tokens)
    cache_hit = round((cached_input_tokens / input_pool) * 100.0, 2) if input_pool > 0 else 0.0
    computed_total = max(total_tokens, input_pool + output_tokens)
    return {
        "calls": max(0, int(calls)),
        "input_tokens": max(0, int(input_tokens)),
        "cached_input_tokens": max(0, int(cached_input_tokens)),
        "cache_write_input_tokens": max(0, int(cache_write_input_tokens)),
        "output_tokens": max(0, int(output_tokens)),
        "reasoning_output_tokens": max(0, int(reasoning_output_tokens)),
        "total_tokens": max(0, int(computed_total)),
        "cache_hit_rate_pct": max(0.0, min(100.0, cache_hit)),
        "cli_version": cli_version,
        "mode": mode,
        "skills_loaded": list(skills_loaded or []),
        "skills_activated": list(skills_activated or []),
    }


def accumulate_codex_usage_event(ev: dict, totals: dict, seen_responses: set[str], source_key: str = "") -> dict | None:
    """Update mutable Codex usage `totals` from a `token_usage_record` or `turn.completed` event.

    Returns the newly counted usage dict if the event contributed, else None.
    """
    ev_type = ev.get("type")
    if ev_type == "token_usage_record":
        payload = ev.get("payload") or {}
        resp_id = payload.get("response_id")
        usage = payload.get("usage")
        if isinstance(usage, dict) and (not resp_id or str(resp_id) not in seen_responses):
            if resp_id:
                seen_responses.add(str(resp_id))
            totals["calls"] += 1
            totals["in_tok"] += int(usage.get("input_tokens") or 0)
            totals["cached_tok"] += int(usage.get("cached_input_tokens") or 0)
            totals["write_tok"] = totals.get("write_tok", 0) + int(usage.get("cache_write_input_tokens") or 0)
            totals["out_tok"] += int(usage.get("output_tokens") or 0)
            totals["reason_tok"] += int(usage.get("reasoning_output_tokens") or 0)
            totals["total_tok"] += int(usage.get("total_tokens") or 0)
            return usage
        return None

    if ev_type == "turn.completed" and isinstance(ev.get("usage"), dict):
        usage = ev["usage"]
        key = f"turn:{source_key}:{totals['calls']}:{usage.get('input_tokens')}:{usage.get('output_tokens')}"
        if key not in seen_responses:
            seen_responses.add(key)
            totals["calls"] += 1
            totals["in_tok"] += int(usage.get("input_tokens") or 0)
            totals["cached_tok"] += int(usage.get("cached_input_tokens") or 0)
            totals["write_tok"] = totals.get("write_tok", 0) + int(usage.get("cache_write_input_tokens") or 0)
            totals["out_tok"] += int(usage.get("output_tokens") or 0)
            totals["reason_tok"] += int(usage.get("reasoning_output_tokens") or 0)
            return usage
    return None


def extract_antigravity_usage_dict(
    result: dict | None,
    *,
    cli_version: str | None = None,
    mode: str = "one-shot",
    skills_loaded: list[str] | None = None,
    skills_activated: list[str] | None = None,
    min_calls: int = 1,
) -> dict:
    """Normalize Antigravity CLI result.usage into benchmark-usage.json format."""
    obj = result if isinstance(result, dict) else {}
    usage = obj.get("usage")
    usage = usage if isinstance(usage, dict) else {}
    in_tok = int(usage.get("input_tokens") or usage.get("prompt_tokens") or 0)
    cached_tok = int(
        usage.get("cache_read_tokens")
        or usage.get("cached_input_tokens")
        or usage.get("cache_read_input_tokens")
        or usage.get("cached_tokens")
        or 0
    )
    written_tok = int(usage.get("cache_write_input_tokens") or usage.get("cache_creation_input_tokens") or 0)
    out_tok = int(usage.get("output_tokens") or usage.get("completion_tokens") or 0)
    reason_tok = int(usage.get("thinking_tokens") or usage.get("reasoning_output_tokens") or 0)
    total_tok = int(usage.get("total_tokens") or 0)
    num_turns = max(int(obj.get("num_turns") or 1), min_calls)
    return normalize_usage_summary(
        calls=num_turns,
        input_tokens=in_tok,
        cached_input_tokens=cached_tok,
        cache_write_input_tokens=written_tok,
        output_tokens=out_tok,
        reasoning_output_tokens=reason_tok,
        total_tokens=total_tok,
        inclusive_input=False,
        cli_version=cli_version,
        mode=mode,
        skills_loaded=skills_loaded,
        skills_activated=skills_activated,
    )


def extract_codex_usage_from_logs(logs_dir: Path, cli_version: str | None = None, skills_loaded: list[str] | None = None) -> dict | None:
    """Parse Codex JSONL / codex.txt event streams in Harbor's agent logs directory."""
    if not logs_dir or not logs_dir.is_dir():
        return None
    totals = {"calls": 0, "in_tok": 0, "cached_tok": 0, "out_tok": 0, "reason_tok": 0, "total_tok": 0}
    seen_responses: set[str] = set()
    loaded_set = {s.lower(): s for s in (skills_loaded or [])}
    activated: list[str] = []
    activated_seen: set[str] = set()

    candidates = sorted(
        [p for p in logs_dir.rglob("*") if p.is_file() and p.suffix in {".jsonl", ".txt", ".json"} and p.stat().st_size <= 32 * 1024 * 1024],
        key=lambda p: p.name,
    )
    for path in candidates:
        if path.name in {"benchmark-usage.json", "antigravity-usage.json", "result.json"}:
            continue
        try:
            with path.open("r", encoding="utf-8", errors="ignore") as fh:
                for raw_line in fh:
                    line = raw_line.strip()
                    if not line:
                        continue
                    if line.startswith("{"):
                        try:
                            ev = json.loads(line)
                        except json.JSONDecodeError:
                            continue
                        if not isinstance(ev, dict):
                            continue
                        if loaded_set:
                            item = ev.get("item") if isinstance(ev.get("item"), dict) else {}
                            payload = ev.get("payload") if isinstance(ev.get("payload"), dict) else {}
                            scan_parts: list[str] = []
                            if item.get("type") == "command_execution" and item.get("command"):
                                scan_parts.append(str(item.get("command")))
                            elif item.get("type") == "mcp_tool_call":
                                scan_parts.append(json.dumps(item.get("arguments") or item.get("input") or {}, ensure_ascii=False))
                            if payload.get("type") in {"function_call", "custom_tool_call"}:
                                args_val = payload.get("arguments") or payload.get("input") or ""
                                scan_parts.append(args_val if isinstance(args_val, str) else json.dumps(args_val, ensure_ascii=False))
                            for scan_text in scan_parts:
                                for match in ACTIVATED_SKILL_RE.finditer(scan_text):
                                    raw_name = match.group(1).lower()
                                    if raw_name in loaded_set and raw_name not in activated_seen:
                                        activated_seen.add(raw_name)
                                        activated.append(loaded_set[raw_name])
                        accumulate_codex_usage_event(ev, totals, seen_responses, source_key=path.name)
                    elif loaded_set:
                        for match in ACTIVATED_SKILL_RE.finditer(line):
                            raw_name = match.group(1).lower()
                            if raw_name in loaded_set and raw_name not in activated_seen:
                                activated_seen.add(raw_name)
                                activated.append(loaded_set[raw_name])
        except OSError:
            continue

    if totals["calls"] == 0:
        return None
    return normalize_usage_summary(
        calls=totals["calls"],
        input_tokens=totals["in_tok"],
        cached_input_tokens=totals["cached_tok"],
        cache_write_input_tokens=totals.get("write_tok", 0),
        output_tokens=totals["out_tok"],
        reasoning_output_tokens=totals["reason_tok"],
        total_tokens=totals["total_tok"],
        inclusive_input=True,
        cli_version=cli_version,
        mode="agentic",
        skills_loaded=skills_loaded,
        skills_activated=activated,
    )


def harbor_print_timeout(adapter_timeout: int) -> int:
    return max(60, adapter_timeout - 30)


def harbor_agent_limits(config: dict, adapter_timeout: int) -> dict[str, int]:
    agent = max(0, int(config.get("agent", {}).get("timeout_sec") or 0))
    one_shot = min(adapter_timeout, harbor_print_timeout(adapter_timeout))
    return {"agent": agent, "one_shot": min(agent, one_shot) if agent else one_shot}


async def prepare_task(name: str, destination: Path, nonce: str | None = None) -> str:
    ref = "sha256:" + TASK_DIGESTS[name]
    task_id = PackageTaskId(org="terminal-bench", name=name, ref=ref)
    downloaded = await TaskClient().download_tasks(task_ids=[task_id], overwrite=True)
    source = downloaded.results[0].path
    with (source / "task.toml").open("rb") as config_file:
        config = tomllib.load(config_file)
    if (config.get("steps") or config["environment"].get("mcp_servers")
            or config["verifier"].get("environment_mode") != "separate"):
        raise ValueError("La tarea no cumple las condiciones de aislamiento.")
    for role in (config["environment"], config["verifier"]["environment"]):
        if "@sha256:" not in role.get("docker_image", ""):
            raise ValueError("La tarea requiere imágenes del entorno y del verificador fijadas por digest.")

    shutil.copytree(source, destination, symlinks=True, ignore=shutil.ignore_patterns("solution", ".git"))
    verifier_compose = destination / "tests" / "docker-compose.yaml"
    if verifier_compose.exists():
        raise ValueError("El verificador requiere una configuración de red que esta suite no admite.")
    offline = json.dumps({"services": {"main": {"network_mode": "none"}}})
    verifier_compose.write_text(offline, encoding="utf-8")
    (destination.parent / "offline-compose.json").write_text(offline, encoding="utf-8")
    if config["verifier"]["environment"].get("allow_internet") is False:
        # Harbor 0.27 rejects this legacy verifier flag on Docker. Compose
        # above enforces the same offline policy for the separate verifier.
        staged_config = destination / "task.toml"
        remove_legacy_verifier_network_flag(staged_config)
    # Codex needs a nested user namespace for its offline shell sandbox. The
    # agent stays in the ordinary, unprivileged container with no host volume.
    (destination.parent / "sandbox-compose.json").write_text(json.dumps({
        "services": {"main": {"security_opt": ["seccomp=unconfined", "no-new-privileges:true"]}},
    }), encoding="utf-8")
    # Keep limits next to the compose files, outside the task and its checksum.
    adapter_timeout = int(load_app_config()["benchmarks"].get("harborAntigravityTimeoutSeconds") or 1230)
    (destination.parent / "agent-limits.json").write_text(
        json.dumps(harbor_agent_limits(config, adapter_timeout)), encoding="utf-8")
    if nonce:
        apply_cache_nonce(destination, nonce)
    return ref


def remove_legacy_verifier_network_flag(path: Path) -> None:
    text = path.read_text(encoding="utf-8")
    header = re.search(r"(?m)^\[verifier\.environment\][ \t]*(?:#.*)?$", text)
    if header is None:
        raise ValueError("Falta la sección del verificador.")
    body_start = header.end()
    next_header = re.search(r"(?m)^\[", text[body_start:])
    body_end = body_start + next_header.start() if next_header else len(text)
    body, count = re.subn(
        r"(?m)^[ \t]*allow_internet[ \t]*=[ \t]*false[ \t]*(?:#[^\n]*)?\n?",
        "", text[body_start:body_end],
    )
    if count != 1:
        raise ValueError("No se pudo aplicar la red aislada al verificador.")
    path.write_text(text[:body_start] + body + text[body_end:], encoding="utf-8", newline="\n")


class IsolatedCodex(Codex):
    if IsolatedCodexOptions is not None:
        options_model = IsolatedCodexOptions

    def __init__(self, *, skills_bundle: str | None = None, **kwargs):
        super().__init__(**kwargs)
        self.skills_bundle = Path(skills_bundle) if skills_bundle else None
        self._loaded_skill_names: list[str] = []

    async def verify_tool_sandbox(self, environment, env=None, cwd=None):
        probe = await super().exec_as_agent(
            environment,
            command=("if [ -s ~/.nvm/nvm.sh ]; then . ~/.nvm/nvm.sh; fi; "
                     "codex sandbox -c sandbox_mode=workspace-write "
                     "-c sandbox_workspace_write.network_access=false -- node -e "
                     + shlex.quote(SANDBOX_PROBE)),
            env=env, cwd=cwd, timeout_sec=30,
        )
        if probe.return_code != 0:
            raise RuntimeError("El sandbox de Codex no pudo confirmar el bloqueo de red.")

    async def prepare_isolated_skills(self, environment, env=None, cwd=None):
        # Always start with zero skills in container so host/image skills cannot leak.
        reset = await super().exec_as_agent(
            environment,
            command="rm -rf /root/.codex/skills /app/.agents/skills && mkdir -p /root/.codex/skills /app/.agents/skills",
            env=env, cwd=cwd, timeout_sec=30,
        )
        if reset.return_code != 0:
            raise RuntimeError("No se pudo preparar un perfil sin skills previas.")
        self._loaded_skill_names = []
        if not self.skills_bundle:
            return
        skills = load_skills_bundle(self.skills_bundle)
        if not skills:
            return
        for skill_name, _ in skills:
            self._loaded_skill_names.append(skill_name)
            for base in ("/root/.codex/skills", "/app/.agents/skills"):
                target_dir = f"{base}/{skill_name}"
                mkdir = await super().exec_as_agent(
                    environment,
                    command="mkdir -p -- " + shlex.quote(target_dir),
                    env=env, cwd=cwd, timeout_sec=15,
                )
                if getattr(mkdir, "return_code", 0) != 0:
                    raise RuntimeError(f"No se pudo preparar la skill {skill_name} en el contenedor.")
                local_file = self.skills_bundle / skill_name / "SKILL.md"
                await environment.upload_file(local_file, f"{target_dir}/SKILL.md")

    async def exec_as_agent(self, environment, command, env=None, cwd=None, timeout_sec=None):
        # Harbor 0.27's Codex adapter normally disables the native tool sandbox.
        is_codex_run = "codex exec " in command
        if is_codex_run:
            bypass = "--dangerously-bypass-approvals-and-sandbox "
            if command.count(bypass) != 1 or "codex exec resume " in command:
                raise RuntimeError("No se pudo aplicar el sandbox de Codex a una sesión nueva.")
            await self.verify_tool_sandbox(environment, env, cwd)
            await self.prepare_isolated_skills(environment, env, cwd)
            command = command.replace(
                bypass,
                "--sandbox workspace-write --ephemeral -c approval_policy=never "
                "-c sandbox_workspace_write.network_access=false -c web_search=disabled "
                "--disable apps --disable in_app_browser --disable plugins --disable memories "
                "--disable multi_agent --disable multi_agent_v2 ",
                1,
            )
        result = await super().exec_as_agent(environment, command, env, cwd, timeout_sec)
        if is_codex_run and getattr(self, "logs_dir", None):
            try:
                usage = extract_codex_usage_from_logs(
                    Path(self.logs_dir),
                    cli_version=getattr(self, "_version", None),
                    skills_loaded=self._loaded_skill_names,
                )
                if usage:
                    Path(self.logs_dir).joinpath("benchmark-usage.json").write_text(
                        json.dumps(usage), encoding="utf-8"
                    )
            except OSError:
                pass
        return result


def main(argv: list[str] | None = None) -> None:
    args = sys.argv if argv is None else argv
    if len(args) >= 3 and args[1] == "--nonce":
        apply_cache_nonce(Path(args[2]), args[3])
        print("OK")
    else:
        nonce_arg = args[3] if len(args) > 3 else None
        print(asyncio.run(prepare_task(args[1], Path(args[2]), nonce=nonce_arg)))


if __name__ == "__main__":
    main()
