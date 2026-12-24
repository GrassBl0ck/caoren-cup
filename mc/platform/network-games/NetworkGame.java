package cn.caotaicup.network;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.menu.CaotaiCupMenu;
import java.io.IOException;
import java.util.HashMap;
import java.util.Map;
import java.util.function.BiConsumer;
import java.util.function.BooleanSupplier;
import java.util.function.IntSupplier;
import java.util.function.Predicate;
import java.util.function.UnaryOperator;
import java.util.function.Supplier;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.NamespacedKey;
import org.bukkit.entity.Player;
import org.bukkit.event.block.Action;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.event.player.PlayerDropItemEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.player.PlayerJoinEvent;
import org.bukkit.event.player.PlayerSwapHandItemsEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.persistence.PersistentDataType;
import org.bukkit.event.player.PlayerQuitEvent;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.inventory.ItemStack;
import org.bukkit.permissions.PermissionAttachment;
import org.bukkit.plugin.java.JavaPlugin;

/** Compiled into the network variants only. The original plugin owns its world and match. */
public final class NetworkGame implements Listener {
    private final JavaPlugin owner;
    private final CaotaiCupMenu menu = JavaPlugin.getPlugin(CaotaiCupMenu.class);
    private final NamespacedKey key;
    private BooleanSupplier smallMode;
    private IntSupplier teamSize;
    private BiConsumer<Player, Page> extras;
    private Supplier<String> state;
    private final String command;
    private final String permission;
    private final Map<Player, PermissionAttachment> managers = new HashMap<>();

    public NetworkGame(JavaPlugin owner, String mode, String command, String permission) {
        if (!mode.equals(System.getProperty("caotaicup.mode")) || !menu.supports(mode)) {
            throw new IllegalStateException("玩法目录和启动配置不一致：" + mode);
        }
        this.owner = owner;
        key = new NamespacedKey(owner, "network_menu");
        this.command = command;
        this.permission = permission;
    }

    public void ready(Supplier<String> checkpoint, BooleanSupplier abort) {
        if (checkpoint.get() == null) throw new IllegalStateException("玩法初始化未完成");
        Bukkit.getPluginManager().registerEvents(this, owner);
        state = checkpoint;
        menu.bind(owner, this::open, player -> menu.travel(player, true));
        menu.switchHandler(checkpoint, abort);
        try {
            menu.available(true);
        } catch (IOException error) {
            throw new IllegalStateException("写入就绪标记失败", error);
        }
        owner.getLogger().info("[草台杯] 已就绪 " + command + " " + checkpoint.get());
    }

    public boolean switching() { return menu.switching(); }

    public boolean owns(InventoryHolder holder) {
        return holder instanceof Page || menu.switchPage(holder);
    }

    @EventHandler public void join(PlayerJoinEvent event) {
        Player player = event.getPlayer();
        if (player.hasPermission("caotaicup.manage.match")) {
            managers.put(player, player.addAttachment(owner, permission, true));
        }
        player.sendMessage(CaotaiCupCore.notice(NamedTextColor.GREEN, "候场时右键指南针，或按 Esc 打开游戏菜单。"));
    }

    @EventHandler public void quit(PlayerQuitEvent event) {
        PermissionAttachment attachment = managers.remove(event.getPlayer());
        if (attachment != null) attachment.remove();
    }

    public void skyMenu(BooleanSupplier smallMode) {
        this.smallMode = smallMode;
    }

    public void cushionMenu(IntSupplier teamSize, BiConsumer<Player, Page> extras) {
        this.teamSize = teamSize;
        this.extras = extras;
    }

    // Selecting a role or rebuilding a board can replace the whole hotbar while still waiting.
    public void compass(int slot, Predicate<Player> waiting, UnaryOperator<ItemStack> mark) {
        var item = new ItemStack(Material.COMPASS);
        item.editMeta(meta -> {
            meta.itemName(Component.text("游戏菜单 · 右键打开", NamedTextColor.GREEN));
            meta.getPersistentDataContainer().set(key, PersistentDataType.BYTE, (byte) 1);
        });
        var compass = mark.apply(item);
        Bukkit.getScheduler().runTaskTimer(owner, () -> {
            for (Player player : Bukkit.getOnlinePlayers()) {
                var inventory = player.getInventory();
                var current = inventory.getItem(slot);
                if (!player.isDead() && waiting.test(player)) {
                    if (current == null || current.getType().isAir()) inventory.setItem(slot, compass.clone());
                } else if (isMenu(current)) {
                    inventory.setItem(slot, null);
                }
            }
        }, 2, 10);
    }

    private boolean isMenu(ItemStack item) {
        return item != null && item.getType() == Material.COMPASS
                && item.getPersistentDataContainer().has(key, PersistentDataType.BYTE);
    }

    @EventHandler public void interact(PlayerInteractEvent event) {
        if (event.getHand() != EquipmentSlot.HAND || !isMenu(event.getItem())) return;
        event.setCancelled(true);
        if (event.getAction() == Action.RIGHT_CLICK_AIR || event.getAction() == Action.RIGHT_CLICK_BLOCK) {
            open(event.getPlayer());
        }
    }

