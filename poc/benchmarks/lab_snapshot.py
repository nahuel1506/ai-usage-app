"""Read-only project intake and explicit, create-only Laboratory exports.

No checkout, reset, stash, hooks, build tools or agent processes run in the source.
Git reads objects from a private repository with no user or project configuration.
"""
from __future__ import annotations

from contextlib import contextmanager
from dataclasses import dataclass
import difflib
import hashlib
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import tempfile
from typing import Iterable, Iterator


_RESERVED = re.compile(r"(?:con|prn|aux|nul|conin\$|conout\$|(?:com|lpt)[0-9¹²³])", re.I)
_INVALID = re.compile(r'[\x00-\x1f<>:"\\|?*\ud800-\udfff]')
_PRIVATE_DIRS = {".git", ".svn", ".hg", ".ssh", ".aws", ".azure", ".kube", ".gnupg", ".docker", ".terraform"}
_GENERATED_DIRS = {
    "node_modules", ".pnpm-store", "__pycache__", ".venv", "venv", ".pytest_cache",
    ".ruff_cache", ".mypy_cache", ".gradle", ".cache", ".next", ".nuxt", ".turbo",
    "dist", "build", "target", "obj", "coverage",
}
_SKIP = {
    *_PRIVATE_DIRS, ".gitmodules", ".git-credentials", ".idea", ".vs", ".vscode", ".history",
    ".agents", ".codex", ".claude", ".gemini", ".antigravity", ".cursor", "_hidden_eval",
    ".config", ".firebase", ".dockerconfigjson", ".vault",
    *_GENERATED_DIRS, ".npmrc", ".netrc", ".pypirc",
    ".yarnrc.yml", "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519", "authorized_keys",
    "credentials", "credentials.json", "secrets", "secrets.json", "auth.json",
    "appsettings.development.json", "appsettings.production.json", "appsettings.local.json", "local.settings.json",
    "service-account.json", "serviceaccount.json", "serviceaccountkey.json", "settings.local.json", "kubeconfig",
}
_SECRET_NAME = re.compile(r"(?:credentials?|secrets?|access[_-]?tokens?)(?:[-_.].*)?\.(?:json|txt|ya?ml|xml|toml|ini|properties)")
_SUFFIXES = (".pem", ".pfx", ".p12", ".key", ".jks", ".keystore", ".kdbx", ".ppk",
             ".db", ".sqlite", ".sqlite3", ".dump", ".bak", ".log", ".pyc", ".env",
             ".tfstate", ".tfvars", ".sql.gz", ".db-wal", ".sqlite-wal")
_GIT_BATCH_BYTES = 8 * 1024 * 1024


def validate_relative(name: str) -> bool:
    """Accept only literal, portable POSIX file paths, including when unpacking tar on Windows."""
    return bool(name) and not _INVALID.search(name) and all(
        part and len(part) <= 255 and not part.endswith((".", " "))
        and not _RESERVED.fullmatch(part.partition(".")[0].rstrip(" "))
        for part in name.split("/")
    )


def allowed_file(name: str) -> bool:
    return validate_relative(name) and all(
        part not in _SKIP and not part.startswith((".env", ".secret", ".npmrc", "client_secret", "service-account-"))
        and ".env." not in part and not _SECRET_NAME.fullmatch(part) and not part.endswith(_SUFFIXES)
        for part in name.casefold().split("/")
    )


def _link(info: os.stat_result) -> bool:
    if stat.S_ISLNK(info.st_mode):
        return True
    if not getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
        return False
    # IO_REPARSE_TAG_CLOUD and CLOUD_1..CLOUD_F are Files On-Demand placeholders,
    # never name surrogates. Unknown tags (including missing metadata) fail closed.
    return getattr(info, "st_reparse_tag", 0) & 0xFFFF0FFF != 0x9000001A


