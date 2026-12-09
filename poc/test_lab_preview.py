"""The host browser talks to a loopback-only server, never to a published container port."""
from contextlib import contextmanager
import base64
import http.client
import io
import tarfile
import json
import os
import struct
import subprocess
from pathlib import Path
import sys
import tempfile
import time
import unittest
from urllib.parse import urlsplit
from unittest.mock import patch
import zlib

sys.path.insert(0, str(Path(__file__).resolve().parent))
from benchmarks.lab_box import Box, image_id
from benchmarks.lab_preview import capture, check_preview, preview
from benchmarks.lab_snapshot import tree_hash
from benchmarks.lab_run import _preview_box


_FIXTURE = """
from http.server import HTTPServer, BaseHTTPRequestHandler
import sys
class Test(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path == "/" and len(sys.argv) > 1:
            self.path = sys.argv[1]
        self.send_response(404 if self.path == "/missing" else 302 if self.path.startswith("/redirect") else 200)
        self.send_header("Content-Type", "text/html; charset=utf-8")
        self.send_header("Set-Cookie", "attack=sent")
        self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Refresh", "0;url=https://example.invalid")
        if self.path == "/redirect":
            self.send_header("Location", "https://example.invalid")
        if self.path == "/redirect-local":
            self.send_header("Location", "/safe")
        if self.path == "/redirect-escaped":
            self.send_header("Location", "/%2fexample.invalid")
        if self.path == "/redirect-loop":
            self.send_header("Location", "/")
        if self.path == "/redirect-missing":
            self.send_header("Location", "/missing")
        if self.path.startswith("/redirect-chain/"):
            n = int(self.path.rsplit("/", 1)[-1])
            self.send_header("Location", "/redirect-chain/" + str(n - 1) if n else "/safe")
        if self.path == "/download":
            self.send_header("Content-Disposition", "attachment")
        self.end_headers()
        self.wfile.write((self.path + " " + str(self.headers.get("Cookie"))).encode())
    def do_POST(self):
        self.send_response(200)
        self.end_headers()
        self.wfile.write(self.rfile.read(int(self.headers["Content-Length"])))
HTTPServer(("127.0.0.1", 8020), Test).serve_forever()
"""


def request(url, method="GET", path="/", body=None, **headers):
    parts = urlsplit(url)
    conn = http.client.HTTPConnection(parts.hostname, parts.port, timeout=15)
    try:
        conn.request(method, path, body, headers)
        response = conn.getresponse()
        return response.status, {k.lower(): v for k, v in response.getheaders()}, response.read()
    finally:
        conn.close()


@contextmanager
def fake_box():
    # Startup and shutdown are the only expected calls for an unauthenticated request.
    with patch("benchmarks.lab_preview.invoke", return_value=(0, b"123", b"")) as invoke:
        with preview(Box("sha256:" + "1" * 64, 60), "run", 3000) as url:
            invoke.reset_mock()
            yield url, invoke


def login(url):
    status, headers, _ = request(url, path=urlsplit(url).path)
    assert status == 303 and headers["location"] == "/"
    cookie = headers["set-cookie"]
    assert "HttpOnly" in cookie and "SameSite=Strict" in cookie
    return cookie.partition(";")[0]


def screenshot(width=390, height=844, extra_rows=0):
    def chunk(kind, payload):
        return struct.pack(">I", len(payload)) + kind + payload + struct.pack(">I", zlib.crc32(kind + payload))
    pixels = (b"\0" + b"\xf2\x05\x0c" * width) * (height + extra_rows)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
            + chunk(b"tEXt", b"internal\0private metadata") + chunk(b"IDAT", zlib.compress(pixels)) + chunk(b"IEND", b""))


