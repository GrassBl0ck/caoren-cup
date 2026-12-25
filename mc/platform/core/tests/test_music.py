"""Run with Python -B, a Purpur libraries directory and the built Core jar."""
from argparse import ArgumentParser
import os
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[2] / "bedwars"))
sys.path.insert(0, str(HERE.parents[1] / "pack"))
import build
import build_pack


def main():
    parser = ArgumentParser()
    parser.add_argument("libraries", type=Path)
    parser.add_argument("core", type=Path)
    args = parser.parse_args()
    libraries = sorted(p for p in args.libraries.rglob("*.jar") if "26.3.build" not in str(p))
    dependencies = [args.core, *libraries]
    with TemporaryDirectory(prefix="mc-music-") as temp:
        folder = Path(temp)
        build_pack.generate(folder / "default.zip")
        # Container signature only, no audio. Boundary values exercise tick rounding.
        build_pack.generate(folder / "metadata.zip", music={
            "lobby": (b"OggS", 51), "decisive": (b"OggS", 50),
        })
        with ZipFile(folder / "metadata.zip") as source, ZipFile(folder / "incomplete.zip", "x") as target:
            for name in source.namelist():
                if not name.endswith(".ogg"):
                    target.writestr(name, source.read(name))
        (folder / "bad.zip").write_bytes(b"not a zip")
        classes = folder / "classes"
        build.compile_sources([HERE / "MusicTests.java"], classes, dependencies)
        classpath = os.pathsep.join(map(str, [classes, *dependencies]))
        build.run_java("java", ["-ea", "-cp", classpath, "cn.caotaicup.core.MusicTests", folder])


if __name__ == "__main__":
    main()
