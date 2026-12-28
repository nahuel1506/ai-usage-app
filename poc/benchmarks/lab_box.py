"""Disposable offline Linux workspace. No mounts, no Docker socket and no project paths in docker arguments."""
from __future__ import annotations

import io
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import threading
import time
import uuid

from .lab_snapshot import _SKIP, _path, _regular, _walk, allowed_file, validate_relative
from .process_io import feed_stdin, kill_process_tree

DOCKER = os.environ.get("QUOTALAB_LAB_DOCKER") or "docker"
MAX_TREE = 256 * 1024 * 1024
MAX_FILES = 30000
MAX_LOG = 64000
LEASE_SECONDS = 600
HIDDEN = getattr(subprocess, "CREATE_NO_WINDOW", 0)
on_container = None
ENV = {k: v for k, v in os.environ.items() if not k.upper().startswith(("DOCKER_", "COMPOSE_"))}


def capture_process(args, data, timeout, limit, *, env, cwd=None, stop=None):
    """Bounded I/O for trusted CLI binaries. A blocked stdin must not defeat the deadline on Windows."""
    proc = subprocess.Popen(args, shell=False, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                            stderr=subprocess.PIPE, env=env, cwd=cwd, creationflags=HIDDEN)
    output, error = bytearray(), bytearray()

    def read(stream, dest, max_bytes):
        with stream:
            while part := stream.read(65536):
                dest.extend(part[:max(0, max_bytes + 1 - len(dest))])

    threads = [threading.Thread(target=read, args=(proc.stdout, output, limit), daemon=True),
               threading.Thread(target=read, args=(proc.stderr, error, MAX_LOG), daemon=True),
               threading.Thread(target=feed_stdin, args=(proc.stdin, data), daemon=True)]
    for thread in threads:
        thread.start()
    try:
        if stop is None:
            proc.wait(timeout=timeout)
        else:
            deadline = time.monotonic() + timeout if timeout is not None else float("inf")
            while proc.poll() is None:
                remaining = deadline - time.monotonic()
                if remaining <= 0 or stop.is_set():
                    raise TimeoutError("Se agotó el presupuesto de la sesión.")
                try:
                    proc.wait(timeout=min(.1, remaining))
                except subprocess.TimeoutExpired:
                    continue
    except BaseException:
        kill_process_tree(proc)
        proc.wait()
        raise
    finally:
        for thread in threads:
            thread.join(timeout=2)
    if any(thread.is_alive() for thread in threads):
        raise RuntimeError("El proceso no cerró sus canales de datos. Se descartó la respuesta incompleta.")
    return proc.returncode, bytes(output), bytes(error)


def invoke(args, data=None, timeout=30, limit=MAX_LOG):
    # Never interpret model output as a command on the host.
    try:
        return capture_process([DOCKER, *args], data, timeout, limit, env=ENV)
    except subprocess.TimeoutExpired:
        raise TimeoutError("Se agotó el tiempo del entorno aislado.") from None


def checked(args, **kwargs):
    code, out, err = invoke(args, **kwargs)
    if code:
        raise RuntimeError(err.decode("utf-8", "replace")[:500] or "Falló el entorno Docker.")
    return out


def _local_engine():
    # Each short-lived worker pins the local engine before using even a previously saved digest.
    if "DOCKER_HOST" in ENV:
        return
    try:
        endpoint = checked(["context", "inspect", "--format", "{{.Endpoints.docker.Host}}"]).decode().strip()
    except (OSError, RuntimeError) as exc:
        raise RuntimeError("No se pudo abrir Docker. Verificá la instalación y el motor local.") from exc
    if len(endpoint) > 4096 or not re.fullmatch(
            r"(?:npipe:////\./pipe/|unix:///)[^/\\?#\x00-\x1f\x7f]+(?:/[^/\\?#\x00-\x1f\x7f]+)*", endpoint):
        raise ValueError("Se requiere un motor Docker local. No se enviará código a un servidor remoto.")
    ENV["DOCKER_HOST"] = endpoint


