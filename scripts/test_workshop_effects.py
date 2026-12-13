"""Offline checks for the effects-only path; no Steam, game or Workshop access."""
import runpy
from struct import pack
import tempfile
import unittest
from pathlib import Path

prepare = runpy.run_path(str(Path(__file__).with_name("prepare-caoren-workshop.py")))


class WorkshopEffectsTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name)
        self.reference = root / "reference"
        self.compiled = root / "compiled"
        self.src = root / "source"
        for path in ("particles/caoren/effects/test.vpcf", "materials/caoren/effects/test.vtex"):
            self.put(self.src, path, b"source")
        for path in ("addoninfo.txt", "models/caoren/infection/wall.vmdl_c", "sounds/existing.vsnd_c",
                     "panorama/layout/custom_game/caoren_hud_effects.vxml_c"):
            self.put(self.reference, path, b"old")
        self.original = prepare["snapshot"](self.reference)
        self.entries = prepare["effect_entries"](self.src)

    @staticmethod
    def put(root, path, data):
        target = root / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)

    @staticmethod
    def resource():
        return pack("<IHHII4sII", 32, 12, 1, 8, 1, b"DATA", 8, 4) + b"data" + b"pixels"

    def test_only_effects_replaced(self):
        for path in ("sounds/existing.vsnd_c", "internal.log", "materials/caoren/effects/test.png"):
            self.put(self.compiled, path, b"new")
        for path in self.entries:
            self.put(self.compiled, path, self.resource())
        actual = prepare["overlay_effects"](self.reference, self.compiled, self.src)
        self.assertEqual(len(self.entries), 6)
        self.assertIn("panorama/images/custom_game/caoren_smoke_plus.vsvg_c", actual)
        self.assertIn("panorama/images/custom_game/caoren_smoke_poison.vsvg_c", actual)
        self.assertEqual(set(actual), self.entries | set(self.original))
        for path in actual:
            self.assertEqual((self.reference / path).read_bytes(), self.resource() if path in self.entries else b"old")

    def test_rejects_placeholders_broken_blocks_and_missing_texture_payload_before_overlay(self):
        for path in self.entries:
            self.put(self.compiled, path, self.resource())
        for bad in (b"stub", b"invalid" * 20, self.resource()[:31], self.resource()[:32],
                    self.resource()[:20] + pack("<I", 999) + self.resource()[24:]):
            with self.subTest(data=bad):
                self.put(self.compiled, "materials/caoren/effects/test.vtex_c", bad)
                with self.assertRaises(ValueError):
                    prepare["overlay_effects"](self.reference, self.compiled, self.src)
                self.assertEqual(self.original, prepare["snapshot"](self.reference))

    def test_retired_particles_cannot_be_reintroduced_from_old_build_or_reference(self):
        for stale in ("particles/caoren/effects/chicken.vpcf_c", "materials/caoren/effects/crest.vtex_c"):
            with self.subTest(stale=stale):
                with self.assertRaisesRegex(ValueError, "Unexpected compiled effects"):
                    prepare["check_effect_set"]({stale: "old"}, self.entries)
        self.put(self.reference, "particles/caoren/effects/chicken.vpcf_c", b"old")
        before = prepare["snapshot"](self.reference)
        with self.assertRaisesRegex(ValueError, "Unexpected compiled effects"):
            prepare["overlay_effects"](self.reference, self.compiled, self.src)
        self.assertEqual(before, prepare["snapshot"](self.reference))

    def test_missing_input_fails_before_writing_anything(self):
        for path in self.entries - {"particles/caoren/effects/test.vpcf_c"}:
            self.put(self.compiled, path, self.resource())
        with self.assertRaisesRegex(ValueError, "Missing compiled effect"):
            prepare["overlay_effects"](self.reference, self.compiled, self.src)
        self.assertEqual(self.original, prepare["snapshot"](self.reference))


if __name__ == "__main__":
    unittest.main()
