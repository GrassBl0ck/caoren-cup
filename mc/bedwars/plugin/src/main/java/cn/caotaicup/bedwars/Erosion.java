package cn.caotaicup.bedwars;

import java.util.ArrayDeque;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.CompletableFuture;
import java.util.logging.Logger;
import org.bukkit.Bukkit;
import org.bukkit.Chunk;
import org.bukkit.WorldBorder;
import org.bukkit.block.Block;
import org.bukkit.entity.FallingBlock;
import org.bukkit.entity.Player;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.World;
import org.bukkit.block.Container;
import org.bukkit.entity.Item;
import org.bukkit.entity.Mannequin;

/** Advance a square ring at a time, with a time and column limit per tick. */
final class Erosion {
    private record Column(int x, int z) {}
    private final BedWarsPlugin plugin;
    private final RoundEvents events;
    private final ArrayDeque<Column> pending = new ArrayDeque<>();
    private final Set<Long> loaded = new HashSet<>();
    private final Map<Long, CompletableFuture<Chunk>> loading = new HashMap<>();
    private final Set<Long> empty = new HashSet<>();
    private int centerX;
    private int centerZ;
    private int initial;
    private int islandEdge;
    private int radius;
    private int boundary;
    private WorldBorder border;
    private final Map<Player, WorldBorder> previous = new HashMap<>();
    private final Set<FallingBlock> debris = new HashSet<>();
    private final Map<Block, Integer> cracks = new HashMap<>();
    private int lastPreview;
    private int serial;
    private int spawned;
    private int removed;
    private boolean completed;
    private long maxNanos;
    private int lastCleanup;

    Erosion(BedWarsPlugin plugin, RoundEvents events) {
        this.plugin = plugin;
        this.events = events;
    }

    void reset() {
        clear();
        lastPreview = -1;
        pending.clear();
        loaded.clear();
        loading.clear();
        empty.clear();
        completed = false;
        removed = 0;
        maxNanos = 0;
        lastCleanup = 0;
        var bases = plugin.map().bases();
        centerX = (int) Math.round(bases.stream().mapToInt(ArenaMap.Base::bedX).average().orElseThrow());
        centerZ = (int) Math.round(bases.stream().mapToInt(ArenaMap.Base::bedZ).average().orElseThrow());
        int distance = 0;
        for (var base : bases) distance = Math.max(distance, distance(base.forge().at(plugin.world())));
        initial = radius = boundary = distance + 32;
        islandEdge = distance;
        for (var base : bases) {
            islandEdge = Math.max(islandEdge, distance(base.min().at(plugin.world())));
            islandEdge = Math.max(islandEdge, distance(base.max().at(plugin.world())));
        }
        islandEdge = Math.min(initial, islandEdge + 1);
    }

    private int distance(Location point) {
        return Math.max(Math.abs(point.getBlockX() - centerX), Math.abs(point.getBlockZ() - centerZ));
    }

    boolean inside(Location point) {
        return distance(point) <= radius;
    }

    boolean buildable(Location point) {
        return distance(point) <= boundary;
    }

    void detach(Player player) {
        if (previous.containsKey(player)) player.setWorldBorder(previous.remove(player));
    }

    void clear() {
        for (Player player : Set.copyOf(previous.keySet())) detach(player);
        border = null;
        for (FallingBlock block : debris) block.remove();
        debris.clear();
        cracks.clear();
    }

    private int groundAt(int seconds) {
        return seconds < 1500 + Timeline.GRACE ? initial : Timeline.radiusAt(islandEdge, seconds);
    }

    private void showBoundary(int seconds) {
        int next = Timeline.boundaryAt(islandEdge, seconds);
        if (border == null) {
            // A viewer border renders the vanilla wall without damaging or trapping stragglers.
            border = Bukkit.createWorldBorder();
            border.setCenter(centerX + .5, centerZ + .5);
            border.setDamageAmount(0);
            border.setWarningDistance(0);
            border.setWarningTimeTicks(0);
        }
        if (boundary != next || border.getSize() != 2 * next + 1) {
            boundary = next;
            border.setSize(2 * next + 1);
        }
        for (Player player : plugin.world().getPlayers()) {
            if (!previous.containsKey(player)) {
                previous.put(player, player.getWorldBorder());
                player.setWorldBorder(border);
            }
        }
    }

