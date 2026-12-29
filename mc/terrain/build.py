"""Build and test the terrain backend with the existing 26.4.1 toolchain."""
from argparse import ArgumentParser
from hashlib import sha256
import os
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT.parent / "bedwars"))
from build import API_HASH, build, compile_sources, run_java


def main():
    parser = ArgumentParser()
    parser.add_argument("libraries", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    libraries = sorted(p for p in args.libraries.rglob("*.jar") if "26.3.build" not in str(p))
    api = [p for p in libraries if p.name.startswith("purpur-api-")]
    if len(api) != 1 or sha256(api[0].read_bytes()).hexdigest() != API_HASH:
        raise SystemExit("需要 Purpur 26.4.1 build 2668 的 API")
    args.output.mkdir(parents=True, exist_ok=False)
    deps = [build("CaotaiCup" + name, ROOT.parent / "platform" / name.lower(), args.output, libraries)
            for name in ("Core", "Players", "Menu")]
    game = build("CaotaiCupGamemode_terrain", ROOT, args.output, [*deps, *libraries],
                 extra_sources=(ROOT.parent / "platform/arena/venues").glob("*.java"))
    tests = args.output / "tests"
    compile_sources(sorted((ROOT / "tests").glob("*.java")), tests, [game, *libraries])
    run_java("java", ["-ea", "-cp", os.pathsep.join(map(str, [tests, game, *libraries])),
                      "cn.caotaicup.terrain.TerrainTests"])


if __name__ == "__main__":
    main()