def inspect_image(name):
    _local_engine()
    try:
        return json.loads(checked(["image", "inspect", name], limit=1024*1024))[0]
    except RuntimeError as e:
        raise ValueError(f"No está disponible la imagen local {name}. Revisá Docker y la imagen elegida.") from e


def image_id(name):
    if not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9._/@:-]{0,240}", name):
        raise ValueError("Nombre de imagen Docker inválido.")
    info = inspect_image(name)
    if info.get("Os") != "linux" or info["Config"].get("Volumes") or not re.fullmatch("sha256:[a-f0-9]{64}", info["Id"]):
        raise ValueError("Usá una imagen Linux sin volúmenes declarados.")
    return info["Id"]


def docker_args(image, name, lifetime):
    # A detached, unlimited run still has to disappear if the worker dies.
    # Docker's --init forwards SIGUSR1 to the guard, which renews its alarm.
    if lifetime is None:
        guard = ("import signal\n"
                 f"signal.signal(signal.SIGUSR1, lambda *_: signal.alarm({LEASE_SECONDS}))\n"
                 f"signal.alarm({LEASE_SECONDS})\n"
                 "while True: signal.pause()")
        wait = f"python3 -I -c '{guard}'"
    else:
        wait = f"sleep {int(lifetime)}"
    return ["run", "-d", "--rm", "--init", "--pull=never", "--name", name, "--label", "quotalab.laboratory=1",
            "--network=none", "--ipc=private", "--cap-drop=ALL", "--security-opt=no-new-privileges",
            "--read-only", "--user=1000:1000", "--pids-limit=256", "--memory=3g", "--cpus=2",
            "--no-healthcheck", "--log-driver=none", "--tmpfs=/lab:rw,exec,nosuid,nodev,size=2g,uid=1000,gid=1000",
            "--tmpfs=/tmp:rw,exec,nosuid,nodev,size=1g,mode=1777", "--env=HOME=/tmp/home",
            "--env=CI=1", "--env=HTTP_PROXY=", "--env=HTTPS_PROXY=", "--env=ALL_PROXY=",
            "--env=http_proxy=", "--env=https_proxy=", "--env=all_proxy=", "--workdir=/lab",
            "--entrypoint=/bin/sh", image, "-c", f"mkdir -p /tmp/home && exec {wait}"]


def safe_output(name):
    return validate_relative(name) and allowed_file(name) and not any(
        p.casefold() in {".ssh", ".aws", ".azure", ".gnupg", ".git", "_hidden_eval"} for p in name.split("/"))


class _HashedSource:
    """tarfile consumes exactly these bytes, even if cloud sync swaps the file."""
    def __init__(self, stream):
        self.stream = stream
        self.digest = hashlib.sha256()

    def read(self, size):
        chunk = self.stream.read(size)
        self.digest.update(chunk)
        return chunk


