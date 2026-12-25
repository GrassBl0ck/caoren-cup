package cn.caotaicup.lobby;

import static cn.caotaicup.lobby.LobbyChallenge.*;
import static net.kyori.adventure.text.format.NamedTextColor.GREEN;

import cn.caotaicup.core.CaotaiCupCore;
import io.papermc.paper.event.player.PlayerArmSwingEvent;
import java.util.HashMap;
import java.util.Locale;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.ThreadLocalRandom;
import java.util.concurrent.TimeUnit;
import net.kyori.adventure.text.Component;
import org.bukkit.Bukkit;
import org.bukkit.FluidCollisionMode;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.NamespacedKey;
import org.bukkit.World;
import org.bukkit.block.Block;
import org.bukkit.block.data.BlockData;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.entity.PlayerDeathEvent;
import org.bukkit.event.player.PlayerMoveEvent;
import org.bukkit.event.player.PlayerTeleportEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.persistence.PersistentDataType;
import org.bukkit.util.Vector;

/** Local to the persistent lobby; never places blocks, spawns projectiles or gives out items. */
final class LobbyActivities implements Listener {
    enum Destination {
        RUN(START, 180), PAD_ENTRY(new Point(565, 133, -306), 180), RANGE(LINE, 0);

        final Point floor;
        final float yaw;

        Destination(Point floor, float yaw) {
            this.floor = floor;
            this.yaw = yaw;
        }
    }

    private static final class Visitor {
        final LobbyChallenge game = new LobbyChallenge(ThreadLocalRandom.current());
        final Map<Point, Material> visible = new HashMap<>();
        boolean moving;
    }

    private final Map<UUID, Visitor> visitors = new HashMap<>();
    private final World world;
    private final CaotaiCupCore core;
    private final NamespacedKey runBest;
    private final NamespacedKey shotBest;
    private final Map<Material, BlockData> colours = new HashMap<>();
    private int ticks;

    LobbyActivities(CaotaiCupLobby plugin, CaotaiCupCore core, World world) {
        this.world = world;
        this.core = core;
        runBest = new NamespacedKey(plugin, "parkour_ms");
        shotBest = new NamespacedKey(plugin, "range_hits");
        check(START, Material.GRASS_BLOCK);
        check(PAD, Material.BIRCH_PLANKS);
        check(Destination.PAD_ENTRY.floor, Material.SAND);
        check(LANDING, Material.REDSTONE_LAMP);
        check(LINE, Material.BIRCH_PLANKS);
        for (Point island : ISLANDS) check(island, Material.REDSTONE_LAMP);
        for (Point target : TARGETS) {
            if (block(target).getType() != Material.BIRCH_PLANKS) throw new IllegalStateException("靶墙不符 " + target);
        }
        Bukkit.getPluginManager().registerEvents(this, plugin);
        Bukkit.getScheduler().runTaskTimer(plugin, this::tick, 1, 1);
    }

    private Block block(Point point) {
        return world.getBlockAt(point.x(), point.y(), point.z());
    }

    private boolean safe(Point point) {
        Block base = block(point);
        return base.getType().isSolid() && base.getRelative(0, 1, 0).isPassable()
                && base.getRelative(0, 2, 0).isPassable();
    }

    private void check(Point point, Material expected) {
        world.getChunkAt(point.x() >> 4, point.z() >> 4);
        if (block(point).getType() != expected || !safe(point)) {
            throw new IllegalStateException("大厅娱乐点位与模板不符 " + point);
        }
    }

    private static long now() {
        return TimeUnit.NANOSECONDS.toMillis(System.nanoTime());
    }

    void join(Player player) {
        visitors.put(player.getUniqueId(), new Visitor());
        tell(player, "大厅娱乐：向北走有弹射板和跑酷，南面可打靶。也可以用指南针前往。");
    }

    void leave(Player player) {
        Visitor visitor = visitors.remove(player.getUniqueId());
        if (visitor != null) clear(player, visitor);
    }

    private void clear(Player player, Visitor visitor) {
        boolean launching = visitor.game.phase() == Phase.LAUNCH;
        long time = now();
        if (visitor.game.leave(time) == Event.TIME_UP) handle(player, visitor, Event.TIME_UP, time);
        if (player.getWorld() == world) {
            if (launching) player.setVelocity(new Vector());
            if (player.isOnline()) {
                for (Point point : visitor.visible.keySet()) restoreBlock(player, point);
                player.sendActionBar(Component.empty());
            }
        }
        visitor.visible.clear();
    }

