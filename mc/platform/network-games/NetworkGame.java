package cn.caotaicup.network;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.menu.CaotaiCupMenu;
import cn.caotaicup.core.CaotaiCupCore.MusicScene;
import java.util.UUID;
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

    public interface Mode {
        /** Null for spectators, eliminated and unassigned players. */
        String team(Player player);
        boolean waitingForPlayers();
        default void revokeReady(Player player) {}
        String startMatch();
        void withdraw(Player player);
    }

    private final CaotaiCupCore core = JavaPlugin.getPlugin(CaotaiCupCore.class);
    private final Mode mode;
    private final NetworkSession session = new NetworkSession(core::setTeamChatIntent, core::resetTeamChatIntents);
    private final NetworkHistory history;
    private final String metric;
    private final java.util.concurrent.ExecutorService worker =
            java.util.concurrent.Executors.newSingleThreadExecutor();
    private java.util.concurrent.CompletableFuture<Void> saving;
    private NetworkSession.Result pending;
    private final Map<UUID, Integer> lastUse = new HashMap<>();
    private final Map<UUID, UUID> requests = new HashMap<>();
    private long generation;
    private Predicate<Player> skyReady;
    private volatile boolean closing;
    private static final java.time.format.DateTimeFormatter DATE =
            java.time.format.DateTimeFormatter.ofPattern("MM-dd HH:mm").withZone(java.time.ZoneId.systemDefault());

    public NetworkGame(JavaPlugin owner, String mode, String command, String permission) {
        if (!mode.equals(System.getProperty("caotaicup.mode")) || !menu.supports(mode)) {
            throw new IllegalStateException("玩法目录和启动配置不一致：" + mode);
        }
        this.mode = (Mode) owner;
        metric = switch (mode) {
            case "spiritsky" -> "部署哨站";
            case "cushion_a" -> "射箭";
            case "cushion_b" -> "铺垫";
            default -> throw new IllegalArgumentException(mode);
        };
        try {
            var folder = java.nio.file.Files.createDirectories(owner.getDataFolder().toPath());
            history = new NetworkHistory(folder.resolve("network-history.db"));
        } catch (IOException | java.sql.SQLException error) {
            throw new IllegalStateException("不能打开本玩法战绩库", error);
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
        menu.bind(owner, this::open, this::back);
        menu.switchHandler(() -> pending != null ? null : checkpoint.get(), () -> {
            long before = generation;
            if (busy() || !abort.getAsBoolean()) return false;
            // A live game's finish already reset the channels. A waiting backend has no finish callback.
            if (before == generation) resetLobby();
            return true;
        });
        core.teamChat(this::chat);
        Bukkit.getScheduler().runTaskTimer(owner, this::tick, 1, 1);
        try {
            menu.available(true);
        } catch (IOException error) {
            throw new IllegalStateException("写入就绪标记失败", error);
        }
        owner.getLogger().info("[草台杯] 已就绪 " + command + " " + checkpoint.get());
    }

    public boolean switching() { return menu.switching(); }

    public boolean owns(InventoryHolder holder) {
        return holder instanceof Page || menu.switchPage(holder) || core.ownsSettings(holder);
    }

    @EventHandler public void join(PlayerJoinEvent event) {
        Player player = event.getPlayer();
        cancelCountdown();
        core.music(player, mode.waitingForPlayers() ? MusicScene.WAITING : MusicScene.SILENT);
        if (player.hasPermission("caotaicup.manage.match")) {
            managers.put(player, player.addAttachment(owner, permission, true));
        }
        player.sendMessage(CaotaiCupCore.notice(NamedTextColor.GREEN, "候场时右键指南针，或按 Esc 打开游戏菜单。"));
    }

    @EventHandler public void quit(PlayerQuitEvent event) {
        Player player = event.getPlayer();
        UUID id = player.getUniqueId();
        if (session.prepared(id)) cancelCountdown();
        session.changed(id);
        lastUse.remove(id);
        requests.remove(id);
        core.music(player, MusicScene.SILENT);
        PermissionAttachment attachment = managers.remove(player);
        if (attachment != null) attachment.remove();
    }

    private void tell(Player player, String text) {
        player.sendMessage(CaotaiCupCore.notice(NamedTextColor.GREEN, text));
    }

    public void announce(String text) {
        Component message = CaotaiCupCore.notice(NamedTextColor.RED, text);
        for (Player player : Bukkit.getOnlinePlayers()) player.sendMessage(message);
        owner.getLogger().info("[草台杯] " + text);
    }

    private String team(Player player) {
        return player.isOnline() ? mode.team(player) : null;
    }

    private boolean chat(Player sender, String text) {
        if (closing || switching() || session.channel(sender.getUniqueId()) == null) return false;
        if (!session.canDeliver(sender.getUniqueId(), team(sender))) {
            session.toggleChat(sender.getUniqueId(), null);
            tell(sender, "队伍已变化，本条未发送。已切回全局聊天。");
            return true;
        }
        var message = CaotaiCupCore.notice(NamedTextColor.YELLOW, sender.getName() + " » " + text);
        for (Player target : Bukkit.getOnlinePlayers()) {
            if (session.canDeliver(sender.getUniqueId(), team(target))) target.sendMessage(message);
        }
        return true;
    }

    public void changed(Player player) {
        cancelCountdown();
        session.changed(player.getUniqueId());
    }

    public void resetLobby() {
        cancelCountdown();
        session.resetLobby();
        generation++;
    }

    private void cancelCountdown() {
        if (session.remaining() == 0) return;
        session.cancelCountdown();
        announce("准备条件变化，倒计时已取消，请重新准备。");
    }

    private Map<UUID, String> roster() {
        Map<UUID, String> players = new HashMap<>();
        for (Player player : Bukkit.getOnlinePlayers()) {
            String side = team(player);
            if (side != null) players.put(player.getUniqueId(), side);
        }
        return players;
    }

    private boolean prepared(Player player) {
        return skyReady == null ? session.prepared(player.getUniqueId()) : skyReady.test(player);
    }

    private void toggleReady(Player player) {
        if (!mode.waitingForPlayers() || switching()) return;
        if (pending != null) {
            tell(player, "正在保存上局战绩，请稍后准备。");
            return;
        }
        if (skyReady != null) {
            player.performCommand(command + " ready");
            return;
        }
        if (team(player) == null) {
            var current = roster().values();
            int red = java.util.Collections.frequency(current, "RED");
            int blue = java.util.Collections.frequency(current, "BLUE");
            player.performCommand(command + (red <= blue ? " join red" : " join blue"));
            if (team(player) == null) return;
        }
        boolean ready = session.toggleReady(player.getUniqueId(), team(player));
        tell(player, ready ? "已准备" : "已取消准备");
        if (session.complete(roster(), teamSize.getAsInt())) {
            session.countdown();
            announce("双方全员已准备，5 秒后开局。");
        } else if (!ready) {
            announce(player.getName() + " 已取消准备。");
        }
    }

    private void tick() {
        if (saving != null && saving.isDone()) {
            try {
                saving.join();
                pending = null;
            } catch (java.util.concurrent.CompletionException error) {
                owner.getLogger().log(java.util.logging.Level.SEVERE, "战绩保存失败，保留原局重试", error.getCause());
                announce("战绩保存失败，暂缓新局，稍后自动重试。");
                Bukkit.getScheduler().runTaskLater(owner, this::savePending, 200);
            }
            saving = null;
        }
        if (session.resumeWaiting(mode.waitingForPlayers(), closing || switching())) scene(MusicScene.WAITING);
        if (session.remaining() == 0) return;
        if (switching() || !mode.waitingForPlayers()) {
            cancelCountdown();
            return;
        }
        if (session.tick(roster(), teamSize.getAsInt())) {
            String error = mode.startMatch();
            if (error != null) {
                resetLobby();
                announce("未能开局，请检查人数和候场状态后重新准备。");
                owner.getLogger().warning(error);
            }
        } else if (session.remaining() == 0) {
            announce("参赛名单变化，倒计时已取消。");
        } else if (session.remaining() % 20 == 0) {
            announce("距离开局还有 " + session.remaining() / 20 + " 秒。");
        }
    }

    public boolean busy() { return pending != null || closing || switching(); }

    private void scene(MusicScene scene) {
        for (Player player : Bukkit.getOnlinePlayers()) core.music(player, scene);
    }

    public void started(boolean ranked) {
        generation++;
        var players = new HashMap<UUID, NetworkSession.Entrant>();
        for (Player player : Bukkit.getOnlinePlayers()) {
            String side = team(player);
            if (side != null) players.put(player.getUniqueId(), new NetworkSession.Entrant(player.getName(), side));
        }
        session.start(players, ranked);
        scene(MusicScene.START);
    }

    public void action(UUID player) { session.action(player); }

    /** A null winner invalidates the entire game, including previously confirmed exits. */
    public void ended(String winner) {
        generation++;
        var result = session.finish(winner);
        if (result != null) {
            pending = result;
            savePending();
        }
        if (closing) return;
        scene(winner == null ? MusicScene.SILENT : MusicScene.END);
    }

    private void savePending() {
        var result = pending;
        if (result == null || saving != null) return;
        saving = java.util.concurrent.CompletableFuture.runAsync(() -> {
            try {
                history.record(result);
            } catch (java.sql.SQLException error) {
                throw new java.util.concurrent.CompletionException(error);
            }
        }, worker);
    }

    public void close() {
        closing = true;
        session.resumeWaiting(false, true);
        core.teamChat((sender, text) -> false);
        scene(MusicScene.SILENT);
        savePending();
        worker.close();
        if (saving != null && saving.isCompletedExceptionally()) {
            owner.getLogger().severe("战绩未能保存：" + pending.id());
        }
    }

    public void back(Player player) {
        if (switching()) return;
        if (!session.playing(player.getUniqueId())) {
            leave(player, null, false);
            return;
        }
        Page page = new Page("确认退出本局？", false, state.get());
        page.action(21, Material.SPRUCE_DOOR, "确认回厅 · 失去资格，计分局记负", () -> {
            if (session.playing(player.getUniqueId())) leave(player, player, false);
        });
        page.action(23, Material.BARRIER, "留在本局", () -> open(player));
        player.openInventory(page.inventory);
    }

    private void leave(Player target, Player actor, boolean disconnect) {
        UUID id = target.getUniqueId();
        boolean removal = actor != null && actor != target;
        // Quit may be delayed or never arrive. Never auto-restore readiness after a failed transfer.
        if (mode.waitingForPlayers()) {
            if (session.revokeReady(id)) announce("准备条件变化，倒计时已取消。");
            mode.revokeReady(target);
        }
        if (!menu.canTravel(target)) {
            if (removal) tell(actor, "目标跨服通道尚未就绪，请稍后重试。");
            return;
        }
        boolean withdrew = actor != null && session.playing(id);
        if (withdrew) {
            session.exit(id, removal ? NetworkSession.Exit.REMOVED : NetworkSession.Exit.WITHDRAWN);
            mode.withdraw(target);
        } else {
            // No departure acknowledgement: invalidate queued text, keep the selected channel on failure.
            core.setTeamChatIntent(id, session.channel(id) != null);
        }
        core.music(target, MusicScene.SILENT);
        try {
            if (disconnect) menu.eject(target);
            else menu.travel(target, true);
        } catch (RuntimeException failure) {
            owner.getLogger().log(java.util.logging.Level.WARNING, "跨服请求未能发出", failure);
            String message = (withdrew ? "已退出本局。" : "") + "跨服请求未能发出，请重试。";
            tell(target, message);
            if (removal) tell(actor, target.getName() + "：" + message);
            return;
        }
        if (removal) {
            String result = withdrew ? "已移出本局，" : "";
            announce(target.getName() + "：" + result + (disconnect ? "已发起断开连接请求。" : "已发起回厅请求。"));
        }
    }

    private boolean mayManage(Player actor, Player target) {
        return target != actor && target.isOnline() && actor.hasPermission("caotaicup.manage.match")
                && core.role(actor).mayRemove(core.role(target));
    }

    private void manage(Player actor, int index) {
        var targets = Bukkit.getOnlinePlayers().stream().filter(p -> mayManage(actor, p)).toList();
        Page page = new Page("管理玩家", true, state.get());
        for (int i = index; i < Math.min(index + 45, targets.size()); i++) {
            Player target = targets.get(i);
            page.action(i - index, Material.PLAYER_HEAD, target.getName(), () -> confirmRemoval(actor, target));
        }
        if (targets.isEmpty()) page.button(22, Material.PAPER, "暂无可管理玩家", null);
        if (index > 0) page.action(45, Material.ARROW, "上一页", () -> manage(actor, index - 45));
        if (targets.size() > index + 45) page.action(53, Material.ARROW, "下一页", () -> manage(actor, index + 45));
        page.action(49, Material.OAK_DOOR, "返回", () -> open(actor));
        actor.openInventory(page.inventory);
    }

    private void confirmRemoval(Player actor, Player target) {
        Page page = new Page("确认管理 · " + target.getName(), true, state.get());
        page.action(21, Material.SPRUCE_DOOR, "确认移回大厅", () -> remove(actor, target, false));
        page.action(23, Material.BARRIER, "确认断开连接", () -> remove(actor, target, true));
        page.action(49, Material.OAK_DOOR, "取消", () -> open(actor));
        actor.openInventory(page.inventory);
    }

    private void remove(Player actor, Player target, boolean disconnect) {
        String permission = disconnect ? "caotaicup.manage.kick" : "caotaicup.manage.move";
        if (!mayManage(actor, target) || !actor.hasPermission(permission)) {
            tell(actor, "目标或权限已变化，操作未执行。");
            return;
        }
        leave(target, actor, disconnect);
    }

    private void history(Player player) {
        UUID id = player.getUniqueId();
        UUID request = UUID.randomUUID();
        requests.put(id, request);
        Page loading = new Page("读取本玩法战绩", false, state.get());
        player.openInventory(loading.inventory);
        worker.execute(() -> {
            try {
                var report = history.read(id);
                if (closing) return;
                Bukkit.getScheduler().runTask(owner, () -> {
                    if (requests.remove(id, request) && player.isOnline() && !switching()
                            && player.getOpenInventory().getTopInventory() == loading.inventory) {
                        report(player, report, 0);
                    }
                });
            } catch (java.sql.SQLException error) {
                owner.getLogger().log(java.util.logging.Level.WARNING, "读取战绩失败", error);
                if (closing) return;
                Bukkit.getScheduler().runTask(owner, () -> {
                    if (requests.remove(id, request) && player.isOnline()) {
                        if (player.getOpenInventory().getTopInventory() == loading.inventory) player.closeInventory();
                        tell(player, "战绩暂时无法读取。");
                    }
                });
            }
        });
    }

    private void report(Player player, NetworkHistory.Report data, int index) {
        Page page = new Page("本玩法战绩 · 最近 50 局", false, state.get());
        page.button(4, Material.BOOK, data.wins() + " 胜 " + data.losses() + " 负 " + data.draws()
                + " 平 · " + metric + " " + data.actions(), null);
        for (int i = index; i < Math.min(index + 27, data.recent().size()); i++) {
            var row = data.recent().get(i);
            String outcome = switch (row.outcome()) {
                case WIN -> "胜";
                case LOSS -> "负";
                case DRAW -> "平";
                case REMOVED -> "管理移出";
            };
            page.button(9 + i - index, Material.PAPER, DATE.format(java.time.Instant.ofEpochMilli(row.ended()))
                    + " · " + outcome + " · " + metric + " " + row.actions(), null);
        }
        if (index > 0) page.action(45, Material.ARROW, "上一页", () -> report(player, data, 0));
        if (data.recent().size() > index + 27) page.action(53, Material.ARROW, "下一页", () -> report(player, data, 27));
        page.action(47, Material.GOLD_INGOT, "胜场榜", () -> leaders(player, data.winners(), "胜场榜"));
        page.action(51, Material.EMERALD, metric + "榜", () -> leaders(player, data.performers(), metric + "榜"));
        page.action(49, Material.OAK_DOOR, "返回", () -> open(player));
        player.openInventory(page.inventory);
    }

    private void leaders(Player player, java.util.List<NetworkHistory.Leader> leaders, String title) {
        Page page = new Page(title, false, state.get());
        int index = 0;
        for (var leader : leaders) {
            page.button(index, Material.PLAYER_HEAD, (index + 1) + ". " + leader.name() + " · " + leader.value(), null);
            index++;
        }
        if (leaders.isEmpty()) page.button(22, Material.PAPER, "暂无记录", null);
        page.action(49, Material.OAK_DOOR, "返回战绩", () -> history(player));
        player.openInventory(page.inventory);
    }

    public void skyMenu(BooleanSupplier smallMode, Predicate<Player> skyReady) {
        this.skyReady = skyReady;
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
        var ready = mark.apply(readyItem(true));
        var unready = mark.apply(readyItem(false));
        Bukkit.getScheduler().runTaskTimer(owner, () -> {
            for (Player player : Bukkit.getOnlinePlayers()) {
                var inventory = player.getInventory();
                var current = inventory.getItem(slot);
                boolean available = !player.isDead() && waiting.test(player);
                var dye = inventory.getItem(7);
                if (available && (dye == null || dye.getType().isAir() || isMenu(dye))) {
                    ItemStack desired = prepared(player) ? ready : unready;
                    if (!desired.equals(dye)) inventory.setItem(7, desired.clone());
                } else if (!available && isMenu(dye)) {
                    inventory.setItem(7, null);
                }
                if (available) {
                    if (current == null || current.getType().isAir()) inventory.setItem(slot, compass.clone());
                } else if (isMenu(current)) {
                    inventory.setItem(slot, null);
                }
            }
        }, 2, 10);
    }

    private ItemStack readyItem(boolean prepared) {
        ItemStack item = new ItemStack(prepared ? Material.LIME_DYE : Material.LIGHT_GRAY_DYE);
        item.editMeta(meta -> {
            meta.itemName(Component.text(prepared ? "已准备 · 右键取消" : "未准备 · 右键准备", NamedTextColor.YELLOW));
            meta.getPersistentDataContainer().set(key, PersistentDataType.BYTE, (byte) 2);
        });
        return item;
    }

    private boolean isMenu(ItemStack item) {
        return item != null && item.hasItemMeta()
                && item.getPersistentDataContainer().has(key, PersistentDataType.BYTE);
    }

    @EventHandler public void interact(PlayerInteractEvent event) {
        if (event.getHand() != EquipmentSlot.HAND || !isMenu(event.getItem())) return;
        event.setCancelled(true);
        if (event.getAction() == Action.RIGHT_CLICK_AIR || event.getAction() == Action.RIGHT_CLICK_BLOCK) {
            Player player = event.getPlayer();
            int tick = Bukkit.getCurrentTick();
            Integer last = lastUse.put(player.getUniqueId(), tick);
            if (last != null && tick - last < 3) return;
            if (event.getItem().getType() == Material.COMPASS) open(player);
            else toggleReady(player);
        }
    }

    @EventHandler public void drop(PlayerDropItemEvent event) {
        if (isMenu(event.getItemDrop().getItemStack())) event.setCancelled(true);
    }

    @EventHandler public void swap(PlayerSwapHandItemsEvent event) {
        if (isMenu(event.getMainHandItem()) || isMenu(event.getOffHandItem())) event.setCancelled(true);
    }

    public final class Page implements InventoryHolder {
        private final long version = generation;
        private final Map<Integer, Runnable> callbacks = new HashMap<>();

        public void action(int slot, Material icon, String title, Runnable callback) {
            button(slot, icon, title, "callback");
            callbacks.put(slot, callback);
        }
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
        if (mode.waitingForPlayers() && checkpoint != null) {
            boolean ready = prepared(player);
            page.action(19, ready ? Material.LIME_DYE : Material.LIGHT_GRAY_DYE,
                    ready ? "取消准备" : "准备", () -> toggleReady(player));
            if (admin) page.action(25, Material.GOLDEN_SWORD, "立即开局 · 跳过准备倒计时", () -> {
                String error = mode.startMatch();
                if (error != null) tell(player, error);
            });
        }
        page.action(45, Material.COMPARATOR, "个人设置", () -> core.settings(player));
        page.action(46, Material.WRITABLE_BOOK, "本玩法战绩与排行榜", () -> history(player));
        page.action(47, Material.OAK_SIGN, session.channel(player.getUniqueId()) == null
                ? "全局聊天 · 切至团队" : "团队聊天 · 切至全局", () -> {
            String side = team(player);
            boolean enabled = session.toggleChat(player.getUniqueId(), side);
            tell(player, enabled ? "团队聊天 · ! 临时发全局" : side == null ? "当前没有队伍，使用全局聊天" : "已切回全局聊天");
        });
        if (admin) page.action(51, Material.PLAYER_HEAD, "管理玩家", () -> manage(player, 0));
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
        int eventSlot = event.getRawSlot();
        String action = page.actions.get(eventSlot);
        if (action == null || !event.isLeftClick()) return;
        Bukkit.getScheduler().runTask(owner, () -> {
            if (!player.isOnline() || switching() || player.getOpenInventory().getTopInventory() != page.inventory) return;
            player.closeInventory();
            if (generation != page.version) {
                open(player);
            } else if (action.equals("lobby")) {
                back(player);
            } else if (action.equals("switch") && player.hasPermission("caotaicup.manage.match")) {
                menu.switchMenu(player);
            } else if (!java.util.Objects.equals(page.checkpoint, state.get())
                    || (page.admin && !player.hasPermission("caotaicup.manage.match"))) {
                open(player);
            } else {
                if (page.callbacks.containsKey(eventSlot)) {
                    page.callbacks.get(eventSlot).run();
                    return;
                }
                player.performCommand(action.isEmpty() ? command : command + " " + action);
                if (action.startsWith("join ") || action.startsWith("size ") || action.startsWith("spawn ")
                        || action.startsWith("admin test ") || action.equals("leave")) open(player);
            }
        });
    }
}