class Box:
    def __init__(self, image, lifetime):
        if not re.fullmatch("sha256:[a-f0-9]{64}", image):
            raise ValueError("Falta identificar la imagen verificada.")
        self.name = "ql-lab-" + uuid.uuid4().hex
        self.image, self.lifetime = image, lifetime
        self._closed = threading.Event()
        self.created = False
        self.review = False

    def _renew_lease(self):
        while not self._closed.wait(LEASE_SECONDS / 5):
            try:
                invoke(["kill", "--signal=SIGUSR1", self.name], timeout=12)
            except (OSError, TimeoutError):
                continue  # Retry next interval if the local engine was briefly unavailable.

    def __enter__(self):
        try:
            _local_engine()
            if on_container:
                on_container(self.name, ENV["DOCKER_HOST"])
            # The daemon can finish starting the container after the client times out.
            self.created = True
            checked(docker_args(self.image, self.name, self.lifetime))
            info = json.loads(checked(["inspect", "--format",
                "[{{json .HostConfig.NetworkMode}},{{json .Mounts}},{{json .Config.User}},{{json .HostConfig.ReadonlyRootfs}}]", self.name]))
            if info[0] != "none" or any(m["Type"] != "tmpfs" for m in info[1] or []) or info[2:] != ["1000:1000", True]:
                raise RuntimeError("Docker no respetó el aislamiento. No se copió el proyecto.")
            try:
                checked(["exec", self.name, "python3", "-I", "-c",
                         "import tarfile, http.client, shutil, sys; sys.exit(not shutil.which('tar'))"])
            except RuntimeError as exc:
                raise RuntimeError("La imagen necesita python3 con su biblioteca estándar y tar. "
                                   "Elegí una imagen Linux que los incluya.") from exc
            if self.lifetime is None:
                threading.Thread(target=self._renew_lease, daemon=True).start()
            return self
        except BaseException:
            self.close()
            raise

    def close(self):
        self._closed.set()
        if self.created:
            self.created = False
            try:
                invoke(["rm", "-f", self.name], timeout=12)
            except (OSError, TimeoutError):
                pass  # The container expires on its own with --rm.

    def __exit__(self, *args):
        self.close()

    def restrict_to_review(self):
        # A different unprivileged user cannot chmod owner-only content back to writable.
        # No project processes run with this identity before the review.
        script = """import os, stat
for parent, dirs, files in os.walk('/lab', followlinks=False):
 for path in [parent] + [os.path.join(parent, f) for f in files + dirs]:
  st = os.lstat(path)
  if stat.S_ISLNK(st.st_mode): continue
  if not (stat.S_ISDIR(st.st_mode) or stat.S_ISREG(st.st_mode)) or st.st_uid != 1000: raise ValueError()
  os.chmod(path, 0o755 if stat.S_ISDIR(st.st_mode) or st.st_mode & 0o111 else 0o644)
"""
        checked(["exec", self.name, "python3", "-I", "-c", script], timeout=90)
        self.review = True
        if self.run("test ! -w /lab && test -r /lab")[0]:
            raise ValueError("No se pudo comprobar el entorno de solo lectura.")

    def exec_args(self):
        user = ["--user", "1001:1001", "--env", "HOME=/tmp/review"] if self.review else []
        return ["exec", "-i", *user, self.name]

    def run(self, command, timeout=120):
        code, out, err = invoke([*self.exec_args(), "/bin/sh", "-s"], command.encode(), timeout)
        text = (out + err).decode("utf-8", "replace")
        return code, text[:MAX_LOG] + ("\n… salida recortada" if len(text) > MAX_LOG else "")

    def timed_run(self, command, timeout=210):
        # Keep the timer inside the box. Shell output goes to stdout, the clock alone to stderr.
        script = """import subprocess, sys, time
command = sys.stdin.buffer.read()
start = time.monotonic_ns()
process = subprocess.run(["/bin/sh", "-s"], input=command, stderr=subprocess.STDOUT)
elapsed = time.monotonic_ns() - start
print(round(elapsed / 1_000_000), file=sys.stderr)
sys.exit(process.returncode if process.returncode >= 0 else 128 - process.returncode)
"""
        code, out, clock = invoke([*self.exec_args(), "python3", "-I", "-c", script], command.encode(), timeout)
        if not re.fullmatch(rb"[0-9]{1,9}", clock.strip()):
            return -1, "No se pudo validar el reloj del contenedor.", 0
        text = out.decode("utf-8", "replace")
        return code, text[:MAX_LOG] + ("\n… salida recortada" if len(text) > MAX_LOG else ""), int(clock)

    def put(self, root: Path, hidden=False, *, executables=None):
        # The source is a sanitized immutable snapshot, never the checkout.
        root = _path(root)
        self.put_files(((rel, root / rel) for rel in _walk(root)), hidden, executables=executables)

    def put_files(self, files, hidden=False, *, executables=None, expected=None):
        modes = set(executables) if executables is not None else None
        buf = io.BytesIO()
        with tarfile.open(fileobj=buf, mode="w") as tar:
            for count, (rel, path) in enumerate(files, 1):
                if count > MAX_FILES or not safe_output(rel) or not _regular(path):
                    raise ValueError("Archivo, cantidad o enlace no admitido en el laboratorio.")
                arc = ("_hidden_eval/" if hidden else "") + rel
                entry = tarfile.TarInfo(arc)
                info = path.stat()
                executable = rel in modes if modes is not None else info.st_mode & 0o111
                entry.size, entry.mode = info.st_size, 0o755 if executable else 0o644
                if buf.tell() + entry.size > MAX_TREE:
                    raise ValueError("La copia excede 256 MiB.")
                if expected is not None:
                    _path(path.parent)
                with path.open("rb") as stream:
                    source = _HashedSource(stream) if expected is not None else stream
                    tar.addfile(entry, source)
                    if expected is not None and source.digest.digest() != expected[rel]:
                        raise ValueError("Los archivos de la vista previa cambiaron durante la preparación.")
        checked(["exec", "-i", self.name, "tar", "--no-same-owner", "-xf", "-"], data=buf.getvalue(), timeout=90)

    def check_edits(self, edits):
        """Verify only the proposed paths after setup. Never export this verification tree."""
        if not edits:
            return
        script = """import hashlib, json, os, stat, sys
for path, expected in json.load(sys.stdin).items():
 if expected is None:
  if os.path.lexists(path): sys.exit(1)
  continue
 if os.path.realpath(path) != os.path.abspath(path): sys.exit(1)
 info = os.lstat(path)
 if not stat.S_ISREG(info.st_mode) or bool(info.st_mode & 0o111) != expected[1]: sys.exit(1)
 with open(path, 'rb') as f:
  digest = hashlib.sha256()
  for part in iter(lambda: f.read(131072), b''): digest.update(part)
  if digest.hexdigest() != expected[0]: sys.exit(1)
"""
        code, _, _ = invoke(["exec", "-i", self.name, "python3", "-I", "-c", script],
                            data=json.dumps(edits).encode(), timeout=90)
        if code:
            raise ValueError("La preparación alteró la propuesta. Revisá el comando antes de evaluar o abrir la vista previa.")

    def get(self, dest: Path):
        # Never use docker cp or extractall on an untrusted tree. Treat the container as hostile.
        script = """import json,os,sys,tarfile,stat
skip = set(json.loads(sys.argv[1]))
def fail(error):
 raise error
with tarfile.open(fileobj=sys.stdout.buffer,mode='w|') as tar:
 for parent,dirs,files in os.walk('.',onerror=fail,followlinks=False):
  dirs[:]=[d for d in dirs if d.casefold() not in skip]
  for item in dirs+files:
   if item.casefold() in skip: continue
   path=os.path.join(parent,item)
   info=os.lstat(path)
   if stat.S_ISDIR(info.st_mode): continue
   if not stat.S_ISREG(info.st_mode) or info.st_nlink!=1: sys.exit('Se rechazó un enlace o archivo especial de la propuesta.')
   tar.add(path,arcname=path[2:],recursive=False)
"""
        data = checked(["exec", self.name, "python3", "-I", "-c", script, json.dumps(sorted(_SKIP))],
                       timeout=90, limit=MAX_TREE)
        if len(data) > MAX_TREE:
            raise ValueError("La propuesta excede 256 MiB.")
        dest.mkdir()
        seen = set()
        executables = []
        with tarfile.open(fileobj=io.BytesIO(data), mode="r:") as tar:
            for entry in tar:
                rel = entry.name
                if (not entry.isfile() or entry.issparse() or entry.size < 0 or entry.size > MAX_TREE
                        or not validate_relative(rel) or rel.casefold() in seen or len(seen) >= MAX_FILES):
                    raise ValueError("La propuesta incluye una ruta, tipo de archivo o tamaño inválido.")
                seen.add(rel.casefold())
                if not safe_output(rel):
                    continue
                path = dest / rel
                path.parent.mkdir(exist_ok=True, parents=True)
                with tar.extractfile(entry) as src, path.open("xb") as out:
                    shutil.copyfileobj(src, out)
                if entry.mode & 0o111:
                    executables.append(rel)
                    if os.name != "nt":
                        path.chmod(0o755)
        return sorted(executables)