class CaptureTests(unittest.TestCase):
    def test_preview_of_saved_delta_requires_no_temporary_checkout_even_during_copy(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            base, files, expected = folder/"base", folder/"A"/"files", folder/"expected"
            for root in (base, files, expected):
                root.mkdir(parents=True)
            (base/"deleted").write_bytes(b"remove")
            (base/"changed").write_bytes(b"v1")
            for root in (base, expected):
                (root/"keep").write_bytes(b"same")
            for root in (files, expected):
                (root/"changed").write_bytes(b"v2")
                (root/"added").write_bytes(b"new")
            changes = dict(hash=tree_hash(expected, ["added"]), delta=tree_hash(files),
                           removed=["deleted"], executables=["added"])
            (folder/"A"/"changes.json").write_text(json.dumps(changes))
            manifest = dict(image="sha256:" + "1" * 64, hash=tree_hash(base), spec=dict(preview="serve"))
            (folder/"manifest.json").write_text(json.dumps(manifest))
            box = Box(manifest["image"], 60)
            with patch.object(Box, "__enter__", return_value=box), patch.object(Box, "__exit__", return_value=False), \
                    patch("benchmarks.lab_box.checked") as send, \
                    patch("benchmarks.lab_run.tempfile.TemporaryDirectory", side_effect=AssertionError("disk copy")):
                with _preview_box(folder, "A"):
                    data = send.call_args.kwargs["data"]
                    with tarfile.open(fileobj=io.BytesIO(data)) as tar:
                        self.assertEqual(set(tar.getnames()), {"keep", "changed", "added"})
                        self.assertEqual(tar.extractfile("changed").read(), b"v2")
                        self.assertEqual(tar.getmember("added").mode, 0o755)
                send.reset_mock()
                def change_before_transfer(*args):
                    (files/"added").write_bytes(b"tampered")
                    return box
                with patch.object(Box, "__enter__", side_effect=change_before_transfer):
                    with self.assertRaises(ValueError), _preview_box(folder, "A"):
                        pass
                send.assert_not_called()
                (files/"added").write_bytes(b"tampered")
                with self.assertRaises(ValueError), _preview_box(folder, "A"):
                    pass
                send.assert_not_called()
            self.assertEqual(tree_hash(base), manifest["hash"])
            self.assertFalse(list(folder.glob("rebuild-*")))

    def test_capture_never_opens_a_host_server_and_only_returns_validated_image_data(self):
        box = Box("sha256:" + "1" * 64, 60)
        replies = [(0, b"123", b""), (0, screenshot(), b""), (0, b"", b"")]
        with patch("benchmarks.lab_preview.invoke", side_effect=replies) as docker, \
                patch("socket.socket.bind", side_effect=AssertionError("host listener")):
            png = capture(box, "demo command", 8020, 2)
        self.assertEqual(struct.unpack(">II", png[16:24]), (390, 844))
        self.assertNotIn(b"private metadata", png)
        for call in docker.call_args_list:
            args = call.args[0]
            self.assertEqual(args[0], "exec")
            self.assertIn(box.name, args)
            self.assertNotIn("demo command", args)
            self.assertNotIn("--no-sandbox", " ".join(args))
            self.assertNotIn("--remote-debugging", " ".join(args))

    def test_rejects_malformed_or_excessive_capture_before_display(self):
        image = screenshot()
        invalid = [b"", b"<html>not an image</html>", image[:-1], image + b"hidden", screenshot(391),
                   screenshot(extra_rows=1), image[:-6] + b"invalid", screenshot(1, 1)]
        for data in invalid:
            replies = [(0, b"123", b""), (0, data, b""), (0, b"", b"")]
            with self.subTest(length=len(data)), patch("benchmarks.lab_preview.invoke", side_effect=replies):
                with self.assertRaises(ValueError):
                    capture(Box("sha256:" + "1" * 64, 60), "demo", 8020, 2)

    def test_capture_rejects_unknown_viewports_before_startup(self):
        with patch("benchmarks.lab_preview.invoke") as docker:
            for viewport in (-1, True, 3, "390,800", None):
                with self.subTest(viewport=viewport), self.assertRaises(ValueError):
                    capture(Box("sha256:" + "1" * 64, 60), "demo", 8020, viewport)
            docker.assert_not_called()

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"), "requiere Docker local")
    def test_capture_worker_uses_only_the_frozen_copy_and_returns_missing_browser_or_png(self):
        image = os.environ.get("QUOTALAB_TEST_CAPTURE_IMAGE")
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp) / ("b" * 32)
            base = folder / "base"
            base.mkdir(parents=True)
            (base / "demo.py").write_text(_FIXTURE, encoding="utf-8")
            spec = dict(source=str(Path(tmp) / "does-not-exist"), preview="python3 -I demo.py", port=8020)
            manifest = dict(image=image_id(image or "node:22-bookworm"), hash=tree_hash(base), spec=spec)
            (folder / "manifest.json").write_text(json.dumps(manifest), encoding="utf-8")
            request = dict(action="capture", root=tmp, id=folder.name, slot="Original", viewport=2)
            process = subprocess.run([sys.executable, "-I", "-B", "-X", "utf8", str(Path(__file__).with_name("laboratory.py"))],
                                     input=json.dumps(request) + "\n", text=True, capture_output=True, timeout=100)
            self.assertEqual(process.returncode, 0, process.stdout)
            messages = [json.loads(line) for line in process.stdout.splitlines()]
            self.assertRegex(messages[0]["container"], r"^ql-lab-[a-f0-9]{32}$")
            self.assertEqual(len(messages), 2)
            if image:
                png = base64.b64decode(messages[-1]["value"], validate=True)
                self.assertEqual(struct.unpack(">II", png[16:24]), (390, 844))
            else:
                self.assertIsNone(messages[-1]["value"])
            self.assertEqual(tree_hash(base), manifest["hash"])
            self.assertFalse(Path(spec["source"]).exists())


