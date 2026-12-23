"""MC 2.9 packaging: build first-party components, keep external worlds out."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
from zipfile import ZipFile


LEGACY_HASH = "5ba1fe1594c40252c6679a8d7f3b4e1430d0b9e0269fa473a8dc559e39ca12c5"
LEGACY_JARS = (
    "cushion-wars/cushion-wars-a/plugins/CushionWarsProbe-0.1.0.jar",
    "cushion-wars/cushion-wars-b/plugins/CushionWarsRealtime-0.1.0.jar",
    "experiments/cross-era/plugins/CrossEraCombat-0.1.0-dev.jar",
    "spirit-sky/plugins/CaorenSpiritSky.jar",
    "experiments/cross-era/plugins/CrossEraProbe-0.0.1-stage03.jar",
)
COMMON = ("CaotaiCupCore", "CaotaiCupMenu", "CaotaiCupPlayers")
ROLES = {
    "proxy": ("CaotaiCupProxy",),
    "lobby": (*COMMON, "CaotaiCupLobby"),
    "game": (*COMMON, "CaotaiCupGamemode_BedWars"),
}
PLUGIN_VERSION = "2.9.0-dev"


def file_hash(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def legacy_plugins(bundle, selected, mc, work):
    """Only reuse a pinned release if the legacy source set and contents still match."""
    if file_hash(bundle) != LEGACY_HASH:
        raise ValueError("Expected the original v2.7.2 MC archive")
    with ZipFile(bundle) as archive:
        inputs = ("cushion-wars/", "cross-era-pvp/", "spirit-sky/", "third-party/")
        current = {p.relative_to(mc).as_posix(): p for p in selected}
        names = {p for p in current if p.startswith(inputs)}
        original = {p.removeprefix("source/") for p in archive.namelist() if p.startswith("source/")}
        if names != {p for p in original if p.startswith(inputs)}:
            raise ValueError("Legacy source list changed; rebuild legacy components")
        for name in sorted(names):
            old = archive.read("source/" + name)
            if current[name].read_bytes().replace(b"\r\n", b"\n") != old.replace(b"\r\n", b"\n"):
                raise ValueError("Legacy input changed; rebuild: " + name)
        jars = []
        for entry in LEGACY_JARS:
            path = work / Path(entry).name
            with path.open("xb") as output:
                output.write(archive.read(entry))
            jars.append(path)
    return jars


def validate_proxy(path):
    with ZipFile(path) as jar:
        meta = json.loads(jar.read("velocity-plugin.json"))
        if (jar.testzip() or meta.get("id") != "caotaicup" or meta.get("name") != "CaotaiCupProxy"
                or meta.get("version") != PLUGIN_VERSION
                or meta.get("main") != "cn.caotaicup.proxy.CaotaiCupProxy"
                or "cn/caotaicup/proxy/CaotaiCupProxy.class" not in jar.namelist()):
            raise ValueError("Wrong Velocity plugin identity or missing entry point")


def stage_network(mc, work, stage, args, *, validate_plugin, pack_datapack, copy):
    built = work / "network-build"
    command = [sys.executable, "-B", mc / "bedwars/build.py", args.purpur_libraries,
               built, "--velocity", args.velocity]
    if args.checker_qual:
        command.extend(["--checker-qual", args.checker_qual])
    with (work / "network-build.log").open("wb") as log:
        subprocess.run(command, check=True, stdout=log, stderr=subprocess.STDOUT)
    plugins = {}
    root = stage / "network"
    for role, names in ROLES.items():
        for name in names:
            jar = built / (name + ".jar")
            if name not in plugins:
                if role == "proxy":
                    validate_proxy(jar)
                else:
                    validate_plugin(jar, name, PLUGIN_VERSION)
                plugins[name] = file_hash(jar)
            copy(jar, root / role / "plugins" / jar.name)
    menu = root / "lobby/world/datapacks/caotaicup-menu.zip"
    menu.parent.mkdir(parents=True)
    pack_datapack(mc / "platform/menu/pack", menu)
    copy(menu, root / "game/world/datapacks" / menu.name)
    resource = root / "control/caotaicup.zip"
    resource.parent.mkdir()
    subprocess.run([sys.executable, "-B", mc / "platform/pack/build_pack.py", resource], check=True)
    with ZipFile(resource) as archive:
        if archive.testzip() or "pack.mcmeta" not in archive.namelist():
            raise ValueError("Invalid public resource pack")
    return {
        "pluginVersion": PLUGIN_VERSION, "minecraft": "26.4.1", "purpurBuild": 2668,
        "velocity": "4.4.1 build 1", "velocitySha256": file_hash(args.velocity),
        "purpurSha256": "2c5b990c0524a3d28fc93987fc6880c65f06d44568416aeb71a317497fd3e886",
        "plugins": plugins, "menuSha256": file_hash(menu),
        "resourcePackSha256": file_hash(resource),
        "resourcePackSha1": hashlib.sha1(resource.read_bytes()).hexdigest(),
        "mapsBundled": False, "requiresExternalLobby": True,
    }
