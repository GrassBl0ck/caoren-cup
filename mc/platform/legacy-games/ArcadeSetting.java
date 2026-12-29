package cn.caotaicup.legacy;

import java.util.List;
import java.util.function.ToIntFunction;
import java.util.stream.IntStream;

/** The old +/- signs used score changes directly. Keep their bounds, not their click handlers. */
enum ArcadeSetting {
    DECAY("每次变色的方块数", "beli.num", 1, 6, 1),
    TIME("初始倒计时", "color.time", 4, 18, 1),
    REDUCTION("最多缩短", "color.maxtime", 1, 17, 1),
    ROUNDS("缩短一秒所需轮数", "color.dec", 1, 30, 1),
    DUEL("骑士只能决斗一次", "wolf.setting.knight", 0, 1, 1),
    RESCUE("守卫和女巫可以同救一人", "wolf.setting.milked", 0, 1, 1),
    ARSON("纵火犯仅首夜行动", "wolf.setting.arsonist", 0, 1, 1),
    SPEECH("白天发言时间", "wolf.setting.daytime", 60, 420, 30),
    ARSONIST("纵火犯", "arsonist", 1),
    CUPID("丘比特", "cupid", 1),
    BOMBER("炸弹人", "tnt", 24),
    HUNTER("猎人", "hunter", 24),
    GUARD("守卫", "guard", 1),
    KNIGHT("骑士", "knight", 24),
    SEER("预言家", "predictor", 1),
    WITCH("女巫", "witch", 1),
    WHITE_WOLF("白狼王", "whitewolf", 24),
    WOLF("狼人", "wolf", 24);

    static final List<ArcadeSetting> ROLES = List.of(ARSONIST, CUPID, BOMBER, HUNTER, GUARD,
            KNIGHT, SEER, WITCH, WHITE_WOLF, WOLF);

    final String label;
    final String score;
    private final int min;
    private final int max;
    private final int step;

    ArcadeSetting(String label, String score, int min, int max, int step) {
        this.label = label;
        this.score = score;
        this.min = min;
        this.max = max;
        this.step = step;
    }

    ArcadeSetting(String name, String role, int max) {
        this(name, "wolf." + role, 0, max, 1);
    }

    // At the initial win check, hunters count as civilians and Cupid as a god.
    // Cupid cannot replace a wolf: the first pairing happens after that check.
    record WolfRoles(long assigned, long wolves, long civilians, long gods, int cupids, int bombers) {
        static WolfRoles count(int players, ToIntFunction<ArcadeSetting> value) {
            long assigned = ROLES.stream().mapToLong(role -> value.applyAsInt(role)).sum();
            long wolves = (long) value.applyAsInt(WOLF) + value.applyAsInt(WHITE_WOLF);
            int hunters = value.applyAsInt(HUNTER);
            int cupids = value.applyAsInt(CUPID);
            int bombers = value.applyAsInt(BOMBER);
            long gods = assigned - wolves - hunters - cupids - bombers;
            return new WolfRoles(assigned, wolves, players - assigned + hunters, gods, cupids, bombers);
        }

        String problem(int players, boolean edge) {
            if (assigned > players) return "多分了 " + (assigned - players) + " 个身份，请减少";
            if (wolves == 0) return "请分配狼人或白狼王";
            if (civilians + gods + cupids == 0) return "请给好人阵营留人";
            if (edge && bombers == 0) {
                if (civilians == 0) return "屠边需要平民或猎人";
                if (gods + cupids == 0) return "屠边需要神职";
            }
            return null;
        }
    }

    static List<ArcadeSetting> extra(String key) {
        return switch (key) {
            case "believer" -> List.of(DECAY);
            case "color" -> List.of(TIME, REDUCTION, ROUNDS);
            case "twolf" -> List.of(DUEL, RESCUE, ARSON, SPEECH);
            default -> List.of();
        };
    }

    boolean toggle() { return max == 1 && !ROLES.contains(this); }

    boolean opensPicker() { return max > 1; }

    List<Integer> choices(int seconds) {
        int limit = this == REDUCTION ? Math.clamp((long) seconds - 1, min, max) : max;
        return IntStream.rangeClosed(0, (limit - min) / step).map(i -> min + i * step).boxed().toList();
    }

    String display(int value) {
        if (toggle()) return value == 1 ? "开" : "关";
        if (this == TIME || this == REDUCTION || this == SPEECH) return value + " 秒";
        return String.valueOf(value);
    }
}
