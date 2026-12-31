"""Offline menu events. Run: python -B mc/platform/menu/tests/replay.py <Purpur libraries>.

Test-only dependencies are read from a local Maven repository, never downloaded
or added to a playable JAR. No server, world, account or client is started.
"""
from argparse import ArgumentParser
from contextlib import chdir
from hashlib import sha256
from pathlib import Path
from subprocess import CalledProcessError
from tempfile import TemporaryDirectory
import os
import sys

HERE = Path(__file__).resolve().parent
MC = HERE.parents[2]
sys.path.insert(0, str(MC / "bedwars"))
from build import API_HASH, compile_sources, run_java


def replay(libraries, repository):
    jars = sorted(p for p in libraries.rglob("*.jar") if "26.3.build" not in str(p))
    api = [p for p in jars if p.name.startswith("purpur-api-")]
    if len(api) != 1 or sha256(api[0].read_bytes()).hexdigest() != API_HASH:
        raise SystemExit("需要 Purpur 26.4.1 build 2668 的 API")
    mockito = repository / "org/mockito/mockito-core/5.17.0/mockito-core-5.17.0.jar"
    mocks = [mockito, repository / "org/objenesis/objenesis/3.3/objenesis-3.3.jar",
             repository / "net/bytebuddy/byte-buddy/1.17.8/byte-buddy-1.17.8.jar",
             repository / "net/bytebuddy/byte-buddy-agent/1.17.8/byte-buddy-agent-1.17.8.jar"]
    missing = [p.name for p in mocks if not p.is_file()]
    if missing:
        raise SystemExit("本地 Maven 库缺少测试依赖：" + ", ".join(missing))

    # Compile the same sources used by each backend. Chain represents the shared arena menu.
    modules = ("platform/core/src", "platform/players/src", "platform/menu/src", "platform/lobby/src",
               "platform/routing", "platform/arena/src", "platform/arena/venues", "chain/src",
               "bedwars/plugin/src/main/java", "terrain/src/main/java", "blastball/plugin/src/main/java")
    sources = [path for module in modules for path in sorted((MC / module).rglob("*.java"))]
    sources.extend(sorted((MC / "platform/network-games").glob("Network*.java")))
    tests = sorted((HERE / "replay").glob("*Test.java"))
    if not tests:
        raise SystemExit("没有找到菜单回放用例")
    with TemporaryDirectory(prefix="mc-menus-") as folder, chdir(folder):
        classes = Path(folder) / "classes"
        compile_sources([*sources, HERE / "replay/MenuRoom.java", *tests], classes, [*mocks, *jars])
        classpath = os.pathsep.join(map(str, [classes, *mocks, *jars]))
        failed = []
        for test in tests:
            package = test.read_text(encoding="utf8").split("package ", 1)[1].split(";", 1)[0]
            try:
                run_java("java", ["-ea", "-javaagent:" + str(mockito), "-cp", classpath, package + "." + test.stem])
            except CalledProcessError:
                failed.append(test.stem)
        if failed:
            raise SystemExit("菜单回放未通过：" + ", ".join(failed))


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("libraries", type=Path)
    parser.add_argument("--repository", type=Path, default=Path.home() / ".m2/repository")
    args = parser.parse_args()
    replay(args.libraries.resolve(), args.repository.resolve())
