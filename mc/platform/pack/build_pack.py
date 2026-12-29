"""Public glyph and sound aliases. No music is bundled by default."""
from pathlib import Path
import json
import struct
import sys
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED
import zlib


# Stable slots in the dedicated chat font. Never map a glyph into minecraft:default.
CHAT_ICONS = (
    "cup", "bedwars", "bedwars-retro", "spiritsky", "cushion-a", "cushion-b",
    "gooseduck", "quiet", "terrain", "blastball", "chain", "gravity",
    "disaster", "ricochet", "grapple", "devour", "vector", "crossage", "partyhub",
)


def chat_entries(private_icons=False):
    providers = []
    entries = {
        "assets/caotaicup/font/chat.json": {"providers": providers},
        "assets/caotaicup/lang/en_us.json": {"caotaicup.chat.icon": "%s"},
    }
    games = json.loads((Path(__file__).resolve().parents[2] / "publication.json").read_bytes())["games"]
    public = {"cup", "partyhub"}
    for key, item in games.items():
        if item["status"] == "public":
            public.update([key, *item.get("aliases", [])])
    for index, name in enumerate(CHAT_ICONS):
        if not private_icons and name not in public:
            name = "cup"  # Keep the same Unicode slot without publishing private artwork.
        png = (Path(__file__).parent / "chat" / f"{name}.png").read_bytes()
        providers.append({
            "type": "bitmap", "file": f"caotaicup:font/chat/{name}.png",
            "height": 8, "ascent": 7, "chars": [chr(0xE100 + index)],
        })
        entries[f"assets/caotaicup/textures/font/chat/{name}.png"] = png
    return entries


def badge():
    rows = (
        ".....GG.....",
        "..GG.GG.GG..",
        "...GGGGGG...",
        ".WWWWWWWWWW.",
        ".WYYYYYYYYW.",
        ".WWYYYYYYWW.",
        "..WWYYYYWW..",
        "....WYYW....",
        ".....YY.....",
        "....WYYW....",
        "...WYYYYW...",
        "..WWWWWWWW..",
    )
    palette = {".": bytes(4), "G": bytes.fromhex("63dd90ff"),
               "W": bytes.fromhex("fff7d8ff"), "Y": bytes.fromhex("ffb234ff")}

    def chunk(key, data):
        return struct.pack(">I", len(data)) + key + data + struct.pack(">I", zlib.crc32(key + data))

    pixels = b"".join(b"\0" + b"".join(palette[ch] for ch in row) for row in rows)
    header = struct.pack(">2I5B", 12, 12, 8, 6, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(pixels)) + chunk(b"IEND", b"")


def generate(path, *, music=None, private_icons=False):
    """Optional inputs: scene -> (approved Ogg bytes, measured duration in milliseconds)."""
    entries = {
        "pack.mcmeta": {"pack": {"min_format": [104, 0], "max_format": [104, 0], "description": "草台杯 · 公共图标与提示音"}},
        "assets/caotaicup/textures/font/cup.png": badge(),
        "assets/caotaicup/font/cup.json": {"providers": [
            {"type": "bitmap", "file": "caotaicup:font/cup.png", "height": 10, "ascent": 8, "chars": ["\ue001"]}]},
        "assets/caotaicup/sounds.json": {"confirm": {"sounds": [
            {"name": "minecraft:ui.button.click", "type": "event", "volume": 0.65, "pitch": 1.25}]}},
    }
    entries.update(chat_entries(private_icons))
    if music:
        events = entries["assets/caotaicup/sounds.json"]
        durations = {}
        for scene, (audio, millis) in sorted(music.items()):
            if scene not in {"lobby", "waiting", "start", "decisive", "end"}:
                raise ValueError("未知音乐场景")
            if not isinstance(audio, bytes) or not audio.startswith(b"OggS"):
                raise ValueError("无效的音乐文件")
            if type(millis) is not int or not 0 < millis <= 2_147_483_647:
                raise ValueError("无效的音乐时长")
            durations[scene] = millis
            events["music." + scene] = {"sounds": [{"name": "caotaicup:music/" + scene, "stream": True}]}
            entries[f"assets/caotaicup/sounds/music/{scene}.ogg"] = audio
        entries["assets/caotaicup/music.json"] = durations
    with ZipFile(path, "x") as archive:
        for name, data in entries.items():
            if not isinstance(data, bytes):
                data = json.dumps(data, ensure_ascii=False, separators=(",", ":")).encode()
            archive.writestr(ZipInfo(name), data, compress_type=ZIP_DEFLATED)


if __name__ == "__main__":
    generate(Path(sys.argv[1]))
