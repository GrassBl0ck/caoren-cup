"""Build an additive adapter pack for a *new* local MiniGames world (never overwrite the original).

The generated functions are adaptations of wifi_left's MiniGames, revision a6cd13e.
Keep the map's LISENCE and credits. The generated pack uses MiniGames Map License 1.0.
"""
import argparse
from hashlib import sha256
from io import BytesIO
import json
from pathlib import Path
import re
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

REGISTRY = "lobby/quickplay/quickplay_lists"
REGISTRY_HASH = "417ebd5cfc6c046729eccef528e2850b9271a0f00b0eaeffafad3022169c3b44"
ENABLED = "if score #enabled cc.arcade matches 1"
BLOCK = f"execute {ENABLED} run return 0"
CREDITS = "# MiniGames by wifi_left, MiniGames 地图许可证 1.0。草台杯修改：适配选关、管理、候场、旁观与回厅，修正计时、名单和提示。\n"
# Coordinates of the actual signs on this revision. Some functions update the block at ~ ~ ~.
SIGNS = {
    "auction/sign/gold": "-450 -44 376",
    "auction/sign/rounds": "-454 -44 376",
    "ballgame/settings/score": "778 -30 -173",
    "ballgame/settings/time": "778 -29 -173",
    "ballgame/settings/type": "788 -30 -173",
    "blaze/settings/mode": "68 81 369",
    "blaze/settings/special": "68 81 371",
    "blaze/settings/time": "68 81 367",
    "blueprint/sign/time": "-505 -44 288",
    "bomb/settings/map": "411 -62 599",
    "bomb/settings/map_all": "411 -63 599",
    "build_guess/settings/time": "-116 -48 296",
    "build_parkour/settings/time": "-16 -48 296",
    "cloud/settings/maps": "691 45 353",
    "cloud/settings/mode": "685 45 353",
    "desk/modify": "66 6 42",
    "duel/setting": "-111 78 -88",
    "endless_wolf/settings/daytime": "-367 21 623",
    "endless_wolf/settings/nighttime": "-367 21 625",
    "endless_wolf/settings/round": "-367 21 624",
    "finder/sign/mode": "76 -7 572",
    "finder/sign/time": "72 -7 572",
    "firstoutwins/settings/map_id": "202 -34 91",
    "golf/settings/map": "-122 -59 118",
    "golf/settings/map_all": "-121 -59 118",
    "golf/settings/scorereset": "-120 -59 118",
    "hideseek/settings/hunter": "406 2 -437",
    "hideseek/settings/map": "412 2 -432",
    "hideseek/settings/nodes": "406 1 -437",
    "hotpotever/maps/last": "-65 61 -81",
    "hotpotever/maps/next": "-67 61 -81",
    "hotpotever/mode_setting/last": "-67 61 -85",
    "hotpotever/mode_setting/next": "-65 61 -85",
    "jumpice/settings/layers": "5 33 -149",
    "killerever/maps/change": "-245 -45 -284",
    "killerever/settings/killer_count": "-245 -45 -286",
    "killerever/settings/time": "-245 -45 -282",
    "live/settings/map": "184 -61 379",
    "pigfight/settings/vehicle": "5 32 -203",
    "pigfight/settings/weapon": "5 33 -203",
    "pillar/settings/floor": "-93 -61 482",
    "pillar/settings/time": "-91 -61 482",
    "platform_drop/sign/time": "-363 22 365",
    "quizzer/sign/count": "-450 -44 420",
    "ranch/sign/p1_time": "-505 -44 541",
    "ranch/sign/p2_time": "-501 -44 541",
    "sculk/sign/time": "-360 -12 258",
    "sheepwars/mapselector/last": "497 -60 735",
    "sheepwars/mapselector/next": "497 -60 733",
    "small_games/chess/modify": "90 126 19",
    "snow/mapselector/change": "-22 33 -76",
    "snow/mapselector/change_mode": "-22 33 -72",
    "stronghold/settings/difficulty": "201 -8 190",
    "surgame/changemode": "-43 182 -116",
    "sweeper/sign/difficulty": "-450 -44 288",
    "sweeper/sign/rounds": "-454 -44 288",
    "t_says/settings/round": "189 -51 373",
    "tntwars/mapselector/last": "496 21 241",
    "tntwars/mapselector/next": "496 21 239",
    "twolf/settings/automode": "15 8 36",
    "twolf/settings/mode": "15 6 36",
    "workshop/sign/time": "-505 -44 414",
    "zombieever/modify": "347 76 22",
    "zombieever/modify_mode": "347 76 21",
}


# These functions already grant spectator mode. Supply the missing view only
# after that decision; never move the waiting team or a respawning contestant.
# Coordinates follow the map's death cameras, spread centers and start points.
VIEWS = {
    "repel": "overworld -94 40 62 0 90",
    "twolf": "killerworld 29 24 31 0 90",
    "colorstorm": "overworld 27 23 -259 0 90",
    "chair": "overworld -166 -56 -394 0 90",
    "believer": "overworld 22 24 -65 0 90",
    "color": "overworld 13 38 95 0 90",
    "poolwar": "overworld -93 16 -10 0 90",
    "sneak": "overworld -151 8 -5 0 90",
    "pacman": "overworld -149 -53 -255 0 90",
    "miner": "airworld -96 158 610 0 90",
    "fishing": "overworld -212 -40 351 -90 50",
    "mining": "airworld -183 -23 623 0 90",
    "snow": "overworld -22 27 -74 0 90",
    "jumpice": "overworld 5 26 -147 0 90",
    "one_arrow": "overworld -79 32 200 0 90",
    "build_guess": "parkourworld -129 -43 318 0 90",
    "t_says": "overworld 183 33 373 0 90",
    "build_parkour": "parkourworld -29 -48 318 0 90",
    "blockrace": "airworld 171 -23 203 0 90",
    "firstoutwins": "airworld 206 -22 116 0 90",
    "gemheist": "overworld 673 -30 -336 0 90",
    "sheepwars": "airworld 371 -33 861 0 90",
    "duel": "overworld -315 28 -76 0 90",
    "pigfight": "overworld 5 26 -201 0 90",
    "battle": "overworld 144 40 -340 0 90",
    "endless_wolf": "overworld -317 30 624 0 90",
    "hunger": "airworld 449 -10 -238 0 60",
    "cloud": "airworld 688 37 353 0 90",
    "elytra": "parkourworld 94 100 352 -90 0",
    "bomb": "overworld 424 -55 626 -135 20",
    "golf": "golfworld -59 -30 60 0 90",
    "mutouren": "parkourworld -6 -55 421 -90 0",
    "random_parkour": "parkourworld 11 -54 229 -90 0",
}
MAP_VIEWS = {
    "hotpotever": (("if score hotpot.map board matches ..1", "overworld -83 60 -82 0 90"),
                   ("if score hotpot.map board matches 2", "overworld -72 66 -143 0 90"),
                   ("if score hotpot.map board matches 3..", "overworld -251 -51 -189 90 35")),
    "live": (("if score live.map board matches 0", "overworld 196 -48 255 0 90"),
             ("if score live.map board matches 1", "overworld 174 -46 242 0 90")),
    "desk": (("if score desk.type board matches 1", "lobby -18 8 54 0 90"),
             ("if score desk.type board matches 2", "lobby -18 4 21 0 90")),
    "ballgame": (("if score ballgame.type board matches 1", "overworld 884 -44 -173 0 90"),
                 ("if score ballgame.type board matches 0", "overworld 783 -38 -173 0 90"),
                 ("if score ballgame.type board matches 4", "overworld 783 -38 -173 0 90")),
    "finder": (("unless score finder.mode board matches 1", "overworld 74 -39 633 180 45"),),
}

# Upstream only brings players on a combat team (or a role tag) back.
# Reuse its join after scoring and only for the spectators that it skipped.
LATE_RETURNS = {
    "repel": ("over", "wait.repel"),
    "gemheist": ("over/tp", "gemheist.wait"),
    "twolf": ("over/tpback", "wait.wolfpeople"),
    "tntwars": ("over/tp", "wait.tntwars"),
}
ROUND_ROLES = {
    "build_guess": ("become_runner", "become_builder"),
    "build_parkour": ("become_runner", "become_builder"),
    "pacman": ("p_next_round",),
    "live": ("p_next_round",),
    "t_says": ("p_next_round",),
}
LATE_RANKS = {"mining", "fishing", "finder", *ROUND_ROLES}


def spectator_commands(game):
    commands = []
    # Zombie story mode can revive on the same tick. Blaze deaths also
    # call spec, so only its join call site may set the tag.
    if game not in {"zombieever", "blaze"}:
        commands.append("tag @s[gamemode=spectator] add cc.arcade.late")
    views = MAP_VIEWS.get(game, ())
    if game in VIEWS:
        views = (("", VIEWS[game]),)
    for condition, view in views:
        world, coords = view.split(" ", 1)
        check = f" {condition}" if condition else ""
        commands.append(f"execute if entity @s[gamemode=spectator]{check} in minecraft:{world} run tp @s {coords}")
    if game == "surgame":
        commands.append("execute if entity @s[gamemode=spectator] in airworld "
                        "run tp @s @e[type=marker,tag=sur.tp,sort=random,limit=1]")
    return commands


def live_ranks(game, text):
    # Each existing calc/highest call includes ties. Snapshot its winners and
    # value, then show a single list instead of swapping teams just to print a
    # personalised line for every position. No rank tags survive this call.
    lines = []
    rank = 0
    for line in text.splitlines():
        if "tellraw " in line or "run team join " in line:
            continue
        if "run team leave @s" not in line:
            lines.append(line)
            continue
        rank += 1
        lines.append(line.replace("team leave @s", f"tag @s add cc.arcade.rank{rank}"))
        lines.append(f"scoreboard players operation #rank{rank} temp = {game}.max board")
    if rank != 3:
        raise ValueError(f"原作即时排名格式发生变化：{game}")
    unit = {"blockrace": "米", "elytra": "米", "mutouren": "米", "finder": "个彩蛋"}.get(game, "分")
    rows = ["§6当前排名"]
    for pos in range(1, 4):
        tag = f"cc.arcade.rank{pos}"
        rows.extend([f"  §e{pos}. ", {"selector": f"@a[tag={tag}]"},
                     " §b", {"score": {"name": f"#rank{pos}", "objective": "temp"}}, unit])
        check = f"execute if entity @a[tag={tag}]"
        if pos < 3:
            check += f" unless entity @a[tag=cc.arcade.rank{pos+1}]"
        lines.append(f"{check} run tellraw @a[team={game}] {json.dumps(rows, ensure_ascii=False)}")
    for pos in range(1, 4):
        lines.append(f"tag @a[tag=cc.arcade.rank{pos}] remove cc.arcade.rank{pos}")
        lines.append(f"scoreboard players reset #rank{pos} temp")
    return "\n".join(lines) + "\n"


LABELS = {
    "请小心！游戏即将开始！": "即将开始", "请小心不要摔下去了！": "小心脚下，别掉下去",
    "准备中… 查看展示台当前订单与加工指引！": "到展示台查看订单和加工方法",
    "SNEAK 贪吃蛇游戏": "贪吃蛇", "Cloudwars": "云端争霸",
    "Battle Box": "羊毛争夺战", "BATTLE BOX": "羊毛争夺战",
    "Preparing Fighting!": "选好装备，准备抢占中央", "Start Fighting!": "把中央九格换成己方羊毛",
    "Believe yourself !": "红色地板马上就会消失", "TNT Wars": "炸药大战",
    "Zombie Day >>> ": "僵尸围城  ", "Zombie Day": "僵尸围城", "烽火燎原": "燎原烽火",
    "混合模式（掘一死战 + TNTRUN）": "混合模式，注意脚下的雪", "TNTRUN模式": "踏雪塌陷模式",
    "爆炸弓模式模式": "爆炸弓模式", "灾难 · 雪灾": "雪灾",
    " 秒 · 右键彩色回答物品作答": " 秒内右键选答案", " 分 · 总分 ": " 分，总分 ",
    " 张 · 自动换下一张": " 张，准备下一张", "轮 · 第 ": "轮第 ",
    "本场结算中 · 自动旁观": "本场正在结算，先观战",
    "对局进行中 · 旁观中": "正在观战", "旁观中 · 下一场可参加": "正在观战，下局可以参加",
    " | 时间限制 Time Limit | 剩余：": "  剩余：", "时间限制 Time Limit | 剩余：": "剩余：",
    "Repeling War": "击退游戏", "Block Believer": "信仰方块", "Duel Game": "战桥",
    "Hot Potato": "烫手的山芋", "Parkour Race": "陷阱跑酷",
    "你不在是": "你不再是", "Unknown (玩家已退出或排名失效)": "玩家已退出或排名失效",
    "[GAMEOVER] ": "", "[INFO] ": "", "[I] ": "", "[MESSAGE]": "",
    "/trigger hub set 1": "/l", "/trigger hub": "/l",
}


