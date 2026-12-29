package cn.caotaicup.bedwars;

import cn.caotaicup.menu.MenuIcon;
import java.util.List;
import java.util.UUID;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.TextDecoration;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.enchantments.Enchantment;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.ItemStack;
import org.bukkit.inventory.meta.Damageable;
import org.bukkit.potion.PotionEffectType;

import static net.kyori.adventure.text.format.NamedTextColor.*;
import static org.bukkit.Material.*;

final class RetroShop implements Listener {
    private static final List<String> LABELS = List.of("方块", "护甲", "武器", "工具", "弓箭", "铜炉升级", "箱子", "药水", "特殊");
    private static final List<Material> ICONS = List.of(SANDSTONE, CHAINMAIL_CHESTPLATE, GOLDEN_SWORD,
            IRON_PICKAXE, BOW, COPPER_INGOT, CHEST, POTION, TNT);
    private final BedWarsPlugin plugin;
    private final RoundEvents events;
    private final BaseSupplies supplies;

    RetroShop(BedWarsPlugin plugin, RoundEvents events, BaseSupplies supplies) {
        this.plugin = plugin;
        this.events = events;
        this.supplies = supplies;
    }

    private static class Page implements ShopWindow {
        final Inventory inventory;
        final UUID round;
        final String team;
        final boolean preview;
        int tab;
        int level;
        List<Catalog.Offer> offers;

        Page(UUID round, String team, boolean preview) {
            this.round = round;
            this.team = team;
            this.preview = preview;
            inventory = Bukkit.createInventory(this, 27, Component.text(preview ? "复古商店配色预览" : "复古商店"));
        }
        @Override public Inventory getInventory() { return inventory; }
    }

    private static Catalog.Offer sale(String name, ItemStack stack, Material currency, int price) {
        return new Catalog.Offer(stack.getType().name(), Catalog.Section.UTILITY, name, stack, currency, price);
    }

    private static Catalog.Offer goods(String name, Material type, int count, Material currency, int price) {
        return sale(name, new ItemStack(type, count), currency, price);
    }

    private static Catalog.Offer gear(String name, Material type, Enchantment enchant, int level, Material currency, int price) {
        ItemStack item = Catalog.durable(type);
        if (level > 0) item.addUnsafeEnchantment(enchant, level);
        if (type.name().endsWith("_PICKAXE")) item.addUnsafeEnchantment(Enchantment.SILK_TOUCH, 1);
        return sale(name, item, currency, price);
    }

    private static Catalog.Offer potion(String name, PotionEffectType effect, int level, int duration, int cost) {
        var item = Catalog.potion(name, name, effect, level, duration, cost).item();
        return sale(name, item, GOLD_INGOT, cost);
    }

