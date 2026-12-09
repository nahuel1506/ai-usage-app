"""Private, single-operation NDJSON worker for the desktop Laboratory."""
import base64
import json
from pathlib import Path
import sys

if __name__ == "__main__":
    sys.path.insert(0, str(Path(__file__).resolve().parent))

from benchmarks import lab_box
from benchmarks.lab_run import prepare, attempt, export, export_copies, launch, capture, session_dir, inspect_project


def send(**message):
    print(json.dumps(message, ensure_ascii=True, allow_nan=False), flush=True)


def measure(phase):
    send(quota=phase)
    if sys.stdin.readline().strip() != "ok":
        raise RuntimeError("Se canceló la medición.")


def main():
    request = json.loads(sys.stdin.readline())
    op = request["action"]
    lab_box.on_container = lambda name, host: send(container=name, dockerHost=host)
    if op == "preflight":
        with lab_box.Box(lab_box.image_id(request["image"]), 90):
            pass
        send(value=True)
        return
    folder = session_dir(Path(request["root"]), request["id"], request.get("spec"))
    if op == "inspect":
        send(value=inspect_project(folder, request["spec"]))
    elif op == "prepare":
        send(value=prepare(folder, request["spec"], request["binaries"]))
    elif op == "attempt":
        send(value=attempt(folder, request["slot"], request["index"], request["binary"],
                           lambda text: send(progress=text), measure, usage=lambda sample: send(usage=sample)))
    elif op == "export":
        export(folder, request["slot"], Path(request["dest"]), request["patch"], request.get("branch", False))
        send(value=True)
    elif op == "export-copies":
        export_copies(folder, request["slots"], Path(request["dest"]))
        send(value=True)
    elif op == "preview":
        with launch(folder, request["slot"]) as url:
            send(value=url)
            sys.stdin.readline()
    elif op == "capture":
        png = capture(folder, request["slot"], request["viewport"])
        send(value=base64.b64encode(png).decode("ascii") if png is not None else None)
    else:
        raise ValueError("Operación de laboratorio desconocida.")


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        import subprocess
        message = ("Se agotó el tiempo de espera del proveedor." if isinstance(error, subprocess.TimeoutExpired)
                   else str(error)[:1500] or "Falló el experimento aislado.")
        send(error=message)
        sys.exit(1)
