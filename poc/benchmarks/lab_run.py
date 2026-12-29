"""Project working copies, archived container experiments and their exports."""
from __future__ import annotations

from contextlib import contextmanager
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import tempfile
import time

from .lab_snapshot import (
    snapshot, tree_hash, tree_diff, export_result, _path, _regular, _manifest, _hash_manifest,
    _check_destination, _copy_entries,
)
from .lab_box import Box, image_id, safe_output
from .lab_agent import _profile, solve, preflight, provider_answer
from .lab_packages import stage_packages, install_packages
from .lab_measurements import check_result, performance_result
from .lab_inspection import inspect_tree

_MAX_SLOT_NUMBER = 2_147_483_647


def disjoint(left, right):
    left, right = left.resolve(), right.resolve()
    if left.is_relative_to(right) or right.is_relative_to(left):
        raise ValueError("Elegí carpetas separadas para el proyecto, las pruebas ocultas y los datos de QuotaLab.")


def _protected(folder, spec):
    return tuple(Path(p).resolve() for p in (folder.parent, spec["source"], spec.get("hiddenDir")) if p)


def session_dir(root: Path, key: str, spec=None):
    if not re.fullmatch("[0-9a-f]{32}", key):
        raise ValueError("Identificador de experimento inválido.")
    if spec:
        source = _path(Path(spec["source"]))
        if not source.is_dir():
            raise ValueError("Elegí la carpeta del proyecto.")
        disjoint(root, source)
        if Path(tempfile.gettempdir()).resolve().is_relative_to(source):
            raise ValueError("La carpeta temporal está dentro del proyecto.")
        if spec.get("hiddenDir"):
            hidden = _path(Path(spec["hiddenDir"]))
            disjoint(source, hidden)
            disjoint(root, hidden)
        if spec.get("copiesDir"):
            copies = Path(spec["copiesDir"])
            disjoint(source, copies)
            disjoint(root, copies)
            if spec.get("hiddenDir"):
                disjoint(Path(spec["hiddenDir"]), copies)
    return root / key


def _read(file):
    return json.loads(_path(file).read_text(encoding="utf-8"))


def _write(file, obj):
    with file.open("x", encoding="utf-8") as f:
        json.dump(obj, f, ensure_ascii=False)


def _info(folder, base=None):
    info = _read(folder/"manifest.json")
    if base is None:
        base = _manifest(folder/"base")
    if _hash_manifest(base, info.get("executables", ())) != info["hash"]:
        raise ValueError("Se alteró la copia inicial del experimento.")
    return info


def _slot(name):
    if isinstance(name, str):
        if re.fullmatch("[A-Z]", name):
            return name
        if re.fullmatch("[1-9][0-9]{1,9}", name) and 27 <= int(name) <= _MAX_SLOT_NUMBER:
            return name
    raise ValueError("Propuesta desconocida.")


@contextmanager
def materialize(folder, slot):
    with _materialized(folder, slot, _info(folder)) as (project, _):
        yield project


def _delivery_files(folder, slot, info, base):
    """Resolve a verified delivery as paths into the private snapshot and its delta."""
    files = {name: folder/"base"/name for name in base}
    if slot == "Original":
        return files, info.get("executables", ()), base
    delta = folder/_slot(slot)
    manifest = _read(delta/"changes.json")
    updates = _manifest(delta/"files")
    if _hash_manifest(updates) != manifest["delta"]:
        raise ValueError("La propuesta fue modificada fuera de QuotaLab.")
    combined = base.copy()
    for name in manifest["removed"]:
        if not safe_output(name) or name not in combined:
            raise ValueError("Ruta inválida en el historial.")
        del files[name], combined[name]
    combined.update(updates)
    modes = manifest.get("executables", ())
    if _hash_manifest(combined, modes) != manifest["hash"]:
        raise ValueError("La propuesta no coincide con la entrega guardada.")
    files.update((name, delta/"files"/name) for name in updates)
    return files, modes, combined


def _assemble_copy(folder, slot, info, base, dest):
    files, modes, expected = _delivery_files(folder, slot, info, base)
    _copy_entries(files.items(), dest, modes)
    if _manifest(dest) != expected:
        raise ValueError("El contenido cambió al reconstruir la entrega.")
    return modes


