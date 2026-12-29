package cn.caotaicup.menu;

import cn.caotaicup.routing.Switchboard;
import java.io.IOException;
import java.nio.file.Path;
import java.util.HashMap;
import java.util.Map;
import java.util.function.BiConsumer;
import java.util.function.BooleanSupplier;
import java.util.function.Supplier;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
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

/** The client chooses a registered mode. Only the current game can approve aborting its own round. */
final class GameSwitch implements Listener {
    private static final int BACK = 49;
    private static final String PERMISSION = "caotaicup.manage.match";
    private final CaotaiCupMenu menu;
    private final Switchboard board;
    private final java.util.List<ArcadeCatalog.Game> catalog;
    private final String instance = System.getProperty("caotaicup.instance");
    private Supplier<String> checkpoint;
    private BooleanSupplier prepare;
    private String lastState;
    private String processed = "";
    private boolean holding;
    private Map<String, ArcadeActivity> lastActivity;

    static boolean owns(InventoryHolder holder) { return holder instanceof Page; }

    Map<String, String> games() { return board.modes(); }

    boolean supports(String id) { return board.modes().containsKey(id); }

    boolean holding() { return holding; }

    private static final class Page implements InventoryHolder {
        final BiConsumer<Player, String> select;
        final Map<Integer, String> buttons = new HashMap<>();
        final Inventory inventory;

        Page(BiConsumer<Player, String> select) {
            this.select = select;
            inventory = Bukkit.createInventory(this, 54, Component.text("切换玩法"));
            add(BACK, Material.ARROW, "返回玩法菜单", null, false);
        }

        @Override public Inventory getInventory() { return inventory; }

        void add(int slot, Material material, String label, String value, boolean warn) {
            var icon = new ItemStack(material);
            icon.editMeta(meta -> {
                meta.itemName(Component.text(label, NamedTextColor.YELLOW));
                if (warn) meta.lore(java.util.List.of(Component.text("进行中的对局将中止，不计战绩", NamedTextColor.YELLOW)));
            });
            inventory.setItem(slot, icon);
            if (value != null) buttons.put(slot, value);
        }
    }

    GameSwitch(CaotaiCupMenu menu) {
        this.menu = menu;
        board = new Switchboard(Path.of(System.getProperty("caotaicup.control", menu.getDataFolder().getPath())));
        try {
            catalog = ArcadeCatalog.load();
        } catch (IOException invalid) {
            throw new IllegalStateException("无法加载小游戏目录", invalid);
        }
        if (enabled()) Bukkit.getPluginManager().registerEvents(this, menu);
    }

    boolean arcadeEnabled() { return !catalog.isEmpty(); }

    Map<String, ArcadeActivity> activity() {
        return instance == null && arcadeEnabled() ? ArcadeActivity.read(board) : Map.of();
    }

    void reportActivity(Map<String, ArcadeActivity> rooms) {
        if (instance == null || !"partyhub".equals(System.getProperty("caotaicup.mode"))
                || !arcadeEnabled() || rooms.equals(lastActivity)) return;
        try {
            ArcadeActivity.publish(board, instance, rooms);
            lastActivity = Map.copyOf(rooms);
        } catch (IOException failure) {
            if (lastActivity != null) menu.getLogger().warning("大厅暂时无法显示小游戏人数");
            lastActivity = null;
        }
    }

    boolean enabled() { return board.modes().size() > 1; }

    String label() {
        if (!enabled()) return board.modes().get("bedwars");
        try {
            return board.modes().get(board.current().mode());
        } catch (IOException unavailable) {
            return "游戏准备中";
        }
    }

    private static void tell(Player player, String text) {
        player.sendMessage(CaotaiCupMenu.notice(NamedTextColor.GREEN, text));
    }

    void open(Player player) {
        if (!enabled() || !player.hasPermission(PERMISSION)) return;
        try {
            var current = board.current();
            String state = board.checkpoint(current);
            var page = new Page((actor, target) -> {
                if (!select(actor, current, state, target, "")) menu.reopen(actor);
            });
            int slot = 9;
            for (var mode : board.modes().entrySet()) {
                boolean selected = mode.getKey().equals(current.mode());
                page.add(slot++, selected ? Material.LIME_DYE : Material.ENDER_PEARL,
                        mode.getValue() + (selected ? "（当前，点击进入）" : "（切换并进入）"),
                        selected && instance != null ? null : mode.getKey(), current.running() && !selected);
            }
            player.openInventory(page.inventory);
        } catch (IOException error) {
            tell(player, "游戏正在准备或结算，请稍后重试");
        }
    }

