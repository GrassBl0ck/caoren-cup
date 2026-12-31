package cn.caotaicup.arena;

import cn.caotaicup.menu.MenuIcon;
import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.core.ChatIcon;
import cn.caotaicup.core.Effect;
import cn.caotaicup.core.GameEffects;
import cn.caotaicup.venue.MapVote;
import cn.caotaicup.menu.CaotaiCupMenu;
import cn.caotaicup.players.CaotaiCupPlayers;
import cn.caotaicup.players.SnapshotStore;
import java.io.IOException;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import java.util.logging.Level;
import net.kyori.adventure.inventory.Book;
import net.kyori.adventure.text.Component;
import org.bukkit.command.ConsoleCommandSender;
import org.bukkit.event.player.PlayerInteractEntityEvent;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.GameMode;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.Sound;
import org.bukkit.World;
import org.bukkit.command.Command;
import org.bukkit.command.CommandSender;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.entity.EntityDamageByEntityEvent;
import org.bukkit.event.entity.EntityDamageEvent;
import org.bukkit.event.entity.EntityPickupItemEvent;
import org.bukkit.event.entity.FoodLevelChangeEvent;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.event.player.PlayerDropItemEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.player.PlayerJoinEvent;
import org.bukkit.event.player.PlayerQuitEvent;
import org.bukkit.event.player.PlayerSwapHandItemsEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.inventory.ItemStack;
import org.bukkit.plugin.java.JavaPlugin;
import org.bukkit.util.Vector;

import static cn.caotaicup.core.CaotaiCupCore.notice;
import static net.kyori.adventure.text.format.NamedTextColor.*;

/** Compiled into one standalone plugin per mode. Owns the whole isolated backend. */
public abstract class ArenaPlugin extends JavaPlugin implements Listener {
    protected static final int FLOOR = Field.Y;
    private final String id;
    private final ChatIcon chatIcon;
    private final String title;
    private final Material wand;
    private final String controls;
    private final String goal;
    private final Book guide;
    private final Objective objective;
    private Field field;
    private MapVote maps;
    private CaotaiCupMenu menu;
    private GameEffects effects;
    private SnapshotStore store;
    private final Set<UUID> joined = new LinkedHashSet<>();
    private final Set<UUID> ready = new HashSet<>();
    private final Map<UUID, Integer> returning = new HashMap<>();
    private final Map<UUID, Integer> lastUse = new HashMap<>();
    private Round round;
    private int clock;
    private int countdown;
    private int generation;
    private boolean failed;
    private final Map<UUID, Location> pausedAt = new HashMap<>();

    protected ArenaPlugin(String id, String title, Material wand, String controls, String goal, String... pages) {
        this(id, title, wand, Objective.LIVES, controls, goal, pages);
    }

    protected ArenaPlugin(String id, String title, Material wand, Objective objective,
                          String controls, String goal, String... pages) {
        this.objective = objective;
        this.id = id;
        this.chatIcon = ChatIcon.forMode(id);
        this.title = title;
        this.wand = wand;
        this.controls = controls;
        this.goal = goal;
        List<Component> contents = new ArrayList<>();
        for (String page : pages) contents.add(Component.text(page));
        contents.add(Component.text(switch (objective) {
            case RESCUE -> """
                等到救援

                每人有三条命。
                掉下去或踩进腐化区
                扣一条命。

                150 秒后救援到达。
                还活着的人一起赢。""";
            case POINTS -> """
                怎样算赢？

                比赛持续 150 秒。
                最后得分最高的人赢。
                最高分相同就平局。

                练习时可以反复尝试，
                结束后不保留分数。""";
            case LIVES -> """
                怎样算赢？

                每人有三条命。
                掉出场地扣一条命。
                只剩你一人就赢了。

                150 秒后还有多人，
                剩命多的赢。
                命数相同时，
                击落人数多的赢。
                还相同就平局。""";
        }));
        guide = Book.book(Component.text(title), Component.text("草台杯"), contents);
    }