    // Observe the first accepted exit, even if the next scheduled tick falls after the deadline.
    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void rangeExit(PlayerMoveEvent event) {
        if (event instanceof PlayerTeleportEvent || !event.hasChangedPosition()) return;
        Player player = event.getPlayer();
        Visitor visitor = visitors.get(player.getUniqueId());
        if (visitor == null || visitor.game.phase() != Phase.SHOOT) return;
        Location to = event.getTo();
        if (inRange(to.getX(), to.getY(), to.getZ())) return;
        long time = now();
        handle(player, visitor, visitor.game.leave(time), time);
        update(player, visitor, time, false);
    }

    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void teleport(PlayerTeleportEvent event) {
        Visitor visitor = visitors.get(event.getPlayer().getUniqueId());
        if (visitor != null && !visitor.moving) clear(event.getPlayer(), visitor);
    }

    @EventHandler public void death(PlayerDeathEvent event) {
        var player = event.getEntity();
        Visitor visitor = visitors.get(player.getUniqueId());
        if (visitor != null) clear(player, visitor);
    }

    void visit(Player player, Destination destination) {
        Visitor visitor = visitors.get(player.getUniqueId());
        if (visitor == null || player.getWorld() != world) return;
        clear(player, visitor);
        if (!move(player, visitor, destination.floor, destination.yaw)) return;
        switch (destination) {
            case RUN -> tell(player, "踩亮每座浮岛中央的标记，跌落回上一站，计时不停。");
            case PAD_ENTRY -> tell(player, "向前踩绿色弹射板，飞往跑酷入口。");
            case RANGE -> tell(player, "切到空手，左键射击亮靶。第一击开始计时，离开靶位取消。");
        }
    }

    private boolean move(Player player, Visitor visitor, Point floor, float yaw) {
        visitor.moving = true;
        try {
            var feet = new Location(world, floor.x() + .5, floor.y() + 1, floor.z() + .5, yaw, 0);
            if (safe(floor) && player.teleport(feet)) {
                player.setVelocity(new Vector());
                player.setFallDistance(0);
                return true;
            }
            clear(player, visitor);
            tell(player, "暂时无法到达安全落点，请用 Esc 返回大厅。");
            return false;
        } finally {
            visitor.moving = false;
        }
    }

    private void tick() {
        ticks++;
        long time = now();
        for (var entry : visitors.entrySet()) {
            Player player = Bukkit.getPlayer(entry.getKey());
            if (player == null || player.getWorld() != world || player.isDead()) continue;
            Visitor visitor = entry.getValue();
            var pos = player.getLocation();
            boolean onFoot = !player.isFlying() && !player.isGliding() && !player.isInsideVehicle();
            var result = visitor.game.step(pos.getX(), pos.getY(), pos.getZ(), onFoot, time);
            if (result != Event.NONE) handle(player, visitor, result, time);
            if (result != Event.NONE || ticks % 5 == 0) {
                update(player, visitor, time, ticks % 40 == 0);
            }
        }
    }

    private void handle(Player player, Visitor visitor, Event event, long time) {
        var game = visitor.game;
        switch (event) {
            case LAUNCH -> {
                player.setVelocity(new Vector(0, .85, -1.65));
                core.cue(player);
            }
            case LAND -> move(player, visitor, LANDING, 180);
            case START -> tell(player, "计时开始！按顺序踩浮岛中央的金色标记。");
            case FALL -> {
                Point from = game.checkpoint();
                Point to = game.next();
                float yaw = (float) Math.toDegrees(Math.atan2(from.x() - to.x(), to.z() - from.z()));
                if (move(player, visitor, from, yaw)) tell(player, "已回到检查点，继续计时。");
            }
            case CHECKPOINT, READY -> core.cue(player);
            case FINISH -> finish(player, runBest, game.elapsed(time));
            case TIME_UP -> finish(player, shotBest, game.hits());
            case CANCEL -> tell(player, "已离开挑战区域，本次挑战取消。");
            case NONE -> { }
        }
    }

    private static String seconds(long ms) {
        return String.format(Locale.ROOT, "%.2f 秒", ms / 1000.0);
    }

    String best(Player player, boolean parkour) {
        var data = player.getPersistentDataContainer();
        NamespacedKey key = parkour ? runBest : shotBest;
        if (!data.has(key)) return "暂无个人最佳";
        if (!data.has(key, PersistentDataType.LONG)) return "暂时无法读取个人最佳";
        long value = data.get(key, PersistentDataType.LONG);
        return "个人最佳：" + (parkour ? seconds(value) : value + " 次");
    }

    private void finish(Player player, NamespacedKey key, long value) {
        var data = player.getPersistentDataContainer();
        boolean parkour = key.equals(runBest);
        String result = parkour ? "跑酷完成，用时 " + seconds(value) : "30 秒打靶结束，命中 " + value + " 次";
        if (data.has(key) && !data.has(key, PersistentDataType.LONG)) {
            tell(player, result + " · 旧纪录读取失败，已保留原数据。");
            return;
        }
        Long previous = data.get(key, PersistentDataType.LONG);
        boolean record = improves(parkour, previous, value);
        if (record) data.set(key, PersistentDataType.LONG, value);
        tell(player, result + " · " + (record ? "刷新个人最佳！" : best(player, parkour)));
        player.sendActionBar(Component.empty());
        if (core.celebrations(player)) core.cue(player);
    }

