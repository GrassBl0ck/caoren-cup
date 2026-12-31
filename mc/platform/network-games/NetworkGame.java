package cn.caotaicup.network;

import cn.caotaicup.menu.MenuIcon;
import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.core.ChatIcon;
import cn.caotaicup.menu.ArcadeCatalog;
import cn.caotaicup.menu.CaotaiCupMenu;
import net.kyori.adventure.inventory.Book;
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
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.event.player.PlayerDropItemEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.player.PlayerInteractEntityEvent;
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
    private final Book guide;
    private final ChatIcon chatIcon;
    private final String permission;
    private final Map<Player, PermissionAttachment> managers = new HashMap<>();

    public interface Mode {
        /** Null for spectators, eliminated and unassigned players. */
        String team(Player player);
        boolean waitingForPlayers();
        default String selection(Player player) { return "选队和职业"; }
        default boolean canReady(Player player) { return true; }
        default void rosterLeft() {}
        default void revokeReady(Player player) {}
        default String startProblem() { return null; }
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
        try {
            guide = ArcadeCatalog.load().stream().filter(entry -> entry.key().equals(mode))
                    .map(entry -> Book.book(Component.text(entry.name()), Component.text("草台杯"),
                            java.util.Arrays.stream(entry.rules().split("[|]")).<Component>map(Component::text).toList()))
                    .findFirst().orElse(null);
        } catch (IOException problem) {
            throw new IllegalStateException("无法读取玩法说明", problem);
        }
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
        this.chatIcon = ChatIcon.forMode(mode);
        this.permission = permission;
        if (manualStart() && mode.startsWith("cushion_")) guardStartCommand();
    }

    public boolean manualStart() { return menu.arcadeEnabled(); }

    // The standalone /cw and /cwb executors also accept local OP or a legacy match grant.
    // In arcade mode check the live server role first, including aliases and direct dispatch.
    private void guardStartCommand() {
        var registered = java.util.Objects.requireNonNull(owner.getCommand(command));
        var original = registered.getExecutor();
        registered.setExecutor((sender, cmd, label, args) -> {
            if (args.length > 0 && args[0].equalsIgnoreCase("start")
                    && !(sender instanceof org.bukkit.command.ConsoleCommandSender)
                    && (!(sender instanceof Player player) || !canManage(player))) {
                CaotaiCupCore.commonReply(sender, "需要对局管理权限。");
                return true;
            }
            return original.onCommand(sender, cmd, label, args);
        });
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
    }

    @EventHandler public void quit(PlayerQuitEvent event) {
        Player player = event.getPlayer();
        UUID id = player.getUniqueId();
        if (session.prepared(id)) cancelCountdown();
        session.changed(id);
        lastUse.remove(id);
        requests.remove(id);
        if (mode.waitingForPlayers()) mode.rosterLeft();
        core.music(player, MusicScene.SILENT);
        PermissionAttachment attachment = managers.remove(player);
        if (attachment != null) attachment.remove();
    }

    public void announceCommon(String text) {
        CaotaiCupCore.commonAnnouncement(Bukkit.getOnlinePlayers(), text);
        owner.getLogger().info("[草台杯] " + text);
    }

    public void announce(String text) {
        Component message = chatIcon.line(NamedTextColor.RED, text);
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
            CaotaiCupCore.commonReply(sender, "队伍已变化，本条未发送。已切回全局聊天。");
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
        announceCommon("准备条件变化，倒计时已取消，请重新准备。");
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
            CaotaiCupCore.commonReply(player, "正在保存上局战绩，请稍后准备。");
            return;
        }
        if (skyReady != null) {
            player.performCommand(command + " ready");
            return;
        }
        boolean autoJoin = team(player) == null;
        if (autoJoin) {
            var counts = teams();
            player.performCommand(command + (counts.red <= counts.blue ? " join red" : " join blue"));
            if (team(player) == null) return;
        }
        boolean counting = session.remaining() > 0;
        boolean ready = session.toggleReady(player.getUniqueId(), team(player));
        if (!manualStart() && session.complete(roster(), teamSize.getAsInt())) {
            session.countdown();
            announceCommon("双方全员已准备，5 秒后开局。");
        } else if (counting && !ready) {
            announceCommon(player.getName() + " 取消准备，倒计时已停止。");
        } else if (!autoJoin) {
            CaotaiCupCore.commonReply(player, ready ? "已准备" : "已取消准备");
        }
    }

    private void tick() {
        if (saving != null && saving.isDone()) {
            try {
                saving.join();
                pending = null;
            } catch (java.util.concurrent.CompletionException error) {
                owner.getLogger().log(java.util.logging.Level.SEVERE, "战绩保存失败，保留原局重试", error.getCause());
                announceCommon("战绩保存失败，暂缓新局，稍后自动重试。");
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
                announceCommon("未能开局，请检查人数和候场状态后重新准备。");
                owner.getLogger().warning(error);
            }
        } else if (session.remaining() == 0) {
            announceCommon("参赛名单变化，倒计时已取消。");
        } else if (session.remaining() % 20 == 0) {
            announceCommon("距离开局还有 " + session.remaining() / 20 + " 秒。");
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
        Page page = new Page("确认退出本局？", PageKind.CONFIRM, state.get());
        String consequence = smallMode != null && smallMode.getAsBoolean() ? "测试局不计战绩" : "本局计负";
        page.action(21, Material.OAK_DOOR, "确认退赛并返回大厅，" + consequence, () -> {
            if (session.playing(player.getUniqueId())) leave(player, player, false);
        });
        page.action(23, Material.ARROW, "取消，留在本局", player::closeInventory);
        player.openInventory(page.inventory);
    }

    private void leave(Player target, Player actor, boolean disconnect) {
        UUID id = target.getUniqueId();
        boolean removal = actor != null && actor != target;
        // Quit may be delayed or never arrive. Never auto-restore readiness after a failed transfer.
        if (mode.waitingForPlayers()) {
            if (session.revokeReady(id)) announceCommon("准备条件变化，倒计时已取消。");
            mode.revokeReady(target);
        }
        if (!menu.canTravel(target)) {
            if (removal) CaotaiCupCore.commonReply(actor, "目标跨服通道尚未就绪，请稍后重试。");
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
            CaotaiCupCore.commonReply(target, message);
            if (removal) CaotaiCupCore.commonReply(actor, target.getName() + "：" + message);
            return;
        }
        if (removal) {
            String result = withdrew ? "已移出本局，" : "";
            announceCommon(target.getName() + "：" + result + (disconnect ? "已发起断开连接请求。" : "已发起回厅请求。"));
        }
    }

    private boolean mayManage(Player actor, Player target) {
        return target != actor && target.isOnline() && actor.hasPermission("caotaicup.manage.match")
                && core.role(actor).mayRemove(core.role(target));
    }

    private void manage(Player actor, int index) {
        var targets = Bukkit.getOnlinePlayers().stream().filter(p -> mayManage(actor, p))
                .sorted(java.util.Comparator.comparing(Player::getName)).toList();
        Page page = new Page("管理玩家", PageKind.ADMIN, state.get());
        for (int i = index; i < Math.min(index + 45, targets.size()); i++) {
            Player target = targets.get(i);
            page.action(i - index, Material.PLAYER_HEAD, target.getName(), () -> playerActions(actor, target, index));
        }
        if (targets.isEmpty()) page.button(22, Material.PAPER, "暂无可管理玩家", null);
        if (index > 0) page.action(45, Material.ARROW, "上一页", () -> manage(actor, index - 45));
        if (targets.size() > index + 45) page.action(53, Material.ARROW, "下一页", () -> manage(actor, index + 45));
        page.action(49, Material.ARROW, "返回管理菜单", () -> openManagement(actor));
        actor.openInventory(page.inventory);
    }

    private void playerActions(Player actor, Player target, int index) {
        if (!mayManage(actor, target)) {
            CaotaiCupCore.commonReply(actor, "玩家已离线或权限已变化。");
            manage(actor, index);
            return;
        }
        Page page = new Page("管理 " + target.getName(), PageKind.ADMIN, state.get());
        if (actor.hasPermission("caotaicup.manage.move")) {
            page.action(20, Material.OAK_DOOR, "移回大厅", () -> confirmRemoval(actor, target, false, index));
        }
        if (actor.hasPermission("caotaicup.manage.kick")) {
            page.action(24, Material.BARRIER, "断开连接", () -> confirmRemoval(actor, target, true, index));
        }
        page.action(49, Material.ARROW, "返回玩家列表", () -> manage(actor, index));
        actor.openInventory(page.inventory);
    }

    private void confirmRemoval(Player actor, Player target, boolean disconnect, int index) {
        Page page = new Page("确认操作", PageKind.ADMIN, state.get());
        String name = target.getName();
        page.action(21, disconnect ? Material.BARRIER : Material.OAK_DOOR,
                disconnect ? "断开 " + name + " 的连接" : "将 " + name + " 移回大厅",
                () -> remove(actor, target, disconnect));
        page.action(23, Material.ARROW, "取消，返回玩家列表", () -> manage(actor, index));
        actor.openInventory(page.inventory);
    }

    private void remove(Player actor, Player target, boolean disconnect) {
        String permission = disconnect ? "caotaicup.manage.kick" : "caotaicup.manage.move";
        if (!mayManage(actor, target) || !actor.hasPermission(permission)) {
            CaotaiCupCore.commonReply(actor, "目标或权限已变化，操作未执行。");
            return;
        }
        leave(target, actor, disconnect);
    }

    private void history(Player player) {
        UUID id = player.getUniqueId();
        UUID request = UUID.randomUUID();
        requests.put(id, request);
        Page loading = new Page("本玩法战绩", PageKind.RECORDS, null);
        loading.button(22, Material.CLOCK, "正在读取战绩", null);
        loading.action(49, Material.ARROW, "返回玩家菜单", () -> open(player));
        player.openInventory(loading.inventory);
        worker.execute(() -> {
            try {
                var report = history.read(id);
                if (closing) return;
                Bukkit.getScheduler().runTask(owner, () -> {
                    if (finishRead(player, request, loading)) {
                        report(player, report, 0);
                    }
                });
            } catch (java.sql.SQLException error) {
                owner.getLogger().log(java.util.logging.Level.WARNING, "读取战绩失败", error);
                if (closing) return;
                Bukkit.getScheduler().runTask(owner, () -> {
                    if (finishRead(player, request, loading)) {
                        loading.action(22, Material.CLOCK, "战绩读取失败，点击重试", () -> history(player));
                    }
                });
            }
        });
    }

    private boolean finishRead(Player player, UUID request, Page loading) {
        if (!requests.remove(player.getUniqueId(), request) || !player.isOnline() || switching()
                || player.getOpenInventory().getTopInventory() != loading.inventory) return false;
        if (generation == loading.version) return true;
        open(player);
        return false;
    }

    private void report(Player player, NetworkHistory.Report data, int index) {
        Page page = new Page("本玩法战绩，最近 50 局", PageKind.RECORDS, null);
        page.button(4, Material.BOOK, data.wins() + " 胜 " + data.losses() + " 负 " + data.draws()
                + " 平，" + metric + " " + data.actions(), null);
        for (int i = index; i < Math.min(index + 27, data.recent().size()); i++) {
            var row = data.recent().get(i);
            String outcome = switch (row.outcome()) {
                case WIN -> "胜";
                case LOSS -> "负";
                case DRAW -> "平";
                case REMOVED -> "管理移出";
            };
            page.button(9 + i - index, Material.PAPER, DATE.format(java.time.Instant.ofEpochMilli(row.ended()))
                    + "，" + outcome + "，" + metric + " " + row.actions(), null);
        }
        if (index > 0) page.action(45, Material.ARROW, "上一页", () -> report(player, data, 0));
        if (data.recent().size() > index + 27) page.action(53, Material.ARROW, "下一页", () -> report(player, data, 27));
        Runnable back = () -> report(player, data, index);
        page.action(47, Material.GOLD_INGOT, "胜场榜", () -> leaders(player, data.winners(), "胜场榜", back));
        page.action(51, Material.EMERALD, metric + "榜", () -> leaders(player, data.performers(), metric + "榜", back));
        page.action(49, Material.ARROW, "返回", () -> open(player));
        player.openInventory(page.inventory);
    }

    private void leaders(Player player, java.util.List<NetworkHistory.Leader> leaders, String title, Runnable back) {
        Page page = new Page(title, PageKind.RECORDS, null);
        int index = 0;
        for (var leader : leaders) {
            page.button(index, Material.PLAYER_HEAD, (index + 1) + ". " + leader.name() + "，" + leader.value(), null);
            index++;
        }
        if (leaders.isEmpty()) page.button(22, Material.PAPER, "暂无记录", null);
        page.action(49, Material.ARROW, "返回战绩", back);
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
            meta.itemName(Component.text("右键打开玩家菜单", NamedTextColor.GREEN));
            meta.getPersistentDataContainer().set(key, PersistentDataType.BYTE, (byte) 1);
        });
        var compass = mark.apply(item);
        var management = new ItemStack(Material.COMPARATOR);
        management.editMeta(meta -> {
            meta.itemName(Component.text("右键管理对局", NamedTextColor.AQUA));
            meta.getPersistentDataContainer().set(key, PersistentDataType.BYTE, (byte) 3);
        });
        var controls = mark.apply(management);
        var ready = mark.apply(readyItem(true));
        var unready = mark.apply(readyItem(false));
        var autoJoin = mark.apply(choice(Material.LIGHT_GRAY_DYE, "未选队，右键加入人数较少的一队并准备"));
        var chooseRole = mark.apply(choice(Material.FEATHER, "右键选队和职业"));
        var unassigned = mark.apply(choice(Material.WHITE_WOOL, "右键选队参赛"));
        var full = mark.apply(choice(Material.CLOCK, "两队已满，等待空位"));
        var red = mark.apply(choice(Material.RED_WOOL, "你在红队，右键换队或退出"));
        var blue = mark.apply(choice(Material.BLUE_WOOL, "你在蓝队，右键换队或退出"));
        Bukkit.getScheduler().runTaskTimer(owner, () -> {
            var teams = mode.waitingForPlayers() ? teams() : null;
            for (Player player : Bukkit.getOnlinePlayers()) {
                var inventory = player.getInventory();
                var current = inventory.getItem(slot);
                boolean available = !player.isDead() && waiting.test(player);
                var adminItem = inventory.getItem(6);
                if (available && canManage(player)) {
                    if (adminItem == null || adminItem.getType().isAir()) inventory.setItem(6, controls.clone());
                } else if (isMenu(adminItem) && adminItem.getType() == Material.COMPARATOR) {
                    inventory.setItem(6, null);
                }
                // Turn-based cushions already supply their own red and blue wool.
                if (command.equals("cwb")) {
                    var wool = inventory.getItem(0);
                    if (available && (wool == null || wool.getType().isAir() || isMenu(wool))) {
                        String side = team(player);
                        ItemStack desired = side == null ? unassigned : "RED".equals(side) ? red : blue;
                        if (!desired.equals(wool)) inventory.setItem(0, desired.clone());
                    } else if (!available && isMenu(wool)) {
                        inventory.setItem(0, null);
                    }
                }
                var dye = inventory.getItem(7);
                if (available && (dye == null || dye.getType().isAir() || isMenu(dye))) {
                    ItemStack desired = prepared(player) ? ready : unready;
                    if (!mode.canReady(player)) desired = chooseRole;
                    else if (teams != null && team(player) == null) desired = teams.full() ? full : autoJoin;
                    if (!desired.equals(dye)) inventory.setItem(7, desired.clone());
                } else if (!available && isMenu(dye)) {
                    inventory.setItem(7, null);
                }
                if (available) {
                    var holder = player.getOpenInventory().getTopInventory().getHolder(false);
                    if (holder instanceof Page page && page.version == generation && mode.waitingForPlayers()) {
                        if (page.shownTeams != null && !page.shownTeams.equals(teams)) {
                            if (teams != null && page.shownTeams.size() != teams.size()) open(player);
                            else if (teams != null) drawTeams(player, page, teams);
                        }
                        if (page.kind == PageKind.PLAYER) readyButton(page, player);
                        if (page.startSlot >= 0 && canManage(player)) startButton(page, player, page.startSlot);
                    }
                    if (current == null || current.getType().isAir()) inventory.setItem(slot, compass.clone());
                } else if (isMenu(current)) {
                    inventory.setItem(slot, null);
                }
            }
        }, 2, 10);
    }

    private ItemStack choice(Material material, String label) {
        var item = new ItemStack(material);
        item.editMeta(meta -> {
            meta.itemName(Component.text(label, NamedTextColor.YELLOW));
            meta.getPersistentDataContainer().set(key, PersistentDataType.BYTE, (byte) 4);
        });
        return item;
    }

    private ItemStack readyItem(boolean prepared) {
        ItemStack item = new ItemStack(prepared ? Material.LIME_DYE : Material.LIGHT_GRAY_DYE);
        item.editMeta(meta -> {
            meta.itemName(Component.text(prepared ? "已准备，右键取消" : "未准备，右键准备", NamedTextColor.YELLOW));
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
        if (event.getAction().isRightClick()) useControl(event.getPlayer(), event.getItem().getType());
    }

    @EventHandler public void target(PlayerInteractEntityEvent event) {
        if (event.getHand() != EquipmentSlot.HAND) return;
        var item = event.getPlayer().getInventory().getItemInMainHand();
        if (!isMenu(item)) return;
        event.setCancelled(true);
        useControl(event.getPlayer(), item.getType());
    }

    private void useControl(Player player, Material icon) {
        if (switching() || !mode.waitingForPlayers()) return;
        switch (icon) {
            case FEATHER -> player.performCommand(command);
            case COMPASS, RED_WOOL, BLUE_WOOL, WHITE_WOOL -> open(player);
            case COMPARATOR -> openManagement(player);
            case LIME_DYE, LIGHT_GRAY_DYE -> {
                int tick = Bukkit.getCurrentTick();
                Integer last = lastUse.put(player.getUniqueId(), tick);
                if (last != null && tick - last < 6) return;
                if (prepared(player) == (icon == Material.LIME_DYE)) toggleReady(player);
            }
            default -> { }
        }
    }

    @EventHandler public void drop(PlayerDropItemEvent event) {
        if (isMenu(event.getItemDrop().getItemStack())) event.setCancelled(true);
    }

    @EventHandler public void swap(PlayerSwapHandItemsEvent event) {
        if (isMenu(event.getMainHandItem()) || isMenu(event.getOffHandItem())) event.setCancelled(true);
    }

    private enum PageKind { PLAYER, ADMIN, CONFIRM, RECORDS }

    public final class Page implements InventoryHolder {
        private final long version = generation;
        private Teams shownTeams;
        private int startSlot = -1;
        private String startProblem;
        private final Map<Integer, Runnable> callbacks = new HashMap<>();

        public void action(int slot, Material icon, String title, Runnable callback) {
            button(slot, icon, title, "callback");
            callbacks.put(slot, callback);
        }
        private final Map<Integer, String> actions = new HashMap<>();
        private final Inventory inventory;
        private final PageKind kind;
        private final String checkpoint;

        private Page(String title, PageKind kind, String checkpoint) {
            this.kind = kind;
            this.checkpoint = checkpoint;
            inventory = Bukkit.createInventory(this, 54, Component.text(title));
        }

        @Override public Inventory getInventory() { return inventory; }
        public boolean admin() { return kind == PageKind.ADMIN; }

        private boolean allows(Player player, String action) {
            // Rankings have no round-specific actions. The click handler still checks the match generation.
            if (kind == PageKind.RECORDS) return true;
            if (admin() && !canManage(player)) return false;
            if (action.equals("cancel-ready")) return mode.waitingForPlayers();
            return java.util.Objects.equals(checkpoint, state.get());
        }

        public void button(int slot, Material icon, String title, String action) {
            var label = Component.text(title, action == null ? NamedTextColor.GRAY : NamedTextColor.YELLOW);
            inventory.setItem(slot, MenuIcon.of(icon, label));
            callbacks.remove(slot);
            if (action == null) actions.remove(slot);
            else actions.put(slot, action);
        }
    }

    private boolean canManage(Player player) {
        return managers.containsKey(player) && player.hasPermission("caotaicup.manage.match");
    }

    private record Teams(int size, int red, int blue) {
        boolean full() { return red >= size && blue >= size; }

        String required() {
            if (red == size && blue == size) return null;
            return "红队 " + red + "/" + size + "，蓝队 " + blue + "/" + size + "，两队满员后可开局";
        }
    }

    private Teams teams() {
        if (teamSize == null) return null;
        var sides = roster().values();
        return new Teams(teamSize.getAsInt(), java.util.Collections.frequency(sides, "RED"),
                java.util.Collections.frequency(sides, "BLUE"));
    }

    private void drawTeams(Player player, Page page, Teams teams) {
        page.shownTeams = teams;
        String side = team(player);
        boolean red = "RED".equals(side);
        boolean blue = "BLUE".equals(side);
        boolean redFull = teams.red >= teams.size;
        boolean blueFull = teams.blue >= teams.size;
        page.button(10, Material.RED_WOOL, (red ? "你在红队" : redFull ? "红队已满" : "加入红队")
                + "（" + teams.red + "/" + teams.size + "）", red || redFull ? null : "join red");
        page.button(12, Material.BLUE_WOOL, (blue ? "你在蓝队" : blueFull ? "蓝队已满" : "加入蓝队")
                + "（" + teams.blue + "/" + teams.size + "）", blue || blueFull ? null : "join blue");
        if (side != null) page.button(16, Material.BARRIER, "退出队伍，不参加本局", "leave");
        else if (teams.full()) page.button(22, Material.CLOCK, "两队已满，等待空位", null);
        else page.action(22, Material.LIGHT_GRAY_DYE, "加入人数较少的一队并准备", () -> {
            if (mode.waitingForPlayers() && team(player) == null) toggleReady(player);
            open(player);
        });
    }

    private boolean canUseReady(Player player) {
        return mode.canReady(player) && (teamSize == null || team(player) != null);
    }

    private void readyButton(Page page, Player player) {
        if (!canUseReady(player)) return;
        boolean ready = prepared(player);
        String action = ready ? "cancel-ready" : "ready";
        if (action.equals(page.actions.get(22))) return;
        String label = ready ? "已准备，点击取消" : "未准备，点击准备";
        page.button(22, ready ? Material.LIME_DYE : Material.LIGHT_GRAY_DYE, label, action);
    }

    private void startButton(Page page, Player player, int slot) {
        String blocked = teamSize != null ? teams().required() : mode.startProblem();
        if (page.startSlot == slot && java.util.Objects.equals(page.startProblem, blocked)) return;
        page.startSlot = slot;
        page.startProblem = blocked;
        if (blocked != null) {
            page.button(slot, Material.CLOCK, blocked, null);
            return;
        }
        page.action(slot, Material.GOLDEN_SWORD, "立即开局", () -> {
            if (manualStart() && (!canManage(player) || busy() || !mode.waitingForPlayers())) {
                CaotaiCupCore.commonReply(player, "权限或对局状态已变化，请稍后重试。");
                return;
            }
            String error = mode.startMatch();
            if (error != null) player.sendMessage(chatIcon.line(NamedTextColor.GREEN, error));
        });
    }

    private void confirmStop(Player player) {
        if (!canManage(player) || switching() || mode.waitingForPlayers()) return;
        Page page = new Page("中止当前对局？", PageKind.ADMIN, state.get());
        page.button(21, Material.REDSTONE_BLOCK, "确认中止，本局不计战绩", smallMode == null ? "stop" : "admin cancel");
        page.action(23, Material.ARROW, "取消，返回管理菜单", () -> openManagement(player));
        player.openInventory(page.inventory);
    }

    private void openManagement(Player player) {
        if (switching() || !canManage(player)) return;
        String checkpoint = state.get();
        boolean waiting = checkpoint != null && checkpoint.startsWith("waiting:");
        var page = new Page("管理菜单", PageKind.ADMIN, checkpoint);
        if (smallMode != null) {
            page.button(20, Material.PAPER, "查看对局状态", "admin status");
            if (waiting) {
                boolean small = smallMode.getAsBoolean();
                page.button(22, Material.COMPARATOR, small ? "恢复正式 4v4" : "开启单人可玩的测试模式",
                        small ? "admin test off" : "admin test on");
            } else if (checkpoint != null) {
                page.action(22, Material.REDSTONE_BLOCK, "中止本局", () -> confirmStop(player));
            }
        } else if (waiting) {
            for (int size = 1; size <= 8; size++) {
                boolean current = size == teamSize.getAsInt();
                String label = (current ? "当前 " : "设置 ") + size + "v" + size;
                if (!current && command.equals("cwb")) label += "，需重新选队";
                page.button(9 + size, current ? Material.LIME_WOOL : Material.PLAYER_HEAD,
                        label, current ? null : "size " + size);
            }
        } else if (checkpoint != null) {
            page.action(22, Material.REDSTONE_BLOCK, "中止本局", () -> confirmStop(player));
            extras.accept(player, page);
        }
        if (mode.waitingForPlayers() && checkpoint != null) {
            startButton(page, player, 24);
        }
        page.action(31, Material.PLAYER_HEAD, "管理玩家", () -> manage(player, 0));
        page.action(49, Material.ARROW, "返回", () -> open(player));
        player.openInventory(page.inventory);
    }

    public void open(Player player) {
        if (switching()) return;
        String checkpoint = state.get();
        boolean waiting = checkpoint != null && checkpoint.startsWith("waiting:");
        boolean countdown = checkpoint != null && checkpoint.startsWith("countdown:");
        String title = menu.currentGame();
        if (smallMode != null) title += smallMode.getAsBoolean() ? "（少人数测试）" : "（4v4）";
        else title += "（" + teamSize.getAsInt() + "v" + teamSize.getAsInt() + "）";
        Page page = new Page(title, PageKind.PLAYER, checkpoint);
        if (smallMode != null) {
            page.button(13, Material.FEATHER, waiting || countdown ? mode.selection(player) : "职业与载具菜单", "");
        } else {
            if (waiting) drawTeams(player, page, teams());
            page.button(14, Material.PAPER, "查看战况", "status");
            extras.accept(player, page);
        }
        if (guide != null) page.action(24, Material.WRITTEN_BOOK, "玩法说明", () -> player.openBook(guide));
        if (waiting || countdown) readyButton(page, player);
        if (manualStart() && waiting && canManage(player)) startButton(page, player, 31);
        page.action(46, Material.WRITABLE_BOOK, "战绩与排行榜", () -> history(player));
        if (team(player) != null) page.action(47, Material.OAK_SIGN, session.channel(player.getUniqueId()) == null
                ? "全局聊天，点击切到团队聊天" : "团队聊天，点击切到全局聊天", () -> {
            String side = team(player);
            boolean enabled = session.toggleChat(player.getUniqueId(), side);
            CaotaiCupCore.commonReply(player, enabled ? "已切到团队聊天" : side == null ? "当前没有队伍，使用全局聊天" : "已切回全局聊天");
        });
        if (canManage(player) && !isMenu(player.getInventory().getItem(6))) {
            page.action(51, Material.COMPARATOR, "管理菜单", () -> openManagement(player));
        }
        page.button(49, Material.OAK_DOOR, "返回大厅", "lobby");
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
        var callback = page.callbacks.get(eventSlot);
        boolean readBook = eventSlot == 24 && !page.admin() && page.inventory.getItem(eventSlot) != null
                && page.inventory.getItem(eventSlot).getType() == Material.WRITTEN_BOOK
                && event.getClick() == org.bukkit.event.inventory.ClickType.RIGHT;
        if (action == null || !readBook && event.getClick() != org.bukkit.event.inventory.ClickType.LEFT) return;
        Bukkit.getScheduler().runTask(owner, () -> {
            if (!player.isOnline() || switching() || player.getOpenInventory().getTopInventory() != page.inventory) return;
            player.closeInventory();
            if (generation != page.version) {
                open(player);
            } else if (action.equals("lobby")) {
                back(player);
            } else if (!page.allows(player, action)) {
                open(player);
            } else if (action.equals("ready") || action.equals("cancel-ready")) {
                // Another player's ready click may have just started the same round's countdown.
                if (mode.waitingForPlayers() && canUseReady(player) && prepared(player) == action.equals("cancel-ready")) {
                    toggleReady(player);
                    if (skyReady != null) return;
                }
                open(player);
            } else {
                if (callback != null) {
                    callback.run();
                    return;
                }
                player.performCommand(action.isEmpty() ? command : command + " " + action);
                if (action.startsWith("size ") || action.startsWith("admin test ")) openManagement(player);
                else if (action.startsWith("join ") || action.startsWith("spawn ") || action.equals("leave")) open(player);
            }
        });
    }
}
