"""Validate a Caotai Cup arcade directory against the actual wifi-left registry."""
import argparse
import hashlib
import re
import subprocess
from pathlib import Path


HERE = Path(__file__).resolve().parent
COMMIT = "a6cd13ea168584866943720accb9d4b33cb686c4"
HEADER = "key\tcategory\toriginal\tname\ticon\tgoal\trules\tquickplay"
GROUPS = {
    "team": "bedwars spiritsky tntwars sheepwars duel battle blaze ballgame colorstorm ranch gemheist",
    "arena": "terrain blastball chain gravity ricochet grapple devour vector crossage repel poolwar one_arrow job_pvp jumpice pigfight",
    "race": "miner build_parkour blockrace elytra dropper mutouren random_parkour parkourrace lpark bridge_practice platform_drop",
    "party": "chair believer color hotpotever sneak build_guess t_says firstoutwins snow rhythm quizzer",
    "mystery": "gooseduck hideseek live killerever twolf endless_wolf pacman sculk quiet",
    "survival": "disaster disaster/snow zombieever stronghold hunger surgame pillar cloud",
    "mind": "cushion_a cushion_b small_games/chess desk fishing mining finder bomb golf auction sweeper blueprint workshop",
}
CATEGORIES = {key: category for category, games in GROUPS.items() for key in games.split()}
ORIGINALS = set("bedwars spiritsky terrain blastball chain gravity ricochet grapple devour vector quiet disaster cushion_a cushion_b".split())
LOCAL = ORIGINALS | {"gooseduck", "crossage"}
OMITTED = {"small_games/total", "bedwars/message", "boatwars", "car_race", "hide2"}
REGISTRY_HASH = "417ebd5cfc6c046729eccef528e2850b9271a0f00b0eaeffafad3022169c3b44"
MACRO_HASH = "0d1242b625647384fa480fc4121f5a61657f1931290d96391fa868b5409731b1"
ENTRY_HASH = "73ac7afe4da2c197e133988f7d0a69bd03aea710d3f7c70ac92f4e130bd7d553"
JOIN_HASH = "992437ea8d7dc7e3ff17d2a1ed852cc550e6ea29e0a7ee83a0a03d5dbf84ded0"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def pinned_text(path, digest):
    raw = path.read_bytes()
    require(hashlib.sha256(raw).hexdigest() == digest, f"{path.name} differs from {COMMIT}")
    return raw.decode("utf-8")


def read_registry(source):
    lobby = source / "datapacks/map_main/data/minecraft/function/lobby"
    registry = pinned_text(lobby / "quickplay/quickplay_lists.mcfunction", REGISTRY_HASH)
    macro = pinned_text(lobby / "quickplay_info.mcfunction", MACRO_HASH)
    require("scoreboard players set quickplay.id temp 1" in registry, "missing ID seed")
    require("scoreboard players add quickplay.id temp 1" in macro, "missing ID increment")
    entry = pinned_text(lobby / "quickplay/quickplay_entry.mcfunction", ENTRY_HASH)
    join = pinned_text(lobby / "quickplay/quickjoin.mcfunction", JOIN_HASH)
    require('joins."$(id)" set value {command:"$(join)"}' in entry, "missing ID registration")
    require('run function cmd:run_cmd with storage minecraft:quickplay joins."$(id)"' in join,
            "missing ID dispatch")
    calls = re.findall(r'^function minecraft:lobby/quickplay_info .*?join:"function ([^"]+)"', registry, re.M)
    require(len(calls) == 67, f"expected 67 registrations, found {len(calls)}")
    routes = {}
    for number, call in enumerate(calls, start=2):
        if call == "surgame:join":
            key, path = "surgame", "surgame/function/join.mcfunction"
        else:
            require(call.endswith("/join"), f"invalid join call: {call}")
            key, path = call.removesuffix("/join"), f"minecraft/function/{call}.mcfunction"
        require(key not in routes, f"duplicate registration: {key}")
        routes[key] = number
        if key in OMITTED:
            continue
        files = list((source / "datapacks").glob(f"*/data/{path}"))
        require(len(files) == 1 and files[0].stat().st_size > 0, f"{key}: join missing or ambiguous")
        folder = files[0].parent
        start = "resettime" if key == "lpark" else "start"
        require((folder / f"{start}.mcfunction").is_file(), f"{key}: missing {start}")
    require(set(routes) - OMITTED == CATEGORIES.keys() - LOCAL, "unexpected upstream selection")
    return {key: 0 if key in LOCAL else routes[key] for key in CATEGORIES}


