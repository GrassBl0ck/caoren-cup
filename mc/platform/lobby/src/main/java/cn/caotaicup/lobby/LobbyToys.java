package cn.caotaicup.lobby;

import cn.caotaicup.core.CaotaiCupCore;
import io.papermc.paper.event.player.PlayerArmSwingEvent;
import java.time.Duration;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.ThreadLocalRandom;
import java.util.function.Consumer;
import java.util.function.Predicate;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.TextDecoration;
import net.kyori.adventure.title.Title;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.inventory.ClickType;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryCloseEvent;
import org.bukkit.event.player.PlayerTeleportEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.inventory.ItemStack;

import static cn.caotaicup.lobby.HandGame.Hand;
import static cn.caotaicup.lobby.ToyFlight.Kind;
import static net.kyori.adventure.text.format.NamedTextColor.*;

final class LobbyToys implements Listener {
    interface Toy {
        boolean advance();
        void swing();
        default void close() {}
    }

    private final CaotaiCupLobby plugin;
    private final CaotaiCupCore core;
    private final Predicate<Player> available;
    private final Map<UUID, Toy> flights = new HashMap<>();
    private final Map<UUID, HandGame> games = new HashMap<>();
    private final Map<UUID, Long> inviteAfter = new HashMap<>();
    private final Map<UUID, Long> useAfter = new HashMap<>();
    private long tick;

    LobbyToys(CaotaiCupLobby plugin, CaotaiCupCore core, Predicate<Player> available) {
        this.plugin = plugin;
        this.core = core;
        this.available = available;
        Bukkit.getPluginManager().registerEvents(this, plugin);
        Bukkit.getScheduler().runTaskTimer(plugin, this::advance, 1, 1);
        core.lobbyToys(this::open);
    }

    private static final class Page implements InventoryHolder {
        final Inventory inventory;
        final Map<Integer, Consumer<Player>> actions = new HashMap<>();
        final HandGame game;

        Page(String title, HandGame game) {
            inventory = Bukkit.createInventory(this, 54, Component.text(title));
            this.game = game;
        }

        @Override public Inventory getInventory() { return inventory; }

        void button(int slot, Material type, String title, String hint, Consumer<Player> action) {
            var item = new ItemStack(type);
            item.editMeta(meta -> {
                meta.itemName(Component.text(title, AQUA));
                if (!hint.isEmpty()) meta.lore(java.util.List.of(Component.text(hint, GRAY)
                        .decoration(TextDecoration.ITALIC, false)));
            });
            inventory.setItem(slot, item);
            if (action != null) actions.put(slot, action);
        }
    }

    private boolean ready(Player player) {
        return player != null && player.isOnline() && !player.isDead() && available.test(player);
    }

    private void open(Player player) {
        if (!ready(player)) {
            CaotaiCupCore.commonReply(player, "请先离开挑战区，或用指南针返回主大厅。");
            return;
        }
        HandGame game = games.get(player.getUniqueId());
        if (game != null) {
            showHand(player, game);
            return;
        }
        var page = new Page("大厅玩具", null);
        page.button(19, Material.FIREWORK_ROCKET, "纸屑礼炮", "朝你看的方向打出一团彩纸", p -> launch(p, Kind.CONFETTI));
        page.button(21, Material.LIGHT_BLUE_STAINED_GLASS, "戳泡泡", "六秒内对准五个泡泡按左键，潜行取消", p -> launch(p, Kind.BUBBLES));
        page.button(23, Material.ELYTRA, "乘风滑翔", "转头控制方向，潜行提前落下", p -> launch(p, Kind.GLIDE));
        page.button(25, Material.SHEARS, "邀请朋友猜拳", "选择 24 格内的朋友，等对方同意", p -> guests(p, 0));
        page.button(29, Material.MINECART, "追星遥控车", "看向地面开车，左键加速，潜行收车", p -> model(p, ModelToy.Kind.RACER));
        page.button(31, Material.ARMOR_STAND, "单人猜拳", "和随机出拳的木头人过一招", this::practice);
        page.button(33, Material.BONE, "飞狗橘子", "左键扔骨头，潜行送它回家", p -> model(p, ModelToy.Kind.PUPPY));
        page.button(49, Material.ARROW, "返回个人设置", "", core::settings);
        player.openInventory(page.inventory);
    }

