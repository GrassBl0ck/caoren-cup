"""MC network packaging: build first-party components, keep external worlds out."""
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
import subprocess
import sys
import tomllib
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo
from mc_public import Policy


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
PLUGIN_VERSION = "2.10.0"
BEDWARS_VERSION = PLUGIN_VERSION
OPTIONAL_GAMES = {
    "spiritsky": ("CaorenSpiritSky", "SkyNetwork"),
    "cushion_a": ("CushionWarsProbe", "TurnNetwork"),
    "cushion_b": ("CushionWarsRealtime", "RealtimeNetwork"),
}
ARENA_GAMES = {
    "terrain": ("地形武器", "TerrainPlugin"),
    "blastball": ("爆破球", "BlastBallPlugin"),
    "chain": ("连锁爆破", "ChainPlugin"),
    "gravity": ("引力战争", "GravityPlugin"),
    "disaster": ("有生命的灾难", "DisasterPlugin"),
    "ricochet": ("弹射竞技", "RicochetPlugin"),
    "grapple": ("飞钩大乱斗", "GrapplePlugin"),
    "devour": ("方块吞噬者", "DevourPlugin"),
    "vector": ("重力竞技场", "VectorPlugin"),
}
CROSSAGE = {"crossage": ("跨时代 PvP", "CrossAge")}