    // Adventure mode cancels block interaction. Use only one main-hand swing, never both events.
    @EventHandler(ignoreCancelled = true)
    public void shoot(PlayerArmSwingEvent event) {
        Player player = event.getPlayer();
        Visitor visitor = visitors.get(player.getUniqueId());
        if (visitor == null || player.isDead() || event.getHand() != EquipmentSlot.HAND || player.getWorld() != world
                || !player.getInventory().getItemInMainHand().getType().isAir()) return;
        var game = visitor.game;
        if (game.phase() != Phase.AIM && game.phase() != Phase.SHOOT) return;
        Location pos = player.getLocation();
        if (!inRange(pos.getX(), pos.getY(), pos.getZ())) return;
        long time = now();
        var trace = player.rayTraceBlocks(18, FluidCollisionMode.NEVER);
        Block hit = trace == null ? null : trace.getHitBlock();
        Point point = hit == null ? null : new Point(hit.getX(), hit.getY(), hit.getZ());
        if (game.fire(point, time)) core.cue(player);
        update(player, visitor, time, false);
    }

    private static boolean near(Location pos, Point point) {
        return Math.abs(pos.getX() - point.x()) <= 20 && Math.abs(pos.getZ() - point.z()) <= 20;
    }

    // Use client-only, full-block substitutions on existing solid surfaces. Repaint after chunk resends.
    private void update(Player player, Visitor visitor, long time, boolean refresh) {
        Location pos = player.getLocation();
        var game = visitor.game;
        var markers = new HashMap<Point, Material>();
        if (near(pos, PAD)) markers.put(PAD, game.padWait(time) > 0 ? Material.GRAY_CONCRETE : Material.LIME_CONCRETE);
        if (near(pos, START) && game.phase() != Phase.RUN) markers.put(START, Material.GOLD_BLOCK);
        if (near(pos, LINE)) markers.put(LINE, Material.LIGHT_BLUE_CONCRETE);
        String hint = switch (game.phase()) {
            case RUN -> {
                markers.put(game.next(), Material.GOLD_BLOCK);
                yield "跑酷 " + game.passed() + "/" + ISLANDS.size() + " · " + seconds(game.elapsed(time))
                        + " · 踩下一座岛的金块";
            }
            case AIM, SHOOT -> {
                for (var point : TARGETS) markers.put(point, Material.TARGET);
                markers.put(game.target(), Material.SHROOMLIGHT);
                if (game.phase() == Phase.AIM) yield "空手左键射击亮靶 · 首次射击开始 30 秒挑战";
                long remaining = Math.max(0, ROUND_MS - game.elapsed(time));
                yield "打靶 · 剩余 " + ((remaining + 999) / 1000) + " 秒 · 命中 " + game.hits() + " 次";
            }
            case LAUNCH -> "前往跑酷入口";
            case IDLE -> nearbyHint(pos, game.padWait(time));
        };
        if (hint != null) player.sendActionBar(CaotaiCupCore.notice(GREEN, hint));
        for (Point point : visitor.visible.keySet()) {
            if (!markers.containsKey(point)) restoreBlock(player, point);
        }
        markers.forEach((point, type) -> {
            if (refresh || visitor.visible.get(point) != type) {
                Location marker = new Location(world, point.x(), point.y(), point.z());
                player.sendBlockChange(marker, colours.computeIfAbsent(type, Material::createBlockData));
            }
        });
        visitor.visible.clear();
        visitor.visible.putAll(markers);
    }

    private String nearbyHint(Location pos, long padWait) {
        if (Math.abs(pos.getX() - 565.5) > 5) return null;
        if (Math.abs(pos.getZ() - PAD.z()) < 5) {
            if (padWait > 0) return "弹射板冷却中 · " + ((padWait + 999) / 1000) + " 秒";
            return "踩绿色弹射板 · 前往跑酷入口";
        }
        if (Math.abs(pos.getZ() - START.z()) < 12) return "踩金块开始计时跑酷 · 跌落回检查点";
        if (Math.abs(pos.getZ() - LINE.z()) < 7) return "站上蓝色标记，空手左键打靶";
        return null;
    }

    private void restoreBlock(Player player, Point point) {
        if (!world.isChunkLoaded(point.x() >> 4, point.z() >> 4)) return;
        Block original = block(point);
        player.sendBlockChange(original.getLocation(), original.getBlockData());
    }

    private static void tell(Player player, String text) {
        player.sendMessage(CaotaiCupCore.notice(GREEN, text));
    }
}