def read_materials(api):
    output = subprocess.check_output(
        ["javap", "-J-XX:-UsePerfData", "-public", "-classpath", str(api), "org.bukkit.Material"],
        encoding="utf-8", errors="replace",
    )
    names = set(re.findall(r"static final org\.bukkit\.Material ([A-Z0-9_]+);", output))
    require(len(names) > 1000, "could not read Bukkit Material enum")
    return names


def validate(content, routes, materials):
    lines = content.splitlines()
    require(lines and lines[0] == HEADER, "expected exact UTF-8 header without BOM")
    require(len(lines) == 79, f"expected 78 games, got {len(lines)-1}")
    seen, names = set(), set()
    pages = []
    for line_no, line in enumerate(lines[1:], start=2):
        fields = line.split("\t")
        require(len(fields) == 8 and all(s and s == s.strip() for s in fields), f"invalid row {line_no}")
        key, category, original, name, icon, goal, rules, quickplay = fields
        require(key in CATEGORIES and key not in seen, f"invalid or duplicate key: {key}")
        require(category == CATEGORIES[key], f"{key}: category")
        require(original == str(key in ORIGINALS).lower(), f"{key}: original")
        require(quickplay == str(routes[key]), f"{key}: expected {routes[key]}, got {quickplay}")
        require(name not in names and re.search("[一-龥]", name), f"{key}: invalid display name")
        require(icon in materials and icon != "AIR", f"{key}: invalid icon {icon}")
        require(goal.endswith("。") and goal.count("。") == 1, f"{key}: goal")
        require(not re.search(r"§|·|快捷栏|第[一二三四五六七八九\d]+格|管理员|服务器|quickplay|/trigger", name + goal + rules),
                f"{key}: avoid slot instructions, markup and backend vocabulary")
        book = rules.split("|")
        require(len(book) >= 2 and all(12 <= len(p) <= 85 and p.endswith("。") for p in book),
                f"{key}: unreadable book pages")
        pages.extend(book)
        seen.add(key)
        names.add(name)
    require(seen == set(routes), "missing keys")
    return len(pages), max(map(len, pages))


def negative_tests(content, routes, materials):
    lines = content.splitlines()
    rows = [line.split("\t") for line in lines[1:]]
    upstream = next(row for row in rows if row[0] == "repel")
    for column, value in [(0, "bedwars"), (1, "original"), (2, "true"), (4, "BROKEN_ITEM"),
                          (6, "请打开快捷栏。|请按下第八格。"), (7, "48"), (7, "4"), (7, "0")]:
        bad = upstream.copy()
        bad[column] = value
        changed = content.replace("\t".join(upstream), "\t".join(bad))
        try:
            validate(changed, routes, materials)
        except ValueError:
            continue
        raise AssertionError(f"incorrectly accepted {column}={value}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=Path, default=HERE / "arcade.tsv")
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--api", type=Path, required=True)
    args = parser.parse_args()
    api = args.api
    routes = read_registry(args.source)
    materials = read_materials(api)
    content = args.catalog.read_bytes().decode("utf-8")
    count, longest = validate(content, routes, materials)
    negative_tests(content, routes, materials)
    print(f"PASS: {len(routes)} games; {len(ORIGINALS)} original; {len(LOCAL)} local; "
          f"{len(routes)-len(LOCAL)} upstream; {count} pages, longest {longest}; 8 invalid variants rejected.")
    print(f"Registry: {COMMIT}; API: {api.name}")


if __name__ == "__main__":
    main()
