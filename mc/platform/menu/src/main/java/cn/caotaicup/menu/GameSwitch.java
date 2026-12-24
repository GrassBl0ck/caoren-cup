package cn.caotaicup.menu;

import cn.caotaicup.routing.Switchboard;
import java.io.IOException;
import java.nio.file.Path;
import java.util.HashMap;
import java.util.Map;
import java.util.function.BooleanSupplier;
import java.util.function.Supplier;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.inventory.ItemStack;

/** The client chooses a registered mode. Only the current game can approve aborting its own round. */
final class GameSwitch implements Listener {
    private static final String PERMISSION = "caotaicup.manage.match";
    private final CaotaiCupMenu menu;
    private final Switchboard board;
    private final String instance = System.getProperty("caotaicup.instance");
    private Supplier<String> checkpoint;
    private BooleanSupplier prepare;
    private String lastState;
    private String processed = "";
    private boolean holding;

    static boolean owns(InventoryHolder holder) { return holder instanceof Page; }

    boolean supports(String id) { return board.modes().containsKey(id); }

    boolean holding() { return holding; }

    private static final class Page implements InventoryHolder {
        final Switchboard.Slot source;
        final String state;
        final boolean confirm;
        final Map<Integer, String> buttons = new HashMap<>();
        final Inventory inventory;

        Page(Switchboard.Slot source, String state, boolean confirm) {
            this.source = source;
            this.state = state;
            this.confirm = confirm;
            inventory = Bukkit.createInventory(this, 54, Component.text(confirm ? "确认切换玩法" : "切换玩法"));
        }

        @Override public Inventory getInventory() { return inventory; }

        void add(int slot, Material material, String label, String value) {
            var icon = new ItemStack(material);
            icon.editMeta(meta -> meta.itemName(Component.text(label, NamedTextColor.YELLOW)));
            inventory.setItem(slot, icon);
            if (value != null) buttons.put(slot, value);
        }
    }

    GameSwitch(CaotaiCupMenu menu) {
        this.menu = menu;
        board = new Switchboard(Path.of(System.getProperty("caotaicup.control", menu.getDataFolder().getPath())));
        if (enabled()) Bukkit.getPluginManager().registerEvents(this, menu);
    }

    boolean enabled() { return board.modes().size() > 1; }

    String label() {
        if (!enabled()) return board.modes().get("bedwars");
        try {
            return board.modes().get(board.current().mode());
        } catch (IOException unavailable) {
            return "游戏服准备中";
        }
    }

    private static void tell(Player player, String text) {
        player.sendMessage(CaotaiCupMenu.notice(NamedTextColor.GREEN, text));
    }

    void open(Player player) {
        if (!enabled() || !player.hasPermission(PERMISSION)) return;
        try {
            var current = board.current();
            var page = new Page(current, board.checkpoint(current), false);
            int slot = 9;
            for (var mode : board.modes().entrySet()) {
                boolean selected = mode.getKey().equals(current.mode());
                page.add(slot++, selected ? Material.LIME_DYE : Material.ENDER_PEARL,
                        mode.getValue() + (selected ? " · 当前" : " · 切换并带队"), selected ? null : mode.getKey());
            }
            player.openInventory(page.inventory);
        } catch (IOException error) {
            tell(player, "游戏服正在准备或结算，请稍后重试");
        }
    }

    @EventHandler public void drag(InventoryDragEvent event) {
        if (event.getView().getTopInventory().getHolder() instanceof Page) event.setCancelled(true);
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!event.isLeftClick() || !(event.getWhoClicked() instanceof Player player)) return;
        String target = page.buttons.get(event.getRawSlot());
        if (target == null) return;
        Bukkit.getScheduler().runTask(menu, () -> {
            if (!player.isOnline() || player.getOpenInventory().getTopInventory() != page.inventory) return;
            player.closeInventory();
            if (target.isEmpty()) return;
            if (!player.hasPermission(PERMISSION)) {
                tell(player, "当前没有切换玩法的权限");
                return;
            }
            try {
                if (!page.source.equals(board.current()) || !page.state.equals(board.checkpoint(page.source))) {
                    tell(player, "对局状态已变化，请重新选择");
                    return;
                }
            } catch (IOException unavailable) {
                tell(player, "游戏服状态已变化，请重新选择");
                return;
            }
            if (!page.confirm) {
                var confirm = new Page(page.source, page.state, true);
                confirm.add(13, Material.PAPER, "仅游戏服玩家跟随", null);
                confirm.add(22, Material.REDSTONE_BLOCK,
                        "确认切换至" + board.modes().get(target) + " · 进行中切换将中止且不计战绩", target);
                confirm.add(26, Material.BARRIER, "取消", "");
                player.openInventory(confirm.inventory);
            } else if (menu.canTravel(player)) {
                player.sendPluginMessage(menu, CaotaiCupMenu.CHANNEL, Switchboard.request(page.source, page.state, target));
            }
        });
    }

    void bind(Supplier<String> checkpoint, BooleanSupplier prepare) {
        if (!enabled() || instance == null) return;
        if (this.checkpoint != null) throw new IllegalStateException("重复注册玩法切换");
        this.checkpoint = checkpoint;
        this.prepare = prepare;
        Bukkit.getScheduler().runTaskTimer(menu, this::poll, 1, 5);
    }

    private void poll() {
        try {
            String state = checkpoint.get();
            if (!java.util.Objects.equals(state, lastState)) {
                board.write("game.round", instance + " " + (state == null ? "" : state));
                lastState = state;
            }
            String[] fields = board.read("switch.prepare").split(" ");
            if (fields.length != 5 || !instance.equals(fields[1]) || !board.modes().containsKey(fields[3])
                    || !fields[4].matches("[0-9]{13}") || Long.parseLong(fields[4]) < System.currentTimeMillis()) {
                holding = false;
                return;
            }
            if (processed.equals(fields[0])) return;
            processed = fields[0];
            holding = fields[2].equals(state) && prepare.getAsBoolean();
            board.write("switch.prepared", processed + (holding ? " ok" : " denied"));
        } catch (IOException error) {
            menu.getLogger().warning("[草台杯] 切换状态读写失败：" + error.getMessage());
        }
    }
}
