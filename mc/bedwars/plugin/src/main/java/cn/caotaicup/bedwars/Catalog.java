package cn.caotaicup.bedwars;

import java.util.List;
import org.bukkit.Material;
import org.bukkit.enchantments.Enchantment;
import org.bukkit.inventory.ItemStack;
import org.bukkit.inventory.meta.PotionMeta;
import org.bukkit.potion.PotionEffect;
import org.bukkit.potion.PotionEffectType;
import org.bukkit.potion.PotionType;

import static org.bukkit.Material.*;

final class Catalog {
    enum Section {
        QUICK("快捷购买", NETHER_STAR), BLOCKS("方块", BRICKS), MELEE("近战", IRON_SWORD),
        ARMOR("护甲", IRON_BOOTS), TOOLS("工具", IRON_PICKAXE), RANGED("远程", BOW),
        POTIONS("药水", POTION), UTILITY("实用", TNT), SETTINGS("设置", COMPARATOR);

        final String label;
        final Material icon;
        Section(String label, Material icon) {
            this.label = label;
            this.icon = icon;
        }
    }

    record Offer(String id, Section section, String name, ItemStack item, Material currency, int price) {
        String detail() {
            if (section == Section.BLOCKS) {
                String type = item.getType().name();
                if (BlastRules.breaks(BlastRules.Kind.FIREBALL, type)) return "火球、TNT 均可破坏";
                if (BlastRules.breaks(BlastRules.Kind.TNT, type)) return "防火球，TNT 可破坏";
                return type.endsWith("_STAINED_GLASS") ? "防爆并遮挡后方方块" : "抵抗火球和 TNT";
            }
            return switch (item.getType()) {
                case MACE -> "基础 4 点，落差至少 2 格时每格 +0.8，最高 14";
                case GOLDEN_APPLE -> "恢复 II 10 秒 · 伤害吸收 I 120 秒";
                case SNOWBALL -> "召唤蠹虫 15 秒 · 生命 8 · 攻击 2";
                case IRON_GOLEM_SPAWN_EGG -> "耐久 20 · 最长 120 秒 · 用铁修理";
                case FIRE_CHARGE -> "直线飞行 · 自伤 2 · 对敌 6 · 冷却 0.5 秒";
                case TNT -> "3 秒引爆 · 自伤最高 6 · 对敌最高 12";
                case ENDER_PEARL -> "传送至合法落点，死亡后失效";
                case WATER_BUCKET -> "放水后不留空桶，无法制造无限水";
                case EGG -> "自动搭桥 · 宽 2 格 · 最长 64 格 · 冷却 1 秒";
                case MILK_BUCKET -> "清空效果，30 秒内免疫负面效果和陷阱";
                case SPONGE -> "吸收附近的水并产生烟雾";
                case CHEST -> "生成羊毛防御塔与梯子 · 冷却 3 秒";
                case WIND_CHARGE -> "击退但不伤人，飞出 10 格后引爆";
                case ICE_BALL -> "保留原版冰球效果";
                case CHORUS_FRUIT -> "随机传送至合法位置";
                case HONEY_BOTTLE -> "只清除负面效果和发光，保留正面效果";
                case SHEARS -> "本局永久保留";
                default -> switch (section) {
                    case ARMOR -> "逐级升级，死亡时仅下界合金降为钻石";
                    case TOOLS -> "原位升级 · 死亡降一级，最低保留 I 级";
                    case POTIONS -> "同级刷新时间，死亡清除";
                    case RANGED -> item.getType() == CROSSBOW ? "快捷栏和副手合计限一把已装填弩" : "死亡不保留";
                    default -> "无限耐久 · 可转交，死亡不保留";
                };
            };
        }

        String unit() {
            return switch (currency) {
                case IRON_INGOT -> "铁";
                case GOLD_INGOT -> "金";
                case EMERALD -> "绿宝石";
                default -> throw new IllegalStateException(currency.name());
            };
        }
    }

    private Catalog() {}

