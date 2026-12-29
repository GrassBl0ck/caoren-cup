package cn.caotaicup.bedwars;

import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.TextDecoration;
import io.papermc.paper.datacomponent.DataComponentTypes;
import io.papermc.paper.datacomponent.item.BlocksAttacks;
import io.papermc.paper.datacomponent.item.ItemAttributeModifiers;
import io.papermc.paper.datacomponent.item.attribute.AttributeModifierDisplay;
import io.papermc.paper.datacomponent.item.blocksattacks.DamageReduction;
import io.papermc.paper.registry.RegistryKey;
import io.papermc.paper.registry.set.RegistrySet;
import java.util.List;
import org.bukkit.NamespacedKey;
import org.bukkit.attribute.Attribute;
import org.bukkit.attribute.AttributeModifier;
import org.bukkit.damage.DamageType;
import org.bukkit.inventory.EquipmentSlotGroup;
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
        QUICK("快捷购买", NETHER_STAR), BLOCKS("方块", BRICKS), MELEE("武器与护甲", IRON_SWORD),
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
        // The shop already renders price, amount and vanilla item components.
        // Only describe exceptions a player needs to know before buying.
        String detail() {
            if (section == Section.BLOCKS) {
                String type = item.getType().name();
                if (type.endsWith("_STAINED_GLASS")) return "保护后方方块免受爆炸";
                if (!BlastRules.breaks(BlastRules.Kind.FIREBALL, type)
                        && BlastRules.breaks(BlastRules.Kind.TNT, type)) return "防火球，不防 TNT";
                return "";
            }
            if (section == Section.ARMOR) {
                return item.getType() == NETHERITE_LEGGINGS ? "死亡后降为钻石" : "死亡保留";
            }
            if (section == Section.TOOLS) {
                return item.getType() == SHEARS ? "死亡保留" : "死亡降一级，保底木制";
            }
            return switch (item.getType()) {
                case WOODEN_SWORD -> "无需蓄力，右键格挡正面近战和箭伤 50%";
                case MACE -> "下落 2 格起增伤";
                case GOLDEN_APPLE -> "生命恢复 II 10 秒";
                case SNOWBALL -> "存活 15 秒";
                case IRON_GOLEM_SPAWN_EGG -> "存活 120 秒，可用铁修理";
                case MAGMA_CREAM -> "冷却 0.5 秒";
                case TNT -> "放下 3 秒后引爆";
                case ENDER_PEARL -> "传送不扣血";
                case WATER_BUCKET -> "不能造无限水";
                case EGG -> "宽 2 格，最长 64 格，冷却 1 秒";
                case MILK_BUCKET -> "免疫负面效果和陷阱 30 秒";
                case CHEST -> "羊毛塔带梯子，冷却 3 秒";
                case WIND_CHARGE -> "飞出 10 格后引爆";
                case HONEY_BOTTLE -> "清除负面效果和发光";
                case CROSSBOW -> "快捷栏和副手限一把已装填弩";
                default -> "";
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
                classicSword(),
                melee("铜剑", COPPER_SWORD, IRON_INGOT, 10),
                melee("铁剑", IRON_SWORD, GOLD_INGOT, 5),
                melee("钻石剑", DIAMOND_SWORD, EMERALD, 3),
                melee("下界合金剑", NETHERITE_SWORD, EMERALD, 5),
                melee("木棍", STICK, GOLD_INGOT, 5, Enchantment.KNOCKBACK),
                melee("重锤", MACE, GOLD_INGOT, 12),
                melee("三叉戟", TRIDENT, IRON_INGOT, 50, Enchantment.LOYALTY),
                melee("木矛", WOODEN_SPEAR, IRON_INGOT, 25),
                melee("铜矛", COPPER_SPEAR, IRON_INGOT, 60),
                ranged("bow", "弓", BOW, GOLD_INGOT, 12),
                ranged("power", "弓", BOW, GOLD_INGOT, 20, Enchantment.POWER),
                ranged("punch", "弓", BOW, EMERALD, 6, Enchantment.POWER, Enchantment.PUNCH),
                new Offer("arrow", Section.RANGED, "普通箭", new ItemStack(ARROW, 6), GOLD_INGOT, 2),
                ranged("crossbow", "弩", CROSSBOW, GOLD_INGOT, 10),
                ranged("quick", "弩", CROSSBOW, GOLD_INGOT, 18, Enchantment.QUICK_CHARGE),
                ranged("multi", "弩", CROSSBOW, EMERALD, 3, Enchantment.MULTISHOT),
                new Offer("spectral", Section.RANGED, "光灵箭", new ItemStack(SPECTRAL_ARROW, 4), IRON_INGOT, 10),
                slowArrows(),
                utility("金苹果", GOLDEN_APPLE, 1, GOLD_INGOT, 3),
                utility("蠹虫雪球", SNOWBALL, 1, IRON_INGOT, 24),
                utility("铁傀儡", IRON_GOLEM_SPAWN_EGG, 1, IRON_INGOT, 120),
                fireball(),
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
                potion("speed", "速度 II 45 秒", PotionEffectType.SPEED, 2, 45, 1),
                potion("jump", "跳跃 V 45 秒", PotionEffectType.JUMP_BOOST, 5, 45, 1),
                potion("invisible", "隐身 30 秒", PotionEffectType.INVISIBILITY, 1, 30, 2),
                potion("feather", "缓降 I 30 秒", PotionEffectType.SLOW_FALLING, 1, 30, 1));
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

    private static Offer classicSword() {
        ItemStack sword = durable(WOODEN_SWORD);
        // Preserve the vanilla attack damage and any other default attributes.
        var attributes = ItemAttributeModifiers.itemAttributes();
        for (var entry : sword.getData(DataComponentTypes.ATTRIBUTE_MODIFIERS).modifiers()) {
            if (entry.attribute() != Attribute.ATTACK_SPEED) {
                attributes.addModifier(entry.attribute(), entry.modifier(), entry.modifier().getSlotGroup(), entry.display());
            }
        }
        attributes.addModifier(Attribute.ATTACK_SPEED, new AttributeModifier(
                new NamespacedKey("caotaicup", "classic_sword"), 96, AttributeModifier.Operation.ADD_NUMBER,
                EquipmentSlotGroup.MAINHAND), EquipmentSlotGroup.MAINHAND, AttributeModifierDisplay.hidden());
        sword.setData(DataComponentTypes.ATTRIBUTE_MODIFIERS, attributes);
        var attacks = RegistrySet.keySetFromValues(RegistryKey.DAMAGE_TYPE, List.of(
                DamageType.PLAYER_ATTACK, DamageType.MOB_ATTACK, DamageType.MOB_ATTACK_NO_AGGRO,
                DamageType.MACE_SMASH, DamageType.SPEAR, DamageType.ARROW));
        var guard = DamageReduction.damageReduction().type(attacks)
                .horizontalBlockingAngle(90).base(0).factor(.5f).build();
        sword.setData(DataComponentTypes.BLOCKS_ATTACKS, BlocksAttacks.blocksAttacks()
                .blockDelaySeconds(0).disableCooldownScale(0).damageReductions(List.of(guard))
                .blockSound(org.bukkit.Sound.ITEM_SHIELD_BLOCK));
        return new Offer(WOODEN_SWORD.name(), Section.MELEE, "经典木剑", sword, GOLD_INGOT, 6);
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

    private static Offer fireball() {
        // A real fire charge predicts ignition client-side before Bukkit can cancel it.
        var item = new ItemStack(MAGMA_CREAM);
        item.editMeta(meta -> {
            meta.setItemModel(FIRE_CHARGE.getKey());
            meta.itemName(Component.text("火球"));
        });
        return new Offer(FIRE_CHARGE.name(), Section.UTILITY, "火球", item, IRON_INGOT, 40);
    }

    static boolean isFireball(ItemStack item) {
        return item != null && (item.getType() == FIRE_CHARGE || item.getType() == MAGMA_CREAM
                && FIRE_CHARGE.getKey().equals(item.getItemMeta().getItemModel()));
    }

    private static Offer utility(String label, Material type, int count, Material payment, int price) {
        ItemStack item = new ItemStack(type, count);
        if (type == EGG || type == SNOWBALL || type == CHEST
                || type == IRON_GOLEM_SPAWN_EGG || type == MILK_BUCKET) {
            item.editMeta(meta -> meta.itemName(Component.text(label)));
        }
        return new Offer(type.name(), Section.UTILITY, label, item, payment, price);
    }

    private static Offer slowArrows() {
        ItemStack arrows = new ItemStack(TIPPED_ARROW, 16);
        arrows.editMeta(PotionMeta.class, meta -> {
            meta.customName(Component.text("缓慢箭").decoration(TextDecoration.ITALIC, false));
            meta.addCustomEffect(new PotionEffect(PotionEffectType.SLOWNESS, 100, 0), true);
        });
        arrows.setData(io.papermc.paper.datacomponent.DataComponentTypes.POTION_DURATION_SCALE, 1.0f);
        return new Offer("slow", Section.RANGED, "缓慢箭 I 5 秒", arrows, EMERALD, 1);
    }

    static Offer potion(String id, String name, PotionEffectType effect, int level, int seconds, int cost) {
        ItemStack item = new ItemStack(POTION);
        item.editMeta(PotionMeta.class, meta -> {
            meta.customName(Component.text(name).decoration(TextDecoration.ITALIC, false));
            meta.setBasePotionType(PotionType.WATER);
            meta.addCustomEffect(new PotionEffect(effect, seconds * 20, level - 1), true);
        });
        return new Offer(id, Section.POTIONS, name, item, EMERALD, cost);
    }
}