def file_hash(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def check_ocm_api(path):
    """Match the combat project's compile-only OCM dependency, never ship its JAR."""
    with ZipFile(path) as archive:
        required = ("OldCombatMechanicsAPI", "PlayerModesetChangeEvent")
        if any(f"kernitus/plugin/OldCombatMechanics/api/{name}.class" not in archive.namelist()
               for name in required):
            raise ValueError("OldCombatMechanics v2.8.0 API classes missing")
        descriptor = archive.read("plugin.yml").decode("utf-8-sig")
        if (not re.search(r"(?m)^name:\s*['\"]?OldCombatMechanics['\"]?\s*$", descriptor)
                or not re.search(r"(?m)^version:\s*['\"]?2\.8\.0['\"]?\s*$", descriptor)
                or archive.testzip()):
            raise ValueError("Expected an intact OldCombatMechanics v2.8.0 JAR")


def rebuild_combat(mc, work, libraries, ocm_jar):
    """Build only production classes and declared resources; OCM stays external."""
    check_ocm_api(ocm_jar)
    project = mc / "cross-era-pvp/combat"
    classes = work / "combat-classes"
    classes.mkdir()
    deps = [*sorted(libraries.glob("*.jar")), ocm_jar]
    arguments = ["-proc:none", "-encoding", "UTF-8", "--release", "25", "-cp",
                 os.pathsep.join(map(str, deps)), "-d", classes,
                 *sorted((project / "src/main/java").rglob("*.java"))]
    argfile = work / "combat-args.txt"
    argfile.write_text("\n".join(json.dumps(str(arg), ensure_ascii=False) for arg in arguments),
                       encoding="utf8")
    with (work / "combat-build.log").open("wb") as log:
        subprocess.run(["javac", "@" + str(argfile)], check=True, stdout=log, stderr=subprocess.STDOUT)
    output = work / "CrossEraCombat-0.1.0-dev.jar"
    resources = project / "src/main/resources"
    with ZipFile(output, "x") as archive:
        for path in sorted(classes.rglob("*.class")):
            name = path.relative_to(classes).as_posix()
            if not name.startswith("com/caoren/crossera/"):
                raise ValueError("Unexpected CrossEraCombat class: " + name)
            archive.writestr(ZipInfo(name), path.read_bytes(), compress_type=ZIP_DEFLATED)
        for name in ("plugin.yml", "config.yml"):
            raw = (resources / name).read_bytes()
            if name == "plugin.yml":
                raw = raw.replace(b"${version}", b"0.1.0-dev")
            archive.writestr(ZipInfo(name), raw, compress_type=ZIP_DEFLATED)
        archive.writestr(ZipInfo("META-INF/LICENSE"), (project / "LICENSE").read_bytes(),
                         compress_type=ZIP_DEFLATED)
    return output


def rebuild_standalone(selected, mc, work, libraries):
    """Run the normal 26.3 builds in a fresh tree, without touching existing dist/ or build/."""
    api = libraries / "paper-api-26.3.build.223-stable.jar"
    if file_hash(api) != "fa309e1f97827079ab40df93d4e5c6dd570137d13623b4655b0693eb0c27f226":
        raise ValueError("Expected Paper 26.3 build 223")
    root = work / "standalone" / "mc"
    for source in selected:
        relative = source.relative_to(mc)
        if relative.parts[0] in {"cushion-wars", "spirit-sky"}:
            target = root / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(source, target)
    jars = {}
    with (work / "standalone-build.log").open("wb") as log:
        for variant, name in (("a", "CushionWarsProbe"), ("b", "CushionWarsRealtime")):
            project = root / "cushion-wars" / ("cushion-wars-" + variant)
            lib = project / "plugin/lib"
            lib.mkdir(parents=True, exist_ok=True)
            for jar in libraries.glob("*.jar"):
                shutil.copyfile(jar, lib / jar.name)
            subprocess.run([sys.executable, "-B", project / "tools/build_plugin.py"],
                           check=True, stdout=log, stderr=subprocess.STDOUT)
            jars[name + "-0.1.0.jar"] = project / "dist" / (name + "-0.1.0.jar")
        spirit = root / "spirit-sky/plugin"
        subprocess.run([sys.executable, "-B", spirit / "build.py"], check=True,
                       stdout=log, stderr=subprocess.STDOUT)
        output = Path((spirit / "build/latest.txt").read_text(encoding="utf8").strip())
        if output.resolve().parent != (spirit / "build").resolve():
            raise ValueError("Spirit Sky build escaped staging")
        jars["CaorenSpiritSky.jar"] = output / "CaorenSpiritSky.jar"
    return jars


def legacy_plugins(bundle, selected, mc, work, libraries=None):
    """For each reused binary, require both pinned archive and unchanged sources."""
    if file_hash(bundle) != LEGACY_HASH:
        raise ValueError("Expected the original v2.7.2 MC archive")
    with ZipFile(bundle) as archive:
        inputs = ("cross-era-pvp/", "third-party/")
        if libraries is None:
            inputs += ("cushion-wars/", "spirit-sky/")
        current = {p.relative_to(mc).as_posix(): p for p in selected}
        names = {p for p in current if p.startswith(inputs)}
        original = {p.removeprefix("source/") for p in archive.namelist() if p.startswith("source/")}
        if names != {p for p in original if p.startswith(inputs)}:
            raise ValueError("Legacy source list changed; rebuild legacy components")
        for name in sorted(names):
            old = archive.read("source/" + name)
            if current[name].read_bytes().replace(b"\r\n", b"\n") != old.replace(b"\r\n", b"\n"):
                raise ValueError("Legacy input changed; rebuild: " + name)
        rebuilt = rebuild_standalone(selected, mc, work, libraries) if libraries else {}
        jars = []
        for entry in LEGACY_JARS:
            path = work / Path(entry).name
            if path.name in rebuilt:
                jars.append(rebuilt[path.name])
                continue
            if libraries and not entry.startswith("experiments/cross-era/"):
                raise ValueError("Missing rebuilt plugin: " + entry)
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


def build_additional_modes(mc, work, libraries, built, combat):
    """Use each project's existing builder. Never copy an entire build directory."""
    builders = {
        "terrain": [mc / "terrain/build.py", libraries],
        "blastball": [mc / "blastball/build.py", libraries],
        "arena": [mc / "platform/arena/build.py", libraries],
        "legacy": [mc / "platform/legacy-games/build_legacy.py", libraries, built, combat],
    }
    for key, args in builders.items():
        output = work / (key + "-build")
        with (work / (key + "-build.log")).open("xb") as log:
            subprocess.run([sys.executable, "-B", *args, output], check=True, cwd=work,
                           stdout=log, stderr=subprocess.STDOUT)
    # The local legacy builder also makes the partyhub adapter. It isn't a public game.
    result = {}
    for mode in ARENA_GAMES:
        key = mode if mode in ("terrain", "blastball") else "arena"
        result[mode] = work / (key + "-build") / f"CaotaiCupGamemode_{mode}.jar"
    result["crossage"] = work / "legacy-build/CaotaiCupGamemode_crossage.jar"
    return result


def check_public_modes(mc, modes):
    policy = Policy((mc / "publication.json").read_bytes())
    denied = set(modes) - policy.allowed_ids
    if denied:
        raise ValueError("Unapproved network games: " + ", ".join(sorted(denied)))


def validate_resource_pack(mc, resource):
    policy = Policy((mc / "publication.json").read_bytes())
    with ZipFile(resource) as archive:
        if archive.testzip() or "pack.mcmeta" not in archive.namelist():
            raise ValueError("Invalid public resource pack")
        for name in archive.namelist():
            path = PurePosixPath(name)
            if (path.is_absolute() or ".." in path.parts or "\\" in name or policy.restricted(name)
                    or path.suffix.lower() in {".ogg", ".mp3", ".wav", ".jar", ".zip"}):
                raise ValueError("Unexpected asset in public resource pack: " + name)
            if (path.parent.as_posix() == "assets/caotaicup/textures/font/chat"
                    and not policy.allows("platform/pack/chat/" + path.name)):
                raise ValueError("Unapproved chat icon: " + name)


def stage_optional(mc, work, stage, libraries, built, menu, validate_plugin, copy, *, combat=None):
    modes = dict(OPTIONAL_GAMES)
    additional = {}
    if combat is not None:
        additional = {**ARENA_GAMES, **CROSSAGE}
        modes.update({key: (f"CaotaiCupGamemode_{key}", info[1])
                      for key, info in additional.items()})
    check_public_modes(mc, modes)
    output = work / "optional-build"
    command = [sys.executable, "-B", mc / "platform/network-games/build_games.py",
               libraries, built, output]
    with (work / "optional-build.log").open("wb") as log:
        subprocess.run(command, check=True, cwd=work, stdout=log, stderr=subprocess.STDOUT)
    catalog = output / "modes.toml"
    games = tomllib.loads(catalog.read_text(encoding="utf8"))["games"]
    if games.keys() != OPTIONAL_GAMES.keys():
        raise ValueError("Unexpected optional game catalog")
    jars = {key: output / f"CaotaiCupGamemode_{key}.jar" for key in games}
    if additional:
        extra = build_additional_modes(mc, work, libraries, built, combat)
        if extra.keys() != additional.keys():
            raise ValueError("Unexpected additional game catalog")
        jars.update(extra)
        games.update({mode: info[0] for mode, info in additional.items()})
    # The launcher only reads control/modes.toml. Never enable unconfigured worlds.
    root = stage / "optional"
    root.mkdir(parents=True)
    with (root / "modes.example.toml").open("x", encoding="utf8", newline="\n") as example:
        example.write("[games]\n")
        for key, label in games.items():
            example.write(f"{key} = {json.dumps(label, ensure_ascii=False)}\n")
    plugins = {}
    for mode, (plugin, entry) in modes.items():
        folder = root / "modes" / mode
        jar = jars[mode]
        validate_plugin(jar, plugin, PLUGIN_VERSION)
        with ZipFile(jar) as archive:
            descriptor = archive.read("plugin.yml").decode("utf8")
            api_version = "26.4" if mode in additional else "26.4.1"
            if (not any(line.startswith("main: ") and line.endswith("." + entry)
                        for line in descriptor.splitlines())
                    or f"api-version: '{api_version}'" not in descriptor):
                raise ValueError("Wrong network entry point: " + mode)
        copy(jar, folder / "plugins" / jar.name)
        for name in COMMON:
            copy(built / (name + ".jar"), folder / "plugins" / (name + ".jar"))
        copy(menu, folder / "world/datapacks" / menu.name)
        plugins[mode] = {"name": games[mode], "plugin": plugin, "sha256": file_hash(jar)}
        if mode == "crossage":
            copy(combat, folder / "plugins" / combat.name)
            plugins[mode].update(experimental=True, requiresExternalOCM=True,
                                 combatJarSha256=file_hash(combat))
    return plugins


def stage_network(mc, work, stage, args, *, validate_plugin, pack_datapack, copy, combat=None):
    # Never compile ignored local classes, private icons, or runtime resources.
    sources = stage / "source"
    built = work / "network-build"
    command = [sys.executable, "-B", sources / "bedwars/build.py", args.purpur_libraries,
               built, "--velocity", args.velocity]
    if args.checker_qual:
        command.extend(["--checker-qual", args.checker_qual])
    with (work / "network-build.log").open("wb") as log:
        subprocess.run(command, check=True, cwd=work, stdout=log, stderr=subprocess.STDOUT)
    plugins = {}
    root = stage / "network"
    for role, names in ROLES.items():
        for name in names:
            jar = built / (name + ".jar")
            if name not in plugins:
                if role == "proxy":
                    validate_proxy(jar)
                else:
                    version = BEDWARS_VERSION if name == "CaotaiCupGamemode_BedWars" else PLUGIN_VERSION
                    validate_plugin(jar, name, version)
                plugins[name] = file_hash(jar)
            copy(jar, root / role / "plugins" / jar.name)
    menu = root / "lobby/world/datapacks/caotaicup-menu.zip"
    menu.parent.mkdir(parents=True)
    pack_datapack(mc / "platform/menu/pack", menu)
    copy(menu, root / "game/world/datapacks" / menu.name)
    optional = stage_optional(sources, work, stage, args.purpur_libraries, built, menu,
                              validate_plugin, copy, combat=combat)
    resource = root / "control/caotaicup.zip"
    resource.parent.mkdir()
    subprocess.run([sys.executable, "-B", sources / "platform/pack/build_pack.py", resource], check=True)
    validate_resource_pack(sources, resource)
    return {
        "pluginVersion": PLUGIN_VERSION, "bedWarsVersion": BEDWARS_VERSION,
        "minecraft": "26.4.1", "purpurBuild": 2668,
        "velocity": "4.4.1 build 1", "velocitySha256": file_hash(args.velocity),
        "purpurSha256": "2c5b990c0524a3d28fc93987fc6880c65f06d44568416aeb71a317497fd3e886",
        "plugins": plugins, "menuSha256": file_hash(menu),
        "resourcePackSha256": file_hash(resource),
        "resourcePackSha1": hashlib.sha1(resource.read_bytes()).hexdigest(),
        "defaultGame": "bedwars", "optionalGames": optional,
        "mapsBundled": False, "requiresExternalLobby": True,
    }