def feedback(name, text):
    if name in ("zombieever/talks/pre/4", "zombieever/spec"):
        text = re.sub(r"CD: (?:\\u00a7|§)e10tick", "冷却：§e0.5 秒", text)
        text = text.replace("可使用次数：", "初始次数：").replace("消耗能量：", "消耗经验等级：")
    # Only player-facing lines, never selectors in scoring functions, custom
    # item IDs or tests against the original item names.
    lines = []
    game = name.split("/", 1)[0]
    if name == game + "/show_rank":
        return live_ranks(game, text)
    if name == "twolf/over/tpback":
        lines.append("tag @a[tag=wolf.tip] remove wolf.toupaoed")
    timed_result = name.endswith("/over/timeout") and f"function minecraft:{game}/over/all" in text
    visible_timer = " actionbar " in text and name.endswith("/step/wait_time")
    for line in text.splitlines():
        if name == "repel/givethings" and line.startswith("give "):
            line = line.replace("Repel Bow", "击退弓").replace("Repel", "击退棒")
            line = line.replace("Use it to Shoot Down Other Players", "把对手打下平台")
        if "tellraw " not in line and "title @" not in line and not ("bossbar set " in line and " name " in line):
            lines.append(line)
            continue
        if "请坐和放宽" in line or (name.startswith("twolf/job/") and "这是你的身份" in line and " subtitle " in line):
            continue
        if name == "small_games/chess/over_all" and line.startswith("tellraw ") and "后传送" in line:
            line = 'tellraw @a[team=chestgame] ["§e5 秒后返回候场。"]'
        if name in {"live/over", "pacman/over", "build_guess/over", "t_says/over", "build_parkour/over"} and "后传送" in line:
            if line.startswith("tellraw "):
                continue
            if " subtitle " in line:
                line = f'title @a[team={game}] subtitle ["§e5 秒后返回候场"]'
        if name == "snow/over" and "[SNOW]" in line:
            alive = "@a[team=play.snow,gamemode=adventure]"
            lines.append(f'execute unless entity {alive} run tellraw @a ["§e本局无人获胜。"]')
            line = f'execute if entity {alive} run tellraw @a ["§a获胜者：",{{"selector":"{alive}"}}]'
        if name == "twolf/start" and "10秒后将会进入黑夜" in line:
            continue
        if name == "snow/start" and " title " in line:
            line = line.replace("SNOW", "雪崩大作战")
        if name == "snow/tntrun/setting/change":
            for key, description in (("TNTRUN", "踏雪塌陷"), ("Normal", "掘一死战"), ("Dig and Run", "混合")):
                line = line.replace(f"§a[Settings] §bNow the game mode changes to §e{key} §bmode.",
                                    f"§a已切换为{description}模式。")
        if name in {"live/start", "pacman/start"} and " subtitle " in line and "游戏将在" in line:
            continue
        if game in {"live", "pacman"} and name.endswith("/start") and "tellraw @a[" in line:
            if "游戏规则" in line or "游戏将在" in line:
                continue  # next_round already sends the actual timer and a personal hint.
        if name in {"live/p_next_round", "pacman/p_next_round"} and line.startswith("tellraw @s "):
            hint = "躲开追杀者，尽量晚被抓到。" if game == "live" else "踩金块捡豆子，小心追捕者。"
            line = f'title @s actionbar ["§e{hint}"]'
        if game == "desk" and "轮合" in line:
            line = line.replace("这不是你们的轮合。", "还没轮到你们出牌。")
        if name.startswith("desk/touzi/confirm") and "出牌小结" in line:
            # Never change the original cost or score, only explain zero-point plays.
            line = line.replace(r"§7---------------------\n", "").replace(r"\n§7---------------------", "")
            line = line.replace(r"本次出牌小结:\n", "本次  ").replace(r"出牌小结:\n", "本回合  ")
            line = line.replace(r"\n§b防御:", "  §b防御:")
            if name.startswith("desk/touzi/confirm/"):
                no_points = "if score touzi.tmp.attack board matches 0 if score touzi.tmp.defend board matches 0"
                lines.append(f'execute {no_points} run tellraw @s ["§e本次没有得分。请分开出攻击和防御，没写数值的技能要配数字骰子。"]')
                lines.append("execute if score touzi.tmp.attack board matches 1.. run " + line)
                line = ("execute if score touzi.tmp.attack board matches 0 "
                        "if score touzi.tmp.defend board matches 1.. run " + line)
        if name == "color/second" and "color.round" in line and " actionbar " in line:
            line = line.replace(" run title ", " if score color.round tick matches 1.. run title ")
        if name == "tntwars/start":
            if line.startswith("tellraw ") and "TNT Wars" in line:
                continue
            line = line.replace(r"\u00a78| \u00a76游戏开始", "").replace("你的同侧为你的队友", "站在同一侧的都是队友")
        if name.startswith("battle/addscore/") and "本局，" in line:
            line = line.replace("本局，", "本回合").replace("胜利，获得一分", "获胜，得 1 分")
        if name == "battle/second" and "bossbar set" in line:
            line = line.replace("本局剩余时间", "本回合剩余时间")
        if name == "blaze/during/out" and "请等待下一局" in line:
            line = 'tellraw @s ["§e本回合已出局。"]'
        if name == "blaze/during/round_start":
            # The opening round and all later rounds share this function.
            if "下一局开始" in line:
                line = 'title @a[tag=blaze.player] title ["§a回合开始"]'
            if "开始你的战斗吧" in line:
                line = 'title @a[tag=blaze.player] subtitle ""'
        if name == "blaze/during/timewarning_waiting_2" and "下一局游戏将在" in line:
            line = line.replace("下一局游戏将在", "下一回合将在 ")
            line = line.replace(r"\u00a7cs", "§c 秒")
        if name == "blaze/getakill" and "100 Coin" in line:
            line = 'tellraw @s ["§6击杀奖励：+100 金币"]'
        if name == "poolwar/die" and " died." in line:
            line = 'tellraw @a[team=pw.play] [{"selector":"@s"},"§e 体力耗尽，出局了。"]'
        if name.startswith(("blaze/during/police/round_win/", "blaze/during/pvp/round_win/")):
            line = line.replace("本局游戏结束", "本回合结束").replace("本局", "本回合")
            side = name.rsplit("/", 1)[1]
            if side in ("a", "b") and line.startswith("title @a[tag=blaze.player] title "):
                # Winners already receive their own main title in this same tick.
                line = line.replace("tag=blaze.player]", f"tag=blaze.player,team=!blaze.team.{side}]")
        if name == "blaze/during/prepare_next_round":
            if "下一局将在" in line:
                continue
            if "你已经打了" in line:
                # Police rounds alternate sides; the complete-match counter
                # is still zero after the first half. Show the live scores.
                line = ('tellraw @a[tag=blaze.player] ["§9A 队 ",'
                        '{"score":{"name":"blaze.score.a","objective":"board"},"color":"yellow"},'
                        '" §7: §cB 队 ",{"score":{"name":"blaze.score.b","objective":"board"},"color":"yellow"},'
                        '"§b，5 秒后开始下一回合。"]')
        if name == "tntwars/second" and "你的队友：" in line:
            # The selector includes the recipient, even in a one-on-one game.
            line = line.replace(r"\u00a7c你的队友：", "在场：")
        # Both games send the real countdown just after assigning teams.
        if name in {"ranch/resetover", "gemheist/resetover"} and line.startswith("title @a[team="):
            continue
        if name == "ranch/resetover" and line.startswith("tellraw ") and "阶段一" in line:
            line = 'tellraw @a[tag=ranch.play] ["§c红队找红边坑，§9蓝队找蓝边坑。§e自己掉进坑会被击倒。"]'
        if name == "gemheist/resetover" and line.startswith("tellraw ") and "中央宝石" in line:
            line = 'tellraw @a[team=gemheist.wait] ["§e右键拾取宝石，带回自家仓库。先存满 9 颗，或 5 分钟结束时库存最多的一队获胜。"]'
        if name == "pigfight/over/draw" and "run title @s title" in line:
            # Keep the shared result and subtitle, not another main title over it.
            continue
        if name == "pigfight/over/over" and line.startswith("title @a[team=pigfight] title "):
            lines.append('execute unless entity @a[team=pigfight,gamemode=adventure] '
                         'run tellraw @a[team=pigfight] ["§e本局无人获胜。"]')
            line = 'title @a[team=pigfight,gamemode=!adventure] title ["§6游戏结束"]'
        if name == "pigfight/true_start":
            if line.startswith("title @a[team=pigfight] title "):
                line = 'title @a[team=pigfight] title "§6开战！"'
            if line.startswith("title @a[team=pigfight] subtitle "):
                lines.append('execute if score pigfight.settings.vehicle board matches 3 '
                             'run title @a[team=pigfight] subtitle "§e徒步作战，限时 6 分钟"')
                line = ('execute unless score pigfight.settings.vehicle board matches 3 '
                        'run title @a[team=pigfight] subtitle "§e骑乘作战，限时 6 分钟"')
        if name == "golf/player_hit_ball":
            # One swing, one readout. The rest of the table is watching this same ball.
            if line.startswith("tellraw @s ") and "golf.scb.tmp" in line:
                continue
            if line.startswith("title @a[team=golf] actionbar "):
                line = ('title @a[team=golf] actionbar ["§e本杆消耗 ",'
                        '{"score":{"name":"golf.scb.tmp","objective":"board"},"color":"gold"},'
                        '"  §e本洞累计 ",{"score":{"name":"@s","objective":"golf.nowroundscore"},"color":"aqua"}]')
        if name == "ballgame/bowls/second" and '"name":"@s"' in line:
            # A global tick has no player score. Resolve personal fields as the
            # recipient; spectators have no turn number or score of their own.
            line = line.replace(r"\u00a7", "§").replace("轮·第 ", "轮 第 ")
            common, marker, _ = line.partition(" §8| §b你的")
            if not marker:
                raise ValueError("无法识别室内滚球的个人计分提示")
            lines.append(common.replace("team=ballgame]", "team=ballgame,tag=!bowl.player]") + '"]')
            line = line.replace("run title @a[team=ballgame]", "as @a[team=ballgame,tag=bowl.player] run title @s")
        if name == "ballgame/bowls/start" and line.startswith("tellraw @a[team=ballgame] ") and "室内滚球" in line:
            line = ('tellraw @a[team=ballgame] ["§6室内滚球 §e在黄色羊毛内用矛击球，左键轻推，右键重击。'
                    '球离开黄区就算出手。\\n§a准度赛定顺序，正式打 3 轮。每轮最接近目标球的人得 1 分，同距并列各得 1 分。"]')
        if name == "ballgame/start":
            # The mode-specific start function explains the rules once.
            if "ballgame.type board matches 2 run tellraw" in line:
                continue
            # The original team draw already supplied the title. Bowls and
            # cuju own their countdowns, so don't send another one first.
            if line.startswith("tellraw @a[team=ballgame]") and "开始" in line:
                continue
            if line.startswith("title @a[team=ballgame] title "):
                continue
            if line.startswith("title @a[team=ballgame] subtitle "):
                line = ('execute unless score ballgame.type board matches 2..3 '
                        'run title @a[team=ballgame] subtitle ["§e5 秒后开始"]')
        if name in {"ballgame/team/a", "ballgame/team/b"} and "是你的队伍" in line and " subtitle " in line:
            continue
        if name == "ballgame/cuju/start":
            if line.startswith("title @a[team=ballgame] title "):
                continue
            if line.startswith("title @a[team=ballgame] subtitle "):
                line = 'title @a[team=ballgame] subtitle ["§e蹴鞠，5 秒后开球"]'
        # Both normal and timeout finishes go through over/all. Report
        # the return there once, after announcing the actual result.
        if name.endswith("/over/over") and game in {"jumpice", "pigfight", "one_arrow",
                                                       "firstoutwins", "disaster", "blockrace"}:
            if "后传送" in line or (" subtitle " in line and "获胜者" in line):
                continue
        if timed_result and " subtitle " in line and "后传送" in line:
            continue
        if name.endswith("/over/all") and "/debug/" not in name and line.startswith("tellraw ") and "后传送" in line:
            if re.search(r"schedule function [^ ]+ 5s", text):
                line = line.split(" [", 1)[0] + ' ["§e5 秒后返回候场。"]'
        if game == "platform_drop":
            line = line.replace('"text":"掉落"', '"text":"高台占水"').replace("掉落 · 最终排名", "高台占水最终排名")
        if "tellraw " in line:
            if name.endswith("/step/wait_start") and "游戏将在" in line:
                if " actionbar " in text and game != "sheepwars":
                    continue
                line = re.sub(r"tellraw (@a\[\S+\]) ", r"title \1 actionbar ", line)
                line = line.replace(r"\u00a7cs \u00a7e后开始", r"\u00a7e 秒后开始")
            if "全局旁观者模式" in line and "/trigger spec set 3" in line:
                line = (line.split(' [', 1)[0] +
                        ' ["§a已开启全局旁观。",{"text":"§e[关闭旁观]",'
                        '"click_event":{"action":"run_command","command":"/trigger spec set 3"}}]')
            if ("[GAMESTART]" in line or "投影MOD" in line or "没有正确返回？" in line
                    or "仅展示前 5 名" in line or name == "repel/givethings" and "你现在可以攻击对手了" in line
                    or visible_timer and "游戏结束" in line and "还有" in line):
                continue
            if "[MESSAGE]" in line and ("游戏开始。" in line or "游戏结束。" in line):
                continue
            if "[I]" in line and "游戏结束" in line and "获胜者" not in line:
                continue
            if name in {"mutouren/win", "elytra/win"} and line.startswith("tellraw @s "):
                continue
            if name == "rhythm/round/end" and ("轮结束" in line or "本轮淘汰" in line):
                continue
            if name in {"rhythm/over/show_self", "sweeper/over/show_self",
                        "blueprint/rank/self_show", "workshop/rank/self_show",
                        "quizzer/rank/self_msg", "auction/rank/self_msg"}:
                # The function also populates reward scores: skip only the
                # duplicate private message for the visible top five.
                line = f"execute unless score @s {game}.rank matches 1..5 run " + line
            if "════" in line and "排名" in line:
                line = line.replace("════", "").replace("\\n", "").replace(" · ", " ")
            if timed_result and "后传送" in line:
                continue
        if timed_result and ("倒计时结束" in line or r'\u00a7c游戏结束"' in line):
            continue
        if name == "repel/givethings" and line.startswith("title "):
            line = line.replace("⚠ 警告", "武器已发放")
        for old, new in LABELS.items():
            line = line.replace(old, new)
        lines.append(line)
    if name == "twolf/over/tpback":
        lines.append("tag @a[tag=wolf.tip] remove wolf.tip")
    return "\n".join(lines) + "\n"


# Single-map spectators do not get a turn. With rotation they become contestants
# only if the original next-map function puts them in its turn queue.
TURN_GAMES = {
    "golf": ("golf", "gaming/next_map", "over/now_round", "golf.map", 3),
    "bomb": ("boom", "round/next_map", "round/now_round_over", "boob.level", 6),
}


def dice_labels(text):
    # Only modify what the player sees. The original confirm/total function
    # reads touzi and number: 2/3 are fixed attack/defence, 4/5 need a number.
    lines = []
    for line in text.splitlines():
        if " give @s " not in line:
            lines.append(line)
            continue
        value = re.search(r"touzi:([0-5]),number:(\d+)", line)
        label = re.search(r'custom_name="([^"]+)"', line)
        if not value or not label:
            raise ValueError("原作骰面格式发生变化")
        kind, points = value.groups()
        if kind != "1":
            die = re.split(r"(?:\\u00a7|§)7- ", label[1], maxsplit=1)[0].strip()
            die = die.replace("Command Block", "命令方块")
            if kind == "0":
                face = "§7空白面"
            else:
                action = "§c攻击" if kind in ("2", "4") else "§b防御"
                face = action + (" " + points if kind in ("2", "3") else "（配数字）")
            line = line[:label.start(1)] + die + "  " + face + line[label.end(1):]
        if "_pickaxe[" in line:
            line = line.replace("_pickaxe[", '_pickaxe[tooltip_display={hidden_components:["minecraft:attribute_modifiers"]},')
        lines.append(line)
    return "\n".join(lines)


def tnt_supplies(packs, result):
    # Keep item models, drop weights and the map's numeric custom_data intact.
    path = "data/minecraft/loot_table/tntwars/tnttool2.json"
    table = json.loads((packs / "map_all" / path).read_text("utf-8-sig"))
    names = {
        "TNT - Minecart": "炸药矿车", "TNT": "炸药", "Creeper": "苦力怕",
        "Fireball": "火球", "TNT Rain": "炸药雨", "Creeper Rain": "苦力怕雨",
        "Fireball Rain": "火球雨", "Long-Way TNT": "远程炸药", "TNT BOW": "炸药弓",
    }
    for entry in table["pools"][0]["entries"]:
        components = entry["modifier"]["components"]
        title = components["minecraft:custom_name"]
        name = title.split("§l", 1)[1].split("§", 1)[0]
        translated = names.pop(name)
        components["minecraft:custom_name"] = title.replace(name, translated)
    if names:
        raise ValueError(f"缺少炸药大战道具：{names}")
    result[path] = (json.dumps(table, ensure_ascii=False, indent=2) + "\n").encode()