    static List<Catalog.Offer> goods(int tab, Material wool, int level) {
        return switch (tab) {
            case 0 -> List.of(goods("平滑砂岩", SMOOTH_SANDSTONE, 2, COPPER_INGOT, 1),
                    goods("队色混凝土", Material.valueOf(wool.name().replace("_WOOL", "_CONCRETE")), 2, COPPER_INGOT, 1),
                    goods("橡木木板", OAK_PLANKS, 4, IRON_INGOT, 1));
            case 1 -> List.of(gear("锁链胸甲", CHAINMAIL_CHESTPLATE, Enchantment.PROTECTION, 1, IRON_INGOT, 1),
                    gear("锁链胸甲", CHAINMAIL_CHESTPLATE, Enchantment.PROTECTION, 3, IRON_INGOT, 3),
                    gear("锁链胸甲", CHAINMAIL_CHESTPLATE, Enchantment.PROTECTION, 5, IRON_INGOT, 7));
            case 2 -> List.of(gear("击退棒", STICK, Enchantment.KNOCKBACK, 1, COPPER_INGOT, 8),
                    gear("木剑", WOODEN_SWORD, Enchantment.SHARPNESS, 0, COPPER_INGOT, 8),
                    gear("木剑", WOODEN_SWORD, Enchantment.SHARPNESS, 1, IRON_INGOT, 1),
                    gear("石剑", STONE_SWORD, Enchantment.SHARPNESS, 1, IRON_INGOT, 3),
                    gear("铁剑", IRON_SWORD, Enchantment.SHARPNESS, 1, IRON_INGOT, 7),
                    gear("钻石剑", DIAMOND_SWORD, Enchantment.SHARPNESS, 1, GOLD_INGOT, 3),
                    gear("三叉戟", TRIDENT, Enchantment.LOYALTY, 1, GOLD_INGOT, 5));
            case 3 -> List.of(gear("木镐", WOODEN_PICKAXE, Enchantment.EFFICIENCY, 0, COPPER_INGOT, 4),
                    gear("石镐", STONE_PICKAXE, Enchantment.EFFICIENCY, 1, IRON_INGOT, 1),
                    gear("铁镐", IRON_PICKAXE, Enchantment.EFFICIENCY, 2, IRON_INGOT, 3),
                    gear("钻石镐", DIAMOND_PICKAXE, Enchantment.EFFICIENCY, 3, GOLD_INGOT, 2),
                    gear("木斧", WOODEN_AXE, Enchantment.EFFICIENCY, 2, COPPER_INGOT, 8),
                    gear("木斧", WOODEN_AXE, Enchantment.EFFICIENCY, 4, IRON_INGOT, 3),
                    gear("铁斧", IRON_AXE, Enchantment.EFFICIENCY, 4, GOLD_INGOT, 2));
            case 4 -> List.of(gear("弓", BOW, Enchantment.POWER, 0, GOLD_INGOT, 2),
                    gear("弓", BOW, Enchantment.POWER, 1, GOLD_INGOT, 4),
                    gear("弓", BOW, Enchantment.POWER, 2, GOLD_INGOT, 7),
                    goods("普通箭", ARROW, 4, IRON_INGOT, 1));
            case 5 -> List.of(goods(level == 3 ? "铜炉已满级" : "铜炉升级至 " + (level + 2) + " 倍产速",
                    COPPER_INGOT, 1, IRON_INGOT, RetroEconomy.price(level)));
            case 6 -> List.of(goods("普通箱子", CHEST, 1, COPPER_INGOT, 8), goods("末影箱", ENDER_CHEST, 1, IRON_INGOT, 2));
            case 7 -> List.of(potion("速度 II 45 秒", PotionEffectType.SPEED, 2, 45, 1),
                    potion("跳跃提升 V 45 秒", PotionEffectType.JUMP_BOOST, 5, 45, 1),
                    potion("力量 I 30 秒", PotionEffectType.STRENGTH, 1, 30, 3),
                    potion("瞬间治疗 II", PotionEffectType.INSTANT_HEALTH, 2, 1, 1));
            case 8 -> {
                ItemStack flint = new ItemStack(FLINT_AND_STEEL);
                flint.editMeta(Damageable.class, meta -> meta.setMaxDamage(10));
                ItemStack rescue = named(SLIME_BALL, "救援平台");
                rescue.editMeta(meta -> meta.lore(Messages.lore(Component.text("空中右键生成 5×5 黏液平台"),
                        Component.text("7 秒后开始缩小，10 秒后消失"),
                        Component.text("冷却 5 秒"))));
                yield List.of(goods("金苹果", GOLDEN_APPLE, 1, GOLD_INGOT, 1), goods("TNT", TNT, 1, IRON_INGOT, 2),
                        sale("打火石（10 次）", flint, IRON_INGOT, 3), goods("水桶", WATER_BUCKET, 1, IRON_INGOT, 2),
                        goods("蜘蛛网", COBWEB, 2, IRON_INGOT, 1), goods("末影珍珠", ENDER_PEARL, 1, GOLD_INGOT, 5),
                        sale("救援平台", rescue, GOLD_INGOT, 3));
            }
            default -> throw new IllegalArgumentException("未知分类");
        };
    }

    private static ItemStack named(Material type, String label) {
        ItemStack icon = new ItemStack(type);
        icon.editMeta(meta -> meta.displayName(Component.text(label, WHITE).decoration(TextDecoration.ITALIC, false)));
        return icon;
    }

    void open(Player player, boolean preview) {
        var match = plugin.match();
        var page = new Page(match.id(), match.participant(player.getUniqueId()).team(), preview);
        render(player, page);
        player.openInventory(page.inventory);
    }