    protected abstract MapVote.Option[] venues();
    protected final int layout() { return field.layout(); }
    protected void buildArena() { field.reset(); }
    protected Location spawnPoint(int index, int count) { return field.spawn(index, count); }
    protected boolean shrinking() { return true; }
    protected boolean outside(Player player) {
        Location at = player.getLocation();
        boolean onGallery = at.getY() >= FLOOR + 5 && at.getY() < FLOOR + 10
                && at.getBlockZ() >= 18 && at.getBlockZ() <= 23 && Math.abs(at.getBlockX()) <= 5;
        return onGallery || at.getY() <= FLOOR - 7 || Math.abs(at.getX()) > 24 || Math.abs(at.getZ()) > 24;
    }

    private void select(int index) {
        field.select(index, maps.option(index));
        buildArena();
    }

    protected abstract void startGame();
    protected abstract void endGame();
    protected abstract void update();
    protected abstract void use(Player user, boolean left);
    protected abstract String status(Player player);
    protected void release(UUID player) {}

    protected final World world() { return field.world; }
    protected final int elapsed() { return round.elapsed; }
    protected final boolean protectedNow(Player p) {
        return elapsed() < round.seats.get(p.getUniqueId()).immuneUntil;
    }
    protected final void score(Player p, int points) {
        if (!active(p.getUniqueId())) return;
        round.seats.get(p.getUniqueId()).points += points;
        if (points > 0) effects.personal(p, Effect.ACTION);
    }
    protected final boolean practice() { return round.practice; }
    protected final void crater(Location center, double radius) { field.crater(center, radius); }
    protected final boolean active(UUID uuid) { return round != null && round.playing(uuid) && joined.contains(uuid); }
    protected final List<Player> fighters() {
        List<Player> result = new ArrayList<>();
        for (UUID uuid : joined) {
            if (!active(uuid)) continue;
            Player player = Bukkit.getPlayer(uuid);
            if (player != null && player.getWorld() == world()) result.add(player);
        }
        return result;
    }

    protected final boolean launch(Player player, UUID by, Vector impulse) {
        if (!round.hit(player.getUniqueId(), by)) return false;
        Vector velocity = player.getVelocity().multiply(.34).add(impulse);
        if (velocity.lengthSquared() > 5.29) velocity.normalize().multiply(2.3);
        player.setVelocity(velocity);
        boolean self = player.getUniqueId().equals(by);
        effects.personal(player, self && objective != Objective.RESCUE ? Effect.JUMP : Effect.HIT);
        return true;
    }

    protected final void sound(Location at, Sound sound, float pitch) {
        for (Player player : world().getPlayers()) soundFor(player, at, sound, pitch);
    }

    protected final void soundFor(Player player, Location at, Sound sound, float pitch) {
        float volume = getPlugin(CaotaiCupCore.class).volume(player);
        if (volume > 0) player.playSound(at, sound, Math.min(1f, volume), pitch);
    }

    protected final void tell(CommandSender target, String message) {
        target.sendMessage(target instanceof Player ? chatIcon.line(GREEN, message) : notice(GREEN, message));
    }

    protected final void broadcast(String message) {
        Bukkit.broadcast(chatIcon.line(RED, message));
    }

    @Override public final void onEnable() {
        try {
            menu = getPlugin(CaotaiCupMenu.class);
            effects = getPlugin(CaotaiCupCore.class).effects();
            String configured = System.getProperty("caotaicup.mode");
            if (configured != null && (!configured.equals(id) || !menu.supports(id)))
                throw new IOException("当前后端没有登记 " + id);
            store = getPlugin(CaotaiCupPlayers.class).open(id);
            maps = new MapVote(this, venues());
            field = new Field(this, id);
            select(maps.cursor());
            menu.bind(this, this::options, this::back, this::backCommand);
            menu.switchHandler(this::checkpoint, this::prepareSwitch);
            Bukkit.getPluginManager().registerEvents(this, this);
            Bukkit.getOnlinePlayers().forEach(this::admit);
            Bukkit.getScheduler().runTaskTimer(this, this::tick, 1, 1);
            menu.available(true);
            getLogger().info("[草台杯] " + title + " 就绪：/" + id);
        } catch (Exception e) {
            fail(e);
        }
    }

    private void fail(Exception problem) {
        failed = true;
        getLogger().log(Level.SEVERE, "[草台杯] " + title + " 已停止，保留恢复记录。", problem);
        Bukkit.getPluginManager().disablePlugin(this);
    }