def round_feedback(read, add, packs, result):
    # Achievements are personal. Keep the original criteria and on-screen
    # toast without broadcasting roles or eliminations to other rooms.
    for name in ("twolfstart", "chess_in_mc", "dropper", "endless_wolf_sign",
                 "hide_animal_died", "hide_block_animal", "i_am_colorblindness",
                 "i_cant_believe_myself", "pool_cold_underwater", "potato_boom"):
        award = f"data/minecraft/advancement/games/{name}.json"
        data = json.loads((packs / "advancements" / award).read_text("utf-8-sig"))
        if name == "pool_cold_underwater":
            data["display"]["description"] = ["这冬天也太冷了吧！冬泳怪鸽都经受不住。"]
        data["display"]["announce_to_chat"] = False
        result[award] = json.dumps(data, ensure_ascii=False).encode()
    add("twolf/tips/new_game",
        'tellraw @s ["§e用工具选玩偶，再点确认选择。§7彩色皮甲标出你的选择，钻石护腿标出正在行动的人。"]')
    add("twolf/start", read("twolf/start")
        .replace("§a§l屠边", "§a屠边，狼人消灭全部平民或全部神职即可获胜")
        .replace("§c§l屠城", "§c屠城，狼人要消灭所有好人"))

    # The role draw and rulebook provide the rest. Keep the original attribution.
    add("endless_wolf/tips",
        'tellraw @s ["§a吸血鬼之夜  §7wifi-left\'s MiniGames\\n'
        '§e幸存者要撑到救援。亲手击杀任何人，自己也会出局。"]')
    # Day one starts on the same tick as the private identity draws.
    add("endless_wolf/start", "data remove storage caotaicup:arcade vampire\n" + "\n".join(
        line for line in read("endless_wolf/start").splitlines()
        if not line.startswith("title @a[team=play.endwolf] ")))
    add("endless_wolf/time/day", "\n".join(
        "execute unless score endwolf.round board = endwolf.round state run " + line
        if line.startswith("title @a[team=play.endwolf] ") else line
        for line in read("endless_wolf/time/day").splitlines()))
    for role, hint in (("vampire", "白天躲开阳光，入夜再出击"), ("normal", "白天搜集物资，入夜提防吸血鬼")):
        name = f"endless_wolf/job/{role}"
        add(name, "\n".join(f'title @s subtitle ["§e{hint}"]' if line.startswith("title @s subtitle ") else line
                            for line in read(name).splitlines()))

    # Re-enter each waiting area exactly once. Joining changes game mode in
    # golf and team in snow, so handle the destination cohort first.
    for game, first, second in (
            ("golf/over/tp", "team=golf,gamemode=spectator", "team=golf,gamemode=adventure"),
            ("snow/over", "team=play.snow", "team=wait.snow")):
        lines = read(game).splitlines()
        one, two = (next(i for i, line in enumerate(lines)
                         if label in line and "/join" in line) for label in (first, second))
        if game == "snow/over":
            lines[one-1], lines[two-1] = lines[two-1], lines[one-1]
        lines[one], lines[two] = lines[two], lines[one]
        text = "\n".join(lines)
        if game == "golf/over/tp":
            text = re.sub(r'(?m)^bossbar set minecraft:golf name .*$', 'bossbar set minecraft:golf name ["§6高尔夫"]', text)
        add(game, text)

    add("color/start", read("color/start").replace("色盲派对", "色盲大战")
        .replace("Shine your eyes !", "看清样本，站到同色地板上"))
    add("color/over", read("color/over").replace("色盲派对", "色盲大战"))
    add("desk/touzi/tips",
        'tellraw @s ["§e对准靶心右键放骰子，再点「确认出牌」。\\n'
        '§f红字进攻，蓝字防御。没有数值的技能要配数字骰子，攻防分开出。\\n'
        '§a每回合可以出牌多次。出完后点「结束回合」。"]')
    add("desk/touzi/round/new_round", "\n".join(
        line for line in read("desk/touzi/round/new_round").splitlines()
        if not line.startswith(("tellraw @a[team=deskgame]", "title @a[team=deskgame]"))))
    for name, current, other in (("atrun", "a", "b"), ("bturn", "b", "a")):
        key = "desk/touzi/round/" + name
        text = []
        for line in read(key).splitlines():
            if line.startswith("tellraw @a[team=deskgame]"):
                line = (f'title @a[team=deskgame,tag=touzi.team.{other}] actionbar '
                        f'["§e你在 {other.upper()} 队，等待 {current.upper()} 队出牌"]')
            if "run title @s subtitle " in line:
                line = line.split(" subtitle ")[0] + f' subtitle ["§f你在 {current.upper()} 队，右键靶心放骰子"]'
            text.append(line)
        add(key, "\n".join(text))

    # An item frame is a block attachment: the 26.4.1 loader expects
    # its anchor when loading the entity, before applying summon offsets.
    table = read("desk/touzi/reset")
    for side in ("a", "b"):
        marker = f"execute as @e[tag=touzi.{side},type=marker] at @s run "
        summon = "summon minecraft:item_frame ~ ~0.5 ~ {"
        original, = (line for line in table.splitlines() if line.startswith(marker + summon))
        target = "caotaicup:arcade/dice/frame_" + side
        add(target, "$" + summon + "Pos:$(Pos),block_pos:$(Pos)," + original.removeprefix(marker + summon))
        table = table.replace(original, marker + "function " + target + " with entity @s")
    add("desk/touzi/reset", table)

    # sur.reset is the next Y coordinate, not a percentage. Count completed
    # layers independently and never touch the clone or scheduling commands.
    reset = read("surgame/reset/process")
    if reset.count(" run clone ") != 245 or "sur.reset board matches -64 run clone " not in reset:
        raise ValueError("原作生存游戏重置范围发生变化")
    steps = []
    for line in reset.splitlines():
        if line.startswith("title @a[team=wait.sur] "):
            continue
        steps.append(line)
        if line == "scoreboard players add sur.reset board 1":
            steps.extend([
                "scoreboard players add #sur.layers cc.arcade 1",
                "scoreboard players add #sur.refresh cc.arcade 1",
                'execute if score #sur.refresh cc.arcade matches 10.. run title @a[team=wait.sur] subtitle '
                '["§b地图进度：",{"score":{"name":"#sur.layers","objective":"cc.arcade"}}," / 245 层"]',
                "execute if score #sur.refresh cc.arcade matches 10.. run scoreboard players set #sur.refresh cc.arcade 0",
            ])
    add("surgame/reset/process", "\n".join(steps))
    for phase, messages in (
        ("start", [
            "scoreboard players set #sur.layers cc.arcade 0",
            "scoreboard players set #sur.refresh cc.arcade 9",
            "title @a[team=wait.sur] times 0 260 5",
            'title @a[team=wait.sur] title ["§e正在准备地图"]',
        ]),
        ("end", [
            "scoreboard players reset #sur.layers cc.arcade",
            "scoreboard players reset #sur.refresh cc.arcade",
            "title @a[team=wait.sur] reset",
            'title @a[team=wait.sur] title ["§a地图已就绪"]',
        ]),
    ):
        name = "surgame/reset/" + phase
        lines = [line for line in read(name).splitlines()
                 if not line.startswith(("tellraw @a[team=wait.sur] ", "title @a[team=wait.sur] "))]
        add(name, "\n".join(messages + lines).replace(r" \u00a7aSurvival Game", ""))
    for name in ("surgame/second", "surgame/over/over"):
        add(name, read(name).replace(r" \u00a7aSurvival Game", ""))


def golf_round_cost(read, add):
    name = "golf/gaming/map_reset"
    source = read(name)
    if source.count("function minecraft:golf/resets/1") != 1 or "golf.nowroundscore" in source:
        raise ValueError("高尔夫切图逻辑已变，请复核每洞消耗与总分。")
    add(name, "scoreboard players set @a[team=golf] golf.nowroundscore 0\n" + source)


def pillar_rounds(read, add):
    # The original timer setup sits after a return. Reset both clocks
    # before the first tick instead of inheriting the previous round.
    start = "pillar/step/timeout/true_start"
    source = read(start)
    timers = source.split("return 0", 1)
    if len(timers) != 2 or "set pillar.remove.time tick 121" not in timers[1]:
        raise ValueError("幸运之柱缩圈计时入口已变化")
    add(start, timers[0] + timers[1].strip() + "\nscoreboard players set pillar.2second tick 0\nreturn 0")

    # A one- or two-minute round ends before the first shrink.
    name = "pillar/step/wait_time"
    lines = []
    active = "if score pillar.remove.time tick < pillar.time tick"
    for line in read(name).splitlines():
        if " actionbar " in line and "距离" in line and "下一次缩圈" in line:
            lines.append('execute if score pillar.remove.now board matches -1..36 unless score '
                         'pillar.remove.time tick < pillar.time tick run title @a[team=pillar] actionbar '
                         '["§e剩余 ",{"score":{"name":"pillar.time","objective":"tick"},"color":"aqua"},"§e 秒"]')
            line = line.replace(" run title", " " + active + " run title")
        elif line.startswith("execute if score pillar.remove.time tick matches 10 "):
            line = line.replace("matches 10 ", "matches 10 " + active + " ")
        lines.append(line)
    add(name, "\n".join(lines))


def turn_rounds(read, add):
    for game, (team, start, end, _, _) in TURN_GAMES.items():
        name = f"{game}/{start}"
        queue = f"tag @a[team={team},gamemode=!creative,tag=!GLOBAL.SPEC] add {team}.waittoplay"
        text = read(name)
        if text.count(queue) != 1:
            raise ValueError(f"原作轮流上场规则发生变化：{name}")
        text = text.replace(queue, queue + f"\ntag @a[team={team},tag={team}.waittoplay] remove cc.arcade.late")
        text = text.replace("让Ball进洞", "让球进洞").replace("将在5s后开始第一位玩家的操作", "5 秒后第一位玩家开始")
        add(name, text)

        # The next map already announces itself, and the last one goes to results.
        # Bomb inherited two golf selectors here, including a score reset.
        name = f"{game}/{end}"
        lines = [line for line in read(name).splitlines() if "即将开始下一个地图" not in line]
        add(name, "\n".join(lines).replace("team=golf", f"team={team}"))

        name = f"{game}/over/find_highest"
        text = read(name)
        rank = f"team={team},tag=!{game}.ranked"
        if text.count(rank) != 10:
            raise ValueError(f"原作名次统计发生变化：{name}")
        eligible = f"team={team},tag=!GLOBAL.SPEC,tag=!cc.arcade.late"
        text = text.replace(rank, f"{eligible},tag=!{game}.ranked")
        text = text.replace(f"execute as @a[team={team}] at @s run tellraw @s",
                            f"execute as @a[{eligible}] at @s run tellraw @s")
        # Tied winners share one broadcast. Keep the per-person award calls.
        winners = f"@a[team={team},tag={game}.win]"
        for command in ("title", "tellraw"):
            text = text.replace(f"execute as {winners} run {command} @a",
                                f"execute if entity {winners} run {command} @a")
        text = text.replace("You Win", "你赢了").replace("你获得了这把比赛的胜利！", "恭喜获得第一名")
        text = text.replace("[GOLF]", "[高尔夫]").replace("[拆弹达人]", "[拆弹专家]")
        add(name, turn_standings(text, game, team))


def turn_standings(text, game, team):
    """Completion and ranking are independent when time expires."""
    win = f"@a[team={team},tag={game}.win]"
    title = f"execute if entity {win} run title {win}"
    completed = f"cc.arcade.{game}.completed"
    failed = "未进洞" if game == "golf" else "未完成拆弹"
    score = '{"score":{"name":"@s","objective":"' + game + '.score"},"color":"gold"}'
    lines = []
    for line in text.splitlines():
        if line.startswith(title + " title "):
            lines += [
                f'execute as {win} if entity @s[tag={completed}] run title @s title ["§6总分第一名"]',
                f'execute as {win} unless entity @s[tag={completed}] run title @s title ["§e{failed}"]',
            ]
        elif line.startswith(title + " subtitle "):
            lines.append(f'execute as {win} run title @s subtitle ["§a总分：",{score}]')
        elif "获胜者：" in line:
            # 越过截止时间并不等于完成。保留并列排名，没人完成时不播报胜者。
            condition = f"if entity @a[team={team},tag={completed},tag=!GLOBAL.SPEC,tag=!cc.arcade.late]"
            lines.append(line.replace("execute if entity", "execute " + condition + " if entity", 1)
                         .replace("获胜者：", "总分第一名："))
        else:
            lines.append(line)
    if not any("总分第一名" in line and "title @s title" in line for line in lines):
        raise ValueError(f"{game}: 轮流游戏排名结构已变")
    lines.append(f"tag @a[tag={completed}] remove {completed}")
    return "\n".join(lines)


def puzzle_rounds(read, add):
    name = "fishing/charge_coin"
    add(name, read(name)
        .replace("上钩了！但你得到了一个稀有的的垃圾：", "钓到了稀有杂物：")
        .replace("上钩了！但你得到了一个好一点点的垃圾：", "钓到了杂物：")
        .replace("上钩了！但你得到了一个垃圾：", "钓到了杂物：")
        .replace("上钩了！你钓到了差一点点的宝藏：", "钓到了宝藏："))
    for game, team, path, success, actor, failed in (
        ("golf", "golf", "gaming", "player_shot", "@s", "未进洞"),
        ("bomb", "boom", "round", "success", "@a[gamemode=adventure,team=boom,limit=1]", "未完成拆弹"),
    ):
        completed = f"cc.arcade.{game}.completed"
        name = f"{game}/start"
        add(name, f"tag @a[team={team}] remove {completed}\n" + read(name))
        name = f"{game}/{path}/{success}"
        add(name, f"tag {actor} add {completed}\n" + read(name).replace("你成功让 §bBall §6进洞§6。§e 分数 +", "球进洞了！§e 得分 +"))
        name = f"{game}/{path}/timeout"
        # 上游掉线处理也走 timeout；旁观者可能刚刚完成，不能也收到失败消息。
        active = f"@a[team={team},gamemode=adventure]"
        old = f'tellraw @a[team={team}] ["§c时间超时。玩家本轮游戏结束！"]'
        notice = (f'tellraw {active} ["§c时间到，本轮{failed}。"]\n'
                  f'execute unless entity {active} run tellraw @a[team={team}] ["§e本轮选手已离场。"]')
        text = read(name)
        if text.count(old) != 1:
            raise ValueError(f"{game}: 上游超时通知已变")
        add(name, text.replace(old, notice))
    name = "golf/gaming/nextplayer"
    add(name, read(name).replace("让Ball进洞（粗金块+铜块）", "把球打进粗金块和铜块标出的球洞"))
    name = "golf/spawnball"
    add(name, read(name).replace("Ball", "高尔夫球"))
    name = "bomb/round/cdover"
    add(name, read(name).replace("冷却cd结束。游戏继续。", "现在可以继续拆弹了。"))
    name = "rhythm/input/start"
    add(name, read(name).replace("按顺序用 Q 丢弃快捷栏 1-8 音符物品", "按亮起的顺序丢出对应颜色的音符"))
    # 拍卖师已发结束语。用同一时刻显示的副标题说明等待时间，避免两秒后再报五秒。
    name = "auction/over/closing"
    text = "\n".join(line for line in read(name).splitlines() if not line.startswith("tellraw @a[team=auction]"))
    add(name, text.replace('subtitle {text:"盲盒拍卖会"', 'subtitle {text:"5 秒后返回候场"'))
    name = "auction/host/settle"
    add(name, "\n".join(line for line in read(name).splitlines() if "schedule function minecraft:auction/host/settle_late" not in line))