    static List<Offer> products(Material wool) {
        String color = wool.name().replace("_WOOL", "");
        return List.of(
                blocks("队色羊毛", wool, 16, IRON_INGOT, 4),
                blocks("队色混凝土", Material.valueOf(color + "_CONCRETE"), 16, IRON_INGOT, 12),
                blocks("队色防爆玻璃", Material.valueOf(color + "_STAINED_GLASS"), 4, IRON_INGOT, 12),
                blocks("末地石砖", END_STONE_BRICKS, 12, IRON_INGOT, 24),
                blocks("梯子", LADDER, 8, IRON_INGOT, 4),
                blocks("橡木木板", OAK_PLANKS, 16, GOLD_INGOT, 4),
                blocks("黑曜石", OBSIDIAN, 4, EMERALD, 4),
                blocks("浮冰", PACKED_ICE, 8, IRON_INGOT, 8),
                blocks("黏液块", SLIME_BLOCK, 4, GOLD_INGOT, 4),
                blocks("脚手架", SCAFFOLDING, 16, IRON_INGOT, 8),
                blocks("干草块", HAY_BLOCK, 4, GOLD_INGOT, 2),
                melee("铜剑", COPPER_SWORD, IRON_INGOT, 10),
                melee("铁剑", IRON_SWORD, GOLD_INGOT, 5),
                melee("钻石剑", DIAMOND_SWORD, EMERALD, 3),
                melee("下界合金剑", NETHERITE_SWORD, EMERALD, 5),
                melee("击退 I 棒", STICK, GOLD_INGOT, 5, Enchantment.KNOCKBACK),
                melee("重锤", MACE, GOLD_INGOT, 12),
                melee("忠诚 I 三叉戟", TRIDENT, IRON_INGOT, 50, Enchantment.LOYALTY),
                melee("木矛", WOODEN_SPEAR, IRON_INGOT, 25),
                melee("铜矛", COPPER_SPEAR, IRON_INGOT, 60),
                ranged("bow", "弓", BOW, GOLD_INGOT, 12),
                ranged("power", "力量 I 弓", BOW, GOLD_INGOT, 20, Enchantment.POWER),
                ranged("punch", "力量 I · 冲击 I 弓", BOW, EMERALD, 6, Enchantment.POWER, Enchantment.PUNCH),
                new Offer("arrow", Section.RANGED, "普通箭", new ItemStack(ARROW, 6), GOLD_INGOT, 2),
                ranged("crossbow", "弩", CROSSBOW, GOLD_INGOT, 10),
                ranged("quick", "快速装填 II 弩", CROSSBOW, GOLD_INGOT, 18, Enchantment.QUICK_CHARGE),
                ranged("multi", "多重射击弩", CROSSBOW, EMERALD, 3, Enchantment.MULTISHOT),
                new Offer("spectral", Section.RANGED, "光灵箭", new ItemStack(SPECTRAL_ARROW, 4), IRON_INGOT, 10),
                slowArrows(),
                utility("金苹果", GOLDEN_APPLE, 1, GOLD_INGOT, 3),
                utility("蠹虫雪球", SNOWBALL, 1, IRON_INGOT, 24),
                utility("铁傀儡", IRON_GOLEM_SPAWN_EGG, 1, IRON_INGOT, 120),
                utility("火球", FIRE_CHARGE, 1, IRON_INGOT, 40),
                utility("TNT", TNT, 1, GOLD_INGOT, 8),
                utility("末影珍珠", ENDER_PEARL, 1, EMERALD, 4),
                utility("水桶", WATER_BUCKET, 1, GOLD_INGOT, 3),
                utility("搭桥蛋", EGG, 1, EMERALD, 1),
                utility("魔法牛奶", MILK_BUCKET, 1, GOLD_INGOT, 6),
                utility("海绵", SPONGE, 4, GOLD_INGOT, 3),
                utility("便携防御塔", CHEST, 1, IRON_INGOT, 24),
                utility("风弹", WIND_CHARGE, 2, IRON_INGOT, 20),
                utility("冰球", ICE_BALL, 8, GOLD_INGOT, 12),
                utility("紫颂果", CHORUS_FRUIT, 1, IRON_INGOT, 25),
                utility("蜂蜜瓶", HONEY_BOTTLE, 1, GOLD_INGOT, 2),
                potion("speed", "速度 II · 45 秒", PotionEffectType.SPEED, 2, 45, 1),
                potion("jump", "跳跃 V · 45 秒", PotionEffectType.JUMP_BOOST, 5, 45, 1),
                potion("invisible", "隐身 · 30 秒", PotionEffectType.INVISIBILITY, 1, 30, 2),
                potion("feather", "缓降 I · 30 秒", PotionEffectType.SLOW_FALLING, 1, 30, 1));
    }

    private static Offer blocks(String name, Material material, int amount, Material currency, int price) {
        String id = material.name();
        if (material.name().endsWith("_WOOL")) id = "wool";
        if (material.name().endsWith("_CONCRETE")) id = "concrete";
        if (material.name().endsWith("_STAINED_GLASS")) id = "glass";
        return new Offer(id, Section.BLOCKS, name, new ItemStack(material, amount), currency, price);
    }

    static ItemStack durable(Material type) {
        ItemStack item = new ItemStack(type);
        item.editMeta(meta -> meta.setUnbreakable(true));
        return item;
    }

    private static Offer melee(String name, Material type, Material currency, int price, Enchantment... enchantments) {
        ItemStack item = durable(type);
        for (var enchant : enchantments) item.addUnsafeEnchantment(enchant, 1);
        return new Offer(type.name(), Section.MELEE, name, item, currency, price);
    }

    private static Offer ranged(String id, String name, Material type, Material currency, int price, Enchantment... enchantments) {
        ItemStack item = durable(type);
        for (var enchant : enchantments) item.addEnchantment(enchant, enchant == Enchantment.QUICK_CHARGE ? 2 : 1);
        return new Offer(id, Section.RANGED, name, item, currency, price);
    }

    private static Offer utility(String label, Material type, int count, Material payment, int price) {
        ItemStack item = new ItemStack(type, count);
        item.editMeta(meta -> meta.displayName(net.kyori.adventure.text.Component.text(label)));
        return new Offer(type.name(), Section.UTILITY, label, item, payment, price);
    }

    private static Offer slowArrows() {
        ItemStack arrows = new ItemStack(TIPPED_ARROW, 16);
        arrows.editMeta(PotionMeta.class, meta -> meta.addCustomEffect(
                new PotionEffect(PotionEffectType.SLOWNESS, 100, 0), true));
        arrows.setData(io.papermc.paper.datacomponent.DataComponentTypes.POTION_DURATION_SCALE, 1.0f);
        return new Offer("slow", Section.RANGED, "缓慢箭 I · 5 秒", arrows, EMERALD, 1);
    }

    private static Offer potion(String id, String name, PotionEffectType effect, int level, int seconds, int cost) {
        ItemStack item = new ItemStack(POTION);
        item.editMeta(PotionMeta.class, meta -> {
            meta.setBasePotionType(PotionType.WATER);
            meta.addCustomEffect(new PotionEffect(effect, seconds * 20, level - 1), true);
        });
        return new Offer(id, Section.POTIONS, name, item, EMERALD, cost);
    }
}
