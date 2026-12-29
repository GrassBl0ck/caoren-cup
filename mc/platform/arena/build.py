"""Build independent arena plugins against an existing 26.4.1 library tree."""
import argparse
import hashlib
import importlib.util
import os
from pathlib import Path
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED

ROOT = Path(__file__).resolve().parent
MC = ROOT.parent.parent
GAMES = ("chain", "gravity", "vector", "grapple", "disaster", "ricochet", "devour")
spec = importlib.util.spec_from_file_location("bedwars_build", MC / "bedwars/build.py")
builder = importlib.util.module_from_spec(spec)
spec.loader.exec_module(builder)


def build(library_root, output, games):
    libraries = sorted(p for p in library_root.rglob("*.jar") if "26.3.build" not in str(p))
    api = [p for p in libraries if p.name.startswith("purpur-api-")]
    if len(api) != 1 or hashlib.sha256(api[0].read_bytes()).hexdigest() != builder.API_HASH:
        raise ValueError("需要 Purpur 26.4.1-2668 的 API")
    output.mkdir(parents=True, exist_ok=False)
    common = [builder.build("CaotaiCup" + name, MC / "platform" / name.lower(), output, libraries)
              for name in ("Players", "Core", "Menu")]
    for game in games:
        module = MC / game
        name = "CaotaiCupGamemode_" + game
        target = output / name
        files = sorted((ROOT / "src").rglob("*.java")) + sorted((module / "src").rglob("*.java"))
        files.extend(sorted((ROOT / "venues").glob("*.java")))
        builder.compile_sources(files, target, common + libraries)
        tests = output / (game + "-tests")
        dependencies = [target, *common, *libraries]
        suites = sorted((ROOT / "tests").glob("*.java")) + sorted((module / "tests").glob("*.java"))
        builder.compile_sources(suites, tests, dependencies)
        for suite in suites:
            package = suite.read_text(encoding="utf-8-sig").split("package ", 1)[1].split(";", 1)[0]
            entry = package + "." + suite.stem
            builder.run_java("java", ["-ea", "-cp", os.pathsep.join(map(str, [tests, *dependencies])), entry])
        jar = output / (name + ".jar")
        with ZipFile(jar, "x") as archive:
            archive.writestr(ZipInfo("plugin.yml"), (module / "plugin.yml").read_bytes())
            for path in sorted(target.rglob("*.class")):
                archive.writestr(ZipInfo(path.relative_to(target).as_posix()), path.read_bytes(),
                                 compress_type=ZIP_DEFLATED)
        print(jar.name, hashlib.sha256(jar.read_bytes()).hexdigest())


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("libraries", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--only", choices=GAMES)
    args = parser.parse_args()
    build(args.libraries.resolve(), args.output.resolve(), [args.only] if args.only else GAMES)