def course_rounds(read, add):
    # Standing on a checkpoint repeats its function every tick. Let plset
    # acknowledge a changed checkpoint once; don't report standing still.
    for name in ("parkourrace/setpoint", "random_parkour/checkpoint/setpoint"):
        lines = read(name).splitlines()
        kept = [line for line in lines if "matches 1 run title @s actionbar" not in line]
        if len(kept) != len(lines) - 1:
            raise ValueError(f"记录点重复提示已变更：{name}")
        add(name, "\n".join(kept))
    # Three courses share park.x/y/z. Keep this race's checkpoints by UUID
    # for same-round re-entry; never reset other games or trust old scores.
    cache = 'caotaicup:arcade racePoints."$(UUID)"'
    save = "caotaicup:arcade/race/save"
    resume = "caotaicup:arcade/race/resume"
    spawn, = (line.split("] ", 1)[1] for line in read("parkourrace/start").splitlines()
              if line.startswith("execute in parkourworld run tp @a[team=play.parkour] "))
    add("parkourrace/start", "data remove storage caotaicup:arcade racePoints\n" + read("parkourrace/start"))
    add("parkourrace/over", "data remove storage caotaicup:arcade racePoints\n" + read("parkourrace/over"))
    add(save, f"$data modify storage {cache} set from entity @s Pos")
    checkpoint = read("parkourrace/plset").replace("[Checkpoint] 记录点已设置！", "已保存记录点，失足后会回到这里。")
    add("parkourrace/plset", checkpoint.rstrip() + f"\nfunction {save} with entity @s")
    add(resume, "\n".join([
        "effect clear @s",
        f"$execute unless data storage {cache} in parkourworld run return run tp @s {spawn}",
        *(f"$execute store result score @s park.{axis} run data get storage {cache}[{index}] 1"
          for index, axis in enumerate("xyz")),
        "execute in parkourworld run function minecraft:parkourrace/backpoint",
    ]))
    race = "parkourrace/jointhegame"
    lines = []
    for line in read(race).splitlines():
        if line.startswith("tellraw @s ") and "[INFO]" in line:
            continue
        if line == "function minecraft:parkourrace/died":
            line = f"function {resume} with entity @s"
        lines.append(line.replace("Parkour Race", "陷阱跑酷"))
    add(race, "\n".join(lines))
    # This is a checkpoint respawn, not a death. The runner already gets a
    # personal confirmation in backpoint; other runners need no death feed.
    add("parkourrace/died", "\n".join(
        line for line in read("parkourrace/died").splitlines() if not line.startswith("tellraw @a[team=play.parkour]")
    ))
    # win resets the level to zero and saves it. Returning here prevents
    # nextlevel from replacing the winning subtitle and double-saving.
    name = "dropper/nextlevel"
    end = "matches 11.. run function dropper/win"
    text = read(name)
    if text.count(end) != 1:
        raise ValueError("跳水末关判断已变更")
    add(name, text.replace(end, "matches 11.. run return run function dropper/win"))
    lines = []
    for line in read("dropper/win").splitlines():
        if line == "function dropper/join":
            lines.extend([line, "attribute @s max_health base set 20", "effect give @s instant_health 1 10 true"])
        elif line.startswith("title @s title "):
            lines.append('title @s title ["§a星跳水立方"]')
        elif line.startswith("title @s subtitle "):
            lines.append('title @s subtitle ["§e全部 10 关挑战成功！"]')
        elif line.startswith("tellraw @a "):
            lines.append('tellraw @a [{"selector":"@s","color":"aqua"},"§a 通关了星跳水立方，累计失败 ",'
                         '{"score":{"name":"@s","objective":"dropper.failed"},"color":"gold"},"§a 次。"]')
        elif not line.startswith("tellraw @s "):
            lines.append(line)
    add("dropper/win", "\n".join(lines))

    # A seatless player is eliminated before the second-level win check:
    # there may be no next round. Only the seat/knockout result is certain.
    add("chair/round_over", "\n".join(
        line for line in read("chair/round_over").splitlines()
        if not line.startswith("tellraw @a[team=chair]")
    ))
    add("chair/over", "\n".join(
        'title @a[team=chair] subtitle ["§e5 秒后返回候场"]'
        if line.startswith("title @a[team=chair] subtitle ") else line
        for line in read("chair/over").splitlines()
        if not (line.startswith("tellraw @a[team=chair]") and "后传送" in line)
    ))
    # The rider controls the pig by looking, not by sprinting. Avoid the
    # simultaneous "started" and "starts in five seconds" on the prep screen.
    lines = []
    for line in read("sneak/start").splitlines():
        if line.startswith("title @a[team=sneak] subtitle "):
            line = 'title @a[team=sneak] subtitle ["§e转动视角控制猪的方向"]'
        if line.startswith("tellraw ") and "保持奔跑" in line:
            line = 'tellraw @a[team=sneak] ["§e走过的地方会变成羊毛尾巴。碰到自己或别人的尾巴就会出局。"]'
        lines.append(line)
    add("sneak/start", "\n".join(lines))
    add("sneak/second", read("sneak/second").replace(r" seconds 后开始变色 \u00a7b !", " 秒后开始变色"))
    add("sneak/startcolor", read("sneak/startcolor").replace("脚下方块开始同化！", "开始！别碰到羊毛尾巴。"))
    add("sneak/died", read("sneak/died").replace("[SNEAK] ", "").replace("对不起，你踩到某人的尾巴了。", "你碰到尾巴，已出局。"))
    # Keep the actual hand-off announcement, not two copies per recipient.
    # Only the visible label changes; hotpot:1 is the original item marker.
    for name in ("hotpotever/summon", "hotpotever/changeto"):
        lines = []
        for line in read(name).splitlines():
            if name.endswith("/changeto"):
                if line.startswith("tellraw @a[tag=hp.flag] "):
                    line = 'title @a[tag=hp.flag] actionbar ["§c土豆传给你了，快击中另一个人！"]'
                elif line.startswith("tellraw @s "):
                    line = 'title @s actionbar ["§a你已传出土豆，快跑！"]'
            if line.startswith("give ") and " potato[" in line:
                line = line.replace("Hot Potato", "烫手的山芋")
            lines.append(line)
        add(name, "\n".join(lines))

    # Only the remaining builders can start another round. The final
    # countdown runs the ranking instead, so don't promise another course.
    for name in ("build_parkour/round_over", "build_parkour/next_round"):
        lines = []
        for line in read(name).splitlines():
            if "下一轮将在" in line:
                continue
            if line.startswith("tellraw ") and "本轮结束" in line:
                continue
            lines.append(line)
        add(name, "\n".join(lines))

    add("build_parkour/win", "\n".join(
        line for line in read("build_parkour/win").splitlines()
        if not (line.startswith("tellraw @s ") and "你完成了跑酷" in line)
    ))


def blockrace_finishers(text):
    # blockrace/finish uses this tag on *every* finisher. It counts earlier
    # finishers and awards points independently. Don't change those selectors.
    result = []
    notices = 0
    for line in text.splitlines():
        if "tag=blockrace.win" in line:
            if "run tellraw @a " in line and "获胜者" in line:
                result.append(line.replace("获胜者：", "完赛玩家："))
                result.append('execute unless entity @a[team=blockrace,tag=blockrace.win] run tellraw @a ["§e本局无人完赛。"]')
                notices += 1
                continue
            if "run title " in line and ("获胜者" in line or "你赢了" in line):
                continue
        result.append(line)
    if notices != 1:
        raise ValueError("方块竞速终局公告已变更")
    return "\n".join(result)


def course_hints(name, text):
    if name == "blockrace/over/over":
        return blockrace_finishers(text)

    # The map already counted earlier finishers to award points. Use that
    # same count for the public finish order, then discard the display copy.
    races = {"miner/finish", "elytra/win", "mutouren/win", "random_parkour/finish"}
    if name in races:
        game = name.split("/")[0]
        lines = []
        for line in text.splitlines():
            if line.startswith(("tellraw @s ", "title @s subtitle ", f"tellraw @a[team={game}] ")):
                continue
            lines.append(line)
            if line == "gamemode spectator @s":
                lines.extend([
                    f"scoreboard players operation #cc.finish temp = {game}.player.win tick",
                    "scoreboard players add #cc.finish temp 1",
                    f'tellraw @a[team={game}] [{{"selector":"@s"}},"§a 完赛，第 ",'
                    '{"score":{"name":"#cc.finish","objective":"temp"},"color":"gold"},"§a 名。"]',
                    "scoreboard players reset #cc.finish temp",
                ])
        return "\n".join(lines)

    # A simultaneous fall may leave no player to put after “获胜者：”.
    # Report the empty outcome without changing elimination or score logic.
    teams = {"sneak/over": "sneak", "believer/over": "play.beli", "color/over": "play.color",
             "hotpotever/over": "play.hotpot", "chair/over": "chair"}
    if name in teams:
        survivor = f"@a[gamemode=adventure,team={teams[name]}]"
        lines = []
        notices = 0
        for line in text.splitlines():
            if "tellraw @a " in line and "获胜者" in line:
                notices += 1
                lines.append(f'execute if entity {survivor} run tellraw @a ["§e获胜者：",{{"selector":"{survivor}"}}]')
                lines.append(f'execute unless entity {survivor} run tellraw @a ["§e本局无人获胜。"]')
            elif not (" subtitle " in line and "获胜者" in line):
                lines.append(line)
        if notices != 1:
            raise ValueError(f"获胜者公告已变更：{name}")
        return "\n".join(lines)

    # Preserve the role tags and ranking eligibility already added by the adapter.
    if name == "build_parkour/over":
        return "\n".join(line for line in text.splitlines() if "获胜者：" not in line
                         and not (line.startswith("tellraw ") and "后传送" in line))
    if name not in {"build_parkour/become_builder", "build_parkour/become_runner"}:
        return text
    builder = name.endswith("become_builder")
    lines = []
    for line in text.splitlines():
        if line.startswith("title @s subtitle "):
            hint = "从绿羊毛出发，用背包里的「放置：终点」收尾" if builder else "只有一次机会，踩上粉色羊毛过关"
            line = f'title @s subtitle ["§e{hint}"]'
        if line.startswith("tellraw @s ") and "特殊方块效果" in line:
            line = ('tellraw @s ["§c红色和黑色混凝土会让你失败。§a淡蓝加速，黄绿跳高，粉色漂浮，'
                    '棕色减速，黄色致盲。§b踩上含水海晶半砖可获得三叉戟。"]')
        if line.startswith("tellraw @s ") and "该你建造" in line:
            line = ('tellraw @s ["§e在起点旁的红色地板上搭路。§a放下终点就开始试跑。'
                    '你能跑通、有人没跑通，你就能拿到金币。"]')
        if line.startswith("tellraw @s ") and "只有一次跑酷机会" in line:
            continue
        lines.append(line)
    return "\n".join(lines)


def _dodgeball(read, add):
    # All five balls start at the same point. Bind each hitbox once, before
    # the next pair is summoned, instead of guessing which ball is closest.
    name = "ballgame/actions/dodgeball/next_round"
    spawn = "execute positioned 884 -58 -173 run function minecraft:ballgame/ball/summon_ball"
    next_round = []
    pairs = []
    for line in read(name).splitlines():
        next_round.append(line)
        if line.strip() != spawn:
            continue
        pair = f"cc.dodge.{len(pairs) + 1}"
        pairs.append(pair)
        for tag in ("ballgame.ball", "ballgame.ball.interact"):
            next_round.append(f"tag @e[tag={tag},tag=!cc.dodge.bound] add {pair}")
        next_round.append(f"tag @e[tag={pair}] add cc.dodge.bound")
    if len(pairs) != 5:
        raise ValueError("躲避球开球数量不再为 5")
    add(name, "\n".join(next_round))

    name = "ballgame/typeticks/dodgeball"
    lines = read(name).splitlines()
    hit = "function minecraft:ballgame/actions/football/kick_ball"
    if not lines[0].startswith("execute as @e[tag=ballgame.ball.interact") or not lines[2].endswith(hit):
        raise ValueError("躲避球交互处理已变化")
    follow = []
    for pair in pairs:
        ball = f"@e[type=armor_stand,tag={pair},limit=1]"
        area = f"@e[type=interaction,tag={pair},limit=1]"
        follow.extend([
            f"tp {area} {ball}",
            f"tag {ball} add cc.dodge.selected",
            f"execute as {area} at @s run {hit}",
            f"tag {ball} remove cc.dodge.selected",
        ])
    add(name, "\n".join(follow + lines[3:]))

    # Even when several balls overlap the attack/catch belongs to the
    # clicked one. Preserve the original single-ball football functions.
    selector = "@e[distance=..10,tag=ballgame.ball,limit=1,sort=nearest]"
    for action in ("make_ball_motion", "make_ball_motion_stop"):
        name = f"ballgame/{action}"
        original = read(name)
        if selector not in original:
            raise ValueError(f"Unexpected motion target in {name}")
        special = f"caotaicup:arcade/dodgeball/{action}"
        add(special, original.replace(selector, "@e[distance=..10,tag=cc.dodge.selected,limit=1]"))
        add(name, f"execute if score ballgame.type board matches 1 run return run function {special}\n" + original)


def team_variants(read, add, packs, result):
    _dodgeball(read, add)
    # The original round counter checks >= 2 after each pair of sides.
    name = "blaze/tips"
    lines = []
    for line in read(name).splitlines():
        if line.startswith("execute if score blaze.mode board matches 3 run tellraw "):
            line = ('execute if score blaze.mode board matches 3 run tellraw @s '
                    '["§e警匪：§f匪方争夺中央据点，警方阻止占领。控点持续得分；'
                    '匪方全歼警方还可获得剩余时间分。双方各攻守一次算一局，共两局，比总分。"]')
        lines.append(line)
    add(name, "\n".join(lines))

    name = "blaze/during/check_or_next"
    # round_over_police already declared a winner and moved the teams
    # back to the waiting room. Do not announce one last role swap.
    lines = []
    for line in read(name).splitlines():
        lines.append(line)
        if line.endswith("run function blaze/during/round_over_police"):
            lines.append("execute unless score blaze.state state matches 2..10 run return 0")
    add(name, "\n".join(lines))
    name = "blaze/during/prepare_next_round"
    add(name, read(name).replace(
        "function minecraft:blaze/before/sel_job",
        "execute unless score blaze.special state matches 2 run function minecraft:blaze/before/sel_job"))
    name = "ballgame/bowls/over/start"
    add(name, read(name).replace("5 秒后返回大厅", "5 秒后返回候场"))
    for page in ("job", "dm_job", "shop", "shop_brawl"):
        path = f"data/minecraft/dialog/blaze/{page}.json"
        if path in result:
            raise ValueError(f"Duplicate dialog: {path}")
        data = json.loads((packs / "map_game_2nd" / path).read_text("utf-8-sig"))
        data["title"] = data["title"].replace("烽火燎原", "燎原烽火")
        result[path] = (json.dumps(data, ensure_ascii=False, indent=2) + "\n").encode()


def build_time_feedback(name, text):
    if not name.startswith("build_parkour/"):
        return text
    phase = name.split("/", 1)[1]
    if phase == "builder_timeout":
        if "scoreboard players set build_parkour.time board 31" not in text:
            raise ValueError("你建我跑的补终点时限已变，更正提示后再更新。")
        lines = []
        for line in text.splitlines():
            if line.startswith("tellraw @a[team=build_parkour] "):
                line = 'tellraw @a[team=build_parkour,gamemode=spectator] ["§e建造时间到，建造者还有 30 秒放置终点。"]'
            elif line.startswith("tellraw @a[team=build_parkour,gamemode=adventure] "):
                continue
            elif line.startswith("title @a[team=build_parkour,gamemode=adventure] "):
                if " subtitle " in line:
                    line = 'title @a[team=build_parkour,gamemode=adventure] subtitle ["§e请在 30 秒内放置终点"]'
                else:
                    line = 'title @a[team=build_parkour,gamemode=adventure] title ["§e建造时间到"]'
            lines.append(line)
        return "\n".join(lines)
    if phase == "time_warning":
        # The live action bar already counts down. Keep the original sound,
        # not a chat line and two titles on every last-second warning.
        return "\n".join(line for line in text.splitlines() if "run tellraw " not in line and "run title " not in line)
    if phase == "second":
        result = []
        for line in text.splitlines():
            if "run title @a[team=build_parkour] actionbar " in line:
                # The transition tick sets a sentinel of 31, then counts 30..1.
                # Don't expose the sentinel. Keep the map's actual timer intact.
                line = line.replace(r'\u00a76s"', r'\u00a76 秒"')
                grace = line.replace("state matches 1..99", "state matches 6")
                result.append(grace.replace("board matches 1.. ", "board matches 1..30 "))
                line = "execute unless score build_parkour.state state matches 6 run " + line
            result.append(line)
        return "\n".join(result)
    if phase == "builder_failed":
        result = []
        for line in text.splitlines():
            if "tellraw " in line and "未能按时完成跑酷" in line:
                result.append('execute if score build_parkour.state state matches 6 run '
                              + line.replace("未能按时完成跑酷", "未能按时放置终点"))
                line = 'execute unless score build_parkour.state state matches 6 run ' + line
            result.append(line)
        return "\n".join(result)
    if phase == "during/timeforbuildertorun":
        return text.replace("建造者已完成建造跑酷。该Ta进行挑战了。", "路线已搭好，建造者先试跑。")
    if phase == "summon_runner":
        return text.replace("建造者成功通过跑酷。该其他玩家进行挑战了。", "试跑成功，轮到其他玩家挑战。")
    if phase == "died":
        return "\n".join(line.replace("建造者没通过Ta自己的跑酷", "建造者未通过自己的路线")
                         for line in text.splitlines() if not line.startswith("tellraw @s "))
    return text


