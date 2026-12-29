"""Exercise the gallery builder with a disposable two-image collection."""

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


class GalleryBuildTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.gallery = self.root / "gallery"
        self.index = self.gallery / "index.json"
        self.pack = self.gallery / "images.pack"
        self.base = self.root / "weaponpaints/base/a.svg"
        sticker = self.root / "weaponpaints/stickers/b.svg"
        for image in (self.base, sticker):
            image.parent.mkdir(parents=True)
            image.write_bytes(b"<svg/>")
        self.build()

    def build(self, *, expect_failure=False):
        result = subprocess.run([
            sys.executable, "-B", Path(__file__).with_name("pack-images.py"), self.root, self.gallery,
        ], capture_output=True, timeout=20)
        self.assertEqual(result.returncode != 0, expect_failure, result.stderr)
        if not expect_failure:
            self.assert_clean()

    def assert_clean(self):
        self.assertEqual(set(self.gallery.iterdir()), {self.index, self.pack})

    def test_invalid_index_rebuilds(self):
        for invalid in (b"{", b"null"):
            with self.subTest(index=invalid):
                self.index.write_bytes(invalid)
                self.build()
                self.assertEqual(len(json.loads(self.index.read_bytes())["images"]), 2)

    def test_missing_index_after_pack_replacement(self):
        original = self.pack.read_bytes()
        self.index.unlink()
        self.pack.write_bytes(b" " * len(original))
        self.build()
        self.assertEqual(self.pack.read_bytes(), original)
        self.build()
        self.assertEqual(self.pack.read_bytes(), original)

    def test_failed_encoding_preserves_previous_gallery(self):
        before = self.index.read_bytes(), self.pack.read_bytes()
        incomplete = self.base.with_suffix(".png")
        incomplete.write_bytes(b"incomplete")
        self.build(expect_failure=True)
        self.assertEqual((self.index.read_bytes(), self.pack.read_bytes()), before)
        self.assert_clean()
        incomplete.unlink()
        self.build()

    @unittest.skipUnless(os.name == "nt", "Windows denies replacing open files")
    def test_locked_destination_preserves_pair_and_allows_retry(self):
        for locked in (self.index, self.pack):
            with self.subTest(locked=locked.name):
                before = self.index.read_bytes(), self.pack.read_bytes()
                self.base.write_bytes(self.base.read_bytes() + b" ")
                with locked.open("rb"):
                    self.build(expect_failure=True)
                self.assertEqual((self.index.read_bytes(), self.pack.read_bytes()), before)
                self.assert_clean()
                self.build()
                self.assertEqual(self.pack.read_bytes(), self.base.read_bytes() + b"<svg/>")
                self.assertEqual(json.loads(self.index.read_bytes())["size"], self.pack.stat().st_size)


if __name__ == "__main__":
    unittest.main()