    @EventHandler public void drop(PlayerDropItemEvent event) {
        if (isMenu(event.getItemDrop().getItemStack())) event.setCancelled(true);
    }

    @EventHandler public void swap(PlayerSwapHandItemsEvent event) {
        if (isMenu(event.getMainHandItem()) || isMenu(event.getOffHandItem())) event.setCancelled(true);
    }

    public static final class Page implements InventoryHolder {
        private final Map<Integer, String> actions = new HashMap<>();
        private final Inventory inventory;
        private final boolean admin;
        private final String checkpoint;

        private Page(String title, boolean admin, String checkpoint) {
            this.admin = admin;
            this.checkpoint = checkpoint;
            inventory = Bukkit.createInventory(this, 54, Component.text(title));
        }

        @Override public Inventory getInventory() { return inventory; }
        public boolean admin() { return admin; }

        public void button(int slot, Material icon, String title, String action) {
            var item = new ItemStack(icon);
            item.editMeta(meta -> meta.itemName(Component.text(title,
                    action == null ? NamedTextColor.GRAY : NamedTextColor.YELLOW)));
            inventory.setItem(slot, item);
            if (action != null) actions.put(slot, action);
        }
    }

    private void open(Player player) {
        if (switching()) return;
        boolean admin = managers.containsKey(player) && player.hasPermission("caotaicup.manage.match");
        String checkpoint = state.get();
        boolean waiting = checkpoint != null && checkpoint.startsWith("waiting:");
        boolean countdown = checkpoint != null && checkpoint.startsWith("countdown:");
        String title = menu.currentGame();
        if (smallMode != null) title += smallMode.getAsBoolean() ? " · 少人数" : " · 正式 4v4";
        else title += " · " + teamSize.getAsInt() + "v" + teamSize.getAsInt();
        Page page = new Page(title, admin, checkpoint);
        if (smallMode != null) {
            page.button(13, Material.ELYTRA, waiting || countdown ? "选队、职业与准备" : "职业与载具菜单", "");
            if (admin) {
                page.button(20, Material.PAPER, "查看对局状态", "admin status");
                if (waiting) {
                    boolean small = smallMode.getAsBoolean();
                    page.button(22, Material.COMPARATOR, small ? "恢复正式 4v4" : "开启少人数模式 · 1 人起",
                            small ? "admin test off" : "admin test on");
                } else if (checkpoint != null) {
                    page.button(24, Material.BARRIER, "中止本局", "admin cancel");
                }
            }
        } else {
            if (waiting) {
                page.button(10, Material.RED_WOOL, "加入红队", "join red");
                page.button(12, Material.BLUE_WOOL, "加入蓝队", "join blue");
                page.button(16, Material.OAK_DOOR, "离开队伍", "leave");
            }
            page.button(14, Material.PAPER, "查看战况", "status");
            if (admin && waiting) {
                page.button(22, Material.LIME_DYE, "开始比赛", "start");
                for (int size = 1; size <= 8; size++) {
                    boolean current = size == teamSize.getAsInt();
                    String label = (current ? "当前 " : "设置 ") + size + "v" + size;
                    if (!current && command.equals("cwb")) label += " · 需重新选队";
                    page.button(35 + size, current ? Material.LIME_WOOL : Material.PLAYER_HEAD,
                            label, current ? null : "size " + size);
                }
            } else if (admin && checkpoint != null) {
                page.button(24, Material.BARRIER, "中止本局", "stop");
            }
            extras.accept(player, page);
        }
        page.button(49, Material.SPRUCE_DOOR, "返回大厅", "lobby");
        if (admin && menu.hasAlternatives()) page.button(53, Material.NETHER_STAR, "切换玩法", "switch");
        player.openInventory(page.inventory);
    }

    @EventHandler public void drag(InventoryDragEvent event) {
        if (event.getView().getTopInventory().getHolder() instanceof Page || isMenu(event.getOldCursor())) {
            event.setCancelled(true);
        }
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getWhoClicked() instanceof Player player)) return;
        int hotbar = event.getHotbarButton();
        if (isMenu(event.getCurrentItem()) || isMenu(event.getCursor())
                || (hotbar >= 0 && isMenu(player.getInventory().getItem(hotbar)))) {
            event.setCancelled(true);
            return;
        }
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        String action = page.actions.get(event.getRawSlot());
        if (action == null || !event.isLeftClick()) return;
        Bukkit.getScheduler().runTask(owner, () -> {
            if (!player.isOnline() || switching() || player.getOpenInventory().getTopInventory() != page.inventory) return;
            player.closeInventory();
            if (action.equals("lobby")) {
                menu.travel(player, true);
            } else if (action.equals("switch")) {
                menu.switchMenu(player);
            } else if (!java.util.Objects.equals(page.checkpoint, state.get())
                    || (page.admin && !player.hasPermission("caotaicup.manage.match"))) {
                open(player);
            } else {
                player.performCommand(action.isEmpty() ? command : command + " " + action);
                if (action.startsWith("join ") || action.startsWith("size ") || action.startsWith("spawn ")
                        || action.startsWith("admin test ") || action.equals("leave")) open(player);
            }
        });
    }
}