def blaze_start_labels(read, add):
    # Police round 0 starts on side A. No side switch has occurred yet.
    name = 'blaze/during/event/police/change_to_a'
    lines = []
    for line in read(name).splitlines():
        if '已经交换' in line:
            line = 'execute if score blaze.round board matches 1.. run ' + line
        lines.append(line.replace('你的新身份为', '你的身份为'))
    add(name, '\n'.join(lines))

    # The same timer is reused for preparation and combat. Round starts
    # already display their own announcement; keep timeout notices in play.
    name = 'blaze/during/timeout'
    lines = []
    for line in read(name).splitlines():
        if line.startswith(('title @a[tag=blaze.player]', 'tellraw @a[tag=blaze.player]')):
            line = 'execute if score blaze.state state matches 2..10 run ' + line
        lines.append(line)
    add(name, '\n'.join(lines))


def sheepwars_single_result(read, add):
    # over/pj sets the ending state to 100 synchronously. Stop there:
    # when both teams are empty, neither side can also be the winner.
    name = "sheepwars/testfor"
    source = read(name)
    guard = "if score sheepwars.state state matches 2.. "
    if source.count(guard) != 3:
        raise ValueError("Expected the draw and both sheepwars win checks")
    add(name, source.replace(guard, "if score sheepwars.state state matches 2..99 "))


def roulette_lifecycle(read, add):
    # 首次开局本就没有轮次人；只在发牌后的正式轮次处理掉线。
    key = "desk/russia/second"
    source = read(key)
    hook = "unless entity @a[tag=desk.russia.nowround] run scoreboard players set desk.time board 0"
    if source.count(hook) != 1:
        raise ValueError("轮盘失联判断已变化")
    add(key, source.replace(hook, "if score desk.state state matches 1 " + hook))

    # 轮次标签只属于这一盘；清掉上一轮未用完的冻结次数与转盘事件。
    cleanup = "\n".join((
        "tag @a[tag=desk.russia.nowround] remove desk.russia.nowround",
        "tag @a[team=deskgame] remove desk.russia.lock",
        "scoreboard players set desk.russia.nowround.rounds board 0",
        "scoreboard players set desk.russia.random.rounds tick -1",
    )) + "\n"
    for key in ("desk/russia/start", "desk/russia/over/tp"):
        add(key, cleanup + read(key))

    key = "desk/russia/over/one"
    add(key, read(key).replace(r"\u00a7\u00a76l游戏结束。", r"\u00a76游戏结束。"))


def disguise_floor(source):
    # Keep the real standing height. Rounding Y down before sampling picked
    # dirt under a lower slab or carpet, and sank the display into the floor.
    return source.replace("align xyz", "align xz").replace("~ ~-0.3 ~", "~ ~-0.01 ~").replace(
        "~ ~-1 ~", "~ ~-0.01 ~")


def hide_feedback(read, add):
    messages = {
        "starting/joinani": ('tellraw @s ["§a你是躲藏者，初始伪装是泥土。§e蹲下不动就能对齐伪装。'
                             r'\n§b点亮并守住全部节点。时间到还有节点没亮，猎人获胜。"]'),
        "starting/joinhun": ('tellraw @s ["§6你是猎人。§e转化所有躲藏者，'
                             '或让时间结束时至少有一个节点没亮，就能获胜。"]'),
        "changeanimal_fail": 'tellraw @s ["§e无法伪装成脚下的方块，换个位置再试。"]',
    }
    for part, notice in messages.items():
        name = "hideseek/" + part
        lines = read(name).splitlines()
        if sum(line.startswith("tellraw @s ") for line in lines) != 1:
            raise ValueError(f"Unexpected hide-and-seek message: {name}")
        add(name, "\n".join(notice if line.startswith("tellraw @s ") else line for line in lines))

    name = "hideseek/defaultanimal"
    add(name, "\n".join(line for line in read(name).splitlines() if "你的新身份为" not in line))

    # The loot result is a namespaced item ID, not a text component. Let the
    # client translate the block name in its language, with a readable fallback.
    name = "hideseek/changeanimal"
    command = "\n".join((
        "data modify storage caotaicup:arcade disguise.id set string block 0 2 0 Items[0].id 10",
        "function caotaicup:arcade/hideseek/disguise_notice with storage caotaicup:arcade disguise",
        "data remove storage caotaicup:arcade disguise",
    ))
    add(name, "\n".join(command if line.startswith("tellraw @s ") and "Items[0].id" in line else line
                        for line in disguise_floor(read(name)).splitlines()))
    add("caotaicup:arcade/hideseek/disguise_notice",
        '$tellraw @s ["§a已伪装成",{"translate":"block.minecraft.$(id)","fallback":"脚下的方块","color":"gold"},"§a。"]')

    for name in ("hideseek/follow", "hideseek/during/fake_mimic", "hideseek/spawnfakeanimal"):
        add(name, disguise_floor(read(name)))

    name = "hideseek/ab/decoy"
    lines = []
    for line in disguise_floor(read(name)).splitlines():
        if line == "tag @e[tag=neww] remove neww":
            # An older decoy in range must not count as a successful placement.
            lines.append('execute unless entity @e[tag=neww,tag=hide.wtf,tag=hide.animals] '
                         'run return run tellraw @s ["§e这里放不了诱饵，换个位置再试。"]')
        if line.startswith("execute if entity @e[tag=hide.wtf,") and "已放置" in line:
            line = 'tellraw @s ["§a已放置诱饵。"]'
        lines.append(line)
    add(name, "\n".join(lines))

    name = "hideseek/prepare/hungo"
    lines = []
    for line in read(name).splitlines():
        if line.startswith("tellraw ") and "补给箱已刷新" in line:
            continue
        if line.startswith("tellraw @a[team=hide.play.ani] ") and "猎人出动" in line:
            line = ('tellraw @a[team=hide.play.ani] ["§c猎人已出动。§e补给箱已刷新，15 秒后可以点亮节点。'
                    r'\n§a全亮累计 30 秒，进入最后一分钟后保持全亮就能获胜。"]')
        if line.startswith("tellraw @a[team=hide.play.hun] ") and "枪械不可用" in line:
            line = 'tellraw @a[team=hide.play.hun] ["§e补给箱已刷新。前 20 秒不能开枪，可以用刀近战。"]'
        lines.append(line)
    add(name, "\n".join(lines))

    name = "hideseek/guide/give"
    guide = read(name).replace("本书会在进入大厅和开局时自动发放。", "蹲下不动，伪装就能对齐。")
    guide = guide.replace(r"全亮守满 30 秒后\n§0坚持到最后 60 秒即可获胜；",
                          r"全亮累计 30 秒，\n§0最后一分钟内全亮就赢；")
    # The total tournament is not enabled on the individual game server.
    guide = guide.replace(r"§6§l贡献值与分数", r"§6§l贡献值")
    guide = guide.replace(r"§0获胜阵营全员 +2 分；\n§0双方阵营内贡献值\n§0最高的三档分数，\n"
                          r"§0对应玩家再 +2 / +1 / +1，\n§0并列一起获得。", "")
    add(name, guide)


def hide_restore(read, add):
    # The normal rematch never calls join(), so a converted hunter would keep
    # the health left at the end of the previous chase.
    name = "hideseek/gameover/tp"
    line = "gamemode adventure @a[team=hide.wait]"
    source = read(name)
    if source.count(line) != 1:
        raise ValueError("躲猫猫结算回场流程已变化")
    add(name, source.replace(line, line + "\neffect give @a[team=hide.wait] instant_health 1 25 true"))


def no_survivors(read, add, result):
    name = "tntwars/tick"
    # Never let the order of the one-sided checks pick team B when nobody
    # remains. Use the original common end path without a team award.
    count = "function tntwars/calcpeople"
    source = read(name)
    if source.splitlines().count(count) != 1:
        raise ValueError("Unexpected TNT roster count")
    empty = (
        "execute if score tnt.state state matches 1..2 "
        "if score TNT.a.player tick matches ..0 if score TNT.b.player tick matches ..0 "
    )
    add(name, source.replace(count, "\n".join((
        count,
        empty + 'run tellraw @a ["§e双方均已淘汰，无人获胜。"]',
        empty + "run return run function minecraft:tntwars/over/over",
    ))))

    for name, team, text in (
        ("repel/over", "play.repel", "击退游戏结束，全员淘汰，无人获胜。\\n§b排名："),
        ("poolwar/gameover", "pw.play", "冬泳怪鸽结束，全员淘汰，无人获胜。"),
    ):
        alive = f"@a[team={team},gamemode=adventure]"
        path = f"data/minecraft/function/{name}.mcfunction"
        source = result[path].decode("utf8") if path in result else read(name)
        lines = []
        for line in source.splitlines():
            if line.startswith("tellraw @a ") and alive in line:
                lines.append(f'execute unless entity {alive} run tellraw @a ["§e{text}"]')
                line = f"execute if entity {alive} run " + line
            lines.append(line)
        if path in result:
            result[path] = ("\n".join(lines) + "\n").encode("utf8")
        else:
            add(name, "\n".join(lines))



def blaze_double_knockout(read, add):
    name = "blaze/during/detect"
    # Only choose a round result while both teams are still registered.
    # Keep the map's earlier missing-team / abandoned-game checks first.
    source = read(name)
    first = "execute if score blaze.state state matches 2..10 if score blaze.mode board matches 2 "
    if first not in source:
        raise ValueError("Unexpected Blaze round conditions")
    checks = []
    for number, mode in ((2, "pvp"), (3, "police")):
        checks.append(
            f"execute if score blaze.state state matches 2..10 if score blaze.mode board matches {number} "
            "if score blaze.team.a.alive tick matches 0 if score blaze.team.b.alive tick matches 0 "
            f"run return run function minecraft:blaze/during/{mode}/round_win/no"
        )
    add(name, source.replace(first, "\n".join(checks) + "\n" + first, 1))

    # A tied round can bring BOTH sides to the target. Use the existing
    # total-score tie branch rather than electing a winner by branch order.
    name = "blaze/during/check_and_over_pvp"
    add(name, (
        "execute if score blaze.state state matches 2..10 if score blaze.score.a board matches 3.. "
        "if score blaze.score.a board = blaze.score.b board "
        "run return run function minecraft:blaze/over/pingju\n"
    ) + read(name))


def harvest_feedback(read, add):
    key = "finder/collect/harvest"
    old = 'tellraw @s ["§a采集成功！记得把蜂蜜带回交付点！"]'
    source = read(key)
    if source.count(old) != 1:
        raise ValueError("采蜜回执已变化，请复核物品来源")
    # 剪刀最后一次耐久用尽也可能已离手。未拿瓶时提醒捡起掉落物。
    replacement = [
        'execute if items entity @s weapon.mainhand glass_bottle run tellraw @s ["§a把蜂蜜瓶带回交付点。"]',
        'execute if items entity @s weapon.mainhand honey_bottle run tellraw @s ["§a把蜂蜜瓶带回交付点。"]',
        'execute unless items entity @s weapon.mainhand glass_bottle unless items entity @s weapon.mainhand honey_bottle run tellraw @s ["§a先捡起掉落的蜜脾，再带回交付点。"]',
    ]
    add(key, source.replace(old, "\n".join(replacement)))


def waiting_notice(read, add):
    for key in (
        "finder/collect/over",
        "sweeper/over/over",
        "blueprint/over/over",
        "workshop/over/over",
        "rhythm/over/over",
        "ranch/over/finish",
        "sculk/over/over",
        "quizzer/over/over",
    ):
        source = read(key)
        old = "§e你将在 §c5s §e后返回等候大厅。"
        if key == "sweeper/over/over":
            old = old.replace("§", r"\u00a7")
        if source.count(old) != 1:
            raise ValueError(f"回候场提示已变：{key}")
        add(key, source.replace(old, "§e5 秒后返回候场。"))

    # 拍卖先展示排名 3 秒，随后由 closing 的副标题开始 5 秒倒计时。
    # 旧的延迟播报已关闭，保留配置文案以防被其他入口引用。
    for key, old, new in (
        ("auction/setup", "5 秒后返回等候大厅。", "5 秒后返回候场。"),
        ("auction/display/over", "拍卖会结束！感谢参与，5 秒后返回等候大厅。", "拍卖结束，最终排名已公布。"),
        ("quizzer/display/over", "将在 5 秒后返回等候大厅", "5 秒后返回候场。"),
    ):
        source = read(key)
        if source.count(old) != 1:
            raise ValueError(f"回候场展示已变：{key}")
        add(key, source.replace(old, new))


def cuju_score(read, add):
    # The next kickoff (or final result) replaces the subtitle on the same
    # tick. Publish the new score with the goal itself, not after the HUD.
    for side in ("a", "b"):
        name = "ballgame/cuju/score/" + side
        lines = read(name).splitlines()
        increment = f"scoreboard players add ball.score.{side} board 1"
        goal = next(line for line in lines if line.startswith("tellraw @a[team=ballgame] "))
        caption = next(line for line in lines if " subtitle " in line and "当前比分" in line)
        if lines.count(increment) != 1 or lines.index(increment) < lines.index(caption):
            raise ValueError(f"蹴鞠计分流程已变更：{name}")
        lines.remove(increment)
        lines.insert(lines.index(goal), increment)
        audience, message = goal.split(" [", 1)
        detail = json.loads("[" + message)
        detail[0] = detail[0].rstrip() + "  "
        detail.extend(json.loads(caption.split(" subtitle ", 1)[1]))
        lines[lines.index(goal)] = audience + " " + json.dumps(detail, ensure_ascii=False)
        add(name, "\n".join(lines))
    name = "ballgame/cuju/reset_after_goal"
    text = "\n".join(line for line in read(name).splitlines()
                     if not (line.startswith("tellraw ") and "下一球" in line))
    add(name, text.replace("5s", "5 秒"))


def wolf_rules(read, add):
    # If a joint save is allowed, consume the pending kill as a protection.
    # Otherwise the final wolf.killed pass treats the rescued player as dead.
    name = "twolf/events/day/show_death"
    text = read(name)
    disabled = next(line for line in text.splitlines() if line.startswith("execute unless score wolf.setting.milked"))
    enabled = disabled.replace("unless score", "if score").replace("death/died_no", "tag/protected")
    if not enabled.endswith("twolf/action/per/tag/protected"):
        raise ValueError("狼人杀同救判定已变化")
    add(name, text.replace(disabled, disabled + "\n" + enabled))
    name = "twolf/action/per/tag/protected"
    add(name, read(name).rstrip() + "\ntag @s remove wolf.fired")

    # wolf.knight is a marker on the player's doll. Count a duel on its
    # actual participant after they confirm a valid non-self target.
    name = "twolf/events/reset"
    add(name, "tag @a[tag=cc.duelled] remove cc.duelled\n" + read(name))
    name = "twolf/control/job/knight/select"
    guard = "execute as @s[tag=wolf.selected] run return 0"
    if read(name).count(guard) != 1:
        raise ValueError("骑士确认选择的条件已变化")
    add(name, read(name).replace(guard, guard + "\ntag @s add cc.duelled"))
    name = "twolf/items/day"
    marker = "@a[tag=wolf.knight,team=wolfpeople,gamemode=adventure]"
    if read(name).count(marker) != 2:
        raise ValueError("骑士决斗次数的判断已变化")
    add(name, read(name).replace(marker, "@s[tag=cc.duelled]"))
    name = "twolf/control/knight/choose"
    add(name, "execute if score wolf.setting.knight state matches 1.. if entity @s[tag=cc.duelled] "
        "run return 0\n" + read(name))

    # The night action only selects a target. The guard can still intervene.
    name = "twolf/control/job/arsonist/select"
    add(name, read(name).replace("烧死了了", "选择纵火目标：").replace("你烧死了", "你选择的纵火目标："))
    name = "twolf/items/arsonist"
    add(name, read(name).replace("请选择你今晚要烧死的人", "请选择今晚的纵火目标"))
    name = "twolf/tips/arsonist"
    hint = next(line for line in read(name).splitlines() if line.startswith("tellraw @s "))
    add(name, "\n".join((
        "execute if score wolf.setting.arsonist state matches 1.. run "
        + hint.replace("每天晚上选择烧死一名玩家。", "仅首夜可选一人纵火，守卫可阻止。"),
        "execute unless score wolf.setting.arsonist state matches 1.. run "
        + hint.replace("每天晚上选择烧死一名玩家。", "每晚可选一人纵火，守卫可阻止。"),
    )))