    private String checkpoint() {
        if (failed || !isEnabled()) return null;
        String phase = round != null ? "live:" : countdown > 0 ? "countdown:" : "waiting:";
        return phase + generation;
    }

    private boolean prepareSwitch() {
        if (failed) return false;
        finish("切换玩法，本局中止。");
        return true;
    }

    @Override public final void onDisable() {
        try {
            if (menu != null) menu.available(false);
        } catch (IOException error) {
            getLogger().log(Level.SEVERE, "[草台杯] 撤销就绪标记失败", error);
        }
        if (field == null) return;
        try {
            endGame();
        } finally {
            for (Player player : Bukkit.getOnlinePlayers()) restore(player);
            field.clearSkyline();
            world().removePluginChunkTickets(this);
        }
    }

    private void admit(Player player) {
        UUID uuid = player.getUniqueId();
        if (joined.contains(uuid)) return;
        try {
            store.restore(player);
            store.capture(player);
            joined.add(uuid);
            countdown = 0;
            if (round == null) {
                deck(player);
                tell(player, goal + "\n" + controls);
                refreshWaiting();
            } else if (round.rejoin(uuid, clock)) {
                spawn(player);
                var seat = round.seats.get(uuid);
                String status = objective == Objective.POINTS
                        ? "保留 " + seat.points + " 分" : "还剩 " + seat.lives + " 条命";
                tell(player, "已回到对局，" + status + "。");
            } else {
                deck(player);
                tell(player, practice() ? "有人正在练习，结束后可以一起玩。" : "本局已开始，可以先观战。");
            }
        } catch (Exception problem) {
            getLogger().log(Level.SEVERE, "[草台杯] 无法准备玩家，保留快照。", problem);
            player.kick(notice(GREEN, "状态准备失败，请联系管理员检查快照。"));
        }
    }

    private void restore(Player player) {
        UUID uuid = player.getUniqueId();
        if (!joined.remove(uuid)) return;
        try {
            store.restore(player);
        } catch (Exception problem) {
            getLogger().log(Level.SEVERE, "[草台杯] 恢复失败，快照已保留：" + uuid, problem);
        }
    }

    private void equip(Player player, Location location, boolean fighting) {
        player.closeInventory();
        player.leaveVehicle();
        if (!player.teleport(location)) throw new IllegalStateException("传送失败");
        player.setGameMode(GameMode.ADVENTURE);
        player.setAllowFlight(false);
        player.setCollidable(fighting);
        player.setVelocity(new Vector());
        player.setFallDistance(0);
        player.setFoodLevel(20);
        player.setFireTicks(0);
        player.getActivePotionEffects().forEach(e -> player.removePotionEffect(e.getType()));
        var inventory = player.getInventory();
        inventory.clear();
        if (fighting) {
            inventory.setItem(0, tool(wand, controls, AQUA));
        } else {
            if (round == null) {
                if (player.hasPermission("caotaicup.manage.match"))
                    inventory.setItem(6, tool(Material.COMPARATOR, "右键管理对局", RED));
                readyItem(player);
            }
            inventory.setItem(8, tool(Material.COMPASS, "右键打开玩家菜单", YELLOW));
        }
        inventory.setHeldItemSlot(fighting ? 0 : 8);
    }

    private void readyItem(Player player) {
        player.getInventory().setItem(7, ready.contains(player.getUniqueId())
                ? tool(Material.LIME_DYE, "已准备，右键取消", GREEN) : tool(Material.LIGHT_GRAY_DYE, "未准备，右键准备", GRAY));
    }

    private static ItemStack tool(Material type, String label, NamedTextColor color) {
        var stack = new ItemStack(type);
        stack.editMeta(meta -> meta.itemName(Component.text(label, color)));
        return stack;
    }

    protected Location gallery() { return field.deck(); }

    protected boolean onGallery(Location at) {
        Location center = gallery();
        return at.getY() >= center.getY() - 1 && at.distanceSquared(center) <= 65;
    }

    /** Only stages with more than one viewpoint offer a relocation button. */
    protected String galleryAction(Player player) { return null; }

    private void deck(Player player) { equip(player, gallery(), false); }