    private void render(Player player, Page page) {
        page.inventory.clear();
        var effects = plugin.core().effects();
        boolean styled = page.preview || effects.style(player, cn.caotaicup.core.Effect.SHOP) != 0;
        for (int i = 0; i < 9; i++) {
            page.inventory.setItem(i, MenuIcon.of(ICONS.get(i), Component.text(LABELS.get(i), WHITE)));
            Material background = styled ? effects.shopGlass(player, i) : GRAY_STAINED_GLASS_PANE;
            page.inventory.setItem(9 + i, named(i == page.tab ? LIME_STAINED_GLASS_PANE : background, " "));
        }
        if (page.preview) {
            page.inventory.setItem(26, named(ARROW, "返回特效与装扮"));
        } else {
            page.inventory.setItem(26, Messages.controls("点上排选分类，左键购买下排商品", "铁锭就是银"));
        }
        page.level = plugin.economy.level(page.team);
        page.offers = goods(page.tab, page.preview ? RED_WOOL : supplies.wool(player), page.level);
        int slot = 18;
        for (var offer : page.offers) {
            var icon = offer.item().clone();
            icon.editMeta(meta -> {
                meta.displayName(Component.text(offer.name(), WHITE).decoration(TextDecoration.ITALIC, false));
                if (offer.price() == 0) return;
                Component price = switch (offer.currency()) {
                    case COPPER_INGOT -> Component.text(offer.price() + " 铜", GOLD);
                    case IRON_INGOT -> Component.text(offer.price() + " 银", GRAY);
                    default -> Component.text(offer.price() + " 金", YELLOW);
                };
                var lore = new java.util.ArrayList<Component>(Messages.lore(price));
                if (meta.hasLore()) lore.addAll(meta.lore());
                if (page.tab == 5) {
                    lore.addAll(Messages.lore(Component.text("全队生效，当前产速 " + (page.level + 1) + " 倍", AQUA)));
                }
                meta.lore(lore);
            });
            page.inventory.setItem(slot++, icon);
        }
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder(false) instanceof Page page)) return;
        event.setCancelled(true);
        if (!event.isLeftClick() || event.isShiftClick() || !(event.getWhoClicked() instanceof Player player)
                || !plugin.ready() || !plugin.retro() || !page.round.equals(plugin.match().id())) return;
        int slot = event.getRawSlot();
        if (slot >= 0 && slot < 9) {
            page.tab = slot;
            render(player, page);
            return;
        }
        if (page.preview) {
            if (slot == 26) {
                Bukkit.getScheduler().runTask(plugin, () -> {
                    if (plugin.active(player) && plugin.ready() && page.round.equals(plugin.match().id())
                            && player.getOpenInventory().getTopInventory() == page.inventory) {
                        plugin.cosmetics().open(player);
                    }
                });
            }
            return;
        }
        if (!events.alive(player) || slot < 18 || slot >= 18 + page.offers.size()
                || !page.team.equals(plugin.match().participant(player.getUniqueId()).team())) return;
        if (page.tab == 5) {
            int quoted = page.level;
            Bukkit.getScheduler().runTask(plugin, () -> upgradeFurnace(player, page, quoted));
            return;
        }
        var offer = page.offers.get(slot - 18);
        var result = Purchase.exchange(player.getInventory(), offer, -1, -1);
        if (result == Purchase.Outcome.POOR) {
            Messages.insufficient(plugin, player);
        } else if (result != Purchase.Outcome.BOUGHT) {
            Messages.rejected(plugin, player, Component.text("背包空间不足"));
        } else {
            Messages.purchased(plugin, player);
            player.sendActionBar(Messages.personal("已购买 " + offer.name() + " ×" + offer.item().getAmount()));
        }
    }

    private void upgradeFurnace(Player player, Page page, int quoted) {
        if (!events.alive(player) || page.tab != 5 || !page.round.equals(plugin.match().id())
                || !page.team.equals(plugin.match().participant(player.getUniqueId()).team())
                || player.getOpenInventory().getTopInventory() != page.inventory) return;
        if (quoted == 3 || quoted != plugin.economy.level(page.team)) {
            Messages.rejected(plugin, player, Component.text(quoted == 3 ? "铜炉已满级" : "铜炉等级已变化"));
            render(player, page);
            return;
        }
        if (!plugin.economy.upgrade(page.team, quoted,
                cost -> Purchase.charge(player.getInventory(), IRON_INGOT, cost))) {
            Messages.insufficient(plugin, player);
            return;
        }
        Messages.purchased(plugin, player);
        int multiplier = quoted + 2;
        for (Player teammate : plugin.world().getPlayers()) {
            if (!plugin.active(teammate) || !page.team.equals(plugin.match().participant(teammate.getUniqueId()).team())) continue;
            teammate.sendMessage(Messages.system(YELLOW, Component.text("铜炉已升至 " + multiplier + " 倍产速")));
            if (teammate.getOpenInventory().getTopInventory().getHolder(false) instanceof Page other
                    && !other.preview && other.tab == 5 && page.team.equals(other.team)) {
                render(teammate, other);
            }
        }
    }
}