def spawn_draw(read, add, name, pool, score):
    # Draw the original map's spawn numbers without replacement until the
    # list is exhausted. The start function resets the bag between matches.
    source = read(name)
    positions = re.findall(rf"if score {re.escape(score)} matches (\d+) run tp @s ", source)
    count = len(positions)
    pick = f"execute store result score {score} run random value 1..{count}"
    if positions != list(map(str, range(1, count + 1))) or source.count(pick) != 1:
        raise ValueError(f"出生点顺序已变化：{name}")
    store = f"caotaicup:arcade {pool}"
    target = f"caotaicup:arcade/{pool}"
    draw = "\n".join((
        f"execute unless data storage {store}.pool[0] run data modify storage "
        f"{store}.pool set value [{','.join(positions)}]",
        f"execute store result score #{pool}.left temp run data get storage {store}.pool",
        f"execute store result storage {store}.last int 1 run scoreboard players remove #{pool}.left temp 1",
        f"data modify storage {store}.index set value 0",
        f"execute if score #{pool}.left temp matches 1.. run function {target}/roll with storage {store}",
        f"function {target}/draw with storage {store}",
    ))
    add(name, source.replace(pick, draw))


def spawn_pools(read, add):
    for pool, score in (("killer", "killer.temp temp"), ("vampire", "tmp board")):
        store = f"caotaicup:arcade {pool}"
        target = f"caotaicup:arcade/{pool}"
        add(target + "/roll", f"$execute store result storage {store}.index int 1 run random value 0..$(last)")
        add(target + "/draw", f"$execute store result score {score} run data get storage {store}.pool[$(index)]\n"
            f"$data remove storage {store}.pool[$(index)]")
    for arena in ("old", "grove", "snow", "monument"):
        spawn_draw(read, add, "killerever/maps/player_pos_" + arena, "killer", "killer.temp temp")
    spawn_draw(read, add, "endless_wolf/random_tp", "vampire", "tmp board")


def killer_round(read, add):
    name = "killerever/start"
    begin = "scoreboard players set killer.time tick 16"
    source = read(name).replace("Trial Chambers", "试炼密室")
    if source.count(begin) != 1:
        raise ValueError("密室杀手开局顺序已变化")
    add(name, source.replace(begin, begin + "\ndata remove storage caotaicup:arcade killer"))

    # Hitting every player in one projectile step could eliminate a civilian
    # along with the killer. Offset the ray rather than every player so we can
    # select the closest single target at the original height and radius.
    name = "killerever/item/gun_step"
    lines = read(name).splitlines()
    hits = [i for i, line in enumerate(lines) if line.endswith("run function minecraft:killerever/item/gun_hit")]
    if len(hits) != 1:
        raise ValueError("手枪命中流程已变化")
    lines[hits[0]] = (
        "execute positioned ~ ~-1.2 ~ as @a[team=play.killer,gamemode=adventure,tag=!killer.gun.self,"
        "distance=..0.7,sort=nearest,limit=1] at @s positioned ~ ~1.2 ~ run function minecraft:killerever/item/gun_hit"
    )
    add(name, "\n".join(lines))


def wand_labels(read, add):
    # Display the item's own cooldown in seconds. 'bullet' changes while the
    # weapon is held and is shown live on the action bar, not in this lore.
    for shop in ("arrowgun", "bettergun", "fallgun", "faster", "fireballgun", "firegun", "onepao",
                 "shooter", "spitgun", "xiandan"):
        name = f"zombieever/shop/{shop}"
        source = read(name)
        ticks = re.search(r"\bcdtime:(\d+)", source)
        if not ticks:
            raise ValueError(f"缺少魔法棒冷却：{name}")
        seconds = int(ticks[1]) / 20
        source, changed = re.subn(r"CD: (?:\\u00a7|§)e\d+tick", f"冷却：§e{seconds:g} 秒", source)
        if changed != 1:
            raise ValueError(f"魔法棒冷却说明已变化：{name}")
        source = re.sub(r" (?:\\u00a7b|§b)?blocks", " 格", source)
        add(name, source.replace("可使用次数：", "初始次数：").replace("子弹数量：", "初始弹量：")
            .replace("10/zombie", "每只僵尸 10 点")
            .replace("AOE 范围伤害 (10 Blocks)", "范围伤害（10 格）").replace("消耗能量：", "消耗经验等级："))


def variant_feedback(read, add):
    # Late infections also arrive here. Point at the actual return sign;
    # dying and becoming the initial infected player are not the same event.
    name = "surgame/joinzom"
    lines = []
    for line in read(name).splitlines():
        if line.startswith("tellraw @s "):
            continue
        if line.startswith("execute in airworld run tp @s"):
            line = "execute in airworld run tp @s -68 -51 11 0 0"
        lines.append(line)
    lines.extend([
        'execute in airworld if block -68 -50 4 minecraft:oak_wall_sign run data modify block -68 -50 4 '
        'front_text.messages set value ["","僵尸出发区","转身右键开始袭击",""]',
        'execute if entity @a[team=play.sur,gamemode=survival] run title @s title ["§c你已被感染"]',
        'execute if entity @a[team=play.sur,gamemode=survival] run title @s subtitle ["§e右键前方的「开始袭击」牌"]',
    ])
    add(name, "\n".join(lines))
    name = "live/items/killer_flyable"
    add(name, read(name).replace("三叉戟 with 激流I", "激流 I 三叉戟").replace("三叉戟 with 忠诚", "忠诚三叉戟"))
    name = "snow/tntrun/startfall"
    add(name, read(name).replace("[TNTRUN] 请注意！脚下方块开始掉落！", "脚下的方块开始塌陷！"))


def riding_round(read, add):
    # Retain the map's pairwise spawn algorithm, but never target spectators
    # or players on another course when this function runs from a schedule.
    name = "pigfight/resetover"
    source = read(name)
    selector = "@a[sort=nearest,limit=2]"
    if source.count(selector) != 1:
        raise ValueError("Unexpected rider spawn selector")
    add(name, source.replace(selector, "@a[team=pigfight,gamemode=adventure,sort=nearest,limit=2]"))

    # Check the active timer BEFORE the countdown can start the match. Otherwise
    # the same second that creates a 360-second match also takes one second off.
    name = "pigfight/second"
    lines = read(name).splitlines()
    countdown = "execute if score pigfight.state state matches 2 run function minecraft:pigfight/countdown"
    advance = "execute if score pigfight.state state matches 3..99 run scoreboard players remove pigfight.time board 1"
    lines.remove(countdown)
    lines.insert(lines.index(advance) + 1, countdown)
    add(name, "\n".join(lines))

    name = "pigfight/countdown"
    add(name, read(name).replace("title @a[team=pigfight] actionbar ",
                                 "execute if score pigfight.time tick matches 1.. run title @a[team=pigfight] actionbar "))


def team_rounds(read, add):
    # The arena is a persistent field. Death returns the player to class
    # selection, not to the main lobby or to the match queue.
    name = "job_pvp/over"
    add(name, "\n".join('title @s subtitle ["§e回到职业区，右键职业牌再次参战"]'
                        if line.startswith("title @s subtitle ") else line for line in read(name).splitlines()))
    name = "job_pvp/adv/player_killed"
    add(name, "\n".join(
        'tellraw @a[tag=job_pvp.listen] [{"selector":"@s"},"§e 击败了 ",{"selector":"@a[tag=job_pvp.died]"}]'
        if line.startswith("tellraw @a[tag=job_pvp.listen]") else line.replace("team=wait.job_pvp", "team=wait.jobpvp")
        for line in read(name).splitlines()))

    # /give 为拾取动画生成不可捡的短命物品。保留禁止拾取标记，避免再领一套装备。
    name = "battle/itemdatamerge"
    add(name, "execute if data entity @s {PickupDelay:32767s} run return 0\n" + read(name))

    # 红胜、蓝胜、平局三个 addscore 分支都会执行 trynextround。
    # 超时分支再次执行会重复胜利提示及连赛积分。
    name = "battle/testfor/finalblock"
    lines = read(name).splitlines()
    if sum(line.strip() == "function battle/trynextround" for line in lines) != 1:
        raise ValueError("羊毛争夺战超时结算入口已改变")
    add(name, "\n".join(line for line in lines if line.strip() != "function battle/trynextround"))

    # 足球、旧版足球和躲避球均在五秒后检查是否应结束整场。
    # 保留比分，去掉末回合也会误报“下一局”的消息。
    for mode in ("football", "dodgeball"):
        name = f"ballgame/actions/{mode}/roundwin/all"
        add(name, "\n".join(
            line for line in read(name).splitlines()
            if not (line.startswith("tellraw ") and "下一局将在" in line)))


def zombie_rewards(read, add):
    # A melee hit earns coins on every damage event. Keep chat clear
    # for NPC conversations; display the new balance above the hotbar.
    name = "zombieever/damagetocoin"
    add(name, "\n".join(
        'title @s actionbar ["§6+",{"score":{"name":"@s","objective":"zombie.hurt"}},'
        '" 金币   §e共 ",{"score":{"name":"@s","objective":"zombie.coin"}}," 金币"]'
        if line.startswith("tellraw @s ") else line for line in read(name).splitlines()))
    # The wand occupies the action bar with uses and cooldown. Merge its
    # two targeted notices, leaving the actual award and health intact.
    for wand in ("aoe", "basic", "custom", "gravity", "pao"):
        name = f"zombieever/wand/hook/{wand}"
        text = read(name)
        notices = [s for s in text.splitlines() if s.startswith("$tellraw ")]
        if len(notices) != 2 or "Coins" not in notices[0] or "剩余血量" not in notices[1]:
            raise ValueError(f"魔法棒命中提示已变更：{name}")
        reward, health = notices
        prefix, hp = health.split(" [", 1)
        if not reward.startswith(prefix + " [") or not reward.endswith("]"):
            raise ValueError(f"魔法棒命中对象不一致：{name}")
        combined = reward[:-1].replace("Coins", "金币") + "," + hp.replace("§8 - 剩余血量：", "§7，目标剩余 ")
        add(name, text.replace(reward + "\n" + health, combined))

    for name in ("zombieever/addcoin", "zombieever/guninfo", "zombieever/second", "zombieever/shop/huishou",
                 "zombieever/talks/crazyrabbit/win", "zombieever/talks/rescue_village/win"):
        add(name, read(name).replace("Zombie Coin", "金币").replace("Coins", "金币")
            .replace("内含金钱", "内含").replace("(金币袋子)", "（钱袋）"))

    name = "zombieever/nextround"
    add(name, "\n".join(
        'execute if score zombie.round board matches 4 run tellraw @a[team=play.zombie] '
        '["§a果园里的怪物已清理。§e凑够 18 个甜浆果后，回柜台找亚奇洛贝。"]'
        if line.startswith("tellraw ") and "进度推进" in line else line for line in read(name).splitlines()))
    name = "zombieever/talks/rescue_village/1"
    add(name, read(name).replace("Mystery Village", "神秘村庄（Mystery Village）"))


