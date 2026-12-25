"""Offline checks against the three built optional JARs; never starts a server."""
from argparse import ArgumentParser
from contextlib import chdir
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile
import os

from build_games import MC, HERE, MODES, compile_sources
from build import run_java


def run(libraries, common, games, work):
    jars = sorted(p for p in libraries.rglob("*.jar") if "26.3.build" not in str(p))
    dependencies = [common / "CaotaiCupCore.jar", common / "CaotaiCupMenu.jar", *jars]
    sources = [HERE / "tests/NetworkTests.java"]
    for mode, (folder, entry, _) in MODES.items():
        jar = games / f"CaotaiCupGamemode_{mode}.jar"
        with ZipFile(jar) as archive:
            if archive.testzip() or entry not in archive.read("plugin.yml").decode():
                raise ValueError(f"Invalid network artifact: {mode}")
            if any(file.endswith(("Tests.class", "Test.class")) for file in archive.namelist()):
                raise ValueError(f"Test class in {mode}")
        dependencies.insert(0, jar)
        project = MC / folder
        sources += sorted((project / "network/tests").glob("*.java"))
        if mode == "spiritsky":
            sources.append(project / "tests/RuleTests.java")
        else:
            sources += sorted((project / "plugin/src/test/java").rglob("*.java"))

    tests = work / "tests"
    compile_sources(sources, tests, dependencies)
    services = tests / "META-INF/services"
    services.mkdir(parents=True)
    for interface, impl in (("registry.RegistryAccess", "TestRegistries"), ("ServerBuildInfo", "TestBuildInfo")):
        (services / ("io.papermc.paper." + interface)).write_text(
            f"com.caoren.cushionwars.realtime.{impl}\n", encoding="utf8")
    classpath = os.pathsep.join(map(str, [tests, *dependencies]))
    for source in sources:
        if not source.stem.endswith(("Tests", "Test")):
            continue
        package = source.read_text(encoding="utf-8-sig").split("package ", 1)[1].split(";", 1)[0]
        target = package + "." + source.stem
        run_java("java", ["-ea", "-Dstdout.encoding=UTF-8", "-Dstderr.encoding=UTF-8",
                          "-cp", classpath, target, work])


if __name__ == "__main__":
    parser = ArgumentParser()
    parser.add_argument("libraries", type=Path)
    parser.add_argument("common", type=Path)
    parser.add_argument("games", type=Path)
    args = parser.parse_args()
    with TemporaryDirectory(prefix="optional-tests-") as folder:
        inputs = (args.libraries.resolve(), args.common.resolve(), args.games.resolve())
        # The Paper substitute can initialize a relative logs/latest.log.
        with chdir(folder):
            run(*inputs, Path(folder))
