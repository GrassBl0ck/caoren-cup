package cn.caotaicup.legacy;

import java.util.List;
import java.util.stream.IntStream;

/** Choices carry the actual map score, not the slot index (e.g. a 3, 5, 8 or 10 minute timer). */
record ArcadeOption(String label, String score, String action, List<Integer> values, List<String> labels) {
    private static ArcadeOption option(String label, String score, String action, int first, String... labels) {
        var values = IntStream.range(first, first + labels.length).boxed().toList();
        return new ArcadeOption(label, score, action, values, List.of(labels));
    }

    private static ArcadeOption number(String label, String score, String action, Integer... choices) {
        var values = List.of(choices);
        // Numeric settings use 0 for automatic. Named modes have their own labels at index 0.
        var labels = values.stream().map(n -> n == 0 ? "自动" : n.toString()).toList();
        return new ArcadeOption(label, score, action, values, labels);
    }

    private static ArcadeOption map(String score, String action, int first, String... labels) {
        return option("地图", score, action, first, labels);
    }

    String objective() {
        return action.startsWith("sign/") || action.startsWith("modify") ? "board" : "state";
    }

    boolean map() { return label.equals("地图"); }

    String value(int number) {
        int index = values.indexOf(number);
        return index >= 0 ? labels.get(index) : Integer.toString(number);
    }

    boolean opensPicker() { return map() || values.size() > 2; }

    boolean limitedByPlayers() {
        return score.equals("hideseek.settings.hunter") || score.equals("killer.settings.killers");
    }

    // The map keeps the chosen limit even if this particular group is smaller.
    String rosterLabel(int configured, int players) {
        if (configured == 0) return label + "：" + value(configured);
        if (players < 2) return label + "上限：" + configured;
        int capacity = score.equals("hideseek.settings.hunter") ? players - 1 : players / 2;
        if (capacity >= configured) return label + "：" + configured;
        return label + "：" + capacity + "（上限 " + configured + "）";
    }

    String step(boolean previous) {
        if (previous && action.endsWith("/next")) return action.replace("/next", "/last");
        return action;
    }