    private void report(Player viewer) {
        if (!buildable(viewer.getLocation())) {
            viewer.sendActionBar(net.kyori.adventure.text.Component.text("越过边界！地面即将崩塌，立即返回中岛",
                    net.kyori.adventure.text.format.NamedTextColor.GOLD));
        }
    }

    private static boolean visible(Block block) {
        return !block.getType().isAir() && !block.isLiquid() && block.getType() != Material.BARRIER
                && block.getType() != Material.LIGHT && block.getType() != Material.STRUCTURE_VOID;
    }

    private void warn(Block block, float progress) {
        int source = cracks.computeIfAbsent(block, unused -> --serial);
        for (var player : previous.keySet()) {
            if (player.getWorld() == block.getWorld() && player.getLocation().distanceSquared(block.getLocation()) < 24 * 24) {
                player.sendBlockDamage(block.getLocation(), progress, source);
            }
        }
    }

    // Only inspect the two-second warning band near players, never load a chunk for effects.
    private void preview(int seconds) {
        if (seconds == lastPreview) return;
        lastPreview = seconds;
        int outer = groundAt(seconds);
        int soon = groundAt(seconds + 2);
        int urgent = groundAt(seconds + 1);
        World world = plugin.world();
        Set<Block> seen = new HashSet<>();
        for (Player viewer : previous.keySet()) {
            if (viewer.getWorld() != world) continue;
            report(viewer);
            Location at = viewer.getLocation();
            if (outer <= soon || distance(at) < soon - 18 || distance(at) > radius + 18) continue;
            for (int x = at.getBlockX() - 16; x <= at.getBlockX() + 16; x++) {
                for (int z = at.getBlockZ() - 16; z <= at.getBlockZ() + 16; z++) {
                    int ring = Math.max(Math.abs(x - centerX), Math.abs(z - centerZ));
                    if (ring <= soon || ring > outer
                            || !world.isChunkLoaded(x >> 4, z >> 4)) continue;
                    float progress = ring > urgent ? .9f : .45f;
                    // A roof or invisible ceiling may be far above a bridge. Warn
                    // the exposed surfaces at the player's height, not just the height map.
                    int top = Math.min(at.getBlockY() + 5, world.getMaxHeight() - 1);
                    int bottom = Math.max(world.getMinHeight(), at.getBlockY() - 12);
                    boolean covered = false;
                    for (int y = top; y >= bottom; y--) {
                        Block block = world.getBlockAt(x, y, z);
                        boolean solid = visible(block);
                        if (solid && (!covered || events.placed(block)) && seen.add(block)) warn(block, progress);
                        covered = solid;
                    }
                }
            }
        }
    }

    private void fall(Block block, boolean warned) {
        if (!visible(block) || !block.getType().isSolid()) return;
        // Reserve animation capacity for the blocks players just saw cracking.
        if (debris.size() >= (warned ? 128 : 64) || spawned >= (warned ? 64 : 8)) return;
        Location point = block.getLocation().toCenterLocation();
        if (block.getWorld().getNearbyPlayers(point, 40).isEmpty()) return;
        FallingBlock falling = block.getWorld().spawnFallingBlock(point, block.getBlockData());
        falling.setPersistent(false);
        falling.setCancelDrop(true);
        falling.setDropItem(false);
        falling.setHurtEntities(false);
        debris.add(falling);
        spawned++;
    }

