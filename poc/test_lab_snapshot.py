"""Independent, disposable Git repositories for the Laboratory file boundary."""
import os
from pathlib import Path
from types import SimpleNamespace
import stat
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))

from benchmarks.lab_snapshot import (
    _link, export_result, snapshot, tree_diff, tree_hash, validate_relative,
)


def git(root, *args):
    return subprocess.run(
        ["git", "-c", "core.autocrlf=false", "-c", "core.hooksPath=" + os.devnull,
         "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", *args],
        cwd=root, check=True, capture_output=True,
        env={key: val for key, val in os.environ.items() if not key.upper().startswith("GIT_")},
    ).stdout.strip()


def files(root):
    return {p.relative_to(root): (p.read_bytes(), p.stat().st_mtime_ns) for p in root.rglob("*") if p.is_file()}


class LaboratoryFilesTests(unittest.TestCase):
    def test_only_recognized_non_redirecting_cloud_reparse_points_are_accepted(self):
        def info(tag, mode=stat.S_IFDIR):
            return SimpleNamespace(st_mode=mode, st_file_attributes=stat.FILE_ATTRIBUTE_REPARSE_POINT, st_reparse_tag=tag)
        for tag in [0x9000001A, 0x9000101A, 0x9000F01A]:
            self.assertFalse(_link(info(tag)), hex(tag))
            self.assertFalse(_link(info(tag, stat.S_IFREG)), hex(tag))
        for tag in [0, 0xA0000003, 0xA000000C, 0xB000001A, 0x9001001A, 0x9000001B]:
            self.assertTrue(_link(info(tag)), hex(tag))
        self.assertTrue(_link(info(0x9000001A, stat.S_IFLNK)))

    def test_git_exec_bit_survives_snapshot_on_windows_and_posix(self):
        self.repo()
        git(self.src, "update-index", "--chmod=+x", "app.js")
        git(self.src, "commit", "-qm", "executable")
        info = snapshot(self.src, self.base)
        self.assertEqual(info["executables"], ["app.js"])
        if os.name == "nt":
            current = snapshot(self.src, self.result, working=True)
            self.assertEqual(current["executables"], ["app.js"])
        else:
            self.assertTrue(os.access(self.base/"app.js",os.X_OK))

    def test_mode_only_changes_are_visible_in_review_patch_and_git_export(self):
        self.repo()
        snapshot(self.src, self.base)
        snapshot(self.src, self.result)
        options = {"base_executables":[], "executables":["app.js"]}
        rows = tree_diff(self.base, self.result, **options)
        self.assertEqual([(row["path"],row["status"]) for row in rows], [("app.js","modified")])
        self.assertIn("100755", rows[0]["patch"])
        patch = self.root/"mode.patch"
        export_result(self.base, self.result, self.src, patch, patch=True, **options)
        self.assertIn("new mode 100755", patch.read_text())
        dest = self.root/"branch"
        export_result(self.base, self.result, self.src, dest, branch=True, **options)
        self.assertTrue(git(dest, "ls-tree", "base", "app.js").startswith(b"100644"))
        self.assertTrue(git(dest, "ls-tree", "proposal", "app.js").startswith(b"100755"))
        with self.assertRaises(ValueError):
            tree_hash(self.base, ["../outside"])

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.src = self.root / "origen con ñ"
        self.src.mkdir()
        self.base = self.root / "base"
        self.result = self.root / "result"

    def repo(self):
        git(self.src, "init", "-q")
        (self.src / ".gitignore").write_bytes(b"ignored.txt\n")
        (self.src / "app.js").write_bytes(b"original\n")
        (self.src / "demo ñ.jpg").write_bytes(b"\x00\x01\x02")
        (self.src / ".env.local").write_bytes(b"do not share")
        git(self.src, "add", ".")
        git(self.src, "commit", "-qm", "test")
        return git(self.src, "rev-parse", "HEAD").decode()

    def test_git_pins_one_commit_and_leaves_source_and_index_unchanged(self):
        rev = self.repo()
        git(self.src, "pack-refs", "--all")
        (self.src / "app.js").write_bytes(b"dirty\n")
        (self.src / "extra").write_text("untracked")
        git(self.src, "config", "core.fsmonitor", "touch compromised")
        git(self.src, "config", "filter.bad.clean", "touch compromised")
        (self.src / ".gitattributes").write_text("* filter=bad\n")
        before = files(self.src)
        info = snapshot(self.src, self.base)
        self.assertEqual(info["revision"], rev)
        self.assertEqual(info["hash"], tree_hash(self.base))
        self.assertEqual(info["files"], 3)
        self.assertGreaterEqual(info["excluded"], 1)
        self.assertEqual((self.base / "app.js").read_bytes(), b"original\n")
        self.assertEqual((self.base / "demo ñ.jpg").read_bytes(), b"\x00\x01\x02")
        self.assertFalse((self.base / ".env.local").exists())
        self.assertFalse((self.base / ".git").exists())
        self.assertFalse((self.base / "extra").exists())
        snapshot(self.src, self.result, working=True)
        self.assertEqual(files(self.src), before)

    def test_working_tree_untracked_ignored_deleted_staged_changes(self):
        self.repo()
        (self.src / "app.js").write_bytes(b"staged")
        git(self.src, "add", "app.js")
        (self.src / "app.js").write_bytes(b"working")
        (self.src / "demo ñ.jpg").unlink()
        for name in ["added", "ignored.txt", ".env", "secret.pem", "tokens.db", "node_modules/x", ".agents/skills/x"]:
            f = self.src / name
            f.parent.mkdir(exist_ok=True, parents=True)
            f.write_bytes(b"local")
        before = files(self.src)
        info = snapshot(self.src, self.base, working=True)
        self.assertEqual(set(files(self.base)), {Path(".gitignore"), Path("app.js"), Path("added")})
        self.assertEqual((self.base / "app.js").read_bytes(), b"working")
        self.assertEqual(info["hash"], tree_hash(self.base))
        self.assertEqual(files(self.src), before)

    def test_no_git_requires_explicit_working_mode_and_copy_is_independent(self):
        (self.src / "file").write_bytes(b"ok")
        with self.assertRaises(ValueError):
            snapshot(self.src, self.base)
        snapshot(self.src, self.base, working=True)
        (self.base / "file").write_bytes(b"mutated")
        self.assertEqual((self.src / "file").read_bytes(), b"ok")

    @unittest.skipUnless(os.getenv("QUOTALAB_TEST_LARGE_COPIES"), "writes large project copies")
    def test_many_files_in_a_working_copy(self):
        for i in range(30_001):
            (self.src / str(i)).touch()
        info = snapshot(self.src, self.base, working=True)
        self.assertEqual(info["files"], 30_001)
        self.assertTrue((self.base / "30000").is_file())

    def test_large_commit_and_working_copy_have_the_same_content(self):
        git(self.src, "init", "-q")
        (self.src / "a.txt").write_text("before")
        size = (128 if os.getenv("QUOTALAB_TEST_LARGE_COPIES") else 9) << 20
        for name in ("b.bin", "c.bin"):
            with (self.src / name).open("wb") as stream:
                stream.seek(size - 1)
                stream.write(b"!")
        (self.src / "z.txt").write_text("after")
        git(self.src, "add", ".")
        git(self.src, "commit", "-qm", "large assets")
        committed = snapshot(self.src, self.base)
        working = snapshot(self.src, self.result, working=True)
        self.assertEqual(committed["files"], 4)
        self.assertEqual(committed["hash"], working["hash"])
        self.assertEqual((self.base / "b.bin").stat().st_size, size)
        self.assertEqual((self.base / "z.txt").read_text(), "after")

    def test_empty_repository_requires_working_mode_until_a_commit_exists(self):
        git(self.src, "init", "-q")
        with self.assertRaises(ValueError):
            snapshot(self.src, self.base)
        info = snapshot(self.src, self.base, working=True)
        self.assertEqual(info["files"], 0)
        self.assertEqual(info["hash"], tree_hash(self.base))
        git(self.src, "commit", "--allow-empty", "-qm", "empty")
        committed = snapshot(self.src, self.result)
        self.assertEqual(committed["revision"], git(self.src, "rev-parse", "HEAD").decode())
        self.assertEqual(committed["hash"], info["hash"])

    def test_excluded_or_ignored_files_do_not_make_an_empty_project(self):
        (self.src / ".env").write_bytes(b"private")
        with self.assertRaisesRegex(ValueError, "archivos aptos"):
            snapshot(self.src, self.base, working=True)
        git(self.src, "init", "-q")
        (self.src / ".git/info/exclude").write_bytes(b".env\n")
        with self.assertRaisesRegex(ValueError, "archivos aptos"):
            snapshot(self.src, self.base, working=True)
        self.assertFalse(self.base.exists())

    def test_sensitive_files_and_control_directories_are_never_intake_roots(self):
        (self.src / "file").write_bytes(b"ok")
        for name in [".git-credentials", ".npmrc.local", "credentials-dev.json", "dev.env.local",
                     "secret.txt", "serviceAccountKey.json", "appsettings.local.json", ".ssh/id_rsa"]:
            path = self.src / name
            path.parent.mkdir(exist_ok=True)
            path.write_bytes(b"private")
        snapshot(self.src, self.base, True)
        self.assertEqual(set(files(self.base)), {Path("file")})
        with self.assertRaises(ValueError):
            snapshot(self.src / ".ssh", self.result, True)

    def test_existing_portable_patch_and_destination_are_never_overwritten(self):
        (self.src / "file").write_bytes(b"ok")
        snapshot(self.src, self.base, True)
        snapshot(self.src, self.result, True)
        destination = self.root / "archive.patch"
        destination.write_bytes(b"other work")
        with self.assertRaises(FileExistsError):
            export_result(self.base, self.result, self.src, destination, True)
        self.assertEqual(destination.read_bytes(), b"other work")

    def test_windows_tar_names(self):
        for path in ["", ".", "a/../b", "/absolute", "bad//path", "a/.", "b\\..\\file", "c:evil",
                     "name:stream", "NUL.TXT", "prn", "coM1.txt", "foo/LPT²", "conin$", "foo/COM3 .log",
                     "a/\x00b", "a/\nb", "a.", "dir /name", "a?b", "C:/Temp/x", "//host/share", "a/"]:
            with self.subTest(path=path):
                self.assertFalse(validate_relative(path))
        self.assertTrue(validate_relative("src/Índice de ventas.tsx"))

    def test_refuse_overwrite_and_overlaps_including_symlinks(self):
        (self.src / "a").write_bytes(b"a")
        snapshot(self.src, self.base, True)
        snapshot(self.src, self.result, True)
        before = files(self.src)
        for dest in [self.src / "child", self.base / "child", self.result / "child", self.src / "a", self.root]:
            with self.subTest(dest=dest), self.assertRaises((FileExistsError, ValueError)):
                export_result(self.base, self.result, self.src, dest)
            with self.assertRaises((FileExistsError, ValueError)):
                export_result(self.base, self.result, self.src, dest, True)
        with self.assertRaises(ValueError):
            snapshot(self.src, self.src / "child", True)
        self.assertEqual(files(self.src), before)
        self.assertFalse((self.src / "child").exists())
        link = self.root / "link"
        if os.name == "nt":
            subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(self.src)], check=True, capture_output=True)
        else:
            link.symlink_to(self.src, target_is_directory=True)
        with self.assertRaises(ValueError):
            export_result(self.base, self.result, self.src, link / "child", True)
        self.assertEqual(files(self.src), before)

    def test_working_tree_skips_junctions_and_hardlinks(self):
        secret = self.root / "private"
        secret.mkdir()
        (secret / "outside").write_bytes(b"secret")
        (self.src / "alias").hardlink_to(secret / "outside")
        link = self.src / "nested"
        if os.name == "nt":
            subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(secret)], check=True, capture_output=True)
        else:
            link.symlink_to(secret, target_is_directory=True)
        with self.assertRaisesRegex(ValueError, "archivos aptos"):
            snapshot(self.src, self.base, True)
        (self.src / "keep").write_bytes(b"ok")
        snapshot(self.src, self.base, True)
        self.assertEqual(set(files(self.base)), {Path("keep")})

    def test_branch_export_is_an_independent_repository(self):
        self.repo()
        before = files(self.src)
        snapshot(self.src, self.base)
        snapshot(self.src, self.result)
        (self.result / "app.js").write_text("proposal\n")
        dest = self.root / "branch"
        export_result(self.base, self.result, self.src, dest, branch=True)
        self.assertEqual(git(dest, "branch", "--show-current"), b"proposal")
        self.assertEqual(git(dest, "show", "base:app.js"), b"original")
        self.assertEqual(git(dest, "show", "proposal:app.js"), b"proposal")
        self.assertEqual(git(dest, "status", "--porcelain"), b"")
        self.assertEqual(git(dest, "remote"), b"")
        with self.assertRaises(ValueError):
            export_result(self.base, self.result, self.src, self.src/"unsafe", branch=True)
        self.assertEqual(files(self.src), before)

    def test_binary_patch_and_export_reconstruct_result(self):
        self.repo()
        snapshot(self.src, self.base)
        snapshot(self.src, self.result)
        (self.result / "app.js").unlink()
        (self.result / "extra").write_bytes(b"added\r\n")
        (self.result / "demo ñ.jpg").write_bytes(b"\x01\x00\x02\xff")
        rows = {r["path"]: r for r in tree_diff(self.base, self.result)}
        self.assertEqual(rows["app.js"]["status"], "deleted")
        self.assertEqual(rows["demo ñ.jpg"]["status"], "modified")
        self.assertEqual(rows["extra"]["status"], "added")
        self.assertIn("+added", rows["extra"]["patch"])
        patch = self.root / "candidate.patch"
        before = files(self.src)
        export_result(self.base, self.result, self.src, patch, True)
        git(self.base, "apply", "--binary", str(patch))
        self.assertEqual(tree_hash(self.base), tree_hash(self.result))
        out = self.root / "new project"
        export_result(self.base, self.result, self.src, out)
        self.assertEqual(tree_hash(out), tree_hash(self.result))
        self.assertEqual(files(self.src), before)


if __name__ == "__main__":
    unittest.main()
