"""Prepare pinned Terminal-Bench tasks and restrict Codex tool execution."""

import asyncio
import json
from pathlib import Path
import shlex
import shutil
import sys
import tomllib

from harbor.agents.installed.codex import Codex
from harbor.models.task.id import PackageTaskId
from harbor.tasks.client import TaskClient


TASK_DIGESTS = {
    "session-window-debug": "2f1a6389c24ab58d0ca4765031fe7c8799ba31284f0af9c7fcd203ad652bfa45",
    "vf2-speedup-networkx": "180215f27a59c91af95176c47c9cd41a158b5709f75a62ab519482a90123b527",
    "mvcc-lsm-compaction": "a72c20ba467d6cd8e855ca0cfb00512dc53464ea02d26042e9eb4adc1cb276ce",
    "risk-scorer-replay": "8817c0b4a542b3f6802a8e4fa72d450a5ae5fb22b15f4cdc9d95b7128af9a955",
}

SANDBOX_PROBE = """
const connection = require('node:net').connect(9, '127.0.0.1');
connection.on('connect', () => process.exit(1));
connection.on('error', error => process.exit(['EPERM', 'EACCES'].includes(error.code) ? 0 : 1));
setTimeout(() => process.exit(1), 3000).unref();
"""


async def prepare_task(name: str, destination: Path) -> str:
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
    # Codex needs a nested user namespace for its offline shell sandbox. The
    # agent stays in the ordinary, unprivileged container with no host volume.
    (destination.parent / "sandbox-compose.json").write_text(json.dumps({
        "services": {"main": {"security_opt": ["seccomp=unconfined", "no-new-privileges:true"]}},
    }), encoding="utf-8")
    return ref


class IsolatedCodex(Codex):
    async def verify_tool_sandbox(self, environment, env=None, cwd=None):
        await super().exec_as_agent(
            environment,
            command=("if [ -s ~/.nvm/nvm.sh ]; then . ~/.nvm/nvm.sh; fi; "
                     "codex sandbox -c sandbox_mode=workspace-write "
                     "-c sandbox_workspace_write.network_access=false -- node -e "
                     + shlex.quote(SANDBOX_PROBE)),
            env=env, cwd=cwd, timeout_sec=30,
        )

    async def exec_as_agent(self, environment, command, env=None, cwd=None, timeout_sec=None):
        # Harbor 0.27's Codex adapter normally disables the native tool sandbox.
        if "codex exec " in command:
            bypass = "--dangerously-bypass-approvals-and-sandbox "
            if command.count(bypass) != 1 or "codex exec resume " in command:
                raise RuntimeError("No se pudo aplicar el sandbox de Codex a una sesión nueva.")
            await self.verify_tool_sandbox(environment, env, cwd)
            command = command.replace(
                bypass,
                "--sandbox workspace-write --ephemeral -c approval_policy=never "
                "-c sandbox_workspace_write.network_access=false -c web_search=disabled "
                "--disable apps --disable in_app_browser --disable plugins --disable memories "
                "--disable multi_agent --disable multi_agent_v2 ",
                1,
            )
        return await super().exec_as_agent(environment, command, env, cwd, timeout_sec)


if __name__ == "__main__":
    print(asyncio.run(prepare_task(sys.argv[1], Path(sys.argv[2]))))
