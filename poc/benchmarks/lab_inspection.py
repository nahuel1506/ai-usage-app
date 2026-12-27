"""Static hints from a sanitized, frozen tree. Never import or execute project code."""
from __future__ import annotations

import json
from pathlib import Path
import re

from .lab_snapshot import _walk

# Only these fixed commands can be suggested. Never copy script bodies into a prompt or a shell.
_MANIFESTS = {
    "package.json": "Node.js", "pyproject.toml": "Python", "requirements.txt": "Python",
    "composer.json": "PHP", "go.mod": "Go", "cargo.toml": "Rust", "pom.xml": "Java",
    "build.gradle": "Gradle", "build.gradle.kts": "Gradle", "gemfile": "Ruby",
    "pubspec.yaml": "Dart", "package.swift": "Swift", "deno.json": "Deno",
}
_PACKAGES = {"react": "React", "vue": "Vue", "@angular/core": "Angular", "next": "Next.js",
             "vite": "Vite", "express": "Express", "@nestjs/core": "NestJS",
             "typescript": "TypeScript", "svelte": "Svelte"}
_SERVICES = {"postgres": "PostgreSQL", "postgresql": "PostgreSQL", "mysql": "MySQL", "mariadb": "MariaDB",
             "redis": "Redis", "mongo": "MongoDB", "rabbitmq": "RabbitMQ", "kafka": "Kafka",
             "mssql": "SQL Server", "elasticsearch": "Elasticsearch"}


def _read(path):
    # Treat oversized / malformed manifests as unknown, not a reason to execute a project tool.
    if path.stat().st_size > 512 * 1024:
        return ""
    return path.read_bytes().decode("utf-8-sig", "replace")


def _package(file):
    try:
        obj = json.loads(_read(file))
        return obj if isinstance(obj, dict) else {}
    except (ValueError, RecursionError):
        return {}


def _script(package, name):
    scripts = package.get("scripts")
    script = scripts.get(name) if isinstance(scripts, dict) else None
    return isinstance(script, str) and script.strip() and "no test specified" not in script.lower()


def inspect_tree(root: Path, meta: dict, review=False):
    names = sorted(_walk(root))
    tech, services = set(), set()
    warnings, checks = [], []
    tests = preview = image = ""
    package = {}
    py_tests = node_tests = pytest = False
    manifests = []
    reads = 0
    for rel in names:
        leaf = rel.rsplit("/", 1)[-1].lower()
        if leaf.endswith(".py"):
            tech.add("Python")
            py_tests |= leaf.startswith("test") or leaf.endswith("_test.py")
        if re.search(r"[.]test[.][cm]?js$",leaf) or leaf in {"test.js","test.mjs","test.cjs"}:
            node_tests = True
            tech.add("Node.js")
        if leaf == "pytest.ini":
            pytest = True
        if leaf in _MANIFESTS:
            tech.add(_MANIFESTS[leaf])
        dotnet = leaf.endswith((".csproj",".fsproj",".vbproj"))
        compose = leaf in {"docker-compose.yml","docker-compose.yaml","compose.yaml","compose.yml"}
        if dotnet:
            tech.add(".NET")
        if compose:
            tech.add("Docker Compose")
        if not (dotnet or compose or leaf in _MANIFESTS):
            continue
        manifests.append(rel)
        if reads >= 60:
            continue
        reads += 1
        if dotnet:
            text = _read(root/rel).lower()
            if "-windows" in text or re.search(r"<use(?:wpf|windowsforms)>\s*true", text):
                tech.add("Windows")
        if compose:
            for name in re.findall(r"(?mi)^\s*image\s*:\s*['\"]?(?:[\w.-]+/)*([\w.-]+)", _read(root/rel)):
                if name.lower() in _SERVICES:
                    services.add(_SERVICES[name.lower()])
        if leaf in ("pyproject.toml","requirements.txt"):
            pytest |= bool(re.search(r"\bpytest\b",_read(root/rel)))
        if leaf == "package.json":
            pkg = _package(root/rel)
            for key in ("dependencies","devDependencies"):
                if isinstance(deps := pkg.get(key), dict):
                    tech.update(_PACKAGES[k] for k in deps if k in _PACKAGES)
            if rel == "package.json":
                package = pkg
    if "index.html" in names:
        tech.add("HTML")
    if "Node.js" in tech:
        image = "node:22-bookworm"
        if _script(package,"test"):
            tests = "npm test"
        elif node_tests:
            tests = "node --test"
        if _script(package,"start"):
            preview = "npm start"
        if package.get("dependencies") or package.get("devDependencies"):
            warnings.append("Requiere paquetes de Node. " + (
                "Verificá el bloqueo de npm o usá una imagen preparada." if "package-lock.json" in names
                else "Sin package-lock.json en la raíz. Usá una imagen con las dependencias."))
    if "Python" in tech:
        image = image or "python:3.12"
        if py_tests and not tests:
            tests = "python3 -m pytest -v" if pytest else "python3 -m unittest discover -v"
        if {"pyproject.toml","requirements.txt","pytest.ini"}.intersection(names):
            warnings.append("Verificá las dependencias de Python en la imagen sin red.")
    if "HTML" in tech and not preview:
        preview = "python3 -m http.server 3000"
        image = image or "python:3.12"
    if "Windows" in tech:
        warnings.append("El proyecto incluye componentes de Windows. Docker Linux permite revisar sus cambios, sin validar su ejecución nativa.")
    elif tech & {".NET","Go","Java","Gradle","PHP","Ruby","Dart","Rust","Swift","Deno"}:
        warnings.append("Se necesita una imagen Linux de confianza con las herramientas y dependencias del proyecto.")
    if "Docker Compose" in tech:
        warnings.append("Los servicios de Compose no se inician automáticamente. Usá servicios de prueba o simulaciones locales.")
    if len(manifests) > 60:
        warnings.append("Inspección limitada a los primeros 60 manifiestos.")
    if names and not tech:
        warnings.append("No se pudo identificar el entorno por sus archivos. La revisión manual sigue disponible.")
    if tests:
        checks.append("Posibles pruebas del proyecto")
    if preview:
        checks.append("Posible vista previa")
    if "package-lock.json" in names and "package.json" in names:
        checks.append("Archivo de bloqueo de npm")
    profile = dict(technologies=sorted(tech), services=sorted(services), warnings=warnings, checks=checks,
                   suggestedImage=image, suggestedTests=tests, suggestedPreview=preview,
                   level="review" if review else "partial" if warnings else "ready",
                   files=len(names), revision=meta["revision"], hash=meta["hash"])
    # Bounded, data-only context, shared verbatim across competitors. No absolute paths, provider,
    # verifier config, prior results, arbitrary script contents or environment variables.
    roots = sorted({name.split("/",1)[0] + ("/" if "/" in name else "") for name in names})
    context = dict(technologies=profile["technologies"], services=profile["services"], files=len(names),
                   rootEntries=[s for s in roots if len(s) <= 100][:42],
                   manifests=[s for s in manifests if "/" in s and len(s) <= 130][:12],
                   suggestedProjectTests=tests, offline=True)
    return profile, json.dumps(context, ensure_ascii=False, separators=(",",":"))