@contextmanager
def _materialized(folder, slot, info):
    if slot == "Original":
        yield folder/"base", info.get("executables", ())
        return
    with tempfile.TemporaryDirectory(dir=folder, prefix="rebuild-") as tmp:
        dest = Path(tmp)/"project"
        modes = _assemble_copy(folder, slot, info, _manifest(folder/"base"), dest)
        yield dest, modes


def export(folder, slot, dest, patch, branch=False):
    info = _info(folder)
    if info["spec"].get("reviewOnly"):
        raise ValueError("La revisión entrega un informe sin archivos para exportar.")
    disjoint(folder.parent, dest)
    if info["spec"].get("hiddenDir"):
        disjoint(Path(info["spec"]["hiddenDir"]), dest)
    with _materialized(folder, slot, info) as (project, modes):
        export_result(folder/"base", project, Path(info["spec"]["source"]), dest, patch, branch,
                      base_executables=info.get("executables", ()), executables=modes)


def export_copies(folder, slots, dest):
    """Write the immutable deliveries to fresh, editable folders named by slot."""
    if not isinstance(slots, list) or not slots or any(not isinstance(s, str) for s in slots):
        raise ValueError("Elegí las propuestas para guardar.")
    names = sorted(_slot(s) for s in slots)
    if len(set(names)) != len(names):
        raise ValueError("Cada propuesta se puede guardar una sola vez por carpeta.")

    base = _manifest(folder/"base")
    info = _info(folder, base)
    spec = info["spec"]
    if spec.get("reviewOnly"):
        raise ValueError("La revisión solo contiene informes.")
    protected = _protected(folder, spec)
    dest = _check_destination(dest, *protected)
    with tempfile.TemporaryDirectory(dir=dest.parent, prefix=".ql-copias-") as tmp:
        assembled = Path(tmp)/"copias"
        assembled.mkdir()
        for slot in names:
            _assemble_copy(folder, slot, info, base, assembled/slot)
        dest = _check_destination(dest, *protected)
        if os.name == "nt":
            # A Windows directory rename fails if the destination exists.
            assembled.rename(dest)
        else:
            # Reserve the name on systems where rename can replace an empty directory.
            dest.mkdir()
            try:
                assembled.rename(dest)
            except OSError:
                try:
                    dest.rmdir()
                except OSError:
                    pass
                raise


def _save_delta(folder, slot, result, files, modes, *, move_files=False):
    # Publish only a complete delta. The delivery directory owns partial writes on interruption.
    delta = result.parent / _slot(slot)
    data = delta / "files"
    data.mkdir(parents=True)
    content_hash = tree_hash(result, modes)
    removed = []
    for row in files:
        name = row["path"]
        if row["status"] == "deleted":
            removed.append(name)
        else:
            (data/name).parent.mkdir(parents=True, exist_ok=True)
            if move_files:
                # A native result and its delta share a private staging directory.
                (result/name).rename(data/name)
            else:
                shutil.copy(result/name, data/name)
    _write(delta/"changes.json", {"removed":removed, "hash":content_hash,
                                  "delta":tree_hash(data), "executables":modes})
    delta.rename(folder/slot)


def _setup(box, spec, folder):
    if spec.get("npm"):
        install_packages(folder, box)
    if spec.get("setup"):
        code, log = box.run("set -e\n" + spec["setup"], timeout=240)
        if code:
            raise RuntimeError("Falló la preparación sin red. Revisá las dependencias de la imagen.\n" + log[-1000:])


def _verify_after_setup(box, spec, base, proposed, base_modes, modes):
    if not (spec.get("setup") or spec.get("npm")):
        return
    old, new = set(base_modes), set(modes)
    changed = {name: [proposed[name].hex(), name in new] if name in proposed else None
               for name in base.keys() | proposed.keys()
               if base.get(name) != proposed.get(name) or (name in old) != (name in new)}
    box.check_edits(changed)


