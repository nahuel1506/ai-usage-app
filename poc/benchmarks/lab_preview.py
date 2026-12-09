"""Session-scoped loopback preview and offline screenshots. No published Docker ports."""
from __future__ import annotations

from contextlib import closing, contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import re
import secrets
import struct
import subprocess
import threading
from urllib.parse import unquote
import zlib

from .lab_box import DOCKER, ENV, HIDDEN, Box, invoke

_MAX_INPUT = 2 * 1024 * 1024
_MAX_OUTPUT = 12 * 1024 * 1024
_MAX_HEADER = 16 * 1024
_CSP = (
    "default-src 'self'; base-uri 'none'; object-src 'none'; frame-src 'none'; frame-ancestors 'none'; "
    "form-action 'self'; connect-src 'self'; worker-src 'none'; script-src 'self' 'unsafe-inline'; "
    "style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self' data:; "
    "sandbox allow-scripts allow-same-origin allow-forms"
)

# All snippets run inside the box. Only the first receives the configured command.
_START = """
import socket, subprocess, sys, time
port = int(sys.argv[1])
with open("/dev/null", "rb+") as null:
    app = subprocess.Popen(["/bin/sh", "-c", sys.stdin.read()], stdin=null, stdout=null,
                           stderr=null, start_new_session=True)
for _ in range(400):
    if app.poll() is not None:
        sys.exit(1)
    try:
        with socket.create_connection(("127.0.0.1", port), timeout=.2):
            print(app.pid)
            sys.exit(0)
    except OSError:
        time.sleep(.1)
sys.exit(2)
"""
_STOP = """
import os, signal, sys, time
for sig in (signal.SIGTERM, signal.SIGKILL):
    try:
        os.killpg(int(sys.argv[1]), sig)
        time.sleep(.1)
    except ProcessLookupError:
        break
"""
_VIEWPORTS = ((1440, 900), (768, 1024), (390, 844))
_MAX_PNG = 8 * 1024 * 1024
_CAPTURE = """
import os, subprocess, sys, tempfile
from pathlib import Path
port, width, height, limit = sys.argv[1:]
names = ("firefox-esr", "firefox", "chromium", "chromium-browser", "google-chrome")
browser = next((path for name in names for root in ("/usr/bin", "/usr/local/bin")
                if os.access(path := root + "/" + name, os.X_OK)), None)
if not browser:
    sys.exit(78)
url = "http://127.0.0.1:" + port + "/"
size = width + "," + height
with tempfile.TemporaryDirectory(dir="/tmp") as work:
    target = Path(work) / "screenshot.png"
    profile = Path(work) / "profile"
    profile.mkdir()
    if "firefox" in browser:
        args = ["--headless", "--no-remote", "--profile", str(profile),
                "--window-size", size, "--screenshot"]
    else:
        args = ["--headless", "--disable-background-networking", "--no-first-run", "--disable-sync",
                "--disable-dev-shm-usage", "--force-device-scale-factor=1", "--user-data-dir=" + str(profile),
                "--window-size=" + size, "--virtual-time-budget=2000", "--screenshot"]
    subprocess.run([browser, *args, url], cwd=work, stdin=subprocess.DEVNULL,
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=35, check=True)
    with target.open("rb") as stream:
        sys.stdout.buffer.write(stream.read(int(limit) + 1))
"""
_FORWARD = r"""
import http.client, json, sys
request = sys.stdin.buffer
out = sys.stdout.buffer
keep = {"content-type", "content-range", "accept-ranges", "location", "content-disposition"}
for frame in iter(request.readline, b""):
    method, path, headers, length = json.loads(frame)
    conn = http.client.HTTPConnection("127.0.0.1", int(sys.argv[1]), timeout=12)
    try:
        conn.request(method, path, request.read(length), headers)
        response = conn.getresponse()
        meta = {key.lower(): val for key, val in response.getheaders() if key.lower() in keep}
        body = response.read(int(sys.argv[2]) + 1)
        out.write(json.dumps([response.status, meta, len(body)]).encode() + b"\n")
        out.write(body)
        out.flush()
    finally:
        conn.close()
"""