    private void spawn(Player player) {
        var lineup = new ArrayList<>(round.seats.keySet());
        int index = lineup.indexOf(player.getUniqueId());
        equip(player, spawnPoint(index, lineup.size()), true);
        round.seats.get(player.getUniqueId()).protect(elapsed());
    }

    @EventHandler public void join(PlayerJoinEvent event) { admit(event.getPlayer()); }

    @EventHandler public void quit(PlayerQuitEvent event) {
        Player player = event.getPlayer();
        UUID uuid = player.getUniqueId();
        if (!joined.contains(uuid)) return;
        withdraw(uuid, false);
        returning.remove(uuid);
        lastUse.remove(uuid);
        restore(player);
        if (round == null) refreshWaiting();
    }

    private void withdraw(UUID uuid, boolean voluntary) {
        countdown = 0;
        ready.remove(uuid);
        maps.leave(uuid);
        pausedAt.remove(uuid);
        if (round != null) {
            release(uuid);
            round.leave(uuid, voluntary, clock);
        }
    }

    private void backCommand(Player player) {
        UUID id = player.getUniqueId();
        if (!active(id) || practice()) {
            back(player);
            return;
        }
        if (returning.getOrDefault(id, -1) >= clock) {
            exit(player);
            return;
        }
        back(player);
        returning.put(id, clock + 100);
    }

    private void back(Player player) {
        UUID id = player.getUniqueId();
        returning.remove(id);
        if (!active(id) || practice()) {
            exit(player);
            return;
        }
        var page = new Page("确认退出本局？");
        page.button(21, Material.OAK_DOOR, "确认退赛并返回大厅", "exit");
        page.button(23, Material.ARROW, "取消，留在本局", "cancel");
        player.openInventory(page.view);
    }

    private void exit(Player player) {
        if (!menu.canTravel(player)) return;
        UUID uuid = player.getUniqueId();
        if (active(uuid)) {
            if (practice()) finish("练习结束。");
            else {
                withdraw(uuid, true);
                deck(player);
            }
        }
        if (ready.remove(uuid)) {
            countdown = 0;
            readyItem(player);
            refreshWaiting();
        }
        returning.remove(uuid);
        menu.travel(player, true);
    }

    private final class Page implements InventoryHolder {
        final Inventory view;
        final int created = generation;
        final Map<Integer, String> actions = new HashMap<>();

        Page(String name) {
            view = Bukkit.createInventory(this, 54, Component.text(title + "  " + name, DARK_AQUA));
        }

        @Override public Inventory getInventory() { return view; }

        void button(int slot, Material icon, String text, String action) {
            view.setItem(slot, MenuIcon.of(icon, Component.text(text, YELLOW)));
            actions.put(slot, action);
        }
    }

    private void options(Player player) {
        if (!joined.contains(player.getUniqueId()) || menu.switching()) return;
        var page = new Page("玩家菜单");
        page.button(24, Material.WRITTEN_BOOK, "玩法说明", "guide");
        if (round == null) {
            waitingPage(page, player);
        } else {
            if (practice() && active(player.getUniqueId())) {
                page.button(22, Material.TARGET, "结束练习，返回候场", "leave");
            } else if (!active(player.getUniqueId())) {
                String view = galleryAction(player);
                if (view != null) page.button(22, Material.SPYGLASS, view, "watch");
            }
            if (player.hasPermission("caotaicup.manage.match")) {
                page.button(51, Material.COMPARATOR, "管理菜单", "admin");
            }
        }
        page.button(49, Material.OAK_DOOR, "返回大厅", "lobby");
        player.openInventory(page.view);
    }

    private void waitingPage(Page page, Player player) {
        boolean prepared = ready.contains(player.getUniqueId());
        page.button(22, prepared ? Material.LIME_DYE : Material.LIGHT_GRAY_DYE,
                prepared ? "已准备，点击取消" : "未准备，点击准备", "ready");
        page.view.setItem(13, tool(Material.FILLED_MAP, "下一场：" + maps.option(maps.cursor()).title(), AQUA));
        var participation = tool(Material.PLAYER_HEAD, "已准备 " + ready.size() + "/" + joined.size(), AQUA);
        participation.editMeta(meta -> meta.lore(List.of(Component.text(menu.arcadeEnabled()
                ? "管理员开局时，所有候场玩家一起参赛。" : "全员准备后倒计时开局。", GRAY))));
        page.view.setItem(4, participation);
        page.actions.remove(20);
        page.view.clear(20);
        page.actions.remove(31);
        page.view.clear(31);
        if (joined.size() == 1) page.button(20, Material.TARGET, "单人练习", "practice");
        if (menu.arcadeEnabled() && player.hasPermission("caotaicup.manage.match")) {
            startButton(page, 31);
        }
    }