def _path(path: Path, *, new: bool = False) -> Path:
    path = Path(path).absolute()
    if ".." in path.parts or (os.name == "nt" and path.drive.startswith("\\\\")):
        raise ValueError("Elegí una ruta local directa, sin rutas de red ni saltos de carpeta.")
    for part in reversed([path, *path.parents]):
        if part.name and not validate_relative(part.name):
            raise ValueError("La ruta contiene un nombre no válido.")
        if new and part == path:
            if os.path.lexists(part):
                raise FileExistsError("Elegí un destino nuevo. El Laboratorio no sobrescribe archivos.")
            break
        if _link(part.lstat()):
            raise ValueError("La ruta atraviesa un enlace o un punto de reanálisis.")
    return path.resolve(strict=not new)


def _check_destination(dest: Path, *protected: Path) -> Path:
    dest = _path(dest, new=True)
    for root in protected:
        if dest.is_relative_to(root) or root.is_relative_to(dest):
            raise ValueError("El destino debe estar fuera del proyecto y de las copias del experimento.")
    return dest


def _regular(path: Path) -> bool:
    info = path.lstat()
    return not _link(info) and stat.S_ISREG(info.st_mode) and info.st_nlink == 1


def _safe_entry(root: Path, name: str) -> bool:
    path = root / name
    try:
        for parent in path.relative_to(root).parents:
            if parent.parts and _link((root / parent).lstat()):
                return False
        return _regular(path)
    except FileNotFoundError:
        return False  # Tracked file deleted in the working tree.


