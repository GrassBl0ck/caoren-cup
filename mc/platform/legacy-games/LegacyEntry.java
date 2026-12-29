package cn.caotaicup.legacy;

import cn.caotaicup.menu.MenuIcon;
import cn.caotaicup.menu.CaotaiCupMenu;
import java.io.IOException;
import java.util.HashMap;
import java.util.Map;
import java.util.Arrays;
import java.util.UUID;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryCloseEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.event.player.PlayerQuitEvent;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.plugin.java.JavaPlugin;

/** Local handoff only. The original backend remains authoritative for its rules. */
public abstract class LegacyEntry extends JavaPlugin implements Listener {
    protected CaotaiCupMenu menu;
    private final Map<UUID, Long> leaving = new HashMap<>();

    protected final class Page implements InventoryHolder {
        private final Inventory inventory;
        private final Map<Integer, Runnable> actions = new HashMap<>();
        private final Map<Integer, Runnable> secondary = new HashMap<>();
        private final Player viewer;
        private boolean exitPrompt;

        boolean exitPrompt() { return exitPrompt; }

        Page(Player player, String title) {
            viewer = player;
            inventory = Bukkit.createInventory(this, 54, Component.text(title));
        }

        void info(int slot, Material icon, String label, String... description) {
            actions.remove(slot);
            secondary.remove(slot);
            var item = MenuIcon.of(icon, Component.text(label, NamedTextColor.AQUA));
            if (description.length > 0) {
                item.editMeta(meta -> meta.lore(Arrays.stream(description)
                        .map(line -> Component.text(line, NamedTextColor.YELLOW)).toList()));
            }
            inventory.setItem(slot, item);
        }

        void button(int slot, Material icon, String label, Runnable action, String... description) {
            info(slot, icon, label, description);
            actions.put(slot, action);
        }

        void adjust(int slot, String label, Runnable increase, Runnable decrease) {
            button(slot, Material.REPEATER, label, increase);
            inventory.getItem(slot).editMeta(meta -> meta.lore(java.util.List.of(
                    Component.text("左键增加，右键减少", NamedTextColor.YELLOW))));
            secondary.put(slot, decrease);
        }

        void show() {
            button(49, Material.OAK_DOOR, "返回大厅", () -> backFromMenu(viewer));
            display();
        }

        void display() { viewer.openInventory(inventory); }

        @Override public Inventory getInventory() { return inventory; }
    }

    protected abstract void open(Player player);
    protected abstract void prepare();
    protected abstract boolean needsConfirmation(Player player);
    protected void cleanup() {}
    protected boolean ready() { return true; }
    protected String checkpoint() { return "waiting:" + Bukkit.getOnlinePlayers().size(); }
    protected boolean prepareSwitch() { return true; }
    protected boolean travelPending(Player player) { return false; }
    protected void travel(Player player) { menu.travel(player, true); }

    @Override public final void onEnable() {
        menu = getPlugin(CaotaiCupMenu.class);
        if (!getName().equals("CaotaiCupGamemode_" + System.getProperty("caotaicup.mode"))) {
            throw new IllegalStateException("玩法目录和入口不匹配");
        }
        prepare();
        menu.bind(this, this::open, this::backFromMenu, this::back);
        Bukkit.getPluginManager().registerEvents(this, this);
        menu.switchHandler(this::checkpoint, this::prepareSwitch);
        Bukkit.getScheduler().runTask(this, () -> {
            try {
                if (!ready()) throw new IOException("地图适配包未就绪");
                menu.available(true);
            } catch (IOException e) {
                getLogger().severe("[草台杯] 无法登记玩法就绪状态：" + e.getMessage());
                Bukkit.getPluginManager().disablePlugin(this);
            }
        });
    }

    @Override public final void onDisable() {
        try {
            if (menu != null) menu.available(false);
        } catch (IOException e) {
            getLogger().warning("[草台杯] 关闭入口时无法清理就绪状态");
        } finally {
            cleanup();
        }
    }

    protected final void resetConfirmation(Player player) {
        leaving.remove(player.getUniqueId());
    }

    protected final void backFromMenu(Player player) {
        if (!needsConfirmation(player)) {
            back(player);
            return;
        }
        if (menu.switching() || travelPending(player) || !menu.canTravel(player)) return;
        resetConfirmation(player);
        var page = new Page(player, "确认离开本局？");
        page.exitPrompt = true;
        page.button(21, Material.OAK_DOOR, "确认离开本局，返回大厅", () -> {
            if (!menu.switching() && !travelPending(player) && menu.canTravel(player)) travel(player);
        });
        page.button(23, Material.ARROW, "取消，继续游戏", () -> resetConfirmation(player));
        page.display();
    }

    protected final void back(Player player) {
        if (menu.switching() || travelPending(player) || !menu.canTravel(player)) return;
        UUID id = player.getUniqueId();
        if (needsConfirmation(player)) {
            long now = System.nanoTime();
            Long deadline = leaving.get(id);
            if (deadline == null || now >= deadline) {
                backFromMenu(player);
                leaving.put(id, now + 5_000_000_000L);
                return;
            }
        }
        leaving.remove(id);
        if (player.getOpenInventory().getTopInventory().getHolder() instanceof Page) player.closeInventory();
        travel(player);
    }

    @EventHandler public void close(InventoryCloseEvent event) {
        if (event.getView().getTopInventory().getHolder() instanceof Page page) {
            resetConfirmation(page.viewer);
        }
    }

    @EventHandler public void leave(PlayerQuitEvent event) {
        leaving.remove(event.getPlayer().getUniqueId());
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (event.getWhoClicked() != page.viewer) return;
        Runnable action = switch (event.getClick()) {
            case LEFT -> page.actions.get(event.getRawSlot());
            case RIGHT -> {
                int slot = event.getRawSlot();
                var item = slot < 0 || slot >= page.inventory.getSize() ? null : page.inventory.getItem(slot);
                yield item != null && item.getType() == Material.WRITTEN_BOOK
                        ? page.actions.get(slot) : page.secondary.get(slot);
            }
            default -> null;
        };
        if (action == null) return;
        Bukkit.getScheduler().runTask(this, () -> {
            Player p = page.viewer;
            if (!p.isOnline() || menu.switching() || p.getOpenInventory().getTopInventory() != page.inventory) return;
            p.closeInventory();
            action.run();
        });
    }

    @EventHandler public void drag(InventoryDragEvent event) {
        if (event.getView().getTopInventory().getHolder() instanceof Page) event.setCancelled(true);
    }
}