    private boolean canLaunch(Player player, boolean needsVisuals) {
        UUID id = player.getUniqueId();
        if (flights.containsKey(id)) {
            CaotaiCupCore.commonReply(player, "请等上一件玩具结束，或按潜行取消");
            return false;
        }
        if (tick < useAfter.getOrDefault(id, 0L)) {
            CaotaiCupCore.commonReply(player, "稍等一下再玩");
            return false;
        }
        if (needsVisuals && core.visuals(player) == 0) {
            CaotaiCupCore.commonReply(player, "先在个人设置中打开视觉效果");
            return false;
        }
        core.effects().endPreview(player);
        return true;
    }

    private void model(Player player, ModelToy.Kind kind) {
        if (!canLaunch(player, true)) return;
        var toy = new ModelToy(plugin, core, player, kind);
        boolean started = false;
        try {
            started = toy.spawn();
        } finally {
            if (!started) toy.close();
        }
        if (!started) {
            CaotaiCupCore.commonReply(player, "这里太挤了，换块空地再试");
            return;
        }
        flights.put(player.getUniqueId(), toy);
        useAfter.put(player.getUniqueId(), tick + 36);
    }

    private void launch(Player player, Kind kind) {
        if (!canLaunch(player, kind != Kind.GLIDE)) return;
        UUID id = player.getUniqueId();
        if (kind == Kind.GLIDE && (!player.isOnGround() || player.isFlying() || player.isInsideVehicle()
                || player.isInWater() || player.collidesAt(player.getLocation().add(0, .75, 0)))) {
            CaotaiCupCore.commonReply(player, "找一块头顶有空间的平地再起飞");
            return;
        }
        flights.put(id, new ToyFlight(core, player, kind));
        useAfter.put(id, tick + 36);
    }

    private void practice(Player player) {
        var opponent = Hand.values()[ThreadLocalRandom.current().nextInt(Hand.values().length)];
        HandGame game = HandGame.practice(player.getUniqueId(), opponent, tick);
        games.put(player.getUniqueId(), game);
        showHand(player, game);
    }

    private boolean near(Player host, Player guest) {
        return host != guest && ready(guest) && guest.getWorld() == host.getWorld()
                && host.canSee(guest) && guest.canSee(host) && !guest.isInvisible()
                && guest.getLocation().distanceSquared(host.getLocation()) <= 24 * 24;
    }

    private void guests(Player player, int requested) {
        var targets = player.getWorld().getNearbyPlayers(player.getLocation(), 24).stream()
                .filter(other -> near(player, other) && !games.containsKey(other.getUniqueId()))
                .sorted(Comparator.comparing(Player::getName, String.CASE_INSENSITIVE_ORDER)).toList();
        int pages = Math.max(1, Math.ceilDiv(targets.size(), 45));
        int index = Math.clamp(requested, 0, pages - 1);
        String suffix = pages == 1 ? "" : " " + (index + 1) + "/" + pages;
        var page = new Page("邀请附近的朋友" + suffix, null);
        int slot = 0;
        for (Player other : targets.subList(index * 45, Math.min(targets.size(), (index + 1) * 45))) {
            UUID id = other.getUniqueId();
            page.button(slot++, Material.PLAYER_HEAD, other.getName(), "邀请猜拳", p -> invite(p, id));
        }
        if (targets.isEmpty()) {
            page.button(20, Material.CLOCK, "附近暂无空闲玩家", "点击重新查找 24 格内的朋友", p -> guests(p, 0));
            page.button(24, Material.ARMOR_STAND, "单人猜拳", "和木头人过一招", this::practice);
        }
        if (index > 0) page.button(45, Material.ARROW, "上一页", "", p -> guests(p, index - 1));
        if (index + 1 < pages) page.button(53, Material.ARROW, "下一页", "", p -> guests(p, index + 1));
        page.button(49, Material.ARROW, "返回大厅玩具", "", this::open);
        player.openInventory(page.inventory);
    }

