# SPDX-License-Identifier: GPL-3.0-only
"""Inventory public feature surfaces, compare reviewed inputs and plan regressions."""
import argparse
import csv
import hashlib
import json
import re
import sys
from collections import defaultdict
from pathlib import Path

from mc_public import Policy
from quality_commands import command_names, register
from quality_web import JS_STRING_OR_COMMENT, entries as web_entries

ROOT = Path(__file__).resolve().parents[1]
BASE = ROOT / "docs/quality-baseline.json"
SPLIT = "cs/game-plugin/PluginSplit/"
RESOURCES = "cs/game-plugin/Features/InGameMenu/resources/"
BINARY_ART = {".tga", ".png", ".jpg", ".ico", ".woff2"}
UI_SUFFIXES = BINARY_ART | {".vxml", ".vcss", ".svg", ".vpcf", ".vmat", ".vmdl", ".vtex", ".smd"}
MODULES = {
    "random": ("随机乱斗", "获取、刷新、交易、成长、死亡、换边、重开"),
    "chaos": ("规则轮盘", "抽选与冲突、重抽、叠加、回合恢复"),
    "ability": ("异能", "禁选、分配、技能、断线补位、职业开关、清除"),
    "unbalanced": ("非对称竞技", "购点限额、固定随机互斥、换边和回合恢复"),
    "duel": ("单挑", "准备、配置、掉线、续赛、结算和重开"),
    "infection": ("生化", "感染、装备归还、重生、胜负与重开"),
    "competitive": ("竞技", "开赛、半场、加时、暂停、回滚、结算"),
    "rush": ("RUSH", "出生、攻防、换边及停局恢复"),
    "deathmatch": ("自由死斗", "出生、选枪、击杀补给、重生与退出"),
    "warmup": ("无限热身", "进入、预热、跳过、切图及取消"),
    "core": ("公共底层", "配置恢复、玩家生命周期、模式互切、连局与首次耗时"),
    "menu": ("菜单与界面", "普通玩家和管理员、浏览取消、投票、关闭恢复输入"),
    "qol": ("辅助功能", "个人设置、换肤、伤害查询、可见范围与重连"),
    "admin": ("管理", "权限、目标、成功公示、失败私聊、撤销"),
    "mini": ("小游戏", "进入、按键、得分、退出、重复启动"),
    "bridge": ("网站桥接", "绑定、准入、重连、乱序重放、结束上报"),
    "web": ("网站", "登录、建房、报名、选项回退、开赛、断线、结算再开"),
    "records": ("战绩", "中止不记、重复上报、重启查询、录像与权限"),
    "desktop": ("桌面", "安装更新、身份、连接取消、下载、设置还原"),
    "mc": ("MC 目录", "对照历史证据；候场、选图、实战、回厅、再开"),
}
DEPENDENTS = {
    "core": set(MODULES) - {"mc"},
    "bridge": {"web", "records", "desktop", "ability", "competitive"},
    "ability": {"menu", "bridge", "records", "web"},
    "menu": {"core", "qol", "admin", "random", "chaos", "ability"},
    "web": {"desktop", "bridge", "records", "mc"},
    "records": {"web", "bridge", "desktop"},
    "desktop": {"web"},
    "mc": {"web"},
}


def module(path):
    if path.startswith("desktop-client/"):
        return "desktop"
    if path == "web-command-center/src/ability-catalog-contract.json":
        return "ability"
    if path.startswith("web-command-center/"):
        return "records" if "/records/" in path else "web"
    if path.startswith("mc/"):
        return "mc"
    for prefix, key in (("cs/duel-", "duel"), ("cs/web-bridge/", "bridge"),
                        ("cs/mini-games-", "mini"), ("cs/admin-", "admin")):
        if path.startswith(prefix):
            return key
    mode = re.search(r"CaotaiCupGamemode_(\w+)/", path)
    if mode:
        return mode[1].lower()
    if path.startswith("cs/game-plugin/ReleaseResources/"):
        return "qol"
    if "InGameMenu/" in path:
        return "menu"
    if "CaotaiCupQOL" in path:
        return "qol"
    return "core"