    private void startButton(Page page, int slot) {
        if (joined.size() >= 2 && joined.size() <= Round.CAPACITY) {
            page.button(slot, Material.GOLDEN_SWORD, "开始对局", "start");
        } else {
            page.actions.remove(slot);
            String reason = joined.size() < 2 ? "再来 1 人就能对战" : "最多 " + Round.CAPACITY + " 人参赛";
            page.view.setItem(slot, tool(Material.CLOCK, reason, GRAY));
        }
    }

    private void refreshWaiting() {
        for (Player player : Bukkit.getOnlinePlayers()) {
            if (!joined.contains(player.getUniqueId())
                    || !(player.getOpenInventory().getTopInventory().getHolder() instanceof Page page)) continue;
            if (page.created != generation) {
                // An aborted countdown invalidates old actions. Reopen the current screen, not an old confirmation.
                if (page.actions.containsValue("guide")) options(player);
                else if (page.actions.containsValue("map1")) management(player);
                else player.closeInventory();
            } else if (page.actions.containsValue("guide")) {
                waitingPage(page, player);
            } else if (page.actions.containsValue("map1")) {
                managementButton(page);
            } else if (countdown == 0 && page.actions.containsValue("stop")) {
                management(player);
            }
        }
    }

    private void managementButton(Page page) {
        if (round == null && countdown == 0) startButton(page, 22);
        else page.button(22, Material.REDSTONE_BLOCK, round == null ? "取消开局倒计时" : "中止本局", "confirm-stop");
    }

    private void management(Player player) {
        if (!player.hasPermission("caotaicup.manage.match")) {
            CaotaiCupCore.commonReply(player, "需要对局管理权限。");
            return;
        }
        var page = new Page("管理菜单");
        if (round == null) maps.display(page.view, page.actions, player.getUniqueId());
        managementButton(page);
        page.button(49, Material.ARROW, "返回", "back");
        player.openInventory(page.view);
    }

    private void confirmStop(Player player) {
        if (!player.hasPermission("caotaicup.manage.match")) return;
        var page = new Page(round == null ? "取消开局倒计时？" : "中止当前对局？");
        page.button(21, Material.REDSTONE_BLOCK,
                round == null ? "确认取消，全员重新准备" : "确认中止，全员返回候场", "stop");
        page.button(23, Material.ARROW, "取消，返回管理菜单", "admin");
        player.openInventory(page.view);
    }

    @Override public boolean onCommand(CommandSender sender, Command command, String label, String[] args) {
        String action = args.length == 1 ? args[0].toLowerCase(java.util.Locale.ROOT) : "";
        boolean manager = sender instanceof ConsoleCommandSender || sender.hasPermission("caotaicup.manage.match");
        if (action.equals("start") || action.equals("stop")) {
            if (!manager) CaotaiCupCore.commonReply(sender, "需要对局管理权限。");
            else if (action.equals("start")) start(sender, false);
            else if (round == null && countdown == 0) CaotaiCupCore.commonReply(sender, "当前没有对局。");
            else finish(round == null ? "管理员已取消倒计时，请重新准备。" : "管理员已中止对局，返回候场。");
            return true;
        }
        if (!(sender instanceof Player p) || !joined.contains(p.getUniqueId())) {
            tell(sender, "/" + id + " start | stop");
            return true;
        }
        if (menu.switching()) { CaotaiCupCore.commonReply(p, "正在切换玩法。"); return true; }
        switch (action) {
            case "practice" -> start(p, true);
            case "admin" -> management(p);
            case "ready" -> toggle(p);
            case "lobby" -> back(p);
            case "leave" -> {
                if (round != null && round.practice && active(p.getUniqueId())) finish("练习结束。");
                else back(p);
            }
            default -> options(p);
        }
        return true;
    }

