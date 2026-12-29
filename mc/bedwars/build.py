"""Build the development plugins against an existing Purpur 26.4.1 library tree."""
from argparse import ArgumentParser
from hashlib import sha256
from pathlib import Path
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED
import json
import os
import subprocess
from tempfile import TemporaryDirectory

MC = Path(__file__).resolve().parent.parent
API_HASH = "ac624fc49051be2e55edb618a00915c610f147e67580641ad86a7d37725ea740"


def run_java(tool, arguments):
    # Full Purpur classpaths plus game sources can exceed Windows' command limit.
    with TemporaryDirectory(prefix="mc-java-") as folder:
        argfile = Path(folder) / "args.txt"
        argfile.write_text("\n".join(json.dumps(str(arg), ensure_ascii=False) for arg in arguments),
                           encoding="utf8")
        subprocess.run([tool, "@" + str(argfile)], check=True)


def compile_sources(files, target, dependencies):
    target.mkdir(parents=True)
    run_java("javac", ["-proc:none", "-encoding", "UTF-8", "--release", "25",
                       "-cp", os.pathsep.join(map(str, dependencies)), "-d", target, *files])


def build(name, directory, dest, libraries, descriptor="plugin.yml", *, extra_sources=()):
    src = directory / "src/main"
    classes = dest / name
    sources = sorted((src / "java").rglob("*.java"))
    sources.extend(sorted(extra_sources))
    if name in {"CaotaiCupMenu", "CaotaiCupProxy"}:
        sources.append(MC / "platform/routing/Switchboard.java")
        sources.append(MC / "platform/core/src/main/java/cn/caotaicup/core/ChatIcon.java")
    if name == "CaotaiCupProxy":
        sources.append(MC / "platform/menu/src/main/java/cn/caotaicup/menu/ArcadeCatalog.java")
    compile_sources(sources, classes, libraries)
    # A candidate rebuilt from the same sources must not change with file mtimes.
    with ZipFile(dest / (name + ".jar"), "x") as jar:
        metadata = (src / "resources" / descriptor).read_text(encoding="utf8")
        jar.writestr(ZipInfo(descriptor), metadata.encode("utf8"), compress_type=ZIP_DEFLATED)
        for path in sorted(classes.rglob("*.class")):
            entry = ZipInfo(path.relative_to(classes).as_posix())
            jar.writestr(entry, path.read_bytes(), compress_type=ZIP_DEFLATED)
    return classes


def main():
    parser = ArgumentParser()
    parser.add_argument("libraries", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--velocity", type=Path)
    parser.add_argument("--checker-qual", type=Path, help="Checker Qual jar for Velocity API tests")
    args = parser.parse_args()
    libraries = sorted(p for p in args.libraries.rglob("*.jar") if "26.3.build" not in str(p))
    api = [p for p in libraries if p.name.startswith("purpur-api-")]
    if len(api) != 1 or sha256(api[0].read_bytes()).hexdigest() != API_HASH:
        raise SystemExit("需要 Purpur 26.4.1 build 2668 的 API")
    args.output.mkdir(parents=True, exist_ok=False)
    players = build("CaotaiCupPlayers", MC / "platform/players", args.output, libraries)
    core = build("CaotaiCupCore", MC / "platform/core", args.output, libraries)
    menu = build("CaotaiCupMenu", MC / "platform/menu", args.output, libraries)
    lobby = build("CaotaiCupLobby", MC / "platform/lobby", args.output, [players, core, menu, *libraries])
    game = build("CaotaiCupGamemode_BedWars", MC / "bedwars/plugin", args.output, [players, core, menu, *libraries])
    if args.velocity:
        if sha256(args.velocity.read_bytes()).hexdigest() != "b42e65870c967e066c4ec464fcebfa115658facb676e0cce6077116b094e0b78":
            raise SystemExit("需要 Velocity 4.4.1 build 1")
        proxy = build("CaotaiCupProxy", MC / "platform/proxy", args.output, [args.velocity], "velocity-plugin.json")
        if args.checker_qual:
            proxy_tests = args.output / "proxy-tests"
            dependencies = [proxy, args.velocity, args.checker_qual]
            compile_sources([MC / "platform/proxy/tests/ProxyTests.java"], proxy_tests, dependencies)
            subprocess.run(["java", "-ea", "-cp", os.pathsep.join(map(str, [proxy_tests, *dependencies])),
                            "cn.caotaicup.proxy.ProxyTests"], check=True)
    tests = args.output / "tests"
    test_sources = [*sorted((MC / "bedwars/tests").glob("*.java")),
                    MC / "platform/core/tests/ChatTests.java", MC / "platform/core/tests/EffectTests.java",
                    MC / "platform/menu/tests/ArcadeActivityTests.java",
                    MC / "platform/lobby/tests/LobbyTests.java", MC / "platform/lobby/tests/HandGameTests.java"]
    compile_sources(test_sources, tests, [game, core, lobby, menu, *libraries])
    subprocess.run(["java", "-cp", os.pathsep.join(map(str, [game, tests])),
                    "cn.caotaicup.bedwars.MatchTests"], check=True)
    classpath = os.pathsep.join(map(str, [game, core, lobby, menu, tests, *libraries]))
    for suite in ("cn.caotaicup.bedwars.HistoryTests", "cn.caotaicup.core.ChatTests",
                  "cn.caotaicup.bedwars.ChatIconTests", "cn.caotaicup.core.EffectTests",
                  "cn.caotaicup.menu.ArcadeActivityTests", "cn.caotaicup.lobby.LobbyTests", "cn.caotaicup.lobby.HandGameTests"):
        run_java("java", ["-ea", "-cp", classpath, suite])


if __name__ == "__main__":
    main()
