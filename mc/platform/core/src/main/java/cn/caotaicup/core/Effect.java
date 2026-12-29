package cn.caotaicup.core;

import org.bukkit.Material;

/** Stable YAML keys are independent of menu order, translations and the old BedWars bit mask. */
public enum Effect {
    PICKUP(10, Material.RAW_GOLD, "拾取资源", "起床实际收到的资源会合并显示", "入袋", "碎金", 1),
    HIT(11, Material.SHIELD, "受击", "受到伤害或被击飞时", "碎冰", "红叶", 1),
    KILL(12, Material.IRON_SWORD, "普通击杀", "击败对手时", "星芒", "青竹", 1),
    FINAL(13, Material.DIAMOND_SWORD, "最终击杀", "击败对手并使其出局时", "爆米花", "碎星", 1),
    BED(14, Material.RED_BED, "拆床", "亲手拆掉敌队的床时", "枕头大战", "落樱", 1),
    VICTORY(15, Material.GOLD_BLOCK, "胜利庆祝", "赢下比赛或等到救援时", "领奖台", "环形星轨", 1),
    DEATH(16, Material.FEATHER, "阵亡与跌落", "倒下或掉出场地时", "散羽", "冰晶", 1),
    ACTION(19, Material.TARGET, "动作反馈", "回击、救援或夺分成功时", "双星", "彩虹弧", 1),
    TRAIL(20, Material.ARROW, "投射物拖尾", "投射物飞行时", "流萤", "青焰", 1),
    JUMP(21, Material.RABBIT_FOOT, "起跳", "支持跳跃的玩法中仅自己可见", "云朵", "青柠", 0),
    SPRAY(22, Material.GLOW_INK_SAC, "喷绘", "起床局中从指南针选择喷绘", "新芽", "小狐狸", 1),
    ISLAND(23, Material.OAK_SAPLING, "岛屿装饰", "起床开局时在己方基地升起", "新芽旗", "晴日花", 1),
    SHOP(24, Material.CHEST, "商店装扮", "经典与复古物品商店", "暖色集市", "深海集市", 0),
    GLYPH(25, Material.DIAMOND, "宝石图案", "捡到钻石、绿宝石或复古金锭时", "晶芽", "流星", 1),
    SOUND(30, Material.NOTE_BLOCK, "击杀音效", "归属自己的击杀", "清响", "双音风铃", 1),
    MESSAGE(32, Material.PAPER, "击杀消息", "起床击杀播报结尾", "收工啦", "下班了", 0);

    final int slot;
    final Material icon;
    final String title;
    final String trigger;
    final String first;
    final String second;
    final int initial;

    Effect(int slot, Material icon, String title, String trigger, String first, String second, int initial) {
        this.slot = slot;
        this.icon = icon;
        this.title = title;
        this.trigger = trigger;
        this.first = first;
        this.second = second;
        this.initial = initial;
    }

    String key() {
        return "styles." + name().toLowerCase(java.util.Locale.ROOT);
    }

    public String label(int style) {
        return style == 2 ? second : style == 1 ? first : "关闭";
    }
}