def evaluate(folder, project, info, modes):
    spec = info["spec"]
    checks = []
    verify = project != folder/"base" and (spec.get("setup") or spec.get("npm"))
    if verify and any(spec.get(k) for k in ("tests","hiddenTests","performance")):
        base, delivery = _manifest(folder/"base"), _manifest(project)
    for key, label in (("tests", "Proyecto"), ("hiddenTests", "Pruebas ocultas"), ("performance", "Rendimiento")):
        if not spec.get(key):
            continue
        # Rebuild every suite independently. No processes or writes survive into the next check.
        with Box(info["image"], 2200 if key == "performance" else 850) as box:
            box.put(project, executables=modes)
            _setup(box, spec, folder)
            if verify:
                _verify_after_setup(box, spec, base, delivery, info.get("executables", ()), modes)
            if key == "hiddenTests" and info.get("hiddenHash"):
                hidden_modes = info.get("hiddenExecutables", ())
                if tree_hash(folder/"hidden", hidden_modes) != info["hiddenHash"]:
                    raise ValueError("Cambiaron las pruebas ocultas.")
                if box.run("test ! -e _hidden_eval && test ! -L _hidden_eval")[0]:
                    raise ValueError("La propuesta intentó ocupar la carpeta de pruebas ocultas.")
                box.put(folder/"hidden", hidden=True, executables=hidden_modes)
            command = "set -e\n" + spec[key]
            if key == "performance":
                checks.append(performance_result(lambda: box.timed_run(command)))
                continue
            start = time.monotonic()
            try:
                code, log = box.run(command, timeout=210)
            except TimeoutError as error:
                code, log = -1, str(error)
            elapsed = round((time.monotonic() - start)*1000)
            checks.append(check_result(label, code, log, elapsed, info.get("baseline", {}).get(label)))
    return checks


def _is_skill_markdown(file: Path) -> bool:
    name = file.name.lower()
    if name == "skill.md":
        return True
    # Claude Code slash-command skills live as *.md files inside a commands/ folder.
    return name.endswith(".md") and name != "readme.md" and "commands" in {p.lower() for p in file.parts}


def _skills(candidate, private):
    selected = []
    for raw in candidate.get("skills") or []:
        file = _path(Path(raw))
        if any(file.is_relative_to(root) for root in private):
            raise ValueError("Elegí una skill fuera de las pruebas ocultas y del historial del laboratorio.")
        if not _is_skill_markdown(file) or not _regular(file) or file.stat().st_size > 256000:
            raise ValueError("Solo se admiten instrucciones SKILL.md o comandos .md locales.")
        selected.append(file.read_text(encoding="utf-8-sig"))
    body = "\n\n".join(selected)
    if len(body) > 96000:
        raise ValueError("Las skills superan el límite de 96 000 caracteres. Elegí menos.")
    return body


def _freeze(folder, spec, target):
    if not spec.get("parentId"):
        return snapshot(Path(spec["source"]), target, spec.get("working", False))
    parent = session_dir(folder.parent, spec["parentId"])
    previous_info = _info(parent)
    if Path(previous_info["spec"]["source"]).resolve() != Path(spec["source"]).resolve():
        raise ValueError("No se puede cambiar el proyecto de una propuesta.")
    if previous_info["spec"].get("reviewOnly"):
        raise ValueError("Un informe no contiene una propuesta de código.")
    with _materialized(parent, spec["parentSlot"], previous_info) as (previous, modes):
        shutil.copytree(previous, target)
    manifest = _manifest(target)
    return {"hash": _hash_manifest(manifest, modes), "files": len(manifest),
            "revision": "Propuesta " + spec["parentSlot"], "executables": modes}


def inspect_project(folder, spec):
    session_dir(folder.parent, folder.name, spec)
    # Use exactly the same intake as prepare(). No Docker, repository scripts, secrets or CLI login.
    folder.parent.mkdir(parents=True, exist_ok=True)
    probe = _path(folder.parent) / ("inspect-" + folder.name)
    probe.mkdir()
    try:
        base = probe/"base"
        meta = _freeze(folder, spec, base)
        if spec.get("mode") == "native":
            # The local CLI follows the project itself. No environment or test detection is needed.
            return dict(files=meta["files"], hash=meta["hash"], revision=meta["revision"], level="ready", warnings=[])
        return inspect_tree(base, meta, spec.get("reviewOnly", False))[0]
    finally:
        shutil.rmtree(probe)


