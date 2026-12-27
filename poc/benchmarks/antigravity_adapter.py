"""Run a subscription-backed Antigravity session with a sealed source bundle and optional isolated skills."""

import asyncio
import json
import os
from pathlib import Path
import re
import shlex
import tempfile

try:
    from harbor.agents.base import BaseAgent
except ImportError:  # Allows running unit tests without Harbor installed globally
    BaseAgent = object

from .config import load_app_config, min_agy_version_tuple, parse_semver
from .isolation import harbor_print_timeout
from .skill_bundle import load_skills_bundle
from .usage import extract_antigravity_usage_dict


_BENCH_CFG = load_app_config()["benchmarks"]
MIN_CLI_VERSION = min_agy_version_tuple()
CLI_VERSION_TIMEOUT_SEC = int(_BENCH_CFG.get("cliVersionTimeoutSeconds") or 15)
HARBOR_AGY_TIMEOUT_SEC = int(_BENCH_CFG.get("harborAntigravityTimeoutSeconds") or 1230)
AGENT_NAME = "isolated-benchmark"
TASK_AREAS = dict(_BENCH_CFG["harborTaskAreas"])
REQUIRED_SOURCE = dict(_BENCH_CFG["harborRequiredSources"])
SOURCE_PATH = re.compile(r"(?:[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,79}/){0,6}[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,79}\.(?:py|rs|go|ts|js|c|h|cpp|toml|json|yaml|yml|md)")
TEXT_EXTENSIONS = {".py", ".md", ".toml", ".json", ".yaml", ".yml", ".txt", ".cfg", ".ini", ".rs", ".go", ".ts", ".js", ".c", ".h", ".cpp"}
MAX_INITIAL_BUNDLE_BYTES = 300_000
MAX_FILE_BYTES = 150_000

FILE_SCHEMA = {
    "type": "object",
    "properties": {"files": {"type": "array", "items": {
        "type": "object", "properties": {"path": {"type": "string"}, "content": {"type": "string"}},
        "required": ["path", "content"],
    }}},
    "required": ["files"],
}

BASE_AGENT = """---
name: isolated-benchmark
description: Solves a coding exercise using its supplied source bundle.
tools: [finish]
mainAgent: true
subagent: false
commandExecutionPolicy: off
---
Work only with the source provided in the prompt. Return the resulting files.
"""


def is_supported_cli_version(raw: str) -> bool:
    parsed = parse_semver(raw)
    return parsed is not None and parsed >= MIN_CLI_VERSION


MAX_EMBEDDED_SKILLS_CHARS = 96_000


def _skill_summary_from_frontmatter(name: str, body: str) -> str:
    match = re.search(r"(?im)^description:\s*(.+)$", body[:2000])
    desc = match.group(1).strip() if match else "Skill available for this workflow."
    return f"### Skill: {name} (resumen)\n{desc}"


def build_agent_definition(skills: list[tuple[str, str]] | None = None) -> str:
    """Build the sealed agent.md definition, embedding selected skills with relevance guidance."""
    if not skills:
        return BASE_AGENT
    sections = [
        BASE_AGENT.rstrip(),
        "",
        "## Available Skills",
        "Apply ONLY the skills below that are directly relevant to solving this coding task "
        "(for example: debugging, testing, implementation, or code review). "
        "Do NOT execute unrelated workflow skills (such as creating documentation, specs, or retrospectives) "
        "unless the task explicitly asks for them.",
    ]
    used_chars = 0
    for name, body in skills:
        cleaned = body.strip()
        if used_chars + len(cleaned) <= MAX_EMBEDDED_SKILLS_CHARS:
            sections.append(f"### Skill: {name}\n{cleaned}")
            used_chars += len(cleaned)
        else:
            sections.append(_skill_summary_from_frontmatter(name, cleaned))
    return "\n\n".join(sections) + "\n"


def audit_trace(lines, workspace: Path, model: str, *, expected_schema=FILE_SCHEMA):
    session = None
    result = None
    for line in lines:
        if not line.strip():
            continue
        event = json.loads(line)
        kind = event.get("event")
        if kind == "init" and session is None:
            init = event["init"]
            if (init["agent"] != AGENT_NAME or init["model"] != model or
                    Path(init["cwd"]).resolve() != workspace or init["permission_mode"] != "request-review"):
                raise RuntimeError("Antigravity inició con un perfil distinto del perfil aislado.")
            session = event["conversation_id"]
        elif kind == "step_update" and session and result is None:
            step = event["step_update"]
            if step["conversation_id"] != session:
                raise RuntimeError("La traza incluye otra conversación.")
            if (step["step_type"] not in {"user_input", "agent_response", "checkpoint", "finish"} or
                    step.get("tool_info") or step.get("tool_name") or step.get("subagent_info")):
                raise RuntimeError("La traza incluye un tipo de paso no validado.")
        elif kind == "result" and session and result is None:
            result = event["result"]
        else:
            raise RuntimeError("La traza de Antigravity tiene eventos inesperados.")
    if (not result or result.get("conversation_id") != session or result.get("status") != "SUCCESS" or
            result.get("num_turns") != 1 or not result.get("usage", {}).get("total_tokens") or
            result.get("json_schema") != expected_schema):
        raise RuntimeError("Antigravity no completó una sesión verificable con el formato requerido.")
    return result