    private void toggle(Player player) {
        if (round != null || menu.switching()) {
            CaotaiCupCore.commonReply(player, "本场结束后才能准备。");
            return;
        }
        UUID uuid = player.getUniqueId();
        if (!ready.add(uuid)) ready.remove(uuid);
        countdown = 0;
        readyItem(player);
        refreshWaiting();
        CaotaiCupCore.commonReply(player, ready.contains(uuid) ? "已准备。" : "已取消准备。");
    }

    private void start(CommandSender sender, boolean training) {
        if (round != null || menu.switching() || failed) { CaotaiCupCore.commonReply(sender, "对局正在进行或切换。"); return; }
        if (training && joined.size() != 1) { CaotaiCupCore.commonReply(sender, "单人练习仅限一个人在线。"); return; }
        if (!training && (joined.size() < 2 || joined.size() > Round.CAPACITY)) {
            CaotaiCupCore.commonReply(sender, "需要 2～10 人，当前 " + joined.size() + " 人。");
            return;
        }
        try {
            countdown = 0;
            generation++;
            ready.clear();
            int map = maps.take(joined);
            select(map);
            round = new Round(new ArrayList<>(joined), training, objective);
            for (Player player : fighters()) spawn(player);
            startGame();
            broadcast(maps.introduction(map) + "\n" + (training
                    ? "练习中按 Esc 打开游戏菜单，可以随时返回候场。" : goal));
        } catch (Exception e) { fail(e); }
    }

    private void finish(String message) {
        generation++;
        countdown = 0;
        returning.clear();
        pausedAt.clear();
        ready.clear();
        if (round == null) {
            for (Player player : Bukkit.getOnlinePlayers()) {
                if (joined.contains(player.getUniqueId())) readyItem(player);
            }
            refreshWaiting();
        } else {
            round = null;
            endGame();
            select(maps.cursor());
            for (Player player : Bukkit.getOnlinePlayers()) {
                if (joined.contains(player.getUniqueId())) deck(player);
            }
        }
        Bukkit.broadcast(ChatIcon.CUP.line(RED, message));
    }

    private void tick() {
        try {
            clock++;
            if (menu.switching()) return;
            if (round == null) {
                if (!menu.arcadeEnabled() && joined.size() >= 2 && joined.size() <= Round.CAPACITY && ready.containsAll(joined)) {
                    if (countdown == 0) {
                        countdown = 100;
                        refreshWaiting();
                    }
                    if (--countdown == 0) start(Bukkit.getConsoleSender(), false);
                } else countdown = 0;
            } else play();
            if (clock % 5 == 0) showStatus();
        } catch (Exception e) { fail(e); }
    }

    private void play() {
        switch (round.phase(clock)) {
            case CANCELLED -> { finish("场内无人，本局中止。"); return; }
            case WAITING -> {
                for (Player player : fighters()) {
                    Location fixed = pausedAt.computeIfAbsent(player.getUniqueId(), id -> player.getLocation());
                    player.setVelocity(new Vector());
                    if (player.getLocation().distanceSquared(fixed) > .0001) player.teleport(fixed);
                    player.setFallDistance(0);
                }
                return;
            }
            case FINISHED -> {
                List<Player> winners = new ArrayList<>();
                if (!practice()) {
                    if (objective == Objective.RESCUE) winners.addAll(fighters());
                    else {
                        UUID winner = round.winner();
                        if (winner != null && active(winner) && Bukkit.getPlayer(winner) != null) {
                            winners.add(Bukkit.getPlayer(winner));
                        }
                    }
                }
                finish(result());
                for (Player winner : winners) effects.personal(winner, Effect.VICTORY);
                return;
            }
            case PLAYING -> pausedAt.clear();
        }
        round.elapsed++;
        if (shrinking() && !practice() && elapsed() >= 1740 && elapsed() < 2940 && elapsed() % 200 == 140)
            broadcast("3 秒后边缘收缩，向场内移动。");
        if (shrinking() && !practice() && elapsed() >= 1800 && elapsed() < Round.LIMIT && elapsed() % 200 == 0) {
            field.shrink();
            broadcast("场地边缘已收缩一格。");
        }
        update();
        for (Player p : fighters()) {
            if (!outside(p)) continue;
            UUID uuid = p.getUniqueId();
            UUID credit = round.fall(uuid);
            release(uuid);
            int left = round.seats.get(uuid).lives;
            if (practice()) tell(p, "回到起点，继续练习。");
            else if (objective == Objective.RESCUE) broadcast(name(uuid)
                    + (left > 0 ? " 遇险，还剩 " + left + " 条命。" : " 已出局。"));
            else if (objective == Objective.POINTS) tell(p, "已回到起点。");
            else broadcast((credit == null ? name(uuid) + " 跌出场地" : name(credit) + " 击落了 " + name(uuid))
                    + (left > 0 ? "，还剩 " + left + " 条命。" : "，已淘汰。"));
            if (left > 0) spawn(p); else deck(p);
            effects.personal(p, Effect.DEATH);
            if (practice() || objective != Objective.LIVES || credit == null || credit.equals(uuid) || !joined.contains(credit)) continue;
            Player striker = Bukkit.getPlayer(credit);
            if (striker != null) {
                effects.personal(striker, left > 0 ? Effect.KILL : Effect.FINAL);
                effects.chime(striker, effects.style(striker, Effect.SOUND));
            }
        }
    }