def _validate_scope(spec):
    steps = spec.get("maxSteps", 60)
    if type(steps) is not int or not 1 <= steps <= 240:
        raise ValueError("Elegí entre 1 y 240 pasos por propuesta.")
    mode = spec.get("mode", "controlled")
    if mode not in ("native", "controlled", "session") or (mode == "session" and any(
            item["provider"] != "Codex" for item in spec["candidates"])):
        raise ValueError("La modalidad de sesión aislada requiere propuestas de Codex.")
    if mode == "native" and any(
            spec.get(key) for key in ("tests", "hiddenTests", "hiddenDir", "performance", "preview", "setup", "npm")):
        raise ValueError("Volvé a guardar la prueba en Mi proyecto para usar copias locales sin comandos automáticos.")
    if type(spec.get("reviewOnly", False)) is not bool or spec.get("reviewOnly") and any(
            spec.get(key) for key in ("tests", "hiddenTests", "hiddenDir", "performance", "preview", "setup", "npm")):
        raise ValueError("La revisión de solo lectura admite informes, sin verificaciones de cambios.")
    if spec.get("hiddenTests") and not spec.get("hiddenDir"):
        raise ValueError("Elegí la carpeta y el comando de las pruebas ocultas.")
    if spec.get("hiddenTests") and not re.search(r"""(?:^|[\s='"])(?:\./|/lab/)?_hidden_eval(?=$|[/\s'"])""", spec["hiddenTests"]):
        raise ValueError("El comando se ejecuta desde /lab. Indicá la carpeta _hidden_eval o una prueba dentro de ella.")


def prepare(folder, spec, binaries, *, message=None):
    session_dir(folder.parent, folder.name, spec)
    native = spec.get("mode", "controlled") == "native"
    if "timeout" not in spec:
        spec = {**spec, "timeout": 0}
    timeout = spec["timeout"]
    if type(timeout) is not int or not (timeout == 0 or 30 <= timeout <= 7200):
        raise ValueError("Elegí Ilimitado o un tiempo entre 30 y 7200 segundos por modelo.")
    if not (1 <= len(spec["candidates"]) and
            1 <= spec.get("port", 3000) <= 65535 and spec["prompt"].strip()):
        raise ValueError("Revisá los competidores, la consigna, el puerto y el tiempo.")
    rounds = spec.get("rounds", 1)
    if type(rounds) is not int or not 1 <= rounds * len(spec["candidates"]) <= _MAX_SLOT_NUMBER:
        raise ValueError("Revisá la cantidad de rondas y el total de copias.")
    parallelism = spec.get("parallelism", 1)
    if type(parallelism) is not int or not 0 <= parallelism <= _MAX_SLOT_NUMBER:
        raise ValueError("Revisá la cantidad de ejecuciones simultáneas.")
    has_rules = bool(spec.get("commonRules") or spec.get("projectRules"))
    if message is None and not has_rules:
        message = spec["prompt"]  # Requests from older versions have no rules.
    if (not isinstance(message, str) or not message.endswith(spec["prompt"])
            or (message != spec["prompt"]) != has_rules or re.search(r"[\0\ud800-\udfff]", message)):
        raise ValueError("El mensaje de la prueba está incompleto o contiene caracteres inválidos. Revisá las reglas y la consigna.")
    _validate_scope(spec)
    image = "" if native else image_id(spec["image"])
    skills = []
    protected = _protected(folder, spec)
    private = [folder.parent.resolve()]
    if spec.get("hiddenDir"):
        private.append(Path(spec["hiddenDir"]).resolve())
    probed = set()
    if native:
        from .lab_native import preflight_native
    for candidate in spec["candidates"]:
        provider = candidate["provider"]
        if native:
            preflight_native(candidate, binaries.get(provider), protected=protected)
        else:
            preflight(candidate, binaries.get(provider), protected=protected, probe=provider not in probed)
        probed.add(provider)
        skills.append(_skills(candidate, private))
    folder.parent.mkdir(parents=True, exist_ok=True)
    _path(folder.parent)
    folder.mkdir()
    try:
        # Durable before copying a single source file. A killed worker can still be found and discarded.
        _write(folder/"experiment.json", {"id":folder.name, "spec":spec, "status":"En curso",
                                          "created":datetime.now(timezone.utc).isoformat()})
        meta = _freeze(folder, spec, folder/"base")
        if spec.get("inspectedHash") and spec["inspectedHash"] != meta["hash"]:
            raise ValueError("El proyecto cambió desde la inspección. Volvé a analizar la copia antes de ejecutar.")
        context = "" if native else inspect_tree(folder/"base", meta, spec.get("reviewOnly", False))[1]
        if spec.get("hiddenDir") and spec.get("hiddenTests"):
            hidden = snapshot(Path(spec["hiddenDir"]), folder/"hidden", True)
            if not hidden["files"]:
                raise ValueError("La carpeta de pruebas ocultas está vacía.")
            meta["hiddenHash"] = hidden["hash"]
            meta["hiddenExecutables"] = hidden["executables"]
        # Keep the editable spec in experiment.json. All attempts consume the same frozen user message.
        worker_spec = {k: v for k, v in spec.items() if k not in ("commonRules", "projectRules")}
        worker_spec["prompt"] = message
        info = dict(meta, spec=worker_spec, image=image, skills=skills, context=context)
        if native:
            info["baseline"] = {}
            _write(folder/"manifest.json", info)
            public = {key: value for key, value in meta.items() if key not in ("executables", "hiddenExecutables")}
            return dict(public, original={"slot": "Original", "checks": []})
        if spec.get("npm"):
            stage_packages(folder)
        original = evaluate(folder, folder/"base", info, meta["executables"])
        for check in original:
            if check["status"] == "error" or (check["status"] == "unverified" and
                    (not check.get("total") or check.get("skipped") == check["total"])):
                raise ValueError(f"No se pudo verificar la base ({check['name']}). {check['reason']} "
                                 "Revisá la configuración o desactivá esa verificación para comparar manualmente.")
        if not original or spec.get("preview"):
            # Each baseline check already validates the image, transfer and setup in its own box.
            with Box(image, 600) as box:
                box.put(folder/"base", executables=meta["executables"])
                _setup(box, spec, folder)
                if spec.get("reviewOnly"):
                    box.restrict_to_review()
                if spec.get("preview"):
                    from .lab_preview import check_preview
                    check_preview(box, spec["preview"], spec.get("port", 3000))
        # Case identities stay in the private manifest. Agents only receive their own fresh project.
        info["baseline"] = {c["name"]: {"total": c["total"], "cases": c.pop("cases", {})} for c in original}
        _write(folder/"manifest.json", info)
        public = {key:value for key,value in meta.items() if key not in ("executables", "hiddenExecutables")}
        return dict(public, original={"slot":"Original", "checks":original})
    except BaseException:
        shutil.rmtree(folder)
        raise