def returned_sources(result):
    payload = result.get("structured_output")
    files = payload.get("files") if isinstance(payload, dict) else None
    if not isinstance(files, list) or len(files) > 40:
        raise RuntimeError("La respuesta de Antigravity no contiene una entrega válida.")
    sources = {}
    for entry in files:
        if not isinstance(entry, dict):
            raise RuntimeError("La entrega contiene un archivo inválido.")
        path, content = entry.get("path"), entry.get("content")
        if (not isinstance(path, str) or ".." in path.split("/") or path.startswith("/") or
                not SOURCE_PATH.fullmatch(path) or path in sources or
                not isinstance(content, str) or len(content) > MAX_FILE_BYTES or "\0" in content):
            raise RuntimeError("La entrega contiene una ruta o un archivo fuera del formato permitido.")
        sources[path] = content
    return sources


def extract_antigravity_usage(result: dict, cli_version: str | None = None, skills_loaded: list[str] | None = None) -> dict:
    """Normalize Antigravity CLI result.usage into benchmark-usage.json format."""
    return extract_antigravity_usage_dict(
        result,
        cli_version=cli_version,
        mode="one-shot",
        skills_loaded=skills_loaded,
    )


class IsolatedAntigravity(BaseAgent):
    @staticmethod
    def name():
        return "antigravity-isolated"

    def version(self):
        return self._detected_version or ".".join(map(str, MIN_CLI_VERSION))

    def __init__(self, *, benchmark_task, agy_binary, skills_bundle=None, cache_nonce=None, **kwargs):
        super().__init__(**kwargs)
        self.task = benchmark_task
        self.agy = Path(agy_binary)
        self.skills_bundle = Path(skills_bundle) if skills_bundle else None
        self.cache_nonce = cache_nonce
        self._detected_version: str | None = None

    async def invoke(self, *args, workspace, env, timeout, prompt=None):
        process = await asyncio.create_subprocess_exec(
            self.agy, *args, cwd=workspace, env=env,
            stdin=asyncio.subprocess.PIPE if prompt is not None else asyncio.subprocess.DEVNULL,
            stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
            creationflags=0x08000000,  # CREATE_NO_WINDOW
        )
        try:
            data = None if prompt is None else (json.dumps({
                "event": "user", "message": {"content": prompt},
            }) + "\n").encode("utf-8")
            output, err = await asyncio.wait_for(process.communicate(data), timeout)
        finally:
            if process.returncode is None:
                process.kill()
                await process.wait()
        if process.returncode:
            detail = err.decode("utf-8", errors="ignore").strip().splitlines()
            tail = f" ({detail[-1][:180]})" if detail else ""
            raise RuntimeError("Antigravity CLI no pudo completar la operación con el perfil aislado." + tail)
        return output.decode("utf-8-sig").splitlines()

    async def setup(self, environment):
        if (self.task not in TASK_AREAS or not self.agy.is_file() or os.name != "nt" or
                not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9_.-]{0,79}", self.model_name or "")):
            raise RuntimeError("La tarea, el modelo o la instalación de Antigravity no son compatibles.")
        version_lines = await self.invoke("--version", workspace=self.logs_dir, env=os.environ, timeout=CLI_VERSION_TIMEOUT_SEC)
        raw_version = version_lines[0].strip() if version_lines else ""
        if not is_supported_cli_version(raw_version):
            min_str = ".".join(map(str, MIN_CLI_VERSION))
            raise RuntimeError(f"Se requiere Antigravity CLI >= {min_str} (detectado: {raw_version or 'ninguno'}).")
        self._detected_version = raw_version

    async def run(self, instruction, environment, context):
        area_name = TASK_AREAS[self.task]
        target = f"/app/{area_name}" if area_name else "/app"
        skills = load_skills_bundle(self.skills_bundle) if self.skills_bundle else []
        skill_names = [name for name, _ in skills]

        with tempfile.TemporaryDirectory(prefix="quotalab-agy-") as directory:
            root = Path(directory).resolve()
            workspace = root / "workspace"
            home = root / "profile"
            definition = home / ".gemini" / "config" / "agents" / AGENT_NAME / "agent.md"
            definition.parent.mkdir(parents=True)
            definition.write_text(build_agent_definition(skills), encoding="utf-8")
            workspace.mkdir()
            initial = root / "initial"
            initial.mkdir()

            required_source = REQUIRED_SOURCE.get(self.task)
            try:
                await environment.download_dir(target, initial)
            except Exception as error:
                if required_source:
                    raise RuntimeError("No se pudo copiar el código inicial oficial de la tarea.") from error

            before = collect_initial_sources(initial)
            if required_source and required_source not in before:
                raise RuntimeError("Falta el código inicial oficial de la tarea.")
            local_env = {name: value for name, value in os.environ.items()
                         if name.upper() in {"PATH", "SYSTEMROOT", "WINDIR", "SYSTEMDRIVE", "COMSPEC", "PATHEXT"}}
            for name, location in {
                "HOME": home, "USERPROFILE": home, "APPDATA": home / "appdata",
                "LOCALAPPDATA": home / "localdata", "TEMP": root / "temp", "TMP": root / "temp",
            }.items():
                location.mkdir(exist_ok=True)
                local_env[name] = str(location)

            settings = json.dumps({
                "allowNonWorkspaceAccess": False, "toolPermission": "request-review", "useG1Credits": False,
                "permissions": {"deny": ["command(*)", "read_url(*)", "execute_url(*)", "mcp(*)",
                                         "read_file(*)", "write_file(*)"]},
            })
            agents = await self.invoke("agents", workspace=workspace, env=local_env, timeout=CLI_VERSION_TIMEOUT_SEC)
            if agents != [AGENT_NAME]:
                raise RuntimeError("No se pudo verificar el perfil de herramientas de Antigravity.")

            nonce_prefix = f"[benchmark-run: {self.cache_nonce}]\n\n" if self.cache_nonce and not instruction.startswith("[benchmark-run:") else ""
            prompt = (
                f"{nonce_prefix}{instruction}\n\n"
                f"The following JSON contains the initial source under {target}. "
                f"Return complete contents for changed or new files. Use paths relative to {target}, "
                f"such as __init__.py. The evaluator runs separately.\n{json.dumps(before)}"
            )
            print_timeout_sec = harbor_print_timeout(HARBOR_AGY_TIMEOUT_SEC)
            lines = await self.invoke(
                "--agent", AGENT_NAME, "--model", self.model_name, "--disable-slash-commands",
                "--settings", settings, "--input-format", "stream-json", "--output-format", "stream-json",
                "--print-timeout", f"{print_timeout_sec}s", "--json-schema", json.dumps(FILE_SCHEMA),
                workspace=workspace, env=local_env, timeout=HARBOR_AGY_TIMEOUT_SEC,
                prompt=prompt,
            )
            result = audit_trace(lines, workspace, self.model_name)
            sources = returned_sources(result)
            self.logs_dir.joinpath("antigravity-usage.json").write_text(json.dumps(result["usage"]), encoding="utf-8")
            normalized = extract_antigravity_usage(result, cli_version=self._detected_version, skills_loaded=skill_names)
            self.logs_dir.joinpath("benchmark-usage.json").write_text(json.dumps(normalized), encoding="utf-8")

            artifact = root / "source.tmp"
            for relative, content in sources.items():
                if before.get(relative) == content:
                    continue
                artifact.write_text(content, encoding="utf-8", newline="\n")
                output = target.rstrip("/") + "/" + relative
                parent = output.rsplit("/", 1)[0]
                mkdir = await environment.exec("mkdir -p -- " + shlex.quote(parent))
                if mkdir.return_code != 0:
                    raise RuntimeError("No se pudo preparar la carpeta de entrega en Harbor.")
                await environment.upload_file(artifact, output)


def collect_initial_sources(area: Path) -> dict[str, str]:
    """Read bounded initial source files from the downloaded container directory."""
    before: dict[str, str] = {}
    total_bytes = 0
    for path in sorted(source_files(area), key=lambda p: p.as_posix()):
        rel = path.relative_to(area).as_posix()
        if any(part.startswith(".") or part in {"__pycache__", "node_modules", "target", "venv", ".venv"} for part in path.relative_to(area).parts):
            continue
        raw = path.read_bytes()
        if len(raw) > MAX_FILE_BYTES or b"\0" in raw or total_bytes + len(raw) > MAX_INITIAL_BUNDLE_BYTES:
            continue
        before[rel] = raw.decode("utf-8", errors="replace")
        total_bytes += len(raw)
    return before


def source_files(area: Path):
    for path in area.rglob("*"):
        if path.is_symlink() or path.is_junction():
            raise RuntimeError("La carpeta de entrega contiene un enlace.")
        if path.is_file() and path.suffix.lower() in TEXT_EXTENSIONS:
            yield path
