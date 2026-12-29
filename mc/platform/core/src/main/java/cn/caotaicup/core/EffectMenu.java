package cn.caotaicup.core;

import java.util.List;
import java.util.function.Consumer;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.TextDecoration;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.inventory.ClickType;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.inventory.ItemStack;

import static net.kyori.adventure.text.format.NamedTextColor.*;

final class EffectMenu implements Listener {
    private final CaotaiCupCore core;
    private final Preferences preferences;

    EffectMenu(CaotaiCupCore core, Preferences preferences) {
        this.core = core;
        this.preferences = preferences;
    }

    private static final class Page implements InventoryHolder {
        final Inventory inventory;
        final Consumer<Player> back;
        final Consumer<Player> shop;
        final boolean swatch;

        Page(Consumer<Player> back, Consumer<Player> shop, boolean swatch) {
            this.back = back;
            this.shop = shop;
            this.swatch = swatch;
            inventory = Bukkit.createInventory(this, 54, Component.text(swatch ? "商店配色预览" : "特效与装扮"));
        }

        @Override public Inventory getInventory() { return inventory; }

        void button(int slot, Material material, String title, String... lines) {
            var item = new ItemStack(material);
            item.editMeta(meta -> {
                meta.itemName(Component.text(title, AQUA));
                meta.addItemFlags(org.bukkit.inventory.ItemFlag.HIDE_ATTRIBUTES);
                meta.lore(java.util.Arrays.stream(lines).map(s -> Component.text(s, GRAY)
                        .decoration(TextDecoration.ITALIC, false)).toList());
            });
            inventory.setItem(slot, item);
        }
    }

    static boolean owns(InventoryHolder holder) { return holder instanceof Page; }

    void open(Player player, Consumer<Player> back, Consumer<Player> shop) {
        core.effects().endPreview(player);
        var page = new Page(back, shop, false);
        for (Effect effect : Effect.values()) {
            int style = preferences.style(player, effect);
            var item = new ItemStack(effect.icon);
            item.editMeta(meta -> {
                meta.addItemFlags(org.bukkit.inventory.ItemFlag.HIDE_ATTRIBUTES);
                meta.itemName(Component.text(effect.title + "：" + effect.label(style), style == 0 ? GRAY : AQUA));
                meta.lore(List.of(Component.text(effect.trigger, WHITE).decoration(TextDecoration.ITALIC, false),
                        Component.text("左键切换到" + effect.label((style + 1) % 3), GREEN)
                                .decoration(TextDecoration.ITALIC, false),
                        Component.text("右键预览" + effect.label(style == 0 ? 1 : style), YELLOW)
                                .decoration(TextDecoration.ITALIC, false)));
            });
            page.inventory.setItem(effect.slot, item);
        }
        page.button(46, Material.SPYGLASS, "连播预览", "只给自己演示，潜行结束");
        page.button(49, Material.ARROW, "返回");
        player.openInventory(page.inventory);
    }

    private void shop(Player player, Page parent, int style) {
        if (parent.shop != null) {
            parent.shop.accept(player);
            return;
        }
        var swatch = new Page(parent.back, null, true);
        for (int slot = 9; slot < 18; slot++) swatch.button(slot, sceneGlass(style, slot), " ");
        swatch.button(20, Material.WHITE_WOOL, "方块");
        swatch.button(22, Material.IRON_SWORD, "武器");
        swatch.button(24, Material.LEATHER_CHESTPLATE, "护甲");
        swatch.button(49, Material.ARROW, "返回");
        player.openInventory(swatch.inventory);
    }

    static Material sceneGlass(int style, int slot) {
        if (style == 2) return slot % 2 == 0 ? Material.CYAN_STAINED_GLASS_PANE : Material.BLUE_STAINED_GLASS_PANE;
        return slot % 2 == 0 ? Material.YELLOW_STAINED_GLASS_PANE : Material.ORANGE_STAINED_GLASS_PANE;
    }

    @EventHandler public void drag(InventoryDragEvent event) {
        if (owns(event.getView().getTopInventory().getHolder())) event.setCancelled(true);
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player)) return;
        if (event.getClick() != ClickType.LEFT && event.getClick() != ClickType.RIGHT) return;
        int slot = event.getRawSlot();
        if (slot < 0 || slot >= 54 || page.inventory.getItem(slot) == null) return;
        boolean preview = event.isRightClick();
        Bukkit.getScheduler().runTask(core, () -> {
            if (!player.isOnline() || player.getOpenInventory().getTopInventory() != page.inventory) return;
            if (slot == 49) {
                if (page.swatch) open(player, page.back, null);
                else page.back.accept(player);
                return;
            }
            if (page.swatch) return;
            if (slot == 46) {
                player.closeInventory();
                core.effects().preview(player, null);
                return;
            }
            for (Effect effect : Effect.values()) {
                if (effect.slot != slot) continue;
                if (preview) {
                    player.closeInventory();
                    if (effect == Effect.SHOP) shop(player, page, Math.max(1, preferences.style(player, effect)));
                    else core.effects().preview(player, effect);
                } else if (preferences.cycle(player, effect)) open(player, page.back, page.shop);
                return;
            }
        });
    }
}