def _local_path(path: str) -> bool:
    value = unquote(path)
    return (value.startswith("/") and not value.startswith("//") and "\\" not in value
            and not re.search(r"[\x00-\x1f\x7f]", value) and len(path) <= 8192)


class _Bridges:
    """Reuse a small number of framed stdio channels exclusively within this one preview."""
    def __init__(self, box, port):
        self.args = [DOCKER, "exec", "-i", box.name, "python3", "-I", "-c", _FORWARD, str(port), str(_MAX_OUTPUT)]
        self.lock = threading.Lock()
        self.live = set()
        self.idle = []
        self.closed = False

    @staticmethod
    def _stop(proc):
        if proc.poll() is None:
            proc.kill()
        proc.wait(timeout=3)
        proc.stdin.close()
        proc.stdout.close()

    @contextmanager
    def channel(self):
        # Only the server's bounded request threads can acquire a channel. No replay of failed POSTs.
        with self.lock:
            if self.closed:
                raise OSError("Preview closed")
            proc = self.idle.pop() if self.idle else subprocess.Popen(
                self.args, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                stderr=subprocess.DEVNULL, env=ENV, creationflags=HIDDEN, shell=False)
            self.live.add(proc)
        deadline = threading.Timer(18, proc.kill)
        deadline.daemon = True
        deadline.start()
        ok = False
        try:
            yield proc
            ok = True
        finally:
            deadline.cancel()
            with self.lock:
                reuse = ok and not self.closed and proc.poll() is None
                if reuse:
                    self.idle.append(proc)
                else:
                    self.live.discard(proc)
            if not reuse:
                self._stop(proc)

    def close(self):
        with self.lock:
            self.closed = True
            idle = self.idle
            self.idle = []
            active = self.live.difference(idle)
            self.live.clear()
        for proc in active:
            proc.kill()  # unblock pending I/O; the owning request closes its streams
        for proc in idle:
            self._stop(proc)


def _fetch(channel, method: str, path: str, headers: dict, body: bytes) -> tuple[int, dict, bytes]:
    channel.stdin.write(json.dumps([method, path, headers, len(body)]).encode() + b"\n")
    channel.stdin.write(body)
    channel.stdin.flush()
    raw = channel.stdout.readline(_MAX_HEADER)
    if not raw.endswith(b"\n"):
        raise ValueError("Invalid preview response header.")
    status, meta, length = json.loads(raw)
    if type(length) is not int or not 0 <= length <= _MAX_OUTPUT:
        raise ValueError("Invalid preview response size.")
    body = channel.stdout.read(length)
    if len(body) != length:
        raise ValueError("Truncated preview response.")
    # Even the bridge output is untrusted. Never replay arbitrary response headers from a proposal.
    if (type(status) is not int or not 200 <= status <= 599 or not isinstance(meta, dict)
            or any(not isinstance(v, str) or not re.fullmatch(r"[\x20-\x7e]*", v) for v in meta.values())
            or "attachment" in meta.get("content-disposition", "").lower()):
        raise ValueError("Invalid preview headers.")
    response = {k: v for k, v in meta.items() if k in {"content-type", "content-range", "accept-ranges"}}
    if 300 <= status < 400 and status != 304:
        if status not in (301, 302, 303, 307, 308) or not _local_path(meta.get("location", "")):
            raise ValueError("Blocked redirect.")
        response["Location"] = meta["location"]
    return status, response, body


class _Server(ThreadingHTTPServer):
    allow_reuse_address = False
    request_queue_size = 16

    def __init__(self, box: Box, port: int):
        self.bridges = _Bridges(box, port)
        self.bootstrap = "/__quotalab/" + secrets.token_urlsafe(32)
        self.cookie = f"ql_{secrets.token_hex(16)}={secrets.token_urlsafe(32)}"
        self.slots = threading.BoundedSemaphore(8)
        super().__init__(("127.0.0.1", 0), _Handler)
        self.host = f"127.0.0.1:{self.server_port}"
        self.origin = f"http://{self.host}"

    def process_request(self, request, client_address):
        if not self.slots.acquire(timeout=.3):
            self.shutdown_request(request)
            return
        request.settimeout(15)
        super().process_request(request, client_address)

    def process_request_thread(self, request, client_address):
        try:
            super().process_request_thread(request, client_address)
        finally:
            self.slots.release()

    def handle_error(self, request, client_address):
        # Never log a browser's launch URL, cookies or user input.
        pass