def _clean_delivery(base, prepared, result, base_modes, prepared_modes, result_modes, review):
    """Rebase actual edits on the clean snapshot, excluding files left unchanged by the agent."""
    before = _manifest(prepared)
    after = _manifest(result)
    pre_x, post_x = set(prepared_modes), set(result_modes)
    edits = {name for name in before.keys() | after.keys()
             if before.get(name) != after.get(name) or (name in pre_x) != (name in post_x)}
    if review and edits:
        raise ValueError("La revisión modificó archivos. Se descartó la entrega.")
    target = result.parent/"clean"
    target.mkdir()
    # Never write through a project path: both inputs are validated private trees.
    original = _manifest(base)
    base_x = set(base_modes)
    if any(before.get(name) != original.get(name) or (name in pre_x) != (name in base_x) for name in edits):
        raise ValueError("La preparación y la propuesta modificaron el mismo archivo. "
                         "Se descartó la entrega para evitar mezclar esos cambios.")
    modes = (base_x - edits) | (post_x & edits)
    for name in (original.keys() - edits) | (after.keys() & edits):
        (target/name).parent.mkdir(exist_ok=True, parents=True)
        source = result if name in edits else base
        with (source/name).open("rb") as src, (target/name).open("xb") as out:
            shutil.copyfileobj(src, out)
    return target, sorted(modes)