    void tick(int seconds) {
        if (seconds < 1500) return;
        long start = System.nanoTime();
        showBoundary(seconds);
        debris.removeIf(block -> {
            if (!block.isValid()) return true;
            if (block.getTicksLived() < 30) return false;
            block.remove();
            return true;
        });
        if (completed) return;
        spawned = 0;
        preview(seconds);
        int target = groundAt(seconds);
        while (radius > target) enqueue(radius--);
        // Large administrative jumps enqueue many rings at once. The clock budget
        // still protects the tick, while empty columns can be retired in bulk.
        collectLoadedChunks();
        int budget = Math.min(768, pending.size());
        while (budget-- > 0) {
            Column column = pending.removeFirst();
            if (!ready(column)) pending.addLast(column);
            else erase(column);
            if (System.nanoTime() - start > 3_000_000L) break;
        }
        if (seconds >= lastCleanup + 5 || radius == 7 && pending.isEmpty()) {
            if (lastCleanup == 0 || seconds / 30 != lastCleanup / 30) {
                plugin.getLogger().info("[草台杯] 侵蚀进度 " + seconds + " 秒，半径 " + radius
                        + "，积压列 " + pending.size() + "，已清 " + removed);
            }
            lastCleanup = seconds;
            for (var entity : plugin.world().getEntities()) {
                if ((entity instanceof Item || entity instanceof Mannequin) && !inside(entity.getLocation())) entity.remove();
            }
        }
        maxNanos = Math.max(maxNanos, System.nanoTime() - start);
        if (radius == 7 && pending.isEmpty()) {
            completed = true;
            Logger logger = plugin.getLogger();
            logger.info("[草台杯] 侵蚀完成：中心 " + centerX + "," + centerZ + " 半径 7，清除 "
                    + removed + " 格，区块 " + loaded.size() + "，单次最大耗时 " + maxNanos / 1_000_000.0 + " ms");
        }
    }

    private void enqueue(int ring) {
        for (int offset = -ring; offset < ring; offset++) {
            pending.add(new Column(centerX + offset, centerZ - ring));
            pending.add(new Column(centerX + ring, centerZ + offset));
            pending.add(new Column(centerX - offset, centerZ + ring));
            pending.add(new Column(centerX - ring, centerZ - offset));
        }
    }

    // Drain requests even when a large time jump puts their columns at the back of the queue.
    private void collectLoadedChunks() {
        var iterator = loading.entrySet().iterator();
        while (iterator.hasNext()) {
            var entry = iterator.next();
            var request = entry.getValue();
            if (!request.isDone()) continue;
            iterator.remove();
            if (request.isCompletedExceptionally()) continue; // Retried when the column comes up.
            Chunk chunk = request.join();
            if (chunk == null) {
                empty.add(entry.getKey());
            } else if (chunk.isLoaded()) {
                plugin.world().addPluginChunkTicket(chunk.getX(), chunk.getZ(), plugin);
                loaded.add(entry.getKey());
            }
        }
    }

    private boolean ready(Column column) {
        World world = plugin.world();
        int cx = column.x >> 4;
        int cz = column.z >> 4;
        long key = ((long) cx << 32) ^ (cz & 0xffffffffL);
        if (empty.contains(key) || loaded.contains(key)) return true;
        if (loading.containsKey(key)) return false;
        if (!world.isChunkLoaded(cx, cz)) {
            // Absent regions stay ungenerated. Never wait on disk in the server tick.
            if (loading.size() < 8) loading.put(key, world.getChunkAtAsync(cx, cz, false));
            return false;
        }
        world.addPluginChunkTicket(cx, cz, plugin);
        loaded.add(key);
        return true;
    }

    private void erase(Column column) {
        World world = plugin.world();
        long key = ((long) (column.x >> 4) << 32) ^ ((column.z >> 4) & 0xffffffffL);
        if (empty.contains(key)) return;
        int top = world.getHighestBlockYAt(column.x, column.z, org.bukkit.HeightMap.WORLD_SURFACE);
        for (int y = top; y >= world.getMinHeight(); y--) {
            var block = world.getBlockAt(column.x, y, column.z);
            boolean warned = cracks.remove(block) != null;
            if (block.getType().isAir()) continue;
            if (block.getState(false) instanceof Container container) container.getInventory().clear();
            if (warned || y == top || events.placed(block)) fall(block, warned);
            events.removePlaced(block);
            block.setType(Material.AIR, false);
            removed++;
        }
    }
}