class _Handler(BaseHTTPRequestHandler):
    server: _Server

    def log_message(self, *args):
        pass

    def _reply(self, status: int, headers=None, body: bytes = b""):
        self.send_response_only(status)
        self.send_header("Content-Security-Policy", _CSP)
        self.send_header("Referrer-Policy", "no-referrer")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("X-Frame-Options", "DENY")
        self.send_header("X-DNS-Prefetch-Control", "off")
        self.send_header("Cross-Origin-Opener-Policy", "same-origin")
        self.send_header("Cross-Origin-Resource-Policy", "same-origin")
        self.send_header("Permissions-Policy", "camera=(), microphone=(), geolocation=(), usb=(), display-capture=(), payment=()")
        for key, val in (headers or {}).items():
            self.send_header(key, val)
        static = status == 200 and self.command == "GET" and re.search(
            r"\.(js|mjs|css|png|webp|svg|jpg|jpeg|gif|ico|woff2?|ttf)(?:\?|$)", self.path, re.I)
        self.send_header("Cache-Control", "private, max-age=60" if static else "no-store")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Connection", "close")
        self.end_headers()
        if self.command != "HEAD":
            self.wfile.write(body)

    def _serve(self):
        srv, h = self.server, self.headers
        safe_method = self.command in ("GET", "HEAD")
        if (h.get_all("Host") != [srv.host] or not _local_path(self.path)
                or h.get_all("Origin", []) not in ([], [srv.origin]) or (not safe_method and "Origin" not in h)
                or h.get_all("Sec-Fetch-Site", []) not in ([], ["same-origin"], ["none"])
                or h.get("Sec-Fetch-Dest") == "serviceworker" or "Service-Worker" in h
                or "Transfer-Encoding" in h or "Upgrade" in h or len(h.get_all("Content-Length", [])) > 1):
            return self._reply(403)
        if self.command == "GET" and self.path == srv.bootstrap:
            return self._reply(303, {"Location": "/", "Set-Cookie": srv.cookie + "; Path=/; HttpOnly; SameSite=Strict"})
        if srv.cookie not in (part.strip() for part in h.get("Cookie", "").split(";")):
            return self._reply(403)
        length = h.get("Content-Length", "0")
        if not re.fullmatch(r"[0-9]{1,9}", length) or int(length) > _MAX_INPUT:
            return self._reply(413)
        data = self.rfile.read(int(length))
        if len(data) != int(length):
            return self._reply(400)
        forwarded = {k: h[k] for k in ("Accept", "Accept-Language", "Content-Type", "Range") if k in h}
        try:
            with srv.bridges.channel() as channel:
                response = _fetch(channel, self.command, self.path, forwarded, data)
        except (OSError, ValueError, TypeError, RecursionError):
            return self._reply(502, {"Content-Type": "text/plain; charset=utf-8"},
                               "La app no respondió o la vista previa bloqueó la respuesta.".encode())
        return self._reply(*response)

    do_GET = do_HEAD = do_POST = do_PUT = do_PATCH = do_DELETE = do_OPTIONS = _serve


@contextmanager
def _application(box: Box, command: str, port: int):
    if type(port) is not int or not 1 <= port <= 65535 or not command.strip():
        raise ValueError("Indicá el comando y el puerto de la aplicación.")
    code, output, _ = invoke(["exec", "-i", box.name, "python3", "-I", "-c", _START, str(port)],
                             data=command.encode(), timeout=50, limit=32)
    if code or not re.fullmatch(rb"[1-9][0-9]{0,8}", output.strip()):
        raise RuntimeError("La app no abrió el puerto solicitado. Revisá el inicio y las dependencias de la imagen.")
    try:
        yield
    finally:
        try:
            invoke(["exec", box.name, "python3", "-I", "-c", _STOP, str(int(output))], timeout=4)
        except OSError:
            pass  # The caller also tears down the entire disposable Box.


