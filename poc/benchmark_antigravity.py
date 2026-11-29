"""Run a subscription-backed Antigravity session with a sealed source bundle."""

import asyncio
import json
import os
from pathlib import Path
import re
import shlex
import tempfile

from harbor.agents.base import BaseAgent


CLI_VERSION = "1.5.19"
AGENT_NAME = "isolated-benchmark"
TASK_AREAS = {"session-window-debug": "app", "vf2-speedup-networkx": "fast_networkx"}
SOURCE_PATH = re.compile(r"(?:[a-zA-Z_][a-zA-Z0-9_]{0,79}/){0,5}[a-zA-Z_][a-zA-Z0-9_]{0,79}\.py")
FILE_SCHEMA = {
    "type": "object",
    "properties": {"files": {"type": "array", "items": {
        "type": "object", "properties": {"path": {"type": "string"}, "content": {"type": "string"}},
        "required": ["path", "content"],
    }}},
    "required": ["files"],
}
AGENT = """---
name: isolated-benchmark
description: Solves a coding exercise using its supplied source bundle.
tools: [finish]
mainAgent: true
subagent: false
commandExecutionPolicy: off
---
Work only with the source provided in the prompt. Return the resulting files.
"""


def audit_trace(lines, workspace: Path, model: str):
    session = None
    result = None
    for line in lines:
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
            result.get("json_schema") != FILE_SCHEMA):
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
        if (not isinstance(path, str) or not SOURCE_PATH.fullmatch(path) or path in sources or
                not isinstance(content, str) or len(content) > 150000 or "\0" in content):
            raise RuntimeError("La entrega contiene una ruta o un archivo fuera del formato permitido.")
        sources[path] = content
    return sources


class IsolatedAntigravity(BaseAgent):
    @staticmethod
    def name():
        return "antigravity-isolated"

    def version(self):
        return CLI_VERSION

    def __init__(self, *, benchmark_task, agy_binary, **kwargs):
        super().__init__(**kwargs)
        self.task = benchmark_task
        self.agy = Path(agy_binary)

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
            output, _ = await asyncio.wait_for(process.communicate(data), timeout)
        finally:
            if process.returncode is None:
                process.kill()
                await process.wait()
        if process.returncode:
            raise RuntimeError("Antigravity CLI no pudo completar la operación con el perfil aislado.")
        return output.decode("utf-8-sig").splitlines()

    async def setup(self, environment):
        if (self.task not in TASK_AREAS or not self.agy.is_file() or os.name != "nt" or
                not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9_.-]{0,79}", self.model_name or "")):
            raise RuntimeError("La tarea, el modelo o la instalación de Antigravity no son compatibles.")
        version = await self.invoke("--version", workspace=self.logs_dir, env=os.environ, timeout=15)
        if version != [CLI_VERSION]:
            raise RuntimeError(f"Se requiere Antigravity CLI {CLI_VERSION}, la versión validada para el aislamiento.")

    async def run(self, instruction, environment, context):
        area_name = TASK_AREAS[self.task]
        target = "/app/" + area_name
        with tempfile.TemporaryDirectory(prefix="aiusage-agy-") as directory:
            root = Path(directory).resolve()
            workspace = root / "workspace"
            home = root / "profile"
            definition = home / ".gemini" / "config" / "agents" / AGENT_NAME / "agent.md"
            definition.parent.mkdir(parents=True)
            definition.write_text(AGENT, encoding="utf-8")
            workspace.mkdir()
            initial = root / "initial"
            initial.mkdir()
            if self.task == "session-window-debug":
                await environment.download_dir(target, initial)
                if not (initial / "sessions.py").is_file():
                    raise RuntimeError("Falta el código inicial oficial de la tarea.")
            before = {path.relative_to(initial).as_posix(): path.read_text(encoding="utf-8")
                      for path in source_files(initial)}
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
            agents = await self.invoke("agents", workspace=workspace, env=local_env, timeout=15)
            if agents != [AGENT_NAME]:
                raise RuntimeError("No se pudo verificar el perfil de herramientas de Antigravity.")
            lines = await self.invoke(
                "--agent", AGENT_NAME, "--model", self.model_name, "--disable-slash-commands",
                "--settings", settings, "--input-format", "stream-json", "--output-format", "stream-json",
                "--print-timeout", "20m", "--json-schema", json.dumps(FILE_SCHEMA),
                workspace=workspace, env=local_env, timeout=1230,
                prompt=f"{instruction}\n\nThe following JSON contains the initial source under {target}. "
                       f"Return complete contents for changed or new Python files. Use paths relative to {target}, "
                       f"such as __init__.py. The evaluator runs separately.\n{json.dumps(before)}",
            )
            result = audit_trace(lines, workspace, self.model_name)
            sources = returned_sources(result)
            self.logs_dir.joinpath("antigravity-usage.json").write_text(json.dumps(result["usage"]), encoding="utf-8")
            artifact = root / "source.py"
            for relative, content in sources.items():
                if before.get(relative) == content:
                    continue
                artifact.write_text(content, encoding="utf-8", newline="\n")
                output = target + "/" + relative
                parent = output.rsplit("/", 1)[0]
                mkdir = await environment.exec("mkdir -p -- " + shlex.quote(parent))
                if mkdir.return_code != 0:
                    raise RuntimeError("No se pudo preparar la carpeta de entrega en Harbor.")
                await environment.upload_file(artifact, output)


def source_files(area: Path):
    for path in area.rglob("*"):
        if path.is_symlink() or path.is_junction():
            raise RuntimeError("La carpeta de entrega contiene un enlace.")
        if path.is_file() and path.suffix in {".py", ".md"}:
            yield path
