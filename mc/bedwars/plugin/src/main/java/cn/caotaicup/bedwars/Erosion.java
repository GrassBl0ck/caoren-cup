package cn.caotaicup.bedwars;

import java.util.ArrayDeque;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.CompletableFuture;
import java.util.logging.Logger;
import org.bukkit.Chunk;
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
    private int radius;
    private int removed;
    private boolean completed;
    private long maxNanos;
    private int lastCleanup;

    Erosion(BedWarsPlugin plugin, RoundEvents events) {
        this.plugin = plugin;
        this.events = events;
    }

    void reset() {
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
        initial = radius = distance + 32;
    }

    private int distance(Location point) {
        return Math.max(Math.abs(point.getBlockX() - centerX), Math.abs(point.getBlockZ() - centerZ));
    }

    boolean inside(Location point) {
        return distance(point) <= radius;
    }

    void tick(int seconds) {
        if (seconds < 1500 || completed) return;
        long start = System.nanoTime();
        int target = Timeline.radiusAt(initial, seconds);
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
            if (block.getType().isAir()) continue;
            if (block.getState(false) instanceof Container container) container.getInventory().clear();
            events.removePlaced(block);
            block.setType(Material.AIR, false);
            removed++;
        }
    }
}