def check_preview(box: Box, command: str, port: int):
    """Probe the same offline bridge as the browser, without a host listener."""
    try:
        # One channel bounds the entire redirect chain with a single deadline.
        with _application(box, command, port), closing(_Bridges(box, port)) as bridges, bridges.channel() as channel:
            path, visited = "/", set()
            while True:
                if path in visited or len(visited) > 5:
                    raise RuntimeError("La aplicación repite una dirección o supera las cinco redirecciones.")
                visited.add(path)
                status, headers, _ = _fetch(channel, "GET", path, {}, b"")
                if 200 <= status < 300:
                    return
                if "Location" not in headers:
                    raise RuntimeError(f"La página inicial respondió con HTTP {status}.")
                # _fetch accepts only local redirects. A browser never sends the fragment.
                path = headers["Location"].partition("#")[0]
    except (RuntimeError, OSError, ValueError, TypeError, subprocess.TimeoutExpired) as error:
        reason = str(error) if type(error) is RuntimeError else (
            "La página no respondió o devolvió una descarga o redirección no permitida.")
        raise ValueError(f"No se pudo abrir la vista previa de la versión original. {reason} "
                         "Revisá el comando y el puerto, o desactivá la vista previa.") from error


@contextmanager
def preview(box: Box, command: str, port: int):
    """Expose one live preview until this context exits. The caller owns and disposes the Box."""
    with _application(box, command, port), _Server(box, port) as server:
        thread = threading.Thread(target=server.serve_forever, args=(.1,), daemon=True)
        thread.start()
        try:
            yield server.origin + server.bootstrap
        finally:
            server.shutdown()
            thread.join()
            server.bridges.close()


def _screen_png(data: bytes, width: int, height: int) -> bytes:
    """Keep only fixed-size RGB(A) pixels. Never pass container metadata or extra frames to WPF."""
    invalid = ValueError("La imagen recibida no corresponde al tamaño de captura solicitado.")
    if len(data) > _MAX_PNG or not data.startswith(b"\x89PNG\r\n\x1a\n"):
        raise invalid
    out = bytearray(data[:8])
    compressed = bytearray()
    pos = 8
    channels = 0
    for _ in range(4096):
        if pos + 12 > len(data):
            raise invalid
        length, kind = struct.unpack_from(">I4s", data, pos)
        end = pos + 12 + length
        if end > len(data) or zlib.crc32(data[pos+4:end-4]) != struct.unpack_from(">I", data, end-4)[0]:
            raise invalid
        payload = data[pos+8:end-4]
        if pos == 8:
            if (kind != b"IHDR" or len(payload) != 13 or payload[:9] != struct.pack(">IIB", width, height, 8)
                    or payload[9] not in (2, 6) or payload[10:] != bytes(3)):
                raise invalid
            channels = 3 if payload[9] == 2 else 4
        elif kind == b"IDAT":
            compressed.extend(payload)
        elif kind == b"IEND":
            if length or end != len(data):
                raise invalid
            out.extend(data[pos:end])
            break
        elif not kind[0] & 32:  # Unknown critical chunk.
            raise invalid
        if kind in (b"IHDR", b"IDAT"):
            out.extend(data[pos:end])
        pos = end
    else:
        raise invalid
    stride = 1 + channels * width
    decoder = zlib.decompressobj()
    try:
        rows = decoder.decompress(compressed, stride * height + 1)
    except zlib.error:
        raise invalid from None
    if (not decoder.eof or decoder.unused_data or len(rows) != stride * height
            or any(method > 4 for method in rows[::stride])):
        raise invalid
    return bytes(out)


def capture(box: Box, command: str, port: int, viewport: int) -> bytes | None:
    """A browser in this disposable box can only reach this box's loopback."""
    if type(viewport) is not int or not 0 <= viewport < len(_VIEWPORTS):
        raise ValueError("Tamaño de captura desconocido.")
    width, height = _VIEWPORTS[viewport]
    with _application(box, command, port):
        code, data, _ = invoke(["exec", box.name, "python3", "-I", "-c", _CAPTURE,
                                str(port), str(width), str(height), str(_MAX_PNG)], timeout=45, limit=_MAX_PNG)
        if code == 78:
            return None
        if code:
            raise RuntimeError("El navegador de la imagen no pudo generar la captura con el aislamiento activo.")
        return _screen_png(data, width, height)