    private void invite(Player player, UUID target) {
        UUID id = player.getUniqueId();
        Player guest = Bukkit.getPlayer(target);
        if (!near(player, guest) || games.containsKey(target)) {
            CaotaiCupCore.commonReply(player, "对方不在附近或正在游戏");
            guests(player, 0);
            return;
        }
        if (tick < inviteAfter.getOrDefault(id, 0L)) {
            CaotaiCupCore.commonReply(player, "刚发过邀请，请稍后再试");
            return;
        }
        HandGame game = new HandGame(id, target, tick);
        games.put(id, game);
        games.put(target, game);
        inviteAfter.put(id, tick + 160);
        showHand(player, game);
        CaotaiCupCore.commonReply(guest, player.getName() + " 邀你猜拳\n15 秒内右键绿宝石，点大厅玩具回应");
    }

    private void showHand(Player player, HandGame game) {
        UUID id = player.getUniqueId();
        if (games.get(id) != game || game.expired(tick)) return;
        var page = new Page("石头剪刀布", game);
        countdown(page);
        if (!game.accepted()) {
            if (id.equals(game.host)) {
                page.button(22, Material.PLAYER_HEAD, "等待对方回应", "", null);
            } else {
                Player host = Bukkit.getPlayer(game.host);
                if (!near(player, host)) {
                    cancel(game, "邀请已失效");
                    return;
                }
                page.button(20, Material.LIME_DYE, "接受 " + host.getName() + " 的邀请", "", p -> accept(game, p));
                page.button(24, Material.RED_DYE, "拒绝", "", p -> cancel(game, "猜拳邀请已被拒绝"));
            }
        } else if (game.own(id) != null) {
            var hand = game.own(id);
            var icon = switch (hand) {
                case ROCK -> Material.STONE;
                case SHEARS -> Material.SHEARS;
                case PAPER -> Material.PAPER;
            };
            page.button(22, icon, "你出了" + hand.name, "等对方出拳后揭晓", null);
        } else {
            page.button(20, Material.STONE, "石头", "赢剪刀", p -> choose(game, p, Hand.ROCK));
            page.button(22, Material.SHEARS, "剪刀", "赢布", p -> choose(game, p, Hand.SHEARS));
            page.button(24, Material.PAPER, "布", "赢石头", p -> choose(game, p, Hand.PAPER));
        }
        page.button(49, Material.ARROW, "退出猜拳", "", p -> {
            cancel(game, "猜拳已取消");
            open(p);
        });
        player.openInventory(page.inventory);
    }

    private void countdown(Page page) {
        int seconds = page.game.secondsLeft(tick);
        var current = page.inventory.getItem(4);
        if (seconds < 1 || current != null && current.getAmount() == seconds) return;
        var clock = new ItemStack(Material.CLOCK, seconds);
        clock.editMeta(meta -> meta.itemName(Component.text("还剩 " + seconds + " 秒", AQUA)));
        page.inventory.setItem(4, clock);
    }

    private void refreshClock(Player player, HandGame game) {
        if (player != null && player.getOpenInventory().getTopInventory().getHolder() instanceof Page page
                && page.game == game) countdown(page);
    }

    private static boolean viewing(Player player, HandGame game) {
        return player != null && player.getOpenInventory().getTopInventory().getHolder() instanceof Page page
                && page.game == game;
    }

    private void accept(HandGame game, Player player) {
        Player host = Bukkit.getPlayer(game.host);
        if (!near(player, host) || !game.accept(player.getUniqueId(), tick)) {
            cancel(game, "邀请已失效");
            return;
        }
        showHand(player, game);
        // A friend who closed the menu should never have another screen forced open.
        if (viewing(host, game)) showHand(host, game);
        else CaotaiCupCore.commonReply(host, "邀请已接受，打开大厅玩具出拳");
    }

    private void choose(HandGame game, Player player, Hand hand) {
        if (!game.choose(player.getUniqueId(), hand, tick)) return;
        if (!game.finished()) {
            showHand(player, game);
            return;
        }
        remove(game);
        reveal(Bukkit.getPlayer(game.host), game);
        if (game.guest != null) reveal(Bukkit.getPlayer(game.guest), game);
    }