    // Freeze the instance and round at menu-open time. A stale click must not
    // cancel a new match that happened to start on the same backend.
    BiConsumer<Player, String> selection() {
        try {
            return selection(board.current());
        } catch (IOException unavailable) {
            return (player, target) -> tell(player, "游戏正在准备或结算，请重新打开菜单");
        }
    }

    String takeArcade(Player player) {
        if (catalog.isEmpty() || instance == null || !"partyhub".equals(System.getProperty("caotaicup.mode"))) return "";
        try {
            String key = board.takeArcade(player.getUniqueId(), instance);
            for (var entry : catalog) {
                if (entry.quickplay() != 0 && entry.key().equals(key)) return key;
            }
        } catch (IOException failure) {
            menu.getLogger().warning("读取小游戏选择失败：" + failure.getMessage());
        }
        return "";
    }

    BiConsumer<Player, ArcadeCatalog.Game> arcadeSelection() {
        if (instance != null) return (player, entry) -> tell(player, "请回大厅选择玩法");
        final Switchboard.Slot source;
        try {
            source = board.current();
        } catch (IOException unavailable) {
            return (player, entry) -> tell(player, "游戏正在准备，请稍后重试");
        }
        String snapshot;
        try {
            snapshot = board.checkpoint(source);
        } catch (IOException unavailable) {
            snapshot = null; // Joining the current game is still allowed while a switch is blocked.
        }
        final String checkpoint = snapshot;
        return (player, entry) -> {
            if (!catalog.contains(entry) || !supports(entry.backend())) {
                tell(player, "这项游戏暂时无法进入");
                return;
            }
            if (!source.mode().equals(entry.backend())) {
                if (checkpoint == null) {
                    tell(player, "游戏正在准备或结算，请重新打开菜单");
                    return;
                }
                select(player, source, checkpoint, entry.backend(), entry.quickplay() == 0 ? "" : entry.key());
                return;
            }
            try {
                if (!source.equals(board.current())) {
                    tell(player, "当前玩法已变化，请重新选择");
                    return;
                }
            } catch (IOException busy) {
                tell(player, "游戏正在准备，请稍后重试");
                return;
            }
            if (entry.quickplay() == 0) {
                menu.travel(player, false);
            } else if (menu.canTravel(player)) {
                String request = "join " + source.epoch() + " " + entry.key();
                player.sendPluginMessage(menu, CaotaiCupMenu.CHANNEL,
                        request.getBytes(java.nio.charset.StandardCharsets.US_ASCII));
            }
        };
    }

    private BiConsumer<Player, String> selection(Switchboard.Slot source) throws IOException {
        String state = board.checkpoint(source);
        return (player, target) -> select(player, source, state, target, "");
    }

    private boolean select(Player player, Switchboard.Slot source, String state, String target, String key) {
        if (!player.hasPermission(PERMISSION) || !supports(target)) {
            tell(player, "当前无法切换到此玩法");
            return false;
        }
        try {
            if (!source.equals(board.current()) || !state.equals(board.checkpoint(source))) {
                tell(player, "对局状态已变化，请重新选择");
                return false;
            }
        } catch (IOException unavailable) {
            tell(player, "游戏正在准备或结算，请稍后重试");
            return false;
        }
        if (!menu.canTravel(player)) return false;
        if (source.mode().equals(target)) {
            if (instance != null) return false;
            menu.travel(player, false);
        } else {
            String destination = key.isEmpty() ? target : target + " " + key;
            player.sendPluginMessage(menu, CaotaiCupMenu.CHANNEL, Switchboard.request(source, state, destination));
        }
        return true;
    }

    @EventHandler public void drag(InventoryDragEvent event) {
        if (event.getView().getTopInventory().getHolder() instanceof Page) event.setCancelled(true);
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (event.getClick() != ClickType.LEFT || !(event.getWhoClicked() instanceof Player player)) return;
        int slot = event.getRawSlot();
        String target = page.buttons.get(slot);
        if (slot != BACK && target == null) return;
        Bukkit.getScheduler().runTask(menu, () -> {
            if (!player.isOnline() || player.getOpenInventory().getTopInventory() != page.inventory) return;
            player.closeInventory();
            if (slot == BACK) menu.reopen(player);
            else page.select.accept(player, target);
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
