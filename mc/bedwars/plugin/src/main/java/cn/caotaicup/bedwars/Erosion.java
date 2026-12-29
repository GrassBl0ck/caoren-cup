package cn.caotaicup.bedwars;

import java.util.ArrayDeque;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ThreadLocalRandom;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Chunk;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.World;
import org.bukkit.block.Block;
import org.bukkit.block.Container;
import org.bukkit.entity.FallingBlock;
import org.bukkit.entity.Item;
import org.bukkit.entity.Mannequin;
import org.bukkit.entity.Player;

/** Queue columns by sweep time; each block gets one independent collapse deadline. */
final class Erosion {
    private record Column(int x, int z, int swept) {}
    private record Tile(Block block, int source, boolean surface) {}
    private final BedWarsPlugin plugin;
    private final RoundEvents events;
    private final TreeMap<Integer, ArrayDeque<Column>> rings = new TreeMap<>();
    private final ArrayDeque<Column> pending = new ArrayDeque<>();
    private final TreeMap<Integer, ArrayDeque<Tile>> falling = new TreeMap<>();
    private final Set<Long> loaded = new HashSet<>();
    private final Map<Long, CompletableFuture<Chunk>> loading = new HashMap<>();
    private final Set<Long> empty = new HashSet<>();
    private final Set<FallingBlock> debris = new HashSet<>();
    private int centerX;
    private int centerZ;
    private int initial;
    private ErosionPlan plan;
    private ErosionBoundary boundary;
    private int elapsed;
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
        elapsed = -1;
        completed = false;
        removed = 0;
        maxNanos = 0;
        lastCleanup = 0;
        var bases = plugin.map().bases();
        centerX = (int) Math.round(bases.stream().mapToInt(ArenaMap.Base::bedX).average().orElseThrow());
        centerZ = (int) Math.round(bases.stream().mapToInt(ArenaMap.Base::bedZ).average().orElseThrow());
        int distance = 0;
        for (var base : bases) distance = Math.max(distance, distance(base.forge().at(plugin.world())));
        // Some maps put diamond islands farther out than every base (e.g. Impere).
        for (var mineral : plugin.map().diamonds()) distance = Math.max(distance, distance(mineral.at(plugin.world())));
        for (var mineral : plugin.map().emeralds()) distance = Math.max(distance, distance(mineral.at(plugin.world())));
        initial = distance + 32;
        int islandEdge = distance;
        for (var base : bases) {
            islandEdge = Math.max(islandEdge, distance(base.min().at(plugin.world())));
            islandEdge = Math.max(islandEdge, distance(base.max().at(plugin.world())));
        }
        plan = new ErosionPlan(Math.min(initial, islandEdge + 1), bases.size() == 8);
        boundary = new ErosionBoundary(plan, centerX, centerZ);
        for (int dx = -initial; dx <= initial; dx++) {
            for (int dz = -initial; dz <= initial; dz++) {
                int swept = plan.sweptAt(dx, dz);
                if (swept != ErosionPlan.NEVER) {
                    rings.computeIfAbsent(swept, unused -> new ArrayDeque<>())
                            .add(new Column(centerX + dx, centerZ + dz, swept));
                }
            }
        }
    }

    private int distance(Location point) {
        return Math.max(Math.abs(point.getBlockX() - centerX), Math.abs(point.getBlockZ() - centerZ));
    }

    private int sweep(Location point) {
        return plan.sweptAt(point.getBlockX() - centerX, point.getBlockZ() - centerZ);
    }

    boolean inside(Location point) {
        return distance(point) <= initial && elapsed - ErosionPlan.MAX_DELAY < sweep(point);
    }

    boolean buildable(Location point) {
        return distance(point) <= initial && elapsed < sweep(point);
    }

    void pause() {
        if (boundary != null) boundary.pause();
    }

    void detach(Player player) {
        if (boundary != null) boundary.detach(player);
    }

    void clear() {
        if (boundary != null) boundary.clear();
        for (FallingBlock block : debris) block.remove();
        debris.clear();
        rings.clear();
        pending.clear();
        falling.clear();
        loaded.clear();
        loading.clear();
        empty.clear();
    }

    private static boolean visible(Block block) {
        return !block.getType().isAir() && !block.isLiquid() && block.getType() != Material.BARRIER
                && block.getType() != Material.LIGHT && block.getType() != Material.STRUCTURE_VOID;
    }

    private void preview(List<Player> viewers) {
        var warnings = falling.subMap(elapsed, false, elapsed + ErosionPlan.WARNING, true);
        for (Player viewer : viewers) {
            Location here = viewer.getLocation();
            if (elapsed % 20 == 0 && !buildable(here)) {
                viewer.sendActionBar(Component.text("越过边界！地面即将崩塌，立即返回中岛", NamedTextColor.GOLD));
            }
            for (var batch : warnings.entrySet()) {
                float progress = 1 - (batch.getKey() - elapsed) / (ErosionPlan.WARNING + 1f);
                for (Tile tile : batch.getValue()) {
                    Block block = tile.block();
                    double dx = block.getX() + .5 - here.getX();
                    double dy = block.getY() + .5 - here.getY();
                    double dz = block.getZ() + .5 - here.getZ();
                    if (dx * dx + dy * dy + dz * dz > 24 * 24 || !visible(block)) continue;
                    if (tile.surface() || !visible(block.getRelative(0, 1, 0))) {
                        viewer.sendBlockDamage(block.getLocation(), progress, tile.source());
                    }
                }
            }
        }
    }

    private void fall(Block block) {
        if (debris.size() >= 128 || spawned >= 32 || !visible(block) || !block.getType().isSolid()) return;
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

    void tick(int progressTicks) {
        if (progressTicks < ErosionPlan.START) return;
        long start = System.nanoTime();
        int next = progressTicks - ErosionPlan.START;
        var viewers = plugin.world().getPlayers();
        boundary.update(viewers, next);
        boolean advanced = next != elapsed;
        elapsed = next;
        debris.removeIf(block -> {
            if (!block.isValid()) return true;
            if (block.getTicksLived() < 30) return false;
            block.remove();
            return true;
        });
        if (completed) return;
        spawned = 0;
        // After a stage jump, warn at the new front first. Backlogged outer
        // columns are already out of play and can use the remaining tick budget.
        while (!rings.isEmpty() && rings.firstKey() <= elapsed) {
            var ring = rings.pollFirstEntry().getValue();
            while (!ring.isEmpty()) pending.addFirst(ring.removeLast());
        }
        collectLoadedChunks();
        // Bound terrain work even if a jump crosses several rings at once.
        collapse(start);
        int budget = Math.min(768, pending.size());
        while (budget-- > 0 && System.nanoTime() - start < 3_000_000L) {
            Column column = pending.removeFirst();
            if (!ready(column)) pending.addLast(column);
            else schedule(column);
        }
        if (advanced && elapsed % 5 == 0) preview(viewers);
        completed = rings.isEmpty() && pending.isEmpty() && falling.isEmpty();
        int seconds = progressTicks / 20;
        if (seconds >= lastCleanup + 5 || completed) {
            if (lastCleanup == 0 || seconds / 30 != lastCleanup / 30) {
                plugin.getLogger().info("[草台杯] 侵蚀进度 " + seconds + " 秒，边界半径 "
                        + (int) Math.floor(plan.halfSize(elapsed)) + "，积压列 " + pending.size() + "，已清 " + removed);
            }
            lastCleanup = seconds;
            for (var entity : plugin.world().getEntities()) {
                if ((entity instanceof Item || entity instanceof Mannequin) && !inside(entity.getLocation())) entity.remove();
            }
        }
        maxNanos = Math.max(maxNanos, System.nanoTime() - start);
        if (completed) {
            plugin.getLogger().info("[草台杯] 侵蚀完成：中心 " + centerX + "," + centerZ + " 半径 7，清除 "
                    + removed + " 格，区块 " + loaded.size() + "，单次最大耗时 " + maxNanos / 1_000_000.0 + " ms");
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

    private void schedule(Column column) {
        World world = plugin.world();
        long key = ((long) (column.x >> 4) << 32) ^ ((column.z >> 4) & 0xffffffffL);
        if (empty.contains(key)) return;
        int top = world.getHighestBlockYAt(column.x, column.z, org.bukkit.HeightMap.WORLD_SURFACE);
        for (int y = top; y >= world.getMinHeight(); y--) {
            Block block = world.getBlockAt(column.x, y, column.z);
            if (block.getType().isAir()) continue;
            boolean surface = y == top || events.placed(block) || !visible(block.getRelative(0, 1, 0));
            int due = column.swept + ThreadLocalRandom.current()
                    .nextInt(ErosionPlan.MIN_DELAY, ErosionPlan.MAX_DELAY + 1);
            if (due <= elapsed) erase(block, surface && elapsed - due < 20);
            else falling.computeIfAbsent(due, unused -> new ArrayDeque<>()).add(new Tile(block, --serial, surface));
        }
    }

    private void collapse(long start) {
        while (!falling.isEmpty() && falling.firstKey() <= elapsed) {
            int due = falling.firstKey();
            var batch = falling.get(due);
            while (!batch.isEmpty()) {
                Tile tile = batch.removeFirst();
                erase(tile.block(), tile.surface() && elapsed - due < 20);
                if (System.nanoTime() - start >= 3_000_000L) return;
            }
            falling.pollFirstEntry();
        }
    }

    private void erase(Block block, boolean surface) {
        if (block.getType().isAir()) return;
        if (block.getState(false) instanceof Container container) container.getInventory().clear();
        if (surface) fall(block);
        events.removePlaced(block);
        block.setType(Material.AIR, false);
        removed++;
    }
}
