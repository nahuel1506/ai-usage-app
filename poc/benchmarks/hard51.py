"""SWE-bench Pro V2 HARD-51, QuotaLab local protocol. No host mounts."""
import hashlib
import io
import json
from pathlib import Path
import re
import tarfile
import time
import urllib.request
import uuid
from contextlib import contextmanager

from . import lab_box as docker

MANIFEST = Path(__file__).resolve().parents[2] / "config" / "hard51.json"
INDEX_HASH = "d7b6187b2e77cfe250b3bf0082016aa5a8f5b66e64e7fe5c305a4eb24ad04b09"
SUMS_HASH = "9d84f8507c89241d42d8b3ef911600a1ec75dbbb32687ce9b45b93318502c0bd"
TESTS = ("config.json", "test.sh", "parser.py", "run_script.sh", "test_patch.patch")
MAX_PATCH = 8 * 1024 * 1024
PROTOCOL = hashlib.sha256(b"hard51-local-v1:offline:60:4g:1cpu:1200").hexdigest()


def catalog():
    raw = MANIFEST.read_bytes().replace(b"\r\n", b"\n").strip()
    if hashlib.sha256(raw).hexdigest() != INDEX_HASH:
        raise ValueError("El catálogo de HARD-51 no coincide con la versión instalada.")
    data = json.loads(raw)
    return {f"hard51-{n:02}": {**t, "revision": data["revision"]}
            for n, t in enumerate(data["tasks"], 1)}


def digest(task):
    identity = "|".join(task[k] for k in ("revision", "id", "sha256"))
    return "sha256:" + hashlib.sha256(identity.encode()).hexdigest()


def download(revision, path, expected, folder=None):
    url = f"https://raw.githubusercontent.com/scaleapi/SWE-bench_Pro-os/{revision}/v2/{path}"
    local = folder / Path(path).name if folder else None
    if local and local.is_file():
        content = local.read_bytes()
    else:
        with urllib.request.urlopen(url, timeout=45) as response:
            content = response.read(16 * 1024 * 1024)
    if hashlib.sha256(content).hexdigest() != expected:
        raise ValueError(f"HARD-51 · No se pudo validar {path}.")
    if local and not local.exists():
        local.write_bytes(content)
    return content


def resources(task, folder=None):
    sums = download(task["revision"], "SHA256SUMS", SUMS_HASH, folder)
    entries = {path: sha for sha, path in (line.split(None, 1) for line in sums.decode().splitlines())}

    def get(name):
        path = f"tasks/{task['id']}/{name}"
        return download(task["revision"], path, entries[path], folder)

    return get


def stage(task, folder):
    prepare(task)
    get = resources(task, folder)
    get("instruction.md")
    for key in TESTS:
        get("tests/" + key)


def prepare(task):
    ref = "ghcr.io/scaleapi/swe-bench_pro-v2@sha256:" + task["sha256"]
    docker._local_engine()
    try:
        info = docker.inspect_image(ref)
    except ValueError:
        docker.checked(["pull", "--quiet", "--platform", "linux/amd64", ref], timeout=1200)
        info = docker.inspect_image(ref)
    if info["Architecture"] != "amd64" or info["Os"] != "linux" or info["Config"].get("Volumes"):
        raise ValueError("HARD-51 requiere una imagen Linux amd64 sin volúmenes.")
    return ref


class Workspace:
    def __init__(self, name):
        self.name = name
        self.cwd = docker.checked(["exec", name, "sh", "-c",
                                   "cd /app 2>/dev/null || cd /testbed || exit 1; pwd"]).decode().strip()
        if self.cwd not in ("/app", "/testbed"):
            raise ValueError("Directorio de trabajo inesperado.")
        self.cmd = ["exec", "-i", "-w", self.cwd, name]

    def run(self, command, timeout):
        code, out, err = docker.invoke([*self.cmd, "sh", "-s"], data=command.encode(), timeout=timeout)
        return code, (out + err).decode("utf-8", "replace")

    def patch(self):
        data = docker.checked([*self.cmd, "sh", "-ec",
                               "git add -A && git diff --cached --binary HEAD"],
                              timeout=90, limit=MAX_PATCH + 1)
        if len(data) > MAX_PATCH:
            raise ValueError("El parche de HARD-51 supera 8 MiB.")
        return data