@dataclass
class _Git:
    meta: Path
    tree: Path
    objects: Path | None = None

    def read(self, *args: str, data: bytes | None = None, output=None) -> bytes:
        # Never inherit GIT_DIR, alternate indexes, config injections, pager or shell overrides.
        env = {key: os.environ[key] for key in ("PATH", "SystemRoot", "TEMP", "TMP") if key in os.environ}
        env.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull, GIT_ATTR_NOSYSTEM="1",
                   GIT_OPTIONAL_LOCKS="0", GIT_NO_LAZY_FETCH="1", GIT_NO_REPLACE_OBJECTS="1",
                   GIT_TERMINAL_PROMPT="0", GIT_ALLOW_PROTOCOL="")
        if self.objects:
            if os.pathsep in str(self.objects):
                raise ValueError("La ruta del proyecto contiene un separador no admitido por Git.")
            env["GIT_ALTERNATE_OBJECT_DIRECTORIES"] = str(self.objects)
        try:
            proc = subprocess.run(
                ["git", "--no-pager", f"--git-dir={self.meta}", f"--work-tree={self.tree}",
                 "-c", "core.autocrlf=false", "-c", "core.fsmonitor=false", *args],
                cwd=self.meta.parent, env=env, input=data, stdout=output or subprocess.PIPE,
                stderr=subprocess.PIPE, timeout=120, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
        except FileNotFoundError as exc:
            raise ValueError("Instalá Git para leer el proyecto o generar un parche.") from exc
        if proc.returncode != 0 and not (args[0] == "diff" and proc.returncode == 1):
            raise ValueError(f"Git no pudo completar la operación aislada de lectura ({args[0]}).")
        return proc.stdout or b""


@contextmanager
def _private_git(parent: Path, source: Path | None = None) -> Iterator[_Git]:
    with tempfile.TemporaryDirectory(prefix="lab-git-", dir=parent) as temp:
        root = Path(temp)
        meta = root / "meta"
        (meta / "objects").mkdir(parents=True)
        (meta / "refs").mkdir()
        (meta / "info").mkdir()
        (meta / "HEAD").write_bytes(b"ref: refs/heads/main\n")
        git = _Git(meta, source or root)
        if source:
            original = _path(source / ".git")
            if not original.is_dir():
                raise ValueError("Seleccioná la raíz de un repositorio Git independiente.")
            git.objects = _path(original / "objects")
            for rel in ("HEAD", "index", "packed-refs", "info/exclude"):
                local = original / rel
                if os.path.lexists(local):
                    if not _regular(_path(local)):
                        raise ValueError("Los metadatos Git contienen un enlace no admitido.")
                    shutil.copyfile(local, meta / rel)
            head = (meta / "HEAD").read_text(encoding="utf-8").strip()
            if head.startswith("ref: "):
                ref = head[5:]
                if not ref.startswith("refs/heads/") or not validate_relative(ref):
                    raise ValueError("La referencia HEAD del repositorio no es válida.")
                if os.path.lexists(original / ref):
                    path = _path(original / ref)
                    (meta / ref).parent.mkdir(parents=True, exist_ok=True)
                    shutil.copyfile(path, meta / ref)
        yield git


def _committed(git: _Git, dest: Path, executables: set[str]) -> tuple[str, int]:
    rev = git.read("rev-parse", "--verify", "HEAD^{commit}").decode("ascii").strip()
    entries = git.read("ls-tree", "-r", "-l", "-z", rev)
    excluded = 0
    batch: list[tuple[str, bytes, int]] = []

    def flush() -> None:
        if not batch:
            return
        raw = git.read("cat-file", "--batch", data=b"".join(oid + b"\n" for _, oid, _ in batch))
        pos = 0
        for name, oid, size in batch:
            header = oid + b" blob " + str(size).encode() + b"\n"
            if not raw.startswith(header, pos) or len(raw) < pos + len(header) + size + 1:
                raise ValueError("Git devolvió un objeto incompleto.")
            pos += len(header)
            file = dest / name
            file.parent.mkdir(exist_ok=True, parents=True)
            with file.open("xb") as stream:
                stream.write(memoryview(raw)[pos:pos + size])
            pos += size + 1
        batch.clear()

    pending = 0
    for entry in entries.split(b"\0"):
        if not entry:
            continue
        metadata, raw_name = entry.split(b"\t", 1)
        mode, kind, oid, size_bytes = metadata.split()
        name = raw_name.decode("utf-8")
        if mode not in (b"100644", b"100755") or kind != b"blob" or not allowed_file(name):
            excluded += 1
            continue
        if mode == b"100755":
            executables.add(name)
        size = int(size_bytes)
        if pending + size > _GIT_BATCH_BYTES or len(batch) >= 2048:
            flush()
            pending = 0
        if size > _GIT_BATCH_BYTES:
            # Bound the in-memory batch, not the size of a project asset.
            file = dest / name
            file.parent.mkdir(exist_ok=True, parents=True)
            with file.open("xb") as stream:
                git.read("cat-file", "blob", oid.decode("ascii"), output=stream)
            if file.stat().st_size != size:
                raise ValueError("Git devolvió un objeto incompleto.")
        else:
            batch.append((name, oid, size))
            pending += size
    flush()
    return rev, excluded


def _walk(root: Path, relative: str = "", *, skip_generated_dirs: bool = False) -> Iterator[str]:
    for entry in (root / relative).iterdir():
        name = entry.relative_to(root).as_posix()
        leaf = entry.name.casefold()
        if skip_generated_dirs and (leaf in _GENERATED_DIRS or leaf == ".git"):
            info = entry.lstat()
            if stat.S_ISDIR(info.st_mode) and not _link(info):
                continue
        if allowed_file(name) and not _link(entry.lstat()) and entry.is_dir():
            yield from _walk(root, name, skip_generated_dirs=skip_generated_dirs)
        else:
            yield name


def _working(root: Path, dest: Path, git: _Git | None, executables: set[str]) -> int:
    def names() -> set[str]:
        if git is None:
            return set(_walk(root))
        listed = git.read("ls-files", "-z", "--cached", "--others", "--exclude-standard")
        return {raw.decode("utf-8") for raw in listed.split(b"\0") if raw}

    candidates = names()
    accepted = {name for name in candidates if allowed_file(name) and _safe_entry(root, name)}
    if git and os.name == "nt":
        # NTFS does not expose Unix permission bits. The Git index preserves them.
        for row in git.read("ls-files", "--stage", "-z").split(b"\0"):
            if row.startswith(b"100755 "):
                name = row.partition(b"\t")[2].decode("utf-8")
                if name in accepted:
                    executables.add(name)
    for name in sorted(accepted):
        if os.name != "nt" and (root / name).stat().st_mode & 0o111:
            executables.add(name)
        target = dest / name
        if target.parent != dest:
            target.parent.mkdir(exist_ok=True, parents=True)
        with (root / name).open("rb") as inp, target.open("xb") as out:
            shutil.copyfileobj(inp, out)
    if names() != candidates or any(
        not _safe_entry(root, name) or _digest(root / name) != _digest(dest / name) for name in accepted
    ):
        raise ValueError("El proyecto cambió durante la copia. Volvé a iniciar el experimento.")
    return len(candidates) - len(accepted)


def snapshot(source: Path, dest: Path, working: bool = False) -> dict:
    source = _path(source)
    if not source.is_dir() or any(part.casefold() in _PRIVATE_DIRS for part in source.parts):
        raise ValueError("Elegí una carpeta de proyecto, fuera de los directorios privados.")
    dest = _check_destination(dest, source)
    has_git = os.path.lexists(source / ".git")
    if not working and not has_git:
        raise ValueError("No hay un repositorio Git en esta carpeta. Elegí los archivos actuales para continuar.")
    dest.mkdir()
    try:
        revision = "working"
        executables = set()
        if has_git:
            with _private_git(dest.parent, source) as git:
                if working:
                    excluded = _working(source, dest, git, executables)
                else:
                    revision, excluded = _committed(git, dest, executables)
        else:
            excluded = _working(source, dest, None, executables)
        if os.name != "nt":
            for name in executables:
                (dest/name).chmod(0o755)
        manifest = _manifest(dest)
        # An empty project is valid. Git may omit ignored files even from the candidate list.
        if not manifest and (excluded or (working and has_git and any(name != ".git" for name in _walk(source)))):
            raise ValueError("No se encontraron archivos aptos para el experimento.")
        return {"hash": _hash_manifest(manifest, executables), "files": len(manifest),
                "excluded": excluded, "revision": revision, "executables": sorted(executables)}
    except BaseException:
        shutil.rmtree(dest)
        raise


def _digest(file: Path) -> bytes:
    with file.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").digest()


def _manifest(root: Path, *, skip_generated_dirs: bool = False) -> dict[str, bytes]:
    result = {}
    for name in _walk(_path(root), skip_generated_dirs=skip_generated_dirs):
        if not allowed_file(name) or not _regular(root / name):
            raise ValueError("La copia contiene un enlace o un archivo no permitido.")
        result[name] = _digest(root / name)
    return result


def _hash_manifest(manifest: dict[str, bytes], executables=()) -> str:
    digest = hashlib.sha256()
    for name in sorted(manifest):
        digest.update(name.encode("utf-8") + b"\0" + manifest[name])
    # Preserve historical content hashes for trees without executable metadata.
    for name in sorted(executables):
        if name not in manifest:
            raise ValueError("El historial de permisos contiene una ruta inválida.")
        digest.update(b"\0+x\0" + name.encode("utf-8") + b"\0")
    return digest.hexdigest()


def tree_hash(path: Path, executables=()) -> str:
    return _hash_manifest(_manifest(path), executables)


def _preview(before: Path, after: Path, name: str, budget: int) -> str:
    texts = []
    for file in (before, after):
        if not file.is_file():
            texts.append([])
            continue
        if file.stat().st_size > 128 * 1024:
            return "Archivo grande. Exportá la propuesta para ver el contenido completo."
        data = file.read_bytes()
        try:
            if b"\0" in data:
                return "Archivo binario."
            lines = data.decode("utf-8").splitlines()
        except UnicodeDecodeError:
            return "Archivo binario."
        if len(lines) > 2500:
            return "Demasiadas líneas para la vista previa."
        texts.append(lines)
    diff = difflib.unified_diff(*texts, fromfile=f"a/{name}", tofile=f"b/{name}", lineterm="")
    patch = "\n".join(diff)
    if len(patch) > budget:
        return patch[:budget] + "\n… Vista previa recortada."
    return patch or "Cambio de formato o archivo vacío."


def tree_diff(base: Path, result: Path, *, base_executables=(), executables=()) -> list[dict]:
    left, right = _manifest(base), _manifest(result)
    before_modes, after_modes = set(base_executables), set(executables)
    rows = []
    budget = 1024 * 1024
    for name in sorted(left.keys() | right.keys()):
        mode_changed = (name in before_modes) != (name in after_modes)
        if left.get(name) == right.get(name) and not mode_changed:
            continue
        status = "added" if name not in left else "deleted" if name not in right else "modified"
        patch = ""
        if budget <= 0:
            patch = "Vista previa omitida."
        else:
            if mode_changed:
                patch = "Modo 100755 (+x)\n" if name in after_modes else "Modo 100644 (−x)\n"
            if left.get(name) != right.get(name):
                patch += _preview(base / name, result / name, name, min(budget, 32000))
        rows.append({"path": name, "status": status, "patch": patch})
        budget -= len(patch)
    return rows


def _copy_files(root: Path, dest: Path, names, executables) -> None:
    _copy_entries(((name, root / name) for name in names), dest, executables)


def _copy_entries(entries: Iterable[tuple[str, Path]], dest: Path, executables) -> None:
    modes = set(executables)
    dest.mkdir()
    for name, source in entries:
        target = dest / name
        if target.parent != dest:
            target.parent.mkdir(parents=True, exist_ok=True)
        with source.open("rb") as inp, target.open("xb") as out:
            shutil.copyfileobj(inp, out)
        if os.name != "nt" and name in modes:
            target.chmod(0o755)


def _git_tree(meta: Path, files: Path, executables) -> str:
    isolated = _Git(meta, files)
    isolated.read("read-tree", "--empty")
    isolated.read("-c", "core.filemode=false", "add", "-f", "-A", "--", ":/")
    if executables:
        paths = b"".join(name.encode("utf-8") + b"\0" for name in executables)
        isolated.read("update-index", "--chmod=+x", "-z", "--stdin", data=paths)
    return isolated.read("write-tree").decode().strip()


def export_result(base: Path, result: Path, source: Path, dest: Path, patch: bool = False, branch: bool = False,
                  *, base_executables=(), executables=()) -> None:
    source, base, result = _path(source), _path(base), _path(result)
    dest = _check_destination(dest, source, base, result)
    right = _manifest(result)
    if not patch and not branch:
        _copy_files(result, dest, right, executables)
        return
    left = _manifest(base)
    if not set(base_executables) <= left.keys() or not set(executables) <= right.keys():
        raise ValueError("Permisos de exportación inválidos.")
    # A brand new repository. No remote, alternates, config, hooks or history from the source.
    with _private_git(dest.parent) as git:
        # Preserve even CRLF and binary files if the project defines filters or conversions.
        (git.meta / "info/attributes").write_bytes(b"* -text -ident -filter !working-tree-encoding !diff\n")
        before = _git_tree(git.meta, base, base_executables)
        after = _git_tree(git.meta, result, executables)
        if branch:
            previous = []
            for label, oid in (("base", before), ("proposal", after)):
                commit = git.read("-c", "user.name=QuotaLab", "-c", "user.email=lab@localhost.invalid",
                                  "commit-tree", oid, *previous, "-m", "Laboratory " + label).decode().strip()
                git.read("update-ref", "refs/heads/" + label, commit)
                previous = ["-p", commit]
            git.read("symbolic-ref", "HEAD", "refs/heads/proposal")
            _copy_files(result, dest, right, executables)
            shutil.copytree(git.meta, dest/".git")
        else:
            with dest.open("xb") as output:
                git.read("diff", "--no-ext-diff", "--no-textconv", "--no-renames", "--binary",
                         before, after, "--", output=output)
