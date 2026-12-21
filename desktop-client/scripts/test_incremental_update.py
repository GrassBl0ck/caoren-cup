"""Windows smoke tests for the generated delta, using disposable client files."""

from pathlib import Path
import os
import stat
import subprocess
import sys
import tempfile
import unittest


@unittest.skipUnless(os.name == "nt", "The updater runs on Windows")
class IncrementalUpdateTests(unittest.TestCase):
    def test_multiple_runtimes_retry_and_unknown_client(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            exe = "草台杯客户端.exe"
            archive = Path("resources/app.asar")

            def client(name, program, data):
                folder = root / name
                (folder / "resources").mkdir(parents=True)
                (folder / exe).write_bytes(program)
                (folder / archive).write_bytes(data)
                return folder

            old = client("old", b"A" * 70000, b"v1")
            current = client("current", b"B" * 80000, b"v2")
            target_a = client("target-a", b"A" * 69999 + b"!", b"v3")
            target_b = client("target-b", b"!" + b"B" * 79999, b"v3")
            patch = root / "update.exe"
            subprocess.run([
                sys.executable, Path(__file__).with_name("build-incremental-update.py"),
                old, target_a, patch, "--also", current, target_b,
            ], check=True)

            def upgrade(path):
                return subprocess.run([patch, "--verify-install", path], timeout=20).returncode

            unknown = client("unknown", (old / exe).read_bytes(), b"v2")
            self.assertNotEqual(upgrade(unknown), 0)
            self.assertEqual((unknown / exe).read_bytes(), (old / exe).read_bytes())
            self.assertEqual((unknown / archive).read_bytes(), b"v2")

            for source, target in [(old, target_a), (current, target_b)]:
                with self.subTest(runtime=source.name):
                    original = (source / archive).read_bytes()
                    for file in (source / exe, source / archive):
                        file.chmod(stat.S_IREAD)
                    config = source / "server.json"
                    config.write_bytes(b"unchanged")
                    for _ in range(2):
                        self.assertEqual(upgrade(source), 0)
                        self.assertEqual((source / exe).read_bytes(), (target / exe).read_bytes())
                        self.assertEqual((source / archive).read_bytes(), b"v3")
                        self.assertEqual(config.read_bytes(), b"unchanged")
                        for file in (source / exe, source / archive):
                            self.assertFalse(file.stat().st_mode & stat.S_IWRITE)
                    for file in (source / exe, source / archive):
                        file.chmod(stat.S_IREAD | stat.S_IWRITE)
                    (source / archive).write_bytes(original)
                    self.assertEqual(upgrade(source), 0)
                    self.assertEqual((source / archive).read_bytes(), b"v3")
                    (source / exe).write_bytes(b"A" * 70000 if source == old else b"B" * 80000)
                    self.assertEqual(upgrade(source), 0)
                    self.assertEqual((source / exe).read_bytes(), (target / exe).read_bytes())
                    self.assertFalse(list(source.rglob("*.caoren-*")))


if __name__ == "__main__":
    unittest.main()
