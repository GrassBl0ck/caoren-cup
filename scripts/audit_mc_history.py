# SPDX-License-Identifier: GPL-3.0-only
"""Read an offline arcade evidence bundle. The JSON output is local-only."""
import argparse
import csv
import hashlib
import json
import re
import sys
from pathlib import Path


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def unique(pairs):
    out = {}
    for key, value in pairs:
        require(key not in out, f"duplicate: {key}")
        out[key] = value
    return out


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique)


def table(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream, delimiter="\t"))


def changes(old, new):
    return {k: [old.get(k), new.get(k)] for k in sorted(old.keys() | new.keys())
            if old.get(k) != new.get(k)}


def audit(root, candidate):
    variants = root / "variants"
    journey = root / "journey"
    cycles = root / "cycles"
    pins = {}

    def pin(path, expected=None):
        path = path.resolve()
        key = path.relative_to(root.parent).as_posix()
        if key not in pins:
            pins[key] = digest(path)
        require(not expected or pins[key] == expected, f"hash mismatch: {key}")
        return key

    def load(path):
        pin(path)
        return read(path)

    report = load(variants / "逐项验收.json")
    require(set(report["files"]) == {"plays.json", "teamplays.json", "ui-verified.json",
            "state-verified.json", "map-matrix.json", "extra-dungeon.json",
            "verified-release.json", "installed-v42.json", "local42-verified.json"}, "manifest")
    for name, entry in report["files"].items():
        pin(variants / name, entry["sha256"])
    edition = report["edition"]
    release = load(variants / "verified-release.json")
    require(edition == release["version"] == report["installation"]["controller"], "edition")
    require(edition == "v42", "unreviewed bundle edition")
    stage = variants / edition
    baseline = load(stage / "input.json")
    require(len(baseline) == release["inputs"], "input count")
    require(len(baseline) == 899, "unexpected baseline size")
    outputs = load(stage / "outputs.json")
    require(len(outputs) == 25, "output count")
    for name, sha in outputs.items():
        pin(stage / name, sha)
    current = {p.relative_to(candidate).as_posix(): digest(p)
               for p in (candidate / "mc").rglob("*") if p.is_file()}
    catalog = "mc/platform/arcade/arcade.tsv"
    require(current.get(catalog) == baseline[catalog] == outputs["arcade.tsv"], "catalog drift")
    games = unique((r["key"], r) for r in table(stage / "arcade.tsv"))
    by_name = unique((r["name"], k) for k, r in games.items())
    party = {k for k, r in games.items() if int(r["quickplay"])}
    deltas = {}
    for old in (journey / "cup16", cycles / "v21", variants / "v38", variants / "v39"):
        pin(old / "arcade.tsv")
        prior = unique((r["key"], r) for r in table(old / "arcade.tsv"))
        require(prior.keys() == games.keys(), old.name)
        deltas[old.name] = {
            "inputs": changes(load(old / "input.json"), baseline),
            "catalog": {k: list(changes(prior[k], row)) for k, row in games.items()
                        if row != prior[k]},
            "outputs": changes(load(old / "outputs.json"), outputs),
        }

    checklist = load(journey / "checklist.json")
    sheet = journey / "玩家核查表.tsv"
    pin(sheet)
    entries = {}
    for line, row in enumerate(table(sheet), 2):
        key = by_name[row["入口"]]
        require(key not in entries, key)
        refs = []
        for batch in re.split(r"[;+]", row["证据批次"]):
            batch = batch.strip()
            if "audit" in batch:
                path = root.parent / (root.name + "-" + batch) / "交接.md"
            else:
                path = journey / (batch + ".log")
            refs.append(pin(path))
        entries[key] = dict(row, line=line, refs=refs, scope="历史入口抽验；当前端到端未测")
    require(entries.keys() == games.keys() and len(entries) == checklist["unique"] == 78, "entries")

    for key, entry in entries.items():
        entry["catalog_changes"] = deltas["cup16"]["catalog"].get(key, [])
    records = unique((r["key"], r) for r in report["records"])
    matches = unique((r["key"], r) for r in load(cycles / "results.json"))
    acceptance = load(cycles / "acceptance.json")
    roster = load(variants / "state-verified.json")["roster"]["records"]
    ui = load(variants / "ui-verified.json")
    require(records.keys() == matches.keys() == roster.keys() == ui["books"].keys() == party
            and len(party) == 62, "party keys")
    require(sum(r["endCondition"] == "常驻场地个人目标" for r in records.values()) == 3
            and acceptance["matches"] == 59 and acceptance["fields"] == 3, "end conditions")

    def verify_run(run):
        folder = variants / run["path"]
        pin(folder / "result.json", run["resultHash"])
        pin(folder / "observations.jsonl", run["observationsHash"])
        require(read(folder / "result.json")["ok"] is True, run["path"])

    plays = load(variants / "plays.json")["plays"]
    teams = load(variants / "teamplays.json")["cases"]
    bonus = load(variants / "extra-dungeon.json")["attempts"]
    for run in plays + list(ui["cases"].values()):
        verify_run(run)
    for case in teams:
        require(case["references"], case["ledger"])
        pin(root.parent / case["ledger"])
        for ref in case["references"]:
            pin(root.parent / ref["source"])
    for key, item in records.items():
        m = matches[key]
        require(item["name"] == games[key]["name"] == m["name"]
                and item["quickplay"] == int(games[key]["quickplay"]) == m["quickplay"]
                and m["status"] == ("field" if item["endCondition"] == "常驻场地个人目标" else "pass") and m["result"] and m["replay"], key)
        data = Path(m["data"])
        pin((cycles if data.parts[0] == "runs" else root.parent) / data)
        if key in acceptance["rechecks"]:
            item["recheck"] = pin(Path(acceptance["rechecks"][key]["log"]))
        state = roster[key]
        require(state["source"] == item["menu"] and state["solo"] == item["solo"], key)
        require(load(variants / "runs" / item["menu"] / "result.json")["ok"], key)
        pin(variants / "runs" / item["menu"] / "observations.jsonl", state["raw"])
        book = ui["books"][key]
        require(state["book"] == book["sha256"]
                and ui["cases"][book["run"]]["source"]["args"]["key"] == key, key)
        item["book"] = dict(book, build=ui["cases"][book["run"]]["build"])
        item["cycle"] = {k: val for k, val in m.items() if k != "evidenceBase"}
        require(item["sources"], key)
        for ref in item["sources"]:
            if ref["file"] == "plays.json":
                n = ref["position"]
                require(1 <= n <= len(plays) and plays[n - 1]["key"] == key
                        and plays[n - 1]["path"] == ref["run"], key)
            elif ref["file"] == "teamplays.json":
                require(ref["positions"] and all(1 <= n <= len(teams)
                        and teams[n - 1]["case"]["key"] == key for n in ref["positions"]), key)
            else:
                require(ref["file"] == "extra-dungeon.json"
                        and any(b["path"] == ref["run"] for b in bonus), key)
        item["catalog_changes"] = deltas["v21"]["catalog"].get(key, [])
        item["scope"] = "历史双轮或连续个人目标；分支见 sources，非当前通关证明"

    matrix = load(variants / "map-matrix.json")
    maps = []
    require(matrix["maps"].keys() == matrix["from_spawn"].keys(), "map keys")
    for key, group in matrix["from_spawn"].items():
        require(group == records[key]["maps"] and group.keys() == matrix["maps"][key].keys(), key)
        for name, sample in group.items():
            require(sample["relocations"] == 0 and matrix["maps"][key][name], name)
            if "source" in sample:
                pin(root.parent / sample["source"])
                pin(root.parent / sample["ledger"])
            else:
                pin(variants / sample["run"] / "rounds.jsonl")
            maps.append(dict(key=key, name=name, sample=sample, scope="历史原生出生点样本"))
    require(len(matrix["maps"]) == 10 and len(maps) == 40, "maps")

    choices, switches = [], []
    for setting, check in ui["tested"].items():
        run = ui["cases"][check["run"]]
        key = check["key"]
        values = check["values"]
        require(run["source"]["args"]["key"] == key and key in party
                and values and len(set(values)) == len(values), setting)
        source = dict(key=key, setting=setting, label=check["label"], run=run["path"],
                      build=run["build"], scope="历史菜单交互；非实战组合")
        if check["picker"]:
            choices.extend(dict(source, value=value) for value in values)
        else:
            require(len(values) == 2, setting)
            switches.append(dict(source, values=values))
    require(len(choices) == ui["choices"] == 503 and len(switches) == ui["binary"] == 9
            and len(ui["tested"]) - len(switches) == ui["pickers"] == 59, "settings")
    return dict(edition=edition, scope="历史协议模拟；仅离线核查，未复跑",
                drift=changes(baseline, current), deltas=deltas, entries=entries,
                records=records, maps=maps, choices=choices, switches=switches, sha256=pins)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path)
    parser.add_argument("candidate", type=Path)
    parser.add_argument("--verify", type=Path, help="compare with an existing local index")
    args = parser.parse_args()
    result = audit(args.bundle.resolve(), args.candidate.resolve())
    if args.verify:
        previous = read(args.verify)
        changed = list(changes(previous, result))
        require(not changed, f"index changed: {changed}")
        print("OK: historical index unchanged")
    else:
        sys.stdout.reconfigure(encoding="utf-8")
        print(json.dumps(result, ensure_ascii=False, indent=2, sort_keys=True))


if __name__ == "__main__":
    try:
        main()
    except (OSError, KeyError, IndexError, ValueError, TypeError) as error:
        sys.exit(f"audit failed: {error}")