    private String result() {
        if (practice()) return "练习结束。";
        if (objective == Objective.RESCUE) {
            var survivors = fighters().stream().map(Player::getName).toList();
            return survivors.isEmpty() ? "无人等到救援。" : "救援到达！获救者：" + String.join("、", survivors);
        }
        UUID winner = round.winner();
        if (objective == Objective.POINTS && winner != null)
            return name(winner) + " 以 " + round.seats.get(winner).points + " 分获胜。";
        return winner == null ? "本局平局。" : "本局获胜：" + name(winner);
    }

    private static String name(UUID uuid) {
        var player = Bukkit.getPlayer(uuid);
        return player == null ? "离场玩家" : player.getName();
    }

    private void showStatus() {
        for (UUID uuid : joined) {
            var player = Bukkit.getPlayer(uuid);
            if (player == null) continue;
            String text;
            if (!active(uuid)) {
                Location pos = player.getLocation();
                if (pos.getWorld() != world() || !onGallery(pos)) deck(player);
                if (round != null) {
                    String view = galleryAction(player);
                    text = (practice() ? "练习中" : "本局剩余") + " " + ((Round.LIMIT - elapsed() + 19) / 20)
                            + " 秒  " + (view == null ? "下一局可加入" : "右键指南针" + view);
                }
                else if (countdown > 0) text = "距离开局 " + ((countdown + 19) / 20) + " 秒";
                else if (joined.size() > 1) text = "已准备 " + ready.size() + "/" + joined.size();
                else continue;
            } else if (player.getWorld() != world()) {
                spawn(player);
                continue;
            } else if (round.phase(clock) == Round.Phase.WAITING) {
                text = "等待对手，对局暂停";
            } else {
                var seat = round.seats.get(uuid);
                String action = player.getInventory().getHeldItemSlot() == 0 ? status(player) : "拿起技能道具";
                String progress = switch (objective) {
                    case POINTS -> seat.points + " 分";
                    case RESCUE -> "剩 " + seat.lives + " 命，救援还需";
                    case LIVES -> "剩 " + seat.lives + " 命  击落 " + seat.knockouts;
                };
                text = (practice() ? (objective == Objective.POINTS ? "练习  " + progress : "练习") : progress)
                        + "    " + ((Round.LIMIT - elapsed() + 19) / 20) + " 秒    " + action
                        + (!practice() && elapsed() < seat.immuneUntil ? "  保护中" : "");
            }
            player.sendActionBar(Component.text(text, AQUA));
        }
    }