def survival_rounds(read, add):
    # The stored lock already uses a namespaced key. Merging its short
    # alias would produce a duplicate, and could keep a previous quest's
    # item filter. Reset only the lock, without changing the lock value.
    name = "zombieever/door/closeall"
    prefix = "execute as @e[tag=pve.house.chest] at @s run data "
    text = read(name)
    pattern = re.escape(prefix) + r'merge block ~ ~ ~ \{Items:\[\],lock:(\{components:\{custom_name:[^}]+\}\}),(CustomName:.*)\}$'
    match = re.search(pattern, text, re.MULTILINE)
    if not match:
        raise ValueError("僵尸围城房屋箱子初始化发生变化")
    lock = match[1].replace("custom_name:", '"minecraft:custom_name":')
    add(name, text.replace(match[0], prefix + "modify block ~ ~ ~ lock set value " + lock + "\n" +
                           prefix + "merge block ~ ~ ~ {Items:[]," + match[2] + "}"))

    # During a round a zombie player is on play.zombie. The story sends
    # the player to an NPC, not into an automatic wave after 15 seconds.
    lines = []
    for line in read("zombieever/start").splitlines():
        if line.startswith("tellraw @a[team=wait.zombie]") and "游戏开始" in line:
            continue
        if "run tellraw @a[team=wait.zombie]" in line and "模式" in line:
            continue
        if "欢迎游玩" in line and "第一波僵尸" in line:
            continue
        if "zombie.type board" in line and " subtitle " in line:
            continue
        if " title " in line and "Zombie Day" in line:
            for number, mode in enumerate(("剧情", "普通", "高手"), 1):
                lines.append(f'execute if score zombie.mode board matches {number} run title '
                             f'@a[team=wait.zombie] subtitle ["§e{mode}模式"]')
        lines.append(line.replace("Zombie Day", "僵尸围城"))
    add("zombieever/start", "\n".join(lines))
    # One result before the map resets zombie.round. Reading it again
    # after over/all reports zero even for players who reached the boss.
    for ending in ("win", "lose_player", "lose_villager"):
        name = "zombieever/over/" + ending
        lines = []
        for line in read(name).splitlines():
            if line.startswith("tellraw @a[team=play.zombie]"):
                continue
            lines.append(line.replace("Good Game!", "击败了魔王").replace("召唤师非正常死亡", "召唤师已阵亡"))
        add(name, "\n".join(lines))
    # A surviving player can leave the boss fight at low health. Clear it
    # after join() has removed the old effects, before the rematch can start.
    name = "zombieever/over/back"
    return_to_wait = "execute as @a[team=play.zombie,gamemode=adventure] run function zombieever/join"
    if read(name).count(return_to_wait) != 1:
        raise ValueError("僵尸围城的回场流程已变化")
    add(name, read(name).replace(return_to_wait, return_to_wait
        + "\neffect give @a[team=wait.zombie] instant_health 1 25 true"))
    name = "zombieever/over/all"
    add(name, "\n".join(
        'tellraw @a[team=play.zombie] ["§e本局进度：",{"score":{"objective":"board","name":"zombie.round"},'
        '"color":"gold"},"§7，5 秒后返回候场。"]' if line.startswith("tellraw @a ") else line
        for line in read(name).splitlines()))
    for name, match, message in (
            ("zombieever/talks/pre/4", "Coins", "§6获得 100 金币、木剑、木斧、基础魔法棒和皮革装备。"),
            ("zombieever/talks/pre/done", "冒险者中心", "§4蜜斯莱哈雅：§f沿大厅走到柜台，右键找亚奇洛贝注册冒险者，领取第一个任务。"),
            ("zombieever/tasks/getfruit", "收到任务", "§a收获果实：§f去果园打怪，全队凑够 18 个甜浆果后，找亚奇洛贝交任务。")):
        add(name, "\n".join(f'tellraw @a[team=play.zombie] ["{message}"]'
                            if line.startswith("tellraw ") and match in line else line
                            for line in read(name).splitlines()))
    name = "zombieever/tasks/detect/fruit"
    add(name, "\n".join(
        'execute if score tmp board matches ..17 run tellraw @s ["§e全队甜浆果：",'
        '{"score":{"name":"tmp","objective":"board"}},"/18，还需要再摘一些。"]'
        if "无法提交任务" in line else line.replace("1000 C", "1000 金币")
        for line in read(name).splitlines()))
    # Story respawns immediately. Avoid stacking a death title, a revival
    # subtitle and a chat message for the same event.
    name = "zombieever/died"
    lines = []
    for line in read(name).splitlines():
        if "run tellraw @s " in line or "matches 1 run title @s subtitle" in line:
            continue
        if line.startswith("title @s title "):
            line = 'execute if score zombie.mode board matches 2.. run title @s title ["§c你已阵亡"]'
        lines.append(line.replace("如果还有玩家存活，你将在当前进度完成后复活", "若有队友存活，完成任务后可复活")
                     .replace("由于模式设置，您已无法复活", "高手模式不能复活"))
    add(name, "\n".join(lines))
    name = "zombieever/fuhuo"
    add(name, read(name).replace('tellraw @s ["§a你复活了。"]', 'title @s title ["§a已复活"]'))
    name = "stronghold/death/died_check_if_fuhuo"
    add(name, "\n".join(line for line in read(name).splitlines() if not line.startswith("tellraw @s ")))
    name = "hunger/out"
    add(name, "\n".join(
        line.replace("@a[team=hunters]", "@a[team=hunger]") for line in read(name).splitlines()
        if not (line.startswith("tellraw @s ") and "淘汰" in line)))
    name = "hunger/over/over"
    add(name, "\n".join(
        'tellraw @a[team=hunger] ["§e6 秒后返回候场。"]' if "加入游戏队列" in line else line
        for line in read(name).splitlines()))
    name = "hunger/step/truestart"
    add(name, "\n".join('title @a[team=hunger] subtitle ["§e收集物资，60 秒后可互相攻击"]'
                        if " subtitle " in line and "PVP" in line else line
                        for line in read(name).splitlines() if not (line.startswith("tellraw ") and "物品箱子" in line)))
    name = "hunger/step/waitallowpvp"
    add(name, read(name).replace("PVP 将在", "保护期还剩").replace("后启用", ""))
    name = "hunger/step/allowpvp"
    add(name, read(name).replace("PVP 目前已被允许。", "保护期结束，现在可以互相攻击了。"))
    name = "surgame/startafterreset"
    # The original survival map stores landing spots as markers, not a list.
    # Reserve each one only during the synchronous assignment of this roster.
    place = "execute as @a[team=wait.sur] run tp @s @e[limit=1,sort=random,tag=sur.tp,type=marker]"
    release = "tag @e[type=marker,tag=sur.tp,tag=cc.sur.spawn] remove cc.sur.spawn"
    if read(name).count(place) != 1:
        raise ValueError("生存游戏落点分配已变化")
    assign = "execute in airworld as @a[team=wait.sur] run function caotaicup:arcade/sur_spawn"
    add(name, read(name).replace("目前 PVP 已被禁止。请留意特殊事件。", "先采集材料、制作装备。准备时间为 3 分钟。")
        .replace(place, "\n".join((release, assign, release))))
    add("caotaicup:arcade/sur_spawn", "\n".join((
        "execute unless entity @e[type=marker,tag=sur.tp,tag=!cc.sur.spawn] run " + release,
        "tp @s @e[type=marker,tag=sur.tp,tag=!cc.sur.spawn,sort=random,limit=1]",
        "execute at @s run tag @e[type=marker,tag=sur.tp,distance=..0.1] add cc.sur.spawn",
    )))
    name = "surgame/enablepvp"
    add(name, "\n".join(line.replace("PVP 已被启用。", "保护期结束，现在可以互相攻击了。")
                        for line in read(name).splitlines() if "一名玩家已被感染" not in line))
    # Cloud already shows a countdown above the hotbar and a start title.
    for name in ("cloud/steps/seconds", "cloud/steps/start"):
        add(name, "\n".join(line for line in read(name).splitlines()
                            if not ("tellraw " in line and ("游戏机将在" in line or "游戏开始！" in line))))


def pursuit_rounds(read, add):
    name = "twolf/control/skip"
    text = read(name)
    skip = "execute if score wolf.event board matches 6..8 run function minecraft:twolf/control/job/general/skip"
    if text.count(skip) != 2:
        raise ValueError("狼人杀跳过行动的入口发生变化")
    add(name, text.replace(skip + "\n", "", 1))
    # Once everyone has hunted there is no next round: the original
    # five-second delay leads to the final ranking, not a new player.
    for game in ("live", "pacman"):
        name = f"{game}/next_round"
        lines = []
        for line in read(name).splitlines():
            if "下一轮将在" in line:
                line = (f"execute if entity @a[team={game},tag={game}.nokiller,gamemode=adventure] "
                        f'run title @a[team={game}] actionbar ["§e5 秒后开始追捕"]')
            lines.append(line)
        add(name, "\n".join(lines))

    for name in ("hideseek/gameover/hunt", "hideseek/gameover/hunttime"):
        # Converted hiders receive the hunter result too. State the
        # winning side, rather than telling the last victim "you won".
        add(name, read(name).replace("你赢了！", "猎人获胜").replace("所有躲避者", "所有躲藏者"))
    name = "hideseek/down/convert"
    add(name, "\n".join(
        "execute if entity @a[team=hide.play.ani,gamemode=adventure] run " + line
        if "继续以猎人身份" in line else line for line in read(name).splitlines()))
    name = "sculk/escape/do"
    # The two-player finish and the shortened clock run in the same
    # second. Only announce the clock if there is someone left to race.
    add(name, read(name).replace(
        "if score sculk.escaped_count board matches 2 if score sculk.time",
        "if score sculk.escaped_count board matches 2 if entity @a[tag=sculk.play,tag=!sculk.escaped] if score sculk.time"))
    name = "endless_wolf/vampire_item"
    add(name, read(name).replace("VAMPIRE'S SWORD", "吸血鬼之剑"))
    name = "endless_wolf/vampire_sunburt"
    add(name, "\n".join(
        'execute unless items entity @s armor.head * run title @s actionbar ["§c阳光正在灼伤你，快躲到阴影里！"]'
        if line.startswith("title @s actionbar ") else line for line in read(name).splitlines()))

    name = "snow/second_xd"
    tools = (("Golden Pickaxe", "破冰镐"), ("Golden Shovel", "挖雪铲"), ("Golden Axe", "破木斧"))
    text = read(name)
    for english, chinese in tools:
        text = text.replace(english, chinese)
    text = text.replace('lore=[["§aIIIIIIIIIIIIIIIIIIII§7IIIIIIIIIIII"]],', "")
    add(name, text.replace("SHOOOOOOOOOOOOOOT!~", "射中地面会炸开缺口"))
    name = "snow/died"
    add(name, "\n".join(line.replace("[SNOW] ", "") for line in read(name).splitlines()
                        if not (line.startswith("tellraw @s ") and "死了" in line)))