def source_files(root, skip):
    for parent, directories, names in root.walk():
        directories[:] = sorted(d for d in directories if d not in skip and not d.endswith(".Tests"))
        for name in sorted(names):
            yield parent / name


def sources():
    roots = ("cs", "desktop-client/src", "web-command-center/src", "web-command-center/pages",
             "web-command-center/public/js", "web-command-center/public/css",
             "web-command-center/public/assets", "web-command-center/public/fonts")
    skip = {"bin", "obj", "build", "node_modules", "ParticleMenu", "Diagnostics", "weaponpaints-plugin",
            "tests", "Properties", "third-party", ".git"}
    required_configs = {"cs/web-bridge/CaotaiCupPlugin/caoren_config.example.json",
                        "cs/game-plugin/module-configs/presets.grass.json",
                        SPLIT + "CaotaiCupGamemode_Random/catalog-source.json",
                        SPLIT + "CaotaiCupGamemode_Chaos/chaos-pool.json"}
    for name in roots:
        for file in source_files(ROOT / name, skip):
            path = file.relative_to(ROOT)
            rel = path.as_posix()
            if rel.startswith(RESOURCES):
                if "development" not in path.parts and file.suffix in UI_SUFFIXES:
                    yield rel
            elif file.suffix in BINARY_ART | {".svg"} and not rel.startswith("cs/"):
                yield rel
            elif rel.startswith(SPLIT + "CaotaiCupGamemode_") and file.suffix == ".json":
                # A new rule table can change play without a C# or command change.
                if (rel not in required_configs and file.name != "caoren_config.json"
                        and not {"runtime", "logs", ".cache"}.intersection(path.parts)
                        and not file.name.endswith((".deps.json", ".runtimeconfig.json"))):
                    yield rel
            elif (file.name.endswith(".example.json") or
                  (file.suffix == ".json" and "module-configs" in path.parts)):
                if rel not in required_configs:
                    yield rel
            elif file.suffix == ".sql" or (file.suffix == ".json" and "lang" in path.parts):
                yield rel
            elif file.name.endswith(".territory.json") or file.name == "CMakeLists.txt":
                yield rel
            elif file.suffix in {".cs", ".csproj", ".cpp", ".ts", ".js", ".cjs", ".mjs", ".cfg", ".html", ".css", ".py", ".tsv"}:
                if ".test." not in file.name:
                    yield rel
    yield "web-command-center/src/ability-catalog-contract.json"
    yield "web-command-center/tsconfig.json"
    yield "desktop-client/build/icon.ico"
    yield from sorted(required_configs)
    for name in ("cs/game-plugin/ReleaseResources", SPLIT + "CaotaiCupQOLs/CaorenWeaponPaints/data",
                 SPLIT + "CaotaiCupQOLs/CaorenWeaponPaints/gamedata"):
        for file in sorted((ROOT / name).rglob("*.json")):
            yield file.relative_to(ROOT).as_posix()
    for file in sorted((ROOT / "desktop-client/scripts").iterdir()):
        if file.suffix in {".py", ".cs", ".js", ".cjs"} and not file.name.startswith("test"):
            yield file.relative_to(ROOT).as_posix()
    yield "mc/publication.json"
    policy = Policy(read("mc/publication.json"))
    # MC verification receipts and local server state are not release inputs (see mc/.gitignore).
    mc_skip = skip | {"test", "out", "target", ".gradle", "runtime", ".runtime", ".kotlin",
                      ".cache", ".assets", "dist", "checks", "logs", "playerdata", "__pycache__"}
    mc_state = {"usercache.json", "ops.json", "whitelist.json", "server.properties"}
    mc_suffixes = {".java", ".kt", ".mcfunction", ".py", ".tsv", ".json", ".yml", ".yaml",
                   ".mcmeta", ".properties", ".toml", ".snbt"}
    for name in sorted(policy.public | {"platform"}):
        for file in source_files(ROOT / "mc" / name, mc_skip):
            rel = file.relative_to(ROOT / "mc").as_posix()
            if file.name not in mc_state and file.suffix in mc_suffixes and policy.allows(rel):
                yield "mc/" + rel
    yield "Directory.Build.props"
    yield "scripts/server-package-manifest.json"
    yield "cs/game-plugin/Features/InGameMenu/audio-events.json"
    for name in ("desktop-client", "web-command-center"):
        yield f"{name}/package.json"
        yield f"{name}/package-lock.json"
    required_pages = ("privacy", "index", "rules", "desktop-update")
    for name in required_pages:
        yield f"web-command-center/public/{name}.html"
    for file in sorted((ROOT / "web-command-center/public").glob("*.html")):
        if file.stem not in required_pages:
            yield file.relative_to(ROOT).as_posix()


