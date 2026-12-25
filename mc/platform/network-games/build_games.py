"""Build only the 2.9 network variants; keep standalone descriptors separate."""
from argparse import ArgumentParser
from hashlib import sha256
from pathlib import Path
import re
import sys
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

HERE = Path(__file__).resolve().parent
MC = HERE.parents[1]
sys.path.insert(0, str(MC / "bedwars"))
from build import API_HASH, compile_sources

MODES = {
    "spiritsky": ("spirit-sky", "SkyNetwork", "灵空战锋"),
    "cushion_a": ("cushion-wars/cushion-wars-a", "TurnNetwork", "坐垫战争 回合制"),
    "cushion_b": ("cushion-wars/cushion-wars-b", "RealtimeNetwork", "坐垫战争 即时制"),
}


def descriptor(text, mode, entry, label):
    text = re.sub(r"(?m)^main: (.*\.)\w+$", rf"main: \g<1>{entry}", text)
    text = re.sub(r"(?m)^description: .*", "description: " + label, text)
    text = re.sub(r"(?m)^version: .*", "version: '2.9.2'", text)
    text = re.sub(r"(?m)^api-version: .*", "api-version: '26.4.1'", text)
    if mode == "cushion_a":
        # The proxy owns travel; never register the old shutdown command or debug command.
        text = re.sub(r"(?ms)^  maps:.*?(?=^  cw:)|^  cwprobe:.*?(?=^permissions:)|^  cushionwars.probe:.*\Z", "", text)
    if mode.startswith("cushion_"):
        prefix = "cushionwars" if mode == "cushion_a" else "cushionwarsb"
        text = text.rstrip() + f"\n  {prefix}.match:\n    default: false\n"
    return text.rstrip() + "\ndepend: [CaotaiCupCore, CaotaiCupMenu, CaotaiCupPlayers]\n"


def build(libraries, common, output):
    jars = sorted(p for p in libraries.rglob("*.jar") if "26.3.build" not in str(p))
    api = [p for p in jars if p.name.startswith("purpur-api-")]
    if len(api) != 1 or sha256(api[0].read_bytes()).hexdigest() != API_HASH:
        raise ValueError("需要 Purpur 26.4.1 build 2668 库")
    output.mkdir(parents=True, exist_ok=False)
    dependencies = [common / "CaotaiCupCore.jar", common / "CaotaiCupMenu.jar", *jars]
    catalog = ["[games]"]
    for mode, (folder, entry, label) in MODES.items():
        project = MC / folder
        src = project / "plugin/src/main"
        classes = output / mode
        files = [*sorted((src / "java").rglob("*.java")), *sorted(HERE.glob("Network*.java")),
                 *sorted((project / "network").glob("*.java"))]
        compile_sources(files, classes, dependencies)
        target = output / f"CaotaiCupGamemode_{mode}.jar"
        with ZipFile(target, "x") as archive:
            for root in (classes, src / "resources"):
                for path in sorted(p for p in root.rglob("*") if p.is_file()):
                    name = path.relative_to(root).as_posix()
                    data = path.read_bytes()
                    if name == "plugin.yml":
                        data = descriptor(data.decode(), mode, entry, label).encode()
                    archive.writestr(ZipInfo(name), data, compress_type=ZIP_DEFLATED)
        catalog.append(f'{mode} = "{label}"')
        print(target.name, sha256(target.read_bytes()).hexdigest())
    (output / "modes.toml").write_text("\n".join(catalog) + "\n", encoding="utf8", newline="\n")


if __name__ == "__main__":
    parser = ArgumentParser()
    parser.add_argument("libraries", type=Path)
    parser.add_argument("common", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    build(args.libraries, args.common, args.output)
