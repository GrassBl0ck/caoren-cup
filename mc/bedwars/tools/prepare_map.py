"""Prepare an external map in a NEW directory; never modify the source archive or a live world."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import re
import tomllib
from zipfile import ZipFile

import yaml


def checked(file, digest):
    if file.is_symlink() or not file.is_file() or file.stat().st_size > 8_000_000:
        raise ValueError(f"Invalid map input: {file.name}")
    data = file.read_bytes()
    if sha256(data).hexdigest() != digest:
        raise ValueError(f"Wrong map version: {file.name}")
    return data


def point(x, y, z):
    return {"x": x, "y": y, "z": z}


def nodes(points):
    return {str(index): entry for index, entry in enumerate(points)}


def bounds(teams, radius):
    for team in teams.values():
        spawn = team["spawn"]
        team["min"] = {key: spawn[key] - radius for key in "xyz"}
        team["max"] = {key: spawn[key] + radius for key in "xyz"}


def elves(archive):
    from io import BytesIO
    verified = checked(archive, "5688ea715089d6cbca998194499cd2359e5d71901088b6254d053fbe83d3aa5a")
    with ZipFile(BytesIO(verified)) as source:
        if sum(i.file_size for i in source.infolist()) > 6_500_000:
            raise ValueError("Unexpected uncompressed world size")
        regions = {Path(i.filename).name: source.read(i) for i in source.infolist()
                   if re.fullmatch(r"[^/]+/region/r\.-?\d+\.-?\d+\.mca", i.filename)
                   and i.external_attr >> 28 != 10}
    config = {"id": "精灵战争", "enabled": True, "build-min": 58, "build-max": 107,
              "diamonds": nodes([point(8.5, 75, -74.5), point(12.5, 75, 91.5)]),
              "emeralds": nodes([point(8.5, 73, 8.5), point(12.5, 73, 8.5)]),
              "unused-beds": nodes([point(8, 76, -69), point(12, 76, 85)]), "teams": {}}
    for color, sign in (("Red", 1), ("Blue", -1)):
        def spot(x, y, z):
            return point(10.5 + x * sign, y, 8.5 + z * sign)

        config["teams"][color] = dict(spawn=dict(spot(83, 75, -2), yaw=90 * sign),
                                      bed=point(10 + 76 * sign, 76, 8 - 2 * sign),
                                      shop=spot(83, 75, -4), upgrade=spot(83, 75, 0), forge=spot(89, 76, -2),
                                      chest=spot(87, 76, 0), ender=spot(87, 76, -4))
    bounds(config["teams"], 21)
    attribution = ("Elves War by _ForgeUser13686646 · CC BY-NC 3.0\n"
                   "https://www.curseforge.com/minecraft/worlds/bedwars-map-elves-war-4v4-8v8/files/2527267\n"
                   "https://creativecommons.org/licenses/by-nc/3.0/\n"
                   "Caotai Cup: two active teams; neutral side islands; runtime bed colors and supplies.\n")
    return config, regions, {"SOURCE.txt": attribution.encode()}


def windmill(root):
    version = "535a18c91e4e6336f367690e61cfee056d3c02fd"
    hashes = json.loads(Path(__file__).with_name("windmill-hashes.json").read_text(encoding="utf8"))
    sources = {"LICENSE": checked(root / "LICENSE", hashes["LICENSE"]),
               "windmill.toml": checked(root / "config/bedwars/arenas/windmill_vale.toml", hashes["windmill.toml"])}
    regions = {name: checked(root / "maps/arenas/windmill_vale/region" / name, digest)
               for name, digest in hashes.items() if name.endswith(".mca")}
    sources["SOURCE.txt"] = (f"a0571145/a05777MC · AGPL-3.0-only\nhttps://github.com/a0571145/a05777MC/tree/{version}\n"
                             "Caotai Cup: converted point configuration and added runtime chests and bed colors.\n").encode()
    original = tomllib.loads(sources["windmill.toml"].decode())
    config = {"id": "风车山谷", "enabled": True, "build-min": 38, "build-max": 110, "teams": {},
              "diamonds": nodes(original["diamond_generators"]), "emeralds": nodes(original["emerald_generators"])}
    for team in original["teams"]:
        spawn = team["spawn"]
        x, y, z = (spawn[key] for key in "xyz")
        dx, dz = (2, 0) if abs(x - team["forge"]["x"]) < 1 else (0, 2)
        config["teams"][team["color"].title()] = dict(
            spawn=spawn, bed=team["bed_foot"], forge=team["forge"], shop=team["shop_npc"],
            upgrade=team["upgrade_npc"], chest=point(x + dx, y, z + dz), ender=point(x - dx, y, z - dz))
    bounds(config["teams"], 14)
    return config, regions, sources


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("map", choices=("elves", "windmill"))
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--primary", action="store_true",
                        help="Prepare the first arena in a new plugin directory (waiting world: world)")
    args = parser.parse_args()
    config, regions, sources = (elves if args.map == "elves" else windmill)(args.source)
    if len(regions) != 4:
        raise ValueError("Expected four regions")
    if args.primary:
        config["waiting-world"] = "world"
    args.output.mkdir(parents=True, exist_ok=False)
    target = args.output / "template/region"
    target.mkdir(parents=True)
    for name, data in regions.items():
        (target / name).write_bytes(data)
    for name, data in sources.items():
        (args.output / name).write_bytes(data)
    # Register a template only after every file is in place.
    pending = args.output / "arena.pending"
    pending.write_text(yaml.safe_dump(config, allow_unicode=True), encoding="utf8")
    pending.rename(args.output / "arena.yml")


if __name__ == "__main__":
    main()
