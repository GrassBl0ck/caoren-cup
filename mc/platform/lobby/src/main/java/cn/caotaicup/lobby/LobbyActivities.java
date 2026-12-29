package cn.caotaicup.lobby;

import static cn.caotaicup.lobby.LobbyChallenge.*;
import static net.kyori.adventure.text.format.NamedTextColor.GREEN;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.core.ChatIcon;
import io.papermc.paper.event.player.PlayerArmSwingEvent;
import java.time.Duration;
import java.util.HashMap;
import java.util.Locale;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.ThreadLocalRandom;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import net.kyori.adventure.title.Title;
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
        RUN(START, 180), RANGE(LINE, 0);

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
        long missedUntil;
        long resultUntil;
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

    private long now() {
        return world.getGameTime() * 50L;
    }

    private Phase phase(Player player) {
        Visitor visitor = visitors.get(player.getUniqueId());
        return visitor == null ? Phase.IDLE : visitor.game.phase();
    }

    boolean playing(Player player) { return phase(player) != Phase.IDLE; }
    boolean running(Player player) { return phase(player) == Phase.RUN; }
    boolean shooting(Player player) { return phase(player) == Phase.SHOOT; }

    void join(Player player) {
        visitors.put(player.getUniqueId(), new Visitor());
    }

    void leave(Player player) {
        Visitor visitor = visitors.remove(player.getUniqueId());
        if (visitor != null) clear(player, visitor);
    }

    private void clear(Player player, Visitor visitor) {
        long time = now();
        if (visitor.game.leave(time) == Event.TIME_UP) handle(player, visitor, Event.TIME_UP, time);
        if (player.getWorld() == world) {
            if (player.isOnline()) {
                for (Point point : visitor.visible.keySet()) restoreBlock(player, point);
                player.sendActionBar(Component.empty());
            }
        }
        visitor.visible.clear();
        visitor.missedUntil = 0;
        dismissResult(player, visitor, time);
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
        player.getInventory().setHeldItemSlot(destination == Destination.RANGE ? 2 : 0);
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
            tell(player, "暂时找不到安全落点，请按 Esc 选择返回大厅。");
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
            boolean onFoot = player.isOnGround() && !player.isFlying() && !player.isGliding() && !player.isInsideVehicle();
            var result = visitor.game.step(pos.getX(), pos.getY(), pos.getZ(), onFoot, time);
            if (result != Event.NONE) handle(player, visitor, result, time);
            if (result != Event.NONE || visitor.game.phase() == Phase.RUN || ticks % 5 == 0) {
                update(player, visitor, time, ticks % 40 == 0);
            }
        }
    }

    private void handle(Player player, Visitor visitor, Event event, long time) {
        var game = visitor.game;
        switch (event) {
            case START -> core.cue(player);
            case FALL -> {
                Point from = game.checkpoint();
                Point to = game.next();
                float yaw = (float) Math.toDegrees(Math.atan2(from.x() - to.x(), to.z() - from.z()));
                move(player, visitor, from, yaw);
            }
            case CHECKPOINT, READY -> core.cue(player);
            case FINISH -> finish(player, visitor, runBest, game.elapsed(time), time);
            case TIME_UP -> finish(player, visitor, shotBest, game.hits(), time);
            case CANCEL -> {
                visitor.missedUntil = 0;
                player.sendActionBar(Component.text("已离开挑战区域，本次挑战取消。", NamedTextColor.YELLOW));
            }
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

    private static void dismissResult(Player player, Visitor visitor, long time) {
        if (time < visitor.resultUntil) player.clearTitle();
        visitor.resultUntil = 0;
    }

    private void finish(Player player, Visitor visitor, NamespacedKey key, long value, long time) {
        var data = player.getPersistentDataContainer();
        boolean parkour = key.equals(runBest);
        String result = parkour ? "跑酷完成，用时 " + seconds(value) : "30 秒打靶结束，命中 " + value + " 次";
        if (data.has(key) && !data.has(key, PersistentDataType.LONG)) {
            tell(player, result + "。未能读取旧纪录。");
            return;
        }
        Long previous = data.get(key, PersistentDataType.LONG);
        boolean record = improves(parkour, previous, value);
        if (record) data.set(key, PersistentDataType.LONG, value);
        tell(player, result + "。" + (record ? "刷新个人最佳！" : best(player, parkour)));
        if (core.celebrations(player)) core.cue(player);
        // A departure on the final tick still earns the score, but not a prompt to shoot again.
        if (!parkour && visitor.game.phase() != Phase.AIM) return;
        visitor.resultUntil = time + 1700;
        String score = parkour ? seconds(value) : "命中 " + value + " 次";
        String next = parkour ? "右键指南针，可重跑或回主大厅" : "再按左键开始下一轮";
        player.showTitle(Title.title(Component.text(score, record ? NamedTextColor.GOLD : GREEN),
                Component.text(next, NamedTextColor.WHITE),
                Title.Times.times(Duration.ofMillis(80), Duration.ofMillis(1350), Duration.ofMillis(220))));
        player.sendActionBar(Component.empty());
    }

    // Adventure mode cancels block interaction. Use only one main-hand swing, never both events.
    @EventHandler(priority = EventPriority.MONITOR)
    public void shoot(PlayerArmSwingEvent event) {
        Player player = event.getPlayer();
        Visitor visitor = visitors.get(player.getUniqueId());
        if (visitor == null || player.isDead() || event.getHand() != EquipmentSlot.HAND || player.getWorld() != world) return;
        var game = visitor.game;
        if (game.phase() != Phase.AIM && game.phase() != Phase.SHOOT) return;
        Location pos = player.getLocation();
        if (!inRange(pos.getX(), pos.getY(), pos.getZ())) return;
        long time = now();
        dismissResult(player, visitor, time);
        Location eye = player.getEyeLocation();
        Vector direction = eye.getDirection();
        var trace = world.rayTraceBlocks(eye, direction, 18, FluidCollisionMode.NEVER, true);
        double stop = trace == null ? 18 : trace.getHitPosition().distance(eye.toVector());
        boolean hit = aimedAt(game.target(), eye.getX(), eye.getY(), eye.getZ(),
                direction.getX(), direction.getY(), direction.getZ(), stop);
        if (game.fire(hit ? game.target() : null, time)) {
            visitor.missedUntil = 0;
            core.cue(player);
        } else if (game.elapsed(time) < ROUND_MS) {
            visitor.missedUntil = time + 400;
        }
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
        if (near(pos, START) && game.phase() != Phase.RUN) markers.put(START, Material.GOLD_BLOCK);
        if (near(pos, LINE)) {
            for (int x = 563; x < 568; x++) {
                for (int z = -275; z < -271; z++) {
                    Point tile = new Point(x, LINE.y(), z);
                    if (block(tile).getType().isOccluding()) markers.put(tile, Material.LIGHT_BLUE_CONCRETE);
                }
            }
            for (Point point : TARGETS) markers.put(point, Material.TARGET);
        }
        String hint = switch (game.phase()) {
            case RUN -> {
                markers.put(game.next(), Material.GOLD_BLOCK);
                yield "跑酷 " + game.passed() + "/" + ISLANDS.size() + "    " + seconds(game.elapsed(time));
            }
            case AIM, SHOOT -> {
                markers.put(game.target(), Material.SHROOMLIGHT);
                if (game.phase() == Phase.AIM) {
                    yield time < visitor.resultUntil ? null : "瞄准亮靶按左键，第一次出手开始计时";
                }
                long remaining = Math.max(0, ROUND_MS - game.elapsed(time));
                yield "剩余 " + ((remaining + 999) / 1000) + " 秒    命中 " + game.hits() + " 次";
            }
            case IDLE -> null;
        };
        if (hint != null) {
            var feedback = Component.text(hint, GREEN);
            if (game.phase() == Phase.SHOOT && time < visitor.missedUntil) {
                feedback = feedback.append(Component.text("    未命中", NamedTextColor.YELLOW));
            }
            player.sendActionBar(feedback);
        }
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

    private void restoreBlock(Player player, Point point) {
        if (!world.isChunkLoaded(point.x() >> 4, point.z() >> 4)) return;
        Block original = block(point);
        player.sendBlockChange(original.getLocation(), original.getBlockData());
    }

    private static void tell(Player player, String text) {
        player.sendMessage(ChatIcon.CUP.line(GREEN, text));
    }
}