def attempt(folder, slot, index, binary, progress, quota=lambda _:None, *, usage=None, conversation=None):
    info = _info(folder)
    spec = info["spec"]
    _slot(slot)
    if not 0 <= index < len(spec["candidates"]) or (folder/slot).exists():
        raise ValueError("La propuesta ya existe o el competidor no está disponible.")
    _validate_scope(spec)
    review = spec.get("reviewOnly", False)
    candidate = spec["candidates"][index]
    protected = _protected(folder, spec)
    prompt = spec["prompt"]
    if info["skills"][index]:
        prompt += "\n\nSelected workflow instructions:\n" + info["skills"][index]
    with tempfile.TemporaryDirectory(dir=folder, prefix="delivery-") as tmp:
        result = Path(tmp)/"files"
        base_modes = info.get("executables", ())
        if spec.get("mode", "controlled") == "native":
            from .lab_native import run_native_attempt
            metrics, modes = run_native_attempt(
                folder, candidate, binary, info, result, progress, quota, usage=usage, conversation=conversation,
            )
            files = tree_diff(folder/"base", result, base_executables=base_modes, executables=modes)
            _save_delta(folder, slot, result, files, modes, move_files=True)
            skill_text = info["skills"][index]
            skill_hash = hashlib.sha256(skill_text.encode()).hexdigest() if skill_text else ""
            return dict(slot=slot, candidate=candidate, checks=[], files=files, skillsHash=skill_hash, **metrics)
        lifetime = spec["timeout"] + 710 if spec["timeout"] else None
        with Box(info["image"], lifetime) as box:
            base_modes = info.get("executables", ())
            box.put(folder/"base", executables=base_modes)
            _setup(box, spec, folder)
            if review:
                box.restrict_to_review()
            # Setup may seed fixtures, overwrite tracked files or remove them. The pre-agent
            # tree is a private reference; it is never used as a new project baseline.
            prepared = Path(tmp)/"prepared" if spec.get("setup") or spec.get("npm") else folder/"base"
            prepared_modes = box.get(prepared) if prepared != folder/"base" else base_modes
            # One disposable profile per proposal; never resume a user's CLI session.
            with _profile() as profile:
                quota("before")
                try:
                    billing = []

                    def answer(text, seconds):
                        return provider_answer(candidate, binary, text, seconds, profile=profile, protected=protected, billing=billing)

                    options = dict(usage=usage, context=info.get("context",""), review=review,
                                   max_steps=spec.get("maxSteps",60))
                    if spec.get("mode") == "session":
                        from .lab_session import run_session
                        metrics = run_session(box, prompt, spec["timeout"], candidate, binary, progress,
                                              profile=profile, protected=protected, scratch=Path(tmp), **options)
                    else:
                        metrics = solve(box, prompt, spec["timeout"], answer, progress, **options)
                        if metrics["tokens"] is not None and len(billing) == metrics["calls"]:
                            metrics["billing"] = billing
                finally:
                    quota("after")
            modes = box.get(result)
        if prepared != folder/"base" or review:
            result, modes = _clean_delivery(folder/"base", prepared, result, base_modes, prepared_modes, modes, review)
        files = tree_diff(folder/"base", result, base_executables=base_modes, executables=modes)
        _save_delta(folder, slot, result, files, modes)
        if any(spec.get(key) for key in ("tests","hiddenTests","performance")):
            progress("Evaluando la entrega en copias nuevas")
        try:
            checks = evaluate(folder, result, info, modes)
        except (ValueError, RuntimeError, TimeoutError) as exc:
            checks = [dict(name="Evaluación incompleta", passed=False, status="error", reason="Revisá el entorno de verificación.", log=str(exc), durationMs=0)]
        skill_text = info["skills"][index]
        skill_hash = hashlib.sha256(skill_text.encode()).hexdigest() if skill_text else ""
        return dict(slot=slot, candidate=candidate, checks=checks, files=files, skillsHash=skill_hash, **metrics)


@contextmanager
def _preview_box(folder, slot):
    base = _manifest(folder/"base")
    info = _info(folder, base)
    spec = info["spec"]
    if not spec.get("preview"):
        raise ValueError("La vista previa no tiene un comando configurado.")
    # A cancelled preview may kill this worker without running finally blocks.
    # Stream the frozen base and its overlay directly into the disposable container.
    files, modes, expected = _delivery_files(folder, slot, info, base)
    with Box(info["image"], 3600) as box:
        box.put_files(files.items(), executables=modes, expected=expected)
        _setup(box, spec, folder)
        _verify_after_setup(box, spec, base, expected, info.get("executables", ()), modes)
        yield box, spec


@contextmanager
def launch(folder, slot):
    from .lab_preview import preview
    with _preview_box(folder, slot) as (box, spec):
        with preview(box, spec["preview"], spec["port"]) as url:
            yield url


def capture(folder, slot, viewport):
    from .lab_preview import capture as screenshot
    with _preview_box(folder, slot) as (box, spec):
        return screenshot(box, spec["preview"], spec["port"], viewport)