    static List<ArcadeOption> forGame(String key) {
        return switch (key) {
            case "tntwars" -> List.of(map("tntwars.map", "mapselector/next", -1, "随机", "帆船", "气球", "云岛", "羊毛星球"));
            case "sheepwars" -> List.of(map("sheepwars.map", "mapselector/next", -1, "随机", "砂岩", "石头"));
            case "hotpotever" -> List.of(
                    map("hotpot.map", "maps/next", 0, "随机", "乱成一锅粥", "冰火四重天", "图书馆"),
                    option("模式", "hotpot.mode", "mode_setting/next", 0, "随机", "普通", "弓", "三叉戟", "弩"));
            case "hideseek" -> List.of(
                    map("hideseek.settings.map", "settings/map", 0, "随机", "庄园之歌", "洞窟之家", "雪山"),
                    number("猎人数", "hideseek.settings.hunter", "settings/hunter",
                            0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15),
                    number("节点数", "hideseek.settings.nodes", "settings/nodes", 0, 3, 4, 5, 6));
            case "killerever" -> List.of(
                    map("killer.map", "maps/change", 0, "随机", "试炼密室", "巨树度假村", "雪山村庄", "碑谷"),
                    number("杀手与侦探对数", "killer.settings.killers", "settings/killer_count", 0, 1, 2, 3, 4),
                    number("时限（分钟）", "killer.settings.time", "settings/time", 3, 5, 8, 10));
            case "snow" -> List.of(
                    map("snow.map", "mapselector/change", -1, "随机", "简单的地图", "小型村庄", "小型塔", "只有一层", "玻璃世界"),
                    option("模式", "snow.tntrun", "mapselector/change_mode", 0, "掘一死战", "不停奔跑", "混合", "爆炸弓"));
            case "live" -> List.of(map("live.map", "settings/map", -1, "随机", "彩虹", "下界"));
            case "firstoutwins" -> List.of(map("firstoutwins.settings.map", "settings/map_id", 0,
                    "随机", "第 1 张", "第 2 张", "第 3 张", "第 4 张", "第 5 张", "第 6 张", "第 7 张", "第 8 张"));
            case "golf" -> List.of(
                    map("golf.map", "settings/map", 1, "地图乱作", "地狱风", "鸳鸯锅"),
                    option("连续换图", "golf.allmap", "settings/map_all", 1, "开", "关"),
                    option("重来时清除本洞消耗", "golf.set.resetscore", "settings/scorereset", 1, "开", "关"));
            case "bomb" -> List.of(
                    map("boom.map", "settings/map", 1, "第 1 张", "第 2 张", "第 3 张", "第 4 张", "第 5 张", "第 6 张"),
                    option("连续换图", "bomb.allmap", "settings/map_all", 1, "开", "关"));
            case "blaze" -> List.of(
                    option("模式", "blaze.mode", "settings/mode", 1, "占点", "团战", "警匪"),
                    option("特殊玩法", "blaze.special", "settings/special", 1, "关", "饥饿游戏", "弹幕"),
                    option("时限（分钟）", "blaze.time", "settings/time", 1, "5", "10", "15", "20", "25", "30", "45", "60"));
            case "ballgame" -> List.of(
                    option("球种", "ballgame.type", "settings/type", 0, "足球", "躲避球", "滚球", "蹴鞠", "旧版足球"),
                    number("目标分数", "ballgame.score", "settings/score",
                            1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21),
                    number("时限（分钟）", "ballgame.time", "settings/time",
                            2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30));
            case "endless_wolf" -> List.of(
                    number("白天（秒）", "endwolf.day", "settings/daytime", 30, 60, 90, 120, 150, 180),
                    number("黑夜（秒）", "endwolf.night", "settings/nighttime", 30, 60, 90, 120, 150, 180),
                    number("回合数", "endwolf.round", "settings/round", 1, 2, 3, 4, 5));
            case "pigfight" -> List.of(
                    option("坐骑", "pigfight.settings.vehicle", "settings/vehicle", 0, "随机", "猪", "马", "无", "骆驼"),
                    option("武器", "pigfight.settings.weapon", "settings/weapon", 0, "随机", "钻石矛", "铁剑", "铁斧", "铁镐", "弓", "重锤"));
            case "pillar" -> List.of(
                    option("地面", "pillar.floor", "settings/floor", 0, "随机", "无", "雪块", "主世界", "地狱", "砂岩", "黏液块",
                            "水", "岩浆", "细雪", "玻璃", "玻璃板", "铁栅栏", "锁链", "蜘蛛网"),
                    option("时限（分钟）", "pillar.time", "settings/time", 0, "自动", "1", "2", "3", "4", "5",
                            "6", "7", "8", "9", "10", "15", "20", "25", "30"));
            case "twolf" -> List.of(
                    option("胜利条件", "wolf.mode", "settings/mode", 1, "屠边", "屠城"),
                    option("角色分配", "wolf.auto", "settings/automode", 1, "自动", "手动"));
            case "t_says" -> List.of(number("回合数", "t_says.round", "settings/round", 5, 10, 15, 20));
            case "jumpice" -> List.of(number("冰层数", "jumpice.settings.layers", "settings/layers", 1, 2, 3));
            case "duel" -> List.of(option("得分后清场", "duel.clear", "setting", 0, "开", "关"));
            case "stronghold" -> List.of(option("难度", "stronghold.difficulty", "settings/difficulty", 0,
                    "自动", "简单", "普通", "困难", "逆天", "变态"));
            case "build_guess", "build_parkour" -> List.of(number("时限（分钟）", key + ".time", "settings/time", 0, 1, 2, 3, 4));
            case "cloud" -> List.of(option("模式", "sw.mode", "settings/mode", 1, "爆炸", "疯狂", "药水", "普通"));
            case "auction" -> List.of(number("初始金币", "auction.default_gold", "sign/gold", 50, 100, 150, 200, 300, 500),
                    number("轮数", "auction.rounds", "sign/rounds", 1, 3, 5, 7, 10, 15, 20));
            case "blueprint" -> List.of(number("时限（秒）", "blueprint.limit", "sign/time",
                    30, 60, 90, 120, 180, 240, 300, 360, 420));
            case "workshop" -> List.of(number("时限（秒）", "workshop.limit", "sign/time",
                    60, 90, 120, 180, 240, 300, 360, 420, 480, 540, 600));
            case "platform_drop" -> List.of(number("时限（秒）", "platform_drop.limit", "sign/time", 60, 90, 120, 180));
            case "sculk" -> List.of(number("时限（秒）", "sculk.limit", "sign/time", 120, 180, 240, 300));
            case "finder" -> List.of(option("模式", "finder.mode", "sign/mode", 0, "彩蛋猎人", "采蜜大作战"),
                    number("时限（秒）", "finder.limit", "sign/time", 90, 120, 180));
            case "quizzer" -> List.of(number("题数", "quizzer.count", "sign/count", 5, 10, 15, 20));
            case "ranch" -> List.of(number("第一阶段（秒）", "ranch.p1.limit", "sign/p1_time", 60, 90, 120, 180),
                    number("第二阶段（秒）", "ranch.p2.limit", "sign/p2_time", 60, 120, 180, 240));
            case "sweeper" -> List.of(option("棋盘", "sweeper.level", "sign/difficulty", 1, "5×5", "9×9", "15×15"),
                    number("每人回合数", "sweeper.rounds", "sign/rounds", 1, 2, 3));
            case "surgame" -> List.of(option("模式", "sur.zommode", "changemode", 0, "竞赛", "感染"));
            case "desk" -> List.of(option("游戏", "desk.type", "modify", 1, "骰子游戏", "俄罗斯转盘"));
            case "small_games/chess" -> List.of(option("棋种", "chest.type", "modify", 1, "五子棋", "爆炸棋", "围棋", "黑白棋"));
            case "zombieever" -> List.of(option("模式", "zombie.mode", "modify_mode", 1, "剧情", "普通", "高手"));
            default -> List.of();
        };
    }
}
