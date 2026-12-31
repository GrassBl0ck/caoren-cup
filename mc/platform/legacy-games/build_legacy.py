"""Build the two adapters against an existing, private 04 installation.
The output contains only the adapters, not world data or third-party plugins.
"""
from argparse import ArgumentParser
from pathlib import Path
import sys
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1] / "bedwars"))
from build import compile_sources


def build_adapters(libraries, common, combat, dest):
    dest.mkdir(parents=True, exist_ok=False)
    shared = [common / f"CaotaiCup{name}.jar" for name in ("Core", "Menu", "Players")]
    shared.extend(sorted(libraries.rglob("*.jar")))
    for mode, entry in (("crossage", "CrossAge"), ("partyhub", "PartyHub")):
        classes = dest / mode
        sources = [HERE / "LegacyEntry.java", HERE / f"{entry}.java"]
        dependencies = ["CaotaiCupCore", "CaotaiCupMenu", "CaotaiCupPlayers"]
        if mode == "crossage":
            dependencies.extend(["OldCombatMechanics", "CrossEraCombat"])
        else:
            sources.extend(HERE / name for name in ("ArcadeGame.java", "ArcadeOption.java", "WaitingCompass.java", "ArcadeSetting.java", "LegacySigns.java"))
        compile_sources(sources, classes, shared + ([combat] if mode == "crossage" else []))
        plugin = f"CaotaiCupGamemode_{mode}"
        descriptor = (f"name: {plugin}\nmain: cn.caotaicup.legacy.{entry}\n"
                      "version: '2.10.1'\napi-version: '26.4'\n"
                      f"depend: [{', '.join(dependencies)}]\n")
        with ZipFile(dest / f"{plugin}.jar", "x") as archive:
            archive.writestr(ZipInfo("plugin.yml"), descriptor.encode(), compress_type=ZIP_DEFLATED)
            for file in sorted(classes.rglob("*.class")):
                name = file.relative_to(classes).as_posix()
                archive.writestr(ZipInfo(name), file.read_bytes(), compress_type=ZIP_DEFLATED)
        print(plugin)


if __name__ == "__main__":
    parser = ArgumentParser()
    for key in ("libraries", "common", "combat", "dest"):
        parser.add_argument(key, type=Path)
    args = parser.parse_args()
    build_adapters(args.libraries, args.common, args.combat, args.dest)