def chunk_ranges(low, high):
    for start in range(low // 16 * 16, high + 1, 16):
        yield max(low, start), min(high, start + 15)


def bridge_lanes(read, add):
    # Each lane is wider than a short client view distance. An unloaded end
    # used to invalidate the entire fill, including the wool next to the player.
    # Mark only this lane, and retry unloaded slices when they become visible.
    single = ["execute store result score temp.z temp run data get entity @s Pos[2]"]
    all_lanes = []
    cleanup = []
    source = read("bridge_practice/clear_bridge")
    lanes = [line for line in read("bridge_practice/clear_all_bridge").splitlines() if line.startswith("fill ")]
    if len(lanes) != 5:
        raise ValueError("原作搭路赛道数量发生变化")
    for lane, line in enumerate(lanes):
        _, x1, y1, z1, x2, y2, z2, block = line.split(maxsplit=7)
        condition = f"execute if score temp.z temp matches {z1}..{z2} run "
        if condition + line not in source or block != "air replace #bw_bridge_blocks":
            raise ValueError("原作搭路赛道范围发生变化")
        for x, right in chunk_ranges(int(x1), int(x2)):
            for z, far in chunk_ranges(int(z1), int(z2)):
                score = f"#br.{lane}.{x}.{z} cc.arcade"
                mark = f"scoreboard players set {score} 1"
                single.append(condition + mark)
                all_lanes.append(mark)
                when = f"execute if score {score} matches 1 if loaded {x} {y1} {z} run "
                cleanup.append(when + f"fill {x} {y1} {z} {right} {y2} {far} {block}")
                cleanup.append(when + f"scoreboard players reset {score}")
    retry = "execute in overworld run function caotaicup:arcade/bridge_cleanup"
    add("caotaicup:arcade/bridge_cleanup", "\n".join(cleanup))
    for command, marks in (("clear_bridge", single), ("clear_all_bridge", all_lanes)):
        name = "bridge_practice/" + command
        drops = [line for line in read(name).splitlines() if " run kill " in line]
        add(name, "\n".join(marks + [retry] + drops))

    apron = [retry]
    for line in read("bridge_practice/hfsecond").splitlines():
        if not line.startswith("fill "):
            apron.append(line)
            continue
        _, x1, y1, z1, x2, y2, z2, blocks = line.split(maxsplit=7)
        for start, end in chunk_ranges(int(z1), int(z2)):
            apron.append(f"execute if loaded {x1} {y1} {start} if loaded {x2} {y2} {end} "
                         f"run fill {x1} {y1} {start} {x2} {y2} {end} {blocks}")
    add("bridge_practice/hfsecond", "\n".join(apron))


def build(world: Path) -> bytes:
    packs = world / "datapacks"
    files = {}
    for pack in ("map_main", "map_all", "map_game_2nd", "map_game_3rd", "map_surgame",
                 "pve", "small_games", "bedwars"):
        namespace = "surgame" if pack == "map_surgame" else "minecraft"
        folder = packs / pack / "data" / namespace / "function"
        for path in folder.rglob("*.mcfunction"):
            name = path.relative_to(folder).with_suffix("").as_posix()
            key = "surgame/" + name if namespace == "surgame" else name
            files[key] = path

    def read(name):
        return files[name].read_text(encoding="utf-8-sig")

    result = {}

    def function_path(key):
        namespace = "minecraft"
        if key.startswith("surgame/"):
            namespace, key = key.split("/", 1)
        elif key.startswith(("caotaicup:", "player:")):
            namespace, key = key.split(":", 1)
        return f"data/{namespace}/function/{key}.mcfunction"

    def add(key, text):
        entry = function_path(key)
        if entry in result:
            raise ValueError(f"Duplicate adapter function: {entry}")
        result[entry] = (CREDITS + text.rstrip() + "\n").encode()

    def restrict(key, condition=BLOCK):
        add(key, condition + "\n" + read(key))

    registry = read(REGISTRY)
    if sha256(registry.encode()).hexdigest() != REGISTRY_HASH:
        raise ValueError("需要 MiniGames a6cd13e 原作注册表")
    joins = re.findall(r'^function minecraft:lobby/quickplay_info .*?join:"function ([a-z0-9_:/]+)"', registry, re.M)
    if len(joins) != 67:
        raise ValueError("小游戏数量不符")
    disabled = {"boatwars", "hide2", "car_race", "bedwars/message", "small_games/total"}
    games = {}
    for number, raw in enumerate(joins, 2):
        join = raw.replace("surgame:", "surgame/")
        key = join.removesuffix("/join")
        if key in disabled:
            restrict(join)
            continue
        games[key] = number
        # Team pulls execute inside the leader's join. Round cleanup calls join on the current team.
        route = f"execute {ENABLED} if entity @s[team=lobby] unless score #join cc.arcade matches {number} run return 0"
        # The menu already carries the goal, controls and rules. Leave denials, spectator notices
        # and actual gameplay feedback alone. This also removes the old 5-minute colorstorm hint.
        lines = [route, "tag @s remove cc.arcade.late"]
        if key == "parkourrace":
            lines.extend(f"scoreboard players reset @s park.{axis}" for axis in "xyz")
        for line in read(join).splitlines():
            # The waiting menu already names the game. Let the last result or
            # private role stay visible instead of replacing it with a splash.
            if line.startswith("title @s") and (" title " in line or " subtitle " in line):
                continue
            if key == "bridge_practice":
                # Clean before players can start, not two seconds into a new attempt.
                line = line.replace("schedule function minecraft:bridge_practice/clear_all_bridge 2s replace",
                                    "function minecraft:bridge_practice/clear_all_bridge")
            if key == "lpark" and line == "function lpark/resettime":
                continue  # A visit to the selection area is not a timed run.
            if key == "lpark" and line.endswith(" run function lpark/plset"):
                # npark/calctime recreates an empty tick score even when read
                # purely for display. Without a point, backpoint uses spawn.
                lines.extend(f"scoreboard players reset @s park.{axis}" for axis in "xyz")
                continue
            if line == "function poolwar/introduct":
                # Keep the designer credit; the new book explains the rules.
                line = 'execute as @s run tellraw @s ["§b冬泳怪鸽由 Gamom 设计。"]'
            if line.startswith(("tellraw @a", "execute as @s run tellraw @a", "tellraw @s ")):
                line = f"execute unless score #enabled cc.arcade matches 1 run {line}"
            lines.append(line)
            if key == "blaze" and line.endswith("run function minecraft:blaze/spec"):
                lines.append("tag @s[team=blaze.wait,gamemode=spectator] add cc.arcade.late")
        add(join, "\n".join(lines))
        if key in {"job_pvp", "dropper", "bridge_practice", "lpark"}:
            continue
        start = key + ("/trystart" if key + "/trystart" in files else "/teststart")
        # Nine older signs double as the native spectator / join-in-progress control.
        # Keep that branch live; when idle only the menu can reach the start checks.
        gate = f"execute {ENABLED} unless score #start cc.arcade matches {number}"
        if key in {"believer", "color", "hotpotever", "poolwar", "tntwars", "duel",
                   "zombieever", "small_games/chess", "parkourrace"}:
            attempt = read(start)
            ongoing = re.search(r"^execute if score ([a-z_.]+ state matches 1(?:\.\.)?) run function "
                                r"minecraft:[a-z_/]+/(?:spec|jointhegame)$", attempt, re.M)
            if not ongoing or "unless score " + ongoing[1].split(" matches")[0] + " matches 1.." not in attempt:
                raise ValueError(f"原作中途加入条件发生变化：{start}")
            gate += " unless score " + ongoing[1]
        restrict(start, gate + " run return 0")

    # A successful spectator click should describe the resulting role, not
    # print a rejection or refer to the retired /trigger hub menu. Do not infer
    # the role from the filename: hideseek/spec joins as a hunter.
    for game in games:
        name = game + "/spec"
        if name not in files:
            continue
        source = read(name)
        if "gamemode spectator @s" not in source:
            continue
        lines = []
        for line in source.splitlines():
            if line.startswith("tellraw @s ") and any(text in line for text in ("开始", "旁观者", "进行中")):
                if game == "zombieever":
                    continue  # Story mode can immediately revive this player.
                if game in TURN_GAMES:
                    _, _, _, board, count = TURN_GAMES[game]
                    rotating = (f"if score {game}.allmap state matches 1 "
                                f"if score {board} board matches 1..{count - 1}")
                    lines.append(f'execute {rotating} unless entity @s[tag=GLOBAL.SPEC] '
                                 'run title @s actionbar ["§a正在旁观，换到下一张图就能参加。"]')
                    lines.append(f'execute unless score {game}.allmap state matches 1 '
                                 'run title @s actionbar ["§a正在旁观，下一局可以参加。"]')
                    lines.append(f'execute if score {game}.allmap state matches 1 if score {board} board matches {count}.. '
                                 'run title @s actionbar ["§a正在旁观，下一局可以参加。"]')
                    continue
                line = 'title @s actionbar ["§a你正在旁观本局，下一局可以参加。"]'
            if game == "zombieever" and line.startswith("tellraw @s ") and "Coins (加入游戏)" in line:
                # The map sets 100, but its previous hard-coded receipt claimed 300.
                line = ('title @s actionbar ["§6当前金币：",'
                        '{"score":{"name":"@s","objective":"zombie.coin"}}]')
            lines.append(line)
        lines.extend(spectator_commands(game))
        if lines != source.splitlines():
            add(name, "\n".join(lines))

    # The adapter identifies the restored game and explains conflicting tickets.
    add("zombieever/rejoin", "\n".join(
        line for line in read("zombieever/rejoin").splitlines()
        if not (line.startswith("tellraw @s ") and "/trigger hub" in line)
    ))
    # Mark only successful upstream spectator entries. Rejoining a lobby, a
    # fresh game or a real sub-round assignment must not retain this marker.
    add("lobby/cleartags", "tag @s remove cc.arcade.late\n" + read("lobby/cleartags"))
    for game, (ending, team) in LATE_RETURNS.items():
        name = f"{game}/{ending}"
        late = f"@a[team={team},gamemode=spectator,tag=cc.arcade.late]"
        add(name, read(name).rstrip() + "\n"
            f"execute as {late} at @s run function caotaicup:arcade/return/{game}")
        add("caotaicup:arcade/return/" + game, "gamemode adventure @s\n"
            f"function minecraft:{game}/join")
    for game, roles in ROUND_ROLES.items():
        for role in roles:
            name = f"{game}/{role}"
            add(name, "tag @s remove cc.arcade.late\n" + read(name))
    # Gem heist may assign teams after a player arrived during construction.
    add("gemheist/resetover", read("gemheist/resetover").rstrip() +
        "\ntag @a[tag=gemheist.play] remove cc.arcade.late")
    # Existing ranks change everyone to spectator first. Keep all eliminated
    # contestants, even with zero points, but exclude unassigned observers.
    for game in LATE_RANKS:
        name = game + ("/over" if game in ROUND_ROLES else "/over/timeout")
        targets = [name]
        if game in {"build_guess", "build_parkour"}:
            targets.append(game + "/show_rank")
        for target in targets:
            needle = f"tag=!GLOBAL.SPEC] add {game}.tobecalc"
            if read(target).count(needle) != 1:
                raise ValueError(f"原作名次统计发生变化：{target}")
            add(target, read(target).replace(needle, "tag=!cc.arcade.late," + needle))

    # Placement is a used-item statistic, not a boolean. Include the first
    # tick's wool and keep elapsed time in ticks for the speed divisor.
    add("bridge_practice/start", read("bridge_practice/start").replace(
        "scoreboard players reset @s bw.bridge.count.wool", "scoreboard players set @s parkour.tick 0"))
    add("bridge_practice/display_time",
        "scoreboard players set #centiseconds temp 5\n"
        "scoreboard players operation @s parkour.tick *= #centiseconds temp\n"
        + read("bridge_practice/display_time").replace(" 的搭桥用时", " 的搭路用时"))
    for action in ("place", "failed", "win"):
        name = "bridge_practice/" + action
        lines = []
        if action != "place":
            # Walking onto a finished lane without placing wool is not a timed run.
            lines.append("execute unless entity @s[tag=bw.bridge.started] run return run function minecraft:bridge_practice/back")
        for line in read(name).splitlines():
            if line == "scoreboard players add @s bw.bridge.count.wool 1":
                line = "scoreboard players operation @s bw.bridge.count.wool += @s bw.bridge.place.wool"
            if " blocks/s" in line:
                if line.startswith("tellraw "):
                    continue  # The subtitle already displays speed.
                speed = line.replace(" blocks/s", " 格/秒").replace("平均搭桥速度", "平均搭路速度")
                padded = speed.replace('e.",{score:', 'e.0",{score:')
                if padded == speed:
                    raise ValueError(f"原作搭路速度格式发生变化：{name}")
                lines.append(f"execute if score temp.speed.dot temp matches ..9 run {padded}")
                line = f"execute if score temp.speed.dot temp matches 10.. run {speed}"
            lines.append(line)
        add(name, "\n".join(lines))

    tnt_supplies(packs, result)
    round_feedback(read, add, packs, result)
    for name in sorted(files):
        if name.startswith("desk/touzi/control/refrush/touzi/"):
            add(name, dice_labels(read(name)))
    turn_rounds(read, add)
    golf_round_cost(read, add)
    pillar_rounds(read, add)
    bridge_lanes(read, add)


    # Two upstream result messages still use the boat game label.
    for ending in ("b", "pj"):
        name = "sheepwars/over/" + ending
        add(name, read(name).replace("BOATWARS", "绵羊突击队"))

    if len(games) != 62:
        raise ValueError("小游戏清单不符")
    for name in ("small_games/total/join_from_lobby", "small_games/total/rejoin", "small_games/total/teststart",
                 "small_games/total/start", "bedwars/before/trystart", "bedwars/during/player/rejoin",
                 "boatwars/trystart", "hide2/trystart", "car_race/teststart", "admin/main",
                 "lobby/menu_opener/tick", "lobby/quickplay_lists_dialog", "lobby/quickplay_lists_dialog_show"):
        restrict(name)

    # Do not let a stale quickplay trigger get replayed. Keep setup's registration list unchanged.
    for name in ("lobby/quickplay", "lobby/quickplay_back_and_retry", "lobby/quickplay_refused", "lobby/quickplay_refused_list"):
        restrict(name, f"execute {ENABLED} run return run scoreboard players reset @s quickplay")
    for name in ("lobby/lobby_enter", "lobby/tick"):
        lines = []
        for line in read(name).splitlines():
            if (line.startswith(("tellraw @a[tag=NEWENTER] ", "tellraw @a[tag=NEWENTER1] "))
                    or "entry_msg." in line or "hub_msg." in line or "function lobby/oneword" in line
                    or ("tag=NEWENTER" in line and "tellraw @a " in line)):
                line = f"execute unless score #enabled cc.arcade matches 1 run {line}"
            lines.append(line)
        add(name, "\n".join(lines))

    # Apply only the original hub branch to @s synchronously, before proxy handoff.
    # Do not run a second world tick or touch any other player's pending /trigger.
    hub = read("lobby/tick").split("tag @a[scores={hub=1..}] add NEWENTER1", 1)[1]
    hub = hub.split("tag @a[tag=NEWENTER1] remove NEWENTER1", 1)[0]
    if not all(s in hub for s in ("team join lobby", "globle.game", "max_health", "function lobby/cleartags")):
        raise ValueError("上游回厅流程发生变化")
    leave = [
        "execute if entity @s[team=bw.bridge,tag=bw.bridge.started] run function minecraft:bridge_practice/clear_bridge",
        "tag @s add NEWENTER1",
    ]
    for line in hub.splitlines():
        if "tellraw " in line or "hub_msg." in line or "function lobby/oneword" in line:
            continue
        leave.append(line.replace("@a[tag=NEWENTER1", "@s[tag=NEWENTER1"))
    leave.extend(["tag @s remove NEWENTER1", "scoreboard players set #left cc.arcade 1"])
    add("caotaicup:arcade/leave", "\n".join(leave))

    # No synthetic map.op or permission grants. Each admin action still calls the original canset.
    restrict("admin/setting/canset",
             f"execute {ENABLED} unless score #manage cc.arcade matches 1.. run return 0")
    for action, coordinates in SIGNS.items():
        key = next(game for game in games if action.startswith(game + "/"))
        if "admin/setting/canset" not in read(action):
            raise ValueError(f"原作设置权限检查发生变化：{action}")
        original = read(action)
        # A direct selection can cycle several signs internally. The Java
        # menu plays one click and announces only the final value.
        lines = []
        for line in original.splitlines():
            click = line.startswith(("playsound ui.button.click ", "playsound minecraft:ui.button.click "))
            if click or ("tellraw " in line and "已设为" in line):
                line = f"execute unless score #manage cc.arcade matches 1.. run {line}"
            lines.append(line)
        if lines != original.splitlines():
            add(action, "\n".join(lines))
        function = "surgame:" + action.removeprefix("surgame/") if key == "surgame" else "minecraft:" + action
        add("caotaicup:arcade/" + action,
            f"execute {ENABLED} if score #manage cc.arcade matches {games[key]} positioned {coordinates} run function {function}")
    add("caotaicup:arcade/check", "scoreboard players set #installed cc.arcade 1")
    add("actions/getuuid", "\n".join(
        line for line in read("actions/getuuid").splitlines() if "Debug Info : Your UUID" not in line
    ))
    # Standing still on the same plate is not a failed checkpoint attempt.
    add("lpark/setpoint", "\n".join(
        line for line in read("lpark/setpoint").splitlines() if "你的记录点已经设置过了" not in line
    ))
    # Leaving during mining used to run the entire timeout routine three
    # times. It already awards all five places and clears the winner tags.
    if read("mining/over/normal").count("function minecraft:mining/over/timeout") != 3:
        raise ValueError("原作挖矿结算发生变化")
    add("mining/over/normal", "function minecraft:mining/over/timeout")

    # Parkour shares npark's centisecond formatter. Only a gold start
    # plate creates a live clock; finishing discards the old checkpoint
    # after the original score has been published. Lava/void rescue and the
    # selection area's fallback position remain available at all times.
    course_tick = []
    for line in read("lpark/tick").splitlines():
        if line.startswith("scoreboard players add @a[team=parkour] parkour.tick"):
            line = line.replace("team=parkour", "team=parkour,scores={cc.arcade=65,parkour.tick=0..}")
        elif "pressure_plate" in line or "give_trident" in line:
            line = line.replace("team=parkour", "team=parkour,scores={cc.arcade=65}")
        course_tick.append(line)
    add("lpark/tick", "\n".join(course_tick))
    add("lpark/end", "\n".join(
        "execute if score @s parkour.tick matches 0.. run " + line if
        line == "function npark/calctime" or "if score @s parkour.second" in line else line
        for line in read("lpark/end").splitlines()
        if line not in ('tellraw @s [""]', 'tellraw @s ["§a§l\\n你完成了这个跑酷！"]')
    ) + "\nscoreboard players reset @s parkour.tick\n"
        "scoreboard players reset @s park.x\nscoreboard players reset @s park.y\n"
        "scoreboard players reset @s park.z\nscoreboard players reset @s park.click")
    course_items = read("lpark/second").replace(
        "item replace entity @a[team=parkour,", "item replace entity @a[team=parkour,scores={cc.arcade=65},"
    ).replace("Checkpoint ", "回到记录点 ").replace("(Right click)", "（右键）").replace(
        "Return to parkour checkpoint", "失足后可回到上次踩过的记录点"
    )
    add("lpark/second", course_items)
    add("lpark/resettime", "\n".join(
        line.replace("reset @s parkour.tick", "set @s parkour.tick 0")
        for line in read("lpark/resettime").splitlines()
        if not line.startswith("title @s actionbar")
    ))
    for name in ("lpark/plset", "lpark/backpoint", "lpark/delect"):
        lines = []
        for line in read(name).splitlines():
            if name == "lpark/backpoint" and line.startswith("tellraw @s "):
                # A fall is not a request for another copy of the action list.
                line = ('execute if score park.tmp board matches 1 run title @s actionbar ["§a已回到选关区。"]\n'
                        'execute if score park.tmp board matches 0 run title @s actionbar ["§a已回到记录点。"]')
            elif "tellraw @s " in line:
                line = "execute unless score #join cc.arcade matches 65 run " + line
                for old, new in (("[Checkpoint] ", ""), ("[Back]", "[回记录点]"),
                                 ("[Delete]", "[删除记录点]"), ("[Reset]", "[回选关区]"), ("[Cancel]", "[返回大厅]")):
                    line = line.replace(old, new)
                line = line.replace("你的所有的进度都将消失！跑酷也将取消。", "退出跑酷并返回大厅。")
                line = line.replace("你的所有的进度都将消失！", "返回选关区，不删除记录点。")
                line = line.replace("/trigger parkour set 4", "/l")
            lines.append(line)
        add(name, "\n".join(lines))
    tip = packs / "utils/data/player/function/spec_mode/tip.mcfunction"
    add("player:spec_mode/tip", feedback("player:spec_mode/tip", tip.read_text("utf-8-sig")))
    for name in ("main", "lobby/specintroduce", "lobby/spec", "team/action/summon"):
        add(name, feedback(name, read(name)))

    puzzle_rounds(read, add)
    course_rounds(read, add)
    riding_round(read, add)
    team_rounds(read, add)
    survival_rounds(read, add)
    zombie_rewards(read, add)
    pursuit_rounds(read, add)

    # A player who disconnected on the death screen may respawn on the
    # map's fallback pad after the lobby reset. Don't make that lobby player
    # a spectator before PartyHub can consume the new ticket. Leave active
    # games, their rejoin flags, and the map's own recovery path untouched.
    fallback = "execute in overworld run tp @a[tag=NEWENTER1] 188 124 32 0 0"
    if fallback not in read("lobby/tick"):
        raise ValueError("原作大厅的安全落点已变更")
    add("sth_wrong", f"execute {ENABLED} if entity @s[team=lobby] in overworld "
                     "run return run tp @s 188 124 32 0 0\n" + read("sth_wrong"))

    team_variants(read, add, packs, result)
    variant_feedback(read, add)
    blaze_start_labels(read, add)
    sheepwars_single_result(read, add)
    hide_feedback(read, add)
    hide_restore(read, add)
    roulette_lifecycle(read, add)
    harvest_feedback(read, add)
    no_survivors(read, add, result)
    blaze_double_knockout(read, add)
    killer_round(read, add)
    spawn_pools(read, add)
    wolf_rules(read, add)
    cuju_score(read, add)
    waiting_notice(read, add)
    wand_labels(read, add)

    # Unqualified broadcasts in the map are global across all subgames. Preserve
    # the original winner, role and team logic; narrow only the audience.
    for name in sorted(files):
        prefix = next((key for key in games if name.startswith(key + "/")), None)
        if not prefix:
            continue
        entry = function_path(name)
        original = result[entry].decode() if entry in result else read(name)
        text = build_time_feedback(name, original)
        text = feedback(name, course_hints(name, text))
        if name == "mutouren/over/all":
            text = "\n".join(line for line in text.splitlines() if not line.startswith("tellraw @a "))
        if name != prefix + "/join":
            audience = "tellraw @a[scores={cc.arcade=" + str(games[prefix]) + "}] "
            text = text.replace("tellraw @a ", audience)
        if text.rstrip() == original.rstrip():
            continue
        if entry in result:
            result[entry] = text.encode()
        else:
            add(name, text)
    result["pack.mcmeta"] = json.dumps({"pack": {
        "min_format": [129, 0], "max_format": [129, 0],
        "description": "MiniGames by wifi_left，草台杯适配：分类入口与管理菜单"
    }}, ensure_ascii=False).encode()
    result["NOTICE.txt"] = (CREDITS + "来源：https://github.com/wifi-left/Map-MiniGames/tree/"
                            "a6cd13ea168584866943720accb9d4b33cb686c4\n许可及制作名单随原地图保留。\n").encode()
    if (world / "LISENCE").is_file():
        result["LISENCE"] = (world / "LISENCE").read_bytes()
    output = BytesIO()
    with ZipFile(output, "w") as archive:
        for name, data in sorted(result.items()):
            archive.writestr(ZipInfo(name), data, compress_type=ZIP_DEFLATED)
    return output.getvalue()


def install(world: Path) -> Path:
    if (world / "session.lock").exists():
        raise ValueError("需要未启动过的新世界副本")
    target = world / "datapacks" / "caotaicup-arcade.zip"
    data = build(world)
    with target.open("xb") as out:
        out.write(data)
    return target


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("world", type=Path)
    print(install(parser.parse_args().world))