def read(path):
    return (ROOT / path).read_text(encoding="utf-8-sig")


def preset_names(rows):
    names = set()
    for row in rows:
        name = row.get("name", "").strip()
        if not name or name.casefold() in names:
            raise ValueError(f"预设名称为空或重复: {name}")
        names.add(name.casefold())
        yield "preset:" + name


def check_menu_resources(entries, desktop):
    layouts = re.search(r"const menuLayouts\s*=\s*\[([^\]]+)\]", desktop)
    styles = re.search(r"const menuStyles\s*=\s*\[\s*\.\.\.menuLayouts,([^\]]+)\]", desktop)
    if not layouts or not styles:
        raise ValueError("请核对客户端菜单资源表")
    names = set(re.findall(r"'(\w+)'", layouts[1]))
    extra = set(re.findall(r"'(\w+)'", styles[1]))
    expected = {f"hud:panorama/layout/custom_game/caoren_{name}.vxml" for name in names}
    expected.update(f"hud:panorama/styles/custom_game/caoren_{name}.vcss" for name in names | extra)
    actual = {entry for entry in entries if entry.startswith("hud:")}
    if expected != actual:
        raise ValueError(f"客户端与游戏的菜单资源清单不一致: {sorted(expected ^ actual)}")


IPC_CALL = re.compile(JS_STRING_OR_COMMENT.pattern +
                      r"|\b(ipcRenderer|ipcMain|ipc|webContents|sender|contents)\s*\??\.\s*"
                      r"(invoke|send|handleOnce|handle|on|once)\s*\(\s*")
IPC_CHANNEL = re.compile(r"""(['"])([^'"\r\n]+)\1\s*[,)]""")


def desktop_messages(text):
    # Keep the host -> window notifications distinct from window -> host events.
    for call in IPC_CALL.finditer(text):
        owner, action = call.groups()
        if not owner:
            continue
        if owner in {"webContents", "sender", "contents"} and action != "send":
            continue  # ordinary Electron lifecycle events
        channel = IPC_CHANNEL.match(text, call.end())
        if not channel:
            raise ValueError(f"未识别的桌面消息: {text[call.start():call.end()+48]}")
        if owner == "ipcRenderer":
            if action in {"invoke", "send"}:
                yield "send", action, channel[2]
            else:
                yield "receive", "notify", channel[2]
        elif action == "send":
            yield "send", "notify", channel[2]
        else:
            yield "receive", "invoke" if action.startswith("handle") else "send", channel[2]


