"""Build and check Blast Ball with the existing Caotai Cup toolchain."""
from argparse import ArgumentParser
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory
import os
import runpy
import subprocess

GAME = Path(__file__).resolve().parent
MC = GAME.parent
NAME = "CaotaiCupGamemode_blastball"


def main():
    parser = ArgumentParser()
    parser.add_argument("libraries", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    tools = runpy.run_path(str(MC / "bedwars/build.py"))
    jars = sorted(p for p in args.libraries.rglob("*.jar") if "26.3.build" not in str(p))
    api = [p for p in jars if p.name.startswith("purpur-api-")]
    if len(api) != 1 or sha256(api[0].read_bytes()).hexdigest() != tools["API_HASH"]:
        raise SystemExit("需要 Purpur 26.4.1 build 2668 的 API")
    args.output.mkdir(parents=True, exist_ok=False)
    with TemporaryDirectory(dir=args.output) as temp:
        work = Path(temp)
        contracts = [MC / "platform/routing/Switchboard.java"]
        for name in ("menu", "core", "players"):
            contracts.extend(sorted((MC / "platform" / name / "src/main/java").rglob("*.java")))
        tools["compile_sources"](contracts, work / "platform", jars)
        classes = tools["build"](NAME, GAME / "plugin", work, [work / "platform", *jars],
                                 extra_sources=(MC / "platform/arena/venues").glob("*.java"))
        tools["compile_sources"](sorted((GAME / "tests").glob("*.java")), work / "tests", [classes])
        subprocess.run(["java", "-ea", "-cp", os.pathsep.join(map(str, [classes, work / "tests"])),
                        "cn.caotaicup.blastball.MatchTests"], check=True)
        jar = args.output / (NAME + ".jar")
        (work / jar.name).rename(jar)
        print(sha256(jar.read_bytes()).hexdigest(), jar)


if __name__ == "__main__":
    main()