    private void activate(Player player, boolean left) {
        UUID uuid = player.getUniqueId();
        if (!joined.contains(uuid) || menu.switching() || failed) return;
        int slot = player.getInventory().getHeldItemSlot();
        if (!active(uuid) && left) return;
        int delay = round == null && slot == 7 ? 6 : 2;
        if (lastUse.getOrDefault(uuid, -10) + delay > clock) return;
        lastUse.put(uuid, clock);
        if (!active(uuid)) {
            if (slot == 8) options(player);
            else if (round == null && slot == 7) toggle(player);
            else if (slot == 6 && player.getInventory().getItemInMainHand().getType() == Material.COMPARATOR)
                management(player);
        } else if (slot == 0 && round.phase(clock) == Round.Phase.PLAYING) use(player, left);
    }

    @EventHandler public void interact(PlayerInteractEvent event) {
        if (!joined.contains(event.getPlayer().getUniqueId())) return;
        event.setCancelled(true);
        if (event.getHand() == EquipmentSlot.HAND && (event.getAction().isLeftClick() || event.getAction().isRightClick()))
            activate(event.getPlayer(), event.getAction().isLeftClick());
    }

    @EventHandler public void target(PlayerInteractEntityEvent event) {
        if (!joined.contains(event.getPlayer().getUniqueId())) return;
        event.setCancelled(true);
        if (event.getHand() == EquipmentSlot.HAND) activate(event.getPlayer(), false);
    }

    @EventHandler public void damage(EntityDamageEvent event) {
        if (event.getEntity() instanceof Player victim && joined.contains(victim.getUniqueId())) {
            event.setCancelled(true);
            if (event instanceof EntityDamageByEntityEvent hit && hit.getDamager() instanceof Player player)
                activate(player, true);
        }
    }

    @EventHandler public void hunger(FoodLevelChangeEvent e) {
        if (joined.contains(e.getEntity().getUniqueId())) e.setCancelled(true);
    }
    @EventHandler public void pickup(EntityPickupItemEvent e) {
        if (joined.contains(e.getEntity().getUniqueId())) e.setCancelled(true);
    }
    @EventHandler public void swap(PlayerSwapHandItemsEvent e) {
        if (joined.contains(e.getPlayer().getUniqueId())) e.setCancelled(true);
    }
    @EventHandler public void drop(PlayerDropItemEvent e) {
        if (joined.contains(e.getPlayer().getUniqueId())) e.setCancelled(true);
    }
    @EventHandler public void click(InventoryClickEvent e) {
        if (!(e.getWhoClicked() instanceof Player p) || !joined.contains(p.getUniqueId())) return;
        e.setCancelled(true);
        if (!(e.getView().getTopInventory().getHolder() instanceof Page page)) return;
        int slot = e.getRawSlot();
        String action = page.actions.get(slot);
        if (action == null || e.getClick() != org.bukkit.event.inventory.ClickType.LEFT
                && !(action.equals("guide") && e.getClick() == org.bukkit.event.inventory.ClickType.RIGHT)) return;
        Bukkit.getScheduler().runTask(this, () -> {
            if (!p.isOnline() || p.getOpenInventory().getTopInventory().getHolder() != page
                    || !action.equals(page.actions.get(slot))) return;
            p.closeInventory();
            if (page.created != generation || !joined.contains(p.getUniqueId()) || menu.switching()) return;
            if (action.equals("cancel")) returning.remove(p.getUniqueId());
            else if (action.equals("exit")) exit(p);
            else if (action.equals("confirm-stop")) confirmStop(p);
            else if (action.equals("watch")) {
                if (round != null && !active(p.getUniqueId()) && galleryAction(p) != null) deck(p);
            }
            else if (action.equals("ready")) {
                toggle(p);
                options(p);
            } else if (action.equals("guide")) p.openBook(guide);
            else if (action.equals("back")) options(p);
            else if (action.startsWith("map")) {
                if (round != null || !p.hasPermission("caotaicup.manage.match")) return;
                maps.vote(p, action, true);
                refreshWaiting();
                management(p);
            } else p.performCommand(id + " " + action);
        });
    }
    @EventHandler public void close(org.bukkit.event.inventory.InventoryCloseEvent event) {
        if (event.getInventory().getHolder() instanceof Page page && page.actions.containsKey(21)) {
            returning.remove(event.getPlayer().getUniqueId());
        }
    }

    @EventHandler public void drag(InventoryDragEvent e) {
        if (joined.contains(e.getWhoClicked().getUniqueId())) e.setCancelled(true);
    }
}
