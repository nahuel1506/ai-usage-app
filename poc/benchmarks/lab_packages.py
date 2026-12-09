"""Optional, opt-in npm bootstrap. Only the initial lockfile can select public, pinned tarballs."""
from __future__ import annotations

import base64
from concurrent.futures import ThreadPoolExecutor
import hashlib
import http.client
import io
import json
from pathlib import Path
import re
import tarfile

from .lab_box import checked

_MAX_TOTAL = 384 * 1024 * 1024
_MAX_PACKAGE = 64 * 1024 * 1024
_PUBLIC = re.compile(r"https://registry\.npmjs\.org/(?:@[a-zA-Z0-9_~-][\w.~+-]*/)?[a-zA-Z0-9_~-][\w.~+-]*/-/[a-zA-Z0-9_~-][\w.~+-]*\.tgz", re.ASCII)


def package_list(lock):
    if lock.get("lockfileVersion") not in (2, 3) or not isinstance(lock.get("packages"), dict):
        raise ValueError("Hace falta package-lock.json de npm versión 2 o 3.")
    pinned = {}
    for name, item in lock["packages"].items():
        if not name:
            continue
        url, sri = item.get("resolved", ""), item.get("integrity", "")
        if (not _PUBLIC.fullmatch(url) or not re.fullmatch(r"sha512-[A-Za-z0-9+/]{86}==", sri)
                or item.get("link") or not name.startswith("node_modules/")):
            raise ValueError("Solo se admiten paquetes públicos de npm con SHA-512. Revisá dependencias locales, enlaces o registros privados.")
        pinned[base64.b64decode(sri[7:], validate=True).hex()] = url
    if len(pinned) > 4000:
        raise ValueError("La preparación supera los 4000 paquetes.")
    return pinned


def download(url):
    # Direct TLS request to a fixed origin. No credentials, URL redirects, proxies or user npm config.
    client = http.client.HTTPSConnection("registry.npmjs.org", timeout=30)
    try:
        client.request("GET", url.removeprefix("https://registry.npmjs.org"))
        reply = client.getresponse()
        if reply.status != 200:
            raise ValueError(f"El registro de npm respondió con estado {reply.status}.")
        return reply.read(_MAX_PACKAGE + 1)
    finally:
        client.close()


def stage_packages(folder: Path):
    source = folder/"base"
    if not all((source/file).is_file() for file in ("package.json","package-lock.json")):
        raise ValueError("No hay package.json y package-lock.json en la raíz. Desactivá la preparación de npm o elegí una versión con ambos.")
    entries = package_list(json.loads((source/"package-lock.json").read_bytes()))
    store = folder/"npm"
    store.mkdir()

    def fetch(pair):
        digest, url = pair
        data = download(url)
        if len(data) > _MAX_PACKAGE or hashlib.sha512(data).hexdigest() != digest:
            raise ValueError("Un paquete supera 64 MiB o no coincide con la firma del archivo de bloqueo.")
        return digest, data

    # Restrict outstanding buffers even on Python versions without Executor.map(buffersize=...).
    items = list(entries.items())
    total = 0
    with ThreadPoolExecutor(max_workers=5) as pool:
        for i in range(0, len(items), 5):
            for digest, data in pool.map(fetch, items[i:i+5]):
                total += len(data)
                if total > _MAX_TOTAL:
                    raise ValueError("Los paquetes superan 384 MiB.")
                (store/digest).write_bytes(data)


def install_packages(folder, box):
    base = folder/"base"
    lock = json.loads((base/"package-lock.json").read_bytes())
    entries = package_list(lock)
    for name, item in lock["packages"].items():
        if name:
            item["resolved"] = "file:/tmp/lab-npm/" + base64.b64decode(item["integrity"][7:]).hex() + ".tgz"
    lock.pop("dependencies", None)
    checked(["exec", box.name, "mkdir", "/tmp/lab-npm"])
    batch = io.BytesIO()
    archive = tarfile.open(fileobj=batch, mode="w")

    def add(name, data):
        entry = tarfile.TarInfo(name)
        entry.size = len(data)
        archive.addfile(entry, io.BytesIO(data))

    def flush():
        archive.close()
        checked(["exec","-i",box.name,"tar","-C","/tmp/lab-npm","-xf","-"], data=batch.getvalue(),timeout=100)

    add("package.json", (base/"package.json").read_bytes())
    add("package-lock.json", json.dumps(lock).encode())
    for digest in entries:
        data = (folder/"npm"/digest).read_bytes()
        if hashlib.sha512(data).hexdigest() != digest:
            raise ValueError("Un paquete guardado cambió desde la preparación.")
        add(digest + ".tgz", data)
        if batch.tell() >= 32*1024*1024:
            flush()
            batch = io.BytesIO()
            archive = tarfile.open(fileobj=batch, mode="w")
    flush()
    # Keep tarballs and npm's cache on /tmp. Expand node_modules directly on the
    # project tmpfs, so the final rename never duplicates the installed tree.
    code, _ = box.run("""set -e
mkdir /lab/.cache
cd /lab/.cache
cp /tmp/lab-npm/package.json /tmp/lab-npm/package-lock.json .
npm ci --cache /tmp/lab-npm/cache --offline --ignore-scripts --no-fund --no-audit
if [ -d node_modules ]; then mv node_modules /lab/node_modules; fi
cd /lab
rm -rf /tmp/lab-npm /lab/.cache
""", timeout=210)
    if code:
        raise RuntimeError("No se pudieron instalar las dependencias bloqueadas con npm en la imagen sin red.")