def collect():
    items = defaultdict(set)
    files = defaultdict(dict)

    def include(path):
        key = module(path)
        if key not in MODULES:
            raise ValueError(f"新模式需补验收场景: {path}")
        if Path(path).suffix in BINARY_ART:
            files[key][path] = hashlib.sha256((ROOT / path).read_bytes()).hexdigest()
            return ""
        text = read(path)
        files[key][path] = hashlib.sha256(text.encode()).hexdigest()
        return text

    def catalog(path, section, field):
        data = json.loads(include(SPLIT + path))
        rows = data[section] if section else data
        result = {row[field]: row for row in rows}
        if not result or len(result) != len(rows):
            raise ValueError(f"空目录或重复标识: {path} {section}")
        return result

    menu = "CaotaiCupInGameMenu/"
    for key, filename, section, field in [
        ("random", "catalog.json", "cards", "key"),
        ("chaos", "chaos-rules.json", "games", "id"),
        ("chaos", "chaos-rules.json", "modifiers", "id"),
    ]:
        data = catalog("CaotaiCupGamemode_" + key.title() + "/" + filename, section, field)
        shown = catalog(menu + "EntertainmentCatalog.json", section, field)
        if set(data) != set(shown) or any(row["name"] != shown[i]["name"] for i, row in data.items()):
            raise ValueError(f"游戏与菜单条目不一致: {section}")
        for i, row in data.items():
            items[key].add(f"{section}:{i} {row['name']}")

    for audience in ("Player", ""):
        help_rows = catalog(menu + audience + "CommandHelpCatalog.json", None, "Console")
        for command in help_rows:
            items["menu"].add(f"{audience or 'Admin'}:{command}")
    roles = json.loads(include("web-command-center/src/released-ability-roles.json"))
    items["ability"].update("role:" + key for key in roles)
    # Both the game provider and the website read the release switches.
    files["ability"]["web-command-center/src/released-ability-roles.json"] = files["web"][
        "web-command-center/src/released-ability-roles.json"]
    contract = json.loads(read("web-command-center/src/ability-catalog-contract.json"))["roles"]
    role_ids = {row["id"] for row in contract}
    if len(role_ids) != len(contract) or not roles or not roles.keys() <= role_ids:
        raise ValueError("放行职业与异能契约不匹配")
    settings = read(SPLIT + "CaotaiCupGamemode_Ability/AbilityRoleSettings.cs")
    switches = set(re.findall(r'JsonPropertyName\("([^"]+)"\)', settings))
    if len(set(roles.values())) != len(roles) or not set(roles.values()) <= switches:
        raise ValueError("职业开关未映射到游戏配置或存在重复映射")
    policy = Policy(read("mc/publication.json"))
    items["mc"].update("game:" + name for name in policy.public)
    items["mc"].update("platform:" + name for name in policy.modules)
    arcade = "mc/platform/arcade/arcade.tsv"
    for row in csv.DictReader(read(arcade).splitlines(), delimiter="\t"):
        entry = "entry:" + row["key"]
        if entry in items["mc"]:
            raise ValueError("重复 MC 入口: " + entry)
        items["mc"].add(entry)
    callers, receivers = set(), set()
    registered = {}
    types = read("web-command-center/src/types.ts")
    enum = re.search(r"enum WsEvents\s*\{([^}]+)\}", types)
    if not enum:
        raise ValueError("未找到网站事件表")
    events = dict(re.findall(r"""(\w+)\s*=\s*['"]([^'"]+)['"]""", enum[1]))
    for path in sources():
        text = include(path)
        key = module(path)
        if path.startswith(RESOURCES) and path.endswith((".vxml", ".vcss")):
            items[key].add("hud:" + path.removeprefix(RESOURCES))
            for style in re.findall(r's2r://(panorama/styles/custom_game/[^"]+\.vcss)_c', text):
                if not (ROOT / RESOURCES / style).is_file():
                    raise ValueError(f"缺少界面样式: {style}")
        elif path.endswith("/presets.grass.json"):
            items["core"].update(preset_names(json.loads(text)["presets"]))
        elif path.endswith(".territory.json"):
            level = json.loads(text)["map"]
            if Path(path).name != level + ".territory.json":
                raise ValueError(f"领地地图名与文件不符: {path}")
            items[key].add("territory:" + level)
        elif path.startswith("desktop-client/scripts/"):
            items[key].add("tool:" + Path(path).name)
        elif path.endswith(".cs"):
            for cmd in command_names(path, text):
                register(registered, cmd, key, path)
                items[key].add("command:" + cmd)
            if "/Features/" in path and path.endswith("Feature.cs"):
                items[key].add("feature:" + Path(path).stem)
        elif path.endswith(".cfg"):
            items[key].add("config:" + Path(path).stem)
        elif path.endswith("/game-mode.ts"):
            mode = None
            for tag, value in re.findall(r"\b(id|name): '([\w-]+)'", text):
                if tag == "id":
                    mode = value
                    items[key].add("mode:" + mode)
                elif mode:
                    items[key].add(f"option:{mode}/{value}")
        elif path.endswith(".ts"):
            items[key].update(web_entries(path, text, events))
        elif path.endswith((".js", ".cjs", ".mjs")):
            if key == "desktop":
                for direction, verb, channel in desktop_messages(text):
                    if direction == "send":
                        callers.add((verb, channel))
                    else:
                        receivers.add((verb, channel))
                        items[key].add(("notify:" if verb == "notify" else "ipc:") + channel)
            items[key].add("surface:" + Path(path).stem)
        elif path.endswith(".html"):
            items[key].add("page:" + Path(path).stem)
        elif path.endswith(".csproj"):
            items[key].add("project:" + Path(path).stem)
    check_menu_resources(items["menu"], read("desktop-client/src/workshop-maps.js"))
    if callers != receivers:
        raise ValueError(f"桌面消息收发不配对: {sorted(callers ^ receivers)}")
    for entry in items["menu"]:
        if entry.startswith(("Admin:", "Player:")):
            missing = set(entry.split(":", 1)[1].split(" / ")) - registered.keys()
            if missing:
                raise ValueError(f"帮助中的指令未匹配到注册: {sorted(missing)}")
    phases = types.split("enum GamePhase {", 1)[1].split("}", 1)[0]
    room = read("web-command-center/public/js/web-room.js").split("const phases = {", 1)[1].split("}", 1)[0]
    if "state.phase === 'Scoreboard'" not in read("web-command-center/public/js/web-room.js"):
        raise ValueError("请核查赛后房间的阶段提示")
    for phase in re.findall(r"= '(\w+)'", phases):
        if not re.search(r"\b" + phase + r"\s*:", room):
            raise ValueError("网页房间缺少阶段名称: " + phase)
        items["web"].add("phase:" + phase)
    expectations = defaultdict(dict)
    for row in json.loads(read("docs/quality-cases.json")):
        if row["module"] not in MODULES or not all(row.get(k) for k in ("id", "expected", "test")):
            raise ValueError(f"专项登记不完整: {row}")
        name = "case:" + row["id"]
        key = row["module"]
        inputs = row.get("inputs", [])
        if not isinstance(inputs, list):
            raise ValueError("专项回归的 inputs 必须是路径列表: " + name)
        for path in [row["test"], *inputs]:
            target = (ROOT / path).resolve()
            if not target.is_relative_to(ROOT) or not target.is_file():
                raise ValueError("专项回归文件缺失: " + path)
            content = target.read_bytes() if target.suffix.lower() in BINARY_ART | {".pdf"} else read(path).encode()
            files[key][path] = hashlib.sha256(content).hexdigest()
        if name in items[key]:
            raise ValueError("重复专项登记: " + name)
        items[key].add(name)
        expectations[key][name] = row["expected"]
        files[key][name] = hashlib.sha256(json.dumps(row, sort_keys=True).encode()).hexdigest()
    ledger = {}
    for key, (title, scenario) in MODULES.items():
        if not files[key]:
            raise ValueError("未找到模块: " + key)
        fingerprint = hashlib.sha256(json.dumps(files[key], sort_keys=True).encode()).hexdigest()
        ledger[key] = dict(title=title, scenario=scenario, fingerprint=fingerprint,
                           entries=sorted(items[key]), expectations=expectations[key])
    return ledger, files


