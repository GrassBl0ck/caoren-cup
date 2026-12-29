package cn.caotaicup.lobby;

/** The original collection is a second view of the same games, not a second set of modes. */
enum ArcadeCategory {
    ORIGINAL("original", "草台杯原创", 10, "体验草台杯自己设计的玩法"),
    TEAM("team", "团队攻防", 12, "和队友一起守家、进攻、抢目标"),
    ARENA("arena", "竞技乱斗", 14, "正面交手，靠走位和技巧取胜"),
    RACE("race", "跑酷竞速", 16, "越过障碍，抢先冲到终点"),
    PARTY("party", "欢乐派对", 28, "和朋友比反应、拼默契"),
    MYSTERY("mystery", "追逃推理", 30, "藏好身份，找出对手或逃出生天"),
    SURVIVAL("survival", "生存冒险", 32, "在危险中寻找活下来的办法"),
    MIND("mind", "休闲益智", 34, "动脑解谜，或慢慢享受钓鱼时光");

    final String key;
    final String title;
    final int slot;
    final String hint;

    ArcadeCategory(String key, String title, int slot, String hint) {
        this.key = key;
        this.title = title;
        this.slot = slot;
        this.hint = hint;
    }

    boolean includes(String primary, boolean original) {
        return this == ORIGINAL ? original : key.equals(primary);
    }

    static ArcadeCategory primary(String key) {
        for (var category : values()) {
            if (category != ORIGINAL && category.key.equals(key)) return category;
        }
        throw new IllegalArgumentException("未知玩法分类：" + key);
    }

    static int gameSlot(int index) {
        if (index < 0 || index >= 28) throw new IllegalArgumentException("分类页超出范围：" + index);
        return 10 + index / 7 * 9 + index % 7;
    }
}
