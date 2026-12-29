"""Check the generated client pack, not just the source artwork."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from zipfile import ZipFile

from build_pack import generate


class ChatPackTests(unittest.TestCase):
    def test_chat_font(self):
        names = ("cup", "bedwars", "bedwars-retro", "spiritsky", "cushion-a", "cushion-b",
                 "gooseduck", "quiet", "terrain", "blastball", "chain", "gravity",
                 "disaster", "ricochet", "grapple", "devour", "vector", "crossage", "partyhub")
        with TemporaryDirectory() as folder:
            pack = Path(folder) / "caotaicup.zip"
            generate(pack)
            with ZipFile(pack) as archive:
                self.assertIsNone(archive.testzip())
                self.assertNotIn("assets/minecraft/font/default.json", archive.namelist())
                root = "assets/caotaicup/"
                languages = json.loads(archive.read(root + "lang/en_us.json"))
                self.assertEqual(languages["caotaicup.chat.icon"], "%s")
                cup = json.loads(archive.read(root + "font/cup.json"))
                self.assertEqual(cup["providers"][0]["chars"], ["\ue001"])
                providers = json.loads(archive.read(root + "font/chat.json"))["providers"]
                self.assertEqual(len(providers), len(names))
                for index, name in enumerate(names):
                    if name in {"gooseduck", "quiet"}:
                        self.assertNotIn(root + f"textures/font/chat/{name}.png", archive.namelist())
                        name = "cup"
                    with self.subTest(name=name):
                        self.assertEqual(providers[index], {
                            "type": "bitmap", "file": f"caotaicup:font/chat/{name}.png",
                            "height": 8, "ascent": 7, "chars": [chr(0xE100 + index)]})
                        png = archive.read(root + f"textures/font/chat/{name}.png")
                        self.assertEqual(png, (Path(__file__).parent / "chat" / f"{name}.png").read_bytes())
                        self.assertEqual(png[16:26], bytes.fromhex("00000020000000200806"))


if __name__ == "__main__":
    unittest.main()
