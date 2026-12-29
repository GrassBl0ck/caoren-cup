package cn.caotaicup.lobby;

/** Minimum to start the actual game, not to join its waiting room or a test round. */
final class ArcadePlayers {
    private ArcadePlayers() {}

    static int minimum(String key) {
        return switch (key) {
            case "crossage", "job_pvp", "elytra", "dropper", "mutouren", "random_parkour",
                    "parkourrace", "lpark", "bridge_practice", "t_says", "firstoutwins", "rhythm",
                    "quizzer", "zombieever", "stronghold", "bomb", "golf", "sweeper", "blueprint",
                    "workshop" -> 1;
            case "twolf" -> 3;
            case "quiet", "gooseduck" -> 4;
            case "spiritsky" -> 8;
            default -> 2;
        };
    }

    static String title(String key, String name) {
        return name + "（" + minimum(key) + "+）";
    }

    static boolean canPractice(String key) {
        return switch (key) {
            case "terrain", "blastball", "chain", "gravity", "ricochet", "grapple", "devour",
                    "vector", "disaster" -> true;
            default -> false;
        };
    }

    static boolean soloAvailable(String key) {
        return minimum(key) == 1 || canPractice(key);
    }

    static String detail(String key) {
        if (canPractice(key)) return "单人只能练习，正式对局至少 2 人";
        return switch (key) {
            case "job_pvp" -> "可以独自进场，对战需要 2 人";
            case "spiritsky" -> "正式对局每队 4 人";
            case "battle" -> "需要偶数人，两队人数相同";
            case "cushion_a", "cushion_b" -> "红蓝两队人数相同，支持 1 对 1 到 8 对 8";
            case "twolf" -> "3～24 人";
            case "cloud" -> "2～12 人，超出人数可能需要旁观";
            case "quiet" -> "4～12 人，准备前请连接语音，能听即可";
            case "gooseduck" -> "4～20 人，支持文字和语音";
            case "crossage" -> "可独自练习，也可和朋友对练";
            default -> minimum(key) == 1 ? "单人也能玩" : "至少 " + minimum(key) + " 人才能开局";
        };
    }
}