@contextmanager
def container(image, marker=None):
    name = "ql-hard-" + uuid.uuid4().hex
    if marker is not None:
        marker.write_text(f"{docker.ENV['DOCKER_HOST']}\n{name}\n", encoding="utf-8")
    try:
        docker.checked(["run", "-d", "--rm", "--pull=never", "--network=none", "--cap-drop=ALL",
                        "--security-opt=no-new-privileges", "--memory=4g", "--cpus=1", "--pids-limit=512",
                        "--name", name, "--entrypoint", "/bin/sleep", image, "3600"], timeout=90)
        yield Workspace(name)
    finally:
        removed = docker.invoke(["rm", "-f", name])
        if marker is not None and removed[0] == 0:
            marker.unlink(missing_ok=True)


def verdict(code, output, reward):
    summary = re.search(r"Required tests: (\d+)\s+Passed tests: \d+\s+"
                        r"Required tests that passed: (\d+)\s+RESULT: (PASSED|FAILED)", output)
    if summary:
        total, passed = map(int, summary.groups()[:2])
        ok = passed == total
        if (0 <= passed <= total and total and code == int(not ok) and reward.strip() == str(int(ok))
                and (summary[3] == "PASSED") == ok):
            return ok, f"{passed}/{total} verificaciones del repositorio"
    raise RuntimeError("HARD-51 · Verificación inconclusa. Revisá Docker y las dependencias del caso.")


def verify(image, files, patch, progress=print, marker=None):
    with container(image, marker) as clean:
        if patch:
            docker.checked([*clean.cmd, "git", "apply", "--binary", "-"], data=patch, timeout=90)
        archive = io.BytesIO()
        with tarfile.open(fileobj=archive, mode="w") as tar:
            for key in TESTS:
                entry = tarfile.TarInfo("tests/" + key)
                entry.size, entry.mode = len(files[key]), 0o755
                tar.addfile(entry, io.BytesIO(files[key]))
        docker.checked([*clean.cmd, "tar", "--no-same-owner", "-xf", "-", "-C", "/"], data=archive.getvalue())
        code, out, err = docker.invoke([*clean.cmd, "bash", "/tests/test.sh"], timeout=1200, limit=2**20)
        reward = docker.checked([*clean.cmd, "cat", "/logs/verifier/reward.txt"]).decode()
        try:
            return verdict(code, out.decode("utf-8", "replace"), reward)
        except RuntimeError:
            progress((out[-800:] + err[-800:]).decode("utf-8", "replace"))
            raise


def run(args, progress):
    from . import lab_agent
    from .skill_bundle import load_skills_bundle

    task = catalog()[args.task]
    candidate = {"provider": args.provider.capitalize(), "model": args.model, "effort": args.effort}
    lab_agent.preflight(candidate, args.binary)
    progress(f"[FASE] HARD-51 · Preparando {task['repo']} en Docker ({task['mb']} MiB sin caché)")
    image = prepare(task)
    get = resources(task, Path(args.hard51_dir) if args.hard51_dir else None)
    prompt = get("instruction.md").decode()
    files = {key: get("tests/" + key) for key in TESTS}
    if args.skills_bundle:
        skills = load_skills_bundle(Path(args.skills_bundle))
        if not skills:
            raise ValueError("No se encontraron las skills solicitadas.")
        prompt += "\n" + "\n".join(f"Skill {name}:\n{body}" for name, body in skills)
    started = time.monotonic()
    marker = Path(args.hard51_dir) / ".active-container" if args.hard51_dir else None
    with container(image, marker) as work:
        result = lab_agent.solve(work, prompt, min(3000, args.timeout) if args.timeout > 0 else 3000,
                                 lambda p, t: lab_agent.provider_answer(candidate, args.binary, p, t),
                                 progress, workspace=work.cwd)
        patch = work.patch()
    duration_ms = round((time.monotonic() - started) * 1000)
    progress("[HARD51_PATCH_READY]")
    progress("[FASE] Verificando el parche en una segunda instancia limpia…")
    if args.artifacts_dir:
        folder = Path(args.artifacts_dir)
        folder.mkdir(parents=True, exist_ok=True)
        (folder / "solution.patch").write_bytes(patch)
    payload = dict(method="HARD-51 · Local", duration_ms=duration_ms, task_ref=digest(task),
                   protocol_version=PROTOCOL, artifacts_dir=args.artifacts_dir,
                   usage={"calls": result["calls"], "total_tokens": result["tokens"]},
                   integrity_violations=[], audit_warnings=[], unexpected_skills=[])
    try:
        ok, summary = verify(image, files, patch, progress, marker)
    except (RuntimeError, OSError, ValueError) as exc:
        return dict(payload, status="error", passed=None, error=str(exc), eval_summary=str(exc))
    return dict(payload, status="ok", passed=ok, tests_passed=int(ok), tests_total=1,
                passed_tests=[args.task] if ok else [], failed_tests=[] if ok else [args.task],
                eval_summary=summary)