class PreviewTests(unittest.TestCase):
    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"), "requiere Docker local")
    def test_preflight_follows_only_bounded_local_redirects_to_a_usable_page(self):
        with TemporaryProject() as project, Box(image_id("node:22-bookworm"), 120) as box:
            box.put(project)
            with patch("socket.socket.bind", side_effect=AssertionError("host listener")):
                for path in ("/safe", "/redirect-local", "/redirect-chain/4"):
                    with self.subTest(path=path):
                        check_preview(box, "python3 -I demo.py " + path, 8020)
                for path in ("/redirect", "/redirect-escaped", "/redirect-loop", "/redirect-chain/5",
                             "/redirect-missing", "/download"):
                    with self.subTest(path=path), self.assertRaisesRegex(ValueError, "vista previa"):
                        check_preview(box, "python3 -I demo.py " + path, 8020)

    def test_reject_before_subprocess(self):
        with fake_box() as (url, invoke):
            self.assertEqual(urlsplit(url).hostname, "127.0.0.1")
            self.assertEqual(request(url)[0], 403)
            self.assertEqual(request(url, path=urlsplit(url).path, Origin="https://example.invalid")[0], 403)
            cookie = login(url)
            for headers in [{"Host": "evil.invalid"}, {"Origin": "null"}, {"Origin": "http://127.0.0.1:1"},
                            {"Sec-Fetch-Site": "same-site"}, {"Service-Worker": "script"},
                            {"Transfer-Encoding": "chunked"}, {"Sec-Fetch-Dest": "serviceworker"}]:
                with self.subTest(headers=headers):
                    self.assertEqual(request(url, Cookie=cookie, **headers)[0], 403)
            self.assertEqual(request(url, "POST", Cookie=cookie)[0], 403)
            self.assertEqual(request(url, Cookie=cookie, **{"Content-Length": str(10**9)})[0], 413)
            invoke.assert_not_called()

    def test_cookie_of_a_different_session_is_never_accepted(self):
        with fake_box() as (first, _):
            cookie = login(first)
            with fake_box() as (second, invoke):
                self.assertEqual(request(second, Cookie=cookie)[0], 403)
                invoke.assert_not_called()

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"), "requiere Docker local")
    def test_multiple_assets_share_one_isolated_bridge_and_release_it(self):
        with TemporaryProject() as project, Box(image_id("node:22-bookworm"), 90) as box:
            box.put(project)
            with preview(box, "python3 -I demo.py", 8020) as url:
                cookie = login(url)
                created = []
                original = subprocess.Popen
                def launch(*args, **kwargs):
                    proc = original(*args, **kwargs)
                    created.append(proc)
                    return proc
                with patch("subprocess.Popen", side_effect=launch):
                    started = time.perf_counter()
                    for i in range(30):
                        path = f"/module-{i}.js"
                        self.assertEqual(request(url, Cookie=cookie, path=path)[2], (path + " None").encode())
                    if os.environ.get("QUOTALAB_PROFILE_CHECKS") == "1":
                        print(f"Preview: 30 GET = {time.perf_counter() - started:.3f} s")
                    self.assertEqual(len(created), 1)
                    self.assertIsNone(created[0].poll())
            self.assertIsNotNone(created[0].poll())

    @unittest.skipUnless(os.environ.get("QUOTALAB_TEST_DOCKER"), "requiere Docker local")
    def test_live_isolated_http_app(self):
        with TemporaryProject() as project, Box(image_id("node:22-bookworm"), 90) as box:
            box.put(project)
            with preview(box, "python3 -I demo.py", 8020) as url:
                cookie = login(url)
                status, headers, body = request(url, path="/demo?q=test", Cookie=cookie)
                self.assertEqual(status, 200)
                self.assertEqual(body, b"/demo?q=test None")
                for forbidden in ("set-cookie", "access-control-allow-origin", "refresh"):
                    self.assertNotIn(forbidden, headers)
                csp = headers["content-security-policy"]
                self.assertIn("connect-src 'self'", csp)
                self.assertIn("sandbox allow-scripts allow-same-origin allow-forms", csp)
                self.assertIn("worker-src 'none'", csp)
                self.assertIn("frame-ancestors 'none'", csp)
                self.assertEqual(headers["referrer-policy"], "no-referrer")
                self.assertEqual(request(url, Cookie=cookie, path="/redirect")[0], 502)
                self.assertEqual(request(url, Cookie=cookie, path="/redirect-escaped")[0], 502)
                self.assertEqual(request(url, Cookie=cookie, path="/redirect-local")[1]["location"], "/safe")
                origin = "http://" + urlsplit(url).netloc
                data = bytes(range(256))
                self.assertEqual(request(url, "POST", body=data, Cookie=cookie, Origin=origin)[2], data)
            with self.assertRaises(OSError):
                request(url)
            with self.assertRaises(RuntimeError):
                with preview(box, "exit 42", 8020):
                    self.fail("a failed app must not be exposed")


@contextmanager
def TemporaryProject():
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        (root / "demo.py").write_text(_FIXTURE, encoding="utf-8")
        yield root