    private void reveal(Player player, HandGame game) {
        if (!ready(player)) return;
        if (viewing(player, game)) player.closeInventory();
        var mine = game.own(player.getUniqueId());
        var theirs = game.opponent(player.getUniqueId());
        int score = mine.versus(theirs);
        String title = score == 0 ? "平手" : score > 0 ? "你赢了！" : "惜败";
        String opponent = game.guest == null ? "木头人" : "对方";
        player.showTitle(Title.title(Component.text(title, score > 0 ? GOLD : AQUA),
                Component.text("你出" + mine.name + "，" + opponent + "出" + theirs.name, WHITE),
                Title.Times.times(Duration.ofMillis(70), Duration.ofMillis(1450), Duration.ofMillis(250))));
        if (score > 0 && core.celebrations(player)) {
            core.effects().personal(player, cn.caotaicup.core.Effect.KILL);
        }
        core.cue(player);
    }

    private void remove(HandGame game) {
        games.remove(game.host, game);
        if (game.guest != null) games.remove(game.guest, game);
    }

    private void cancel(HandGame game, String message) {
        remove(game);
        var players = game.guest == null ? java.util.List.of(game.host) : java.util.List.of(game.host, game.guest);
        for (UUID id : players) {
            Player player = Bukkit.getPlayer(id);
            if (viewing(player, game)) player.closeInventory();
            if (!ready(player)) continue;
            if (game.guest != null) CaotaiCupCore.commonReply(player, message);
            else if (game.expired(tick)) player.sendActionBar(Component.text(message, YELLOW));
        }
    }

    @EventHandler public void closed(InventoryCloseEvent event) {
        if (event.getReason() != InventoryCloseEvent.Reason.PLAYER
                || !(event.getPlayer() instanceof Player player)
                || !(event.getInventory().getHolder() instanceof Page page) || page.game == null) return;
        if (games.get(player.getUniqueId()) == page.game && !page.game.expired(tick)) {
            player.sendActionBar(Component.text("右键绿宝石，点大厅玩具继续猜拳", AQUA));
        }
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player) || event.getClick() != ClickType.LEFT) return;
        var action = page.actions.get(event.getRawSlot());
        if (action == null) return;
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (!ready(player) || player.getOpenInventory().getTopInventory() != page.inventory) return;
            player.closeInventory();
            if (games.get(player.getUniqueId()) != page.game) open(player);
            else action.accept(player);
        });
    }

    @EventHandler(priority = EventPriority.MONITOR)
    public void swing(PlayerArmSwingEvent event) {
        if (event.getHand() != EquipmentSlot.HAND) return;
        var player = event.getPlayer();
        var toy = flights.get(player.getUniqueId());
        if (toy != null && ready(player)) toy.swing();
    }

    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void moved(PlayerTeleportEvent event) {
        leave(event.getPlayer());
    }

    private void advance() {
        if (!Bukkit.getServerTickManager().isRunningNormally()) return;
        tick++;
        flights.entrySet().removeIf(entry -> {
            var toy = entry.getValue();
            try {
                if (ready(Bukkit.getPlayer(entry.getKey())) && toy.advance()) return false;
            } catch (RuntimeException error) {
                plugin.getLogger().log(java.util.logging.Level.WARNING, "[草台杯] 大厅玩具已收起", error);
            }
            toy.close();
            return true;
        });
        if (games.isEmpty()) return;
        for (var game : new HashSet<>(games.values())) {
            Player host = Bukkit.getPlayer(game.host);
            Player guest = game.guest == null ? null : Bukkit.getPlayer(game.guest);
            if (game.expired(tick)) cancel(game, "猜拳超时");
            else if (!ready(host) || game.guest != null && !ready(guest)) {
                cancel(game, "猜拳已取消");
            } else {
                refreshClock(host, game);
                refreshClock(guest, game);
            }
        }
    }

    void leave(Player player) {
        UUID id = player.getUniqueId();
        Toy toy = flights.remove(id);
        if (toy != null) toy.close();
        inviteAfter.remove(id);
        useAfter.remove(id);
        var game = games.get(id);
        if (game != null) cancel(game, "猜拳已取消");
    }

    void close() {
        core.lobbyToys(null);
        games.clear();
        flights.values().forEach(Toy::close);
        flights.clear();
        inviteAfter.clear();
        useAfter.clear();
    }
}
