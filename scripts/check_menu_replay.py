# SPDX-License-Identifier: GPL-3.0-only
"""Check an isolated CS server's menu capture TSV; never launch the game."""
import argparse
import ast
import csv
import itertools
from pathlib import Path


def check(path):
    targets = {
        "menu_exit": None,
        "menu": "caoren_player_menu.xml",
        "menu_admin": "caoren_admin_menu.xml",
        "vote": "caoren_vote.xml",
        "admin_hold_close": None,
    }
    missing = set(itertools.product(("True", "False"), ("cc", "crc"), targets))
    with path.open(encoding="utf-8-sig", newline="") as stream:
        rows = list(csv.DictReader(stream, delimiter="\t"))
    for i, row in enumerate(rows):
        prefix = row["action"].removeprefix("direct:css_").removesuffix("admin_hold_open")
        if prefix not in ("cc", "crc") or row["action"] != f"direct:css_{prefix}admin_hold_open":
            continue
        group = rows[i:i + 4]
        if len(group) != 4:
            raise ValueError(f"步骤 {i}：按住菜单后缺少切换和退出记录")
        target = group[1]["action"].removeprefix(f"direct:css_{prefix}")
        key = row["root"], prefix, target
        if key not in missing:
            continue
        if [r["action"] for r in group[2:]] != ["direct:css_ccmenu_exit", "direct:css_ccadmin_hold_close"]:
            continue
        admin = row["root"] == "True"
        expected = ("caoren_match_menu.xml" if admin else None,
                    None if target == "menu_admin" and not admin else targets[target], None, None)
        for step, layout in zip(group, expected):
            if step["role"] != row["role"] or step["root"] != row["root"]:
                raise ValueError(f"步骤 {i}：同组玩家或权限不一致")
            state = ast.literal_eval(step["menu"])
            if state.get("layout", []) != ([layout] if layout else []) or bool(state.get("held")) != (
                layout == "caoren_match_menu.xml"
            ):
                raise ValueError(f"步骤 {step['i']}：{step['action']} 预期 {layout}，实际 {state}")
        missing.remove(key)
    if missing:
        raise ValueError(f"缺少以下菜单组合：{sorted(missing)}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("trace", type=Path)
    check(parser.parse_args().trace)
    print("普通玩家和管理员、新旧别名、五种切换路径均通过")