def impact(changed):
    affected = set(changed)
    for key in changed:
        affected.update(DEPENDENTS.get(key, {"menu", "bridge", "records"}))
    return sorted(affected)


COLUMNS = ["模块", "入口或实现", "复测场景", "版本指纹", "状态", "证据"]


def has_evidence(row):
    # Free-form descriptions and relative paths are both valid. This checks
    # presence, not authenticity or accessibility on another machine.
    value = row["证据"].strip()
    if any(value == row[column].strip() for column in COLUMNS[:-1]):
        return False
    return bool(re.search(r"\w", value)) and value.casefold() not in {
        "待补", "待补充", "无", "暂无", "n/a", "none", "todo", "tbd"
    }


def export_matrix(path, previous, current, files):
    inventory = {
        key: data["entries"] + [p for p in files[key] if not p.startswith("case:")]
        for key, data in current.items()
    }
    history = {}
    previous_names = defaultdict(set)
    stale = set()
    if previous:
        with previous.open(encoding="utf-8-sig", newline="") as stream:
            reader = csv.DictReader(stream, delimiter="\t")
            header = reader.fieldnames or []
            if not set(COLUMNS) <= set(header) or len(header) != len(set(header)):
                raise ValueError("请使用逐项复测表作为历史输入，缺列或表头重复")
            for row in reader:
                if None in row or any(row[k] is None for k in COLUMNS) or not all(row[k].strip() for k in COLUMNS[:4]):
                    raise ValueError(f"历史表第 {reader.line_num} 行不完整")
                key, name = row["模块"], row["入口或实现"]
                if (key, name) in history:
                    raise ValueError("历史表重复项: " + name)
                history[key, name] = row
                previous_names[key].add(name)
                if key not in current or row["版本指纹"] != current[key]["fingerprint"]:
                    stale.add(key)
        # A scanner change or truncated report can change the inventory without
        # changing the source digest. Never sign off its surviving rows by accident.
        stale.update(key for key, names in inventory.items()
                     if key not in previous_names or previous_names[key] != set(names))
        stale = set(impact(stale))
    with path.open("x", encoding="utf-8-sig", newline="") as out:
        writer = csv.writer(out, delimiter="\t")
        writer.writerow(COLUMNS)
        for key, data in current.items():
            for name in inventory[key]:
                old = history.get((key, name))
                status, evidence = "待核验", ""
                scenario = data.get("expectations", {}).get(name, data["scenario"])
                if old and has_evidence(old):
                    needs_review = key in stale or old["复测场景"] != scenario
                    status = "待复测" if needs_review else old["状态"].strip() or "待核验"
                    evidence = old["证据"]
                writer.writerow([key, name, scenario, data["fingerprint"], status, evidence])


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--write", action="store_true", help="确认差异后登记新基线，不表示测试通过")
    parser.add_argument("--only", choices=sorted(MODULES), nargs="+", help="只登记指定模块，保留其他待核对差异")
    parser.add_argument("--matrix", type=Path, help="导出本地逐项复测表，拒绝覆盖已有结果")
    parser.add_argument("--carry", type=Path, help="从上次逐项表继承未受影响且有证据的结果")
    args = parser.parse_args()
    if args.only and not args.write:
        parser.error("--only requires --write")
    if args.carry and not args.matrix:
        parser.error("--carry requires --matrix")
    current, files = collect()
    before = json.loads(read(BASE)) if BASE.exists() else {}
    changed = sorted(k for k in current.keys() | before.keys() if current.get(k) != before.get(k))
    for key in changed:
        old = set(before.get(key, {}).get("entries", []))
        new = set(current.get(key, {}).get("entries", []))
        print(key, f"+{len(new-old)} -{len(old-new)}", sorted(new ^ old)[:12])
    print("登记项", sum(len(v["entries"]) for v in current.values()), "建议复测", impact(changed))
    if args.matrix:
        export_matrix(args.matrix, args.carry, current, files)
    if not args.write or not changed:
        return int(bool(changed))
    selected = set(args.only or changed)
    updated = {key: value for key, value in before.items() if key not in selected}
    updated.update({key: value for key, value in current.items() if key in selected})
    if updated != before:
        ordered = {key: updated[key] for key in dict.fromkeys([*current, *before]) if key in updated}
        tmp = BASE.with_suffix(".json.tmp")
        tmp.write_text(json.dumps(ordered, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        tmp.replace(BASE)
    pending = sorted(set(changed) - selected)
    if pending:
        print("仍待核对，未登记：", pending)
    return int(bool(pending))


if __name__ == "__main__":
    sys.exit(main())
