package cn.caotaicup.bedwars;

import java.util.EnumMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import org.bukkit.HeightMap;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.World;
import org.bukkit.block.Block;
import org.bukkit.block.data.BlockData;

/** The observation deck lives only in the disposable copy of the selected arena. */
final class WaitingDeck {
    private static final int EDGE = 8;
    // The local atlas has a second, decorative sky room. Never clear an arbitrary
    // volume: only these materials in an exact matching room are hidden.
    private static final Map<Material, Integer> SKY_ROOM = Map.of(
            Material.OAK_LOG, 240, Material.BROWN_STAINED_GLASS, 161,
            Material.OAK_FENCE, 128, Material.SPRUCE_PLANKS, 116,
            Material.GRAY_STAINED_GLASS, 104, Material.OAK_STAIRS, 52,
            Material.OAK_SLAB, 40, Material.OAK_PLANKS, 24, Material.SPRUCE_SLAB, 12);

    private final World world;
    private final int previousView;
    private final int previousSend;
    private final Map<Block, BlockData> original = new LinkedHashMap<>();
    private Location spawn;
    private final List<org.bukkit.Chunk> tickets = new java.util.ArrayList<>();
    private org.bukkit.plugin.Plugin owner;

    private WaitingDeck(World world) {
        this.world = world;
        previousView = world.getViewDistance();
        previousSend = world.getSendViewDistance();
    }

    static WaitingDeck create(World world, ArenaMap map) {
        var deck = new WaitingDeck(world);
        var bases = map.bases();
        int cx = (int) Math.round(bases.stream().mapToInt(ArenaMap.Base::bedX).average().orElseThrow());
        int cz = (int) Math.round(bases.stream().mapToInt(ArenaMap.Base::bedZ).average().orElseThrow());
        int bedY = bases.stream().mapToInt(ArenaMap.Base::bedY).max().orElseThrow();
        int gridX = (int) Math.round(cx / 1024.0) * 1024;
        int gridZ = (int) Math.round(cz / 1024.0) * 1024;
        if (Math.abs(gridX - cx) <= EDGE && Math.abs(gridZ - cz) <= EDGE
                && deck.hideSkyRoom(gridX, gridZ, bedY)) {
            cx = gridX;
            cz = gridZ;
        }
        deck.place(cx, cz, bedY);
        deck.frame(map, cx, cz);
        return deck;
    }

    Location location() { return spawn.clone(); }

    private boolean hideSkyRoom(int x, int z, int bedY) {
        for (int y = bedY + 3; y < world.getMaxHeight() - 7; y++) {
            if (world.getBlockAt(x, y, z).getType() != Material.BROWN_STAINED_GLASS
                    || world.getBlockAt(x + 3, y, z).getType() != Material.GRAY_STAINED_GLASS
                    || world.getBlockAt(x - 3, y, z).getType() != Material.GRAY_STAINED_GLASS) continue;
            var counts = new EnumMap<Material, Integer>(Material.class);
            var parts = new java.util.ArrayList<Block>();
            for (int dx = -12; dx <= 12; dx++) {
                for (int dz = -12; dz <= 12; dz++) {
                    for (int h = y - 2; h <= y + 7; h++) {
                        Block part = world.getBlockAt(x + dx, h, z + dz);
                        Material type = part.getType();
                        if (!SKY_ROOM.containsKey(type)) continue;
                        counts.merge(type, 1, Integer::sum);
                        parts.add(part);
                    }
                }
            }
            if (!counts.equals(SKY_ROOM)) continue;
            for (Block part : parts) replace(part, Material.AIR);
            return true;
        }
        return false;
    }

    void pin(org.bukkit.plugin.Plugin plugin) {
        owner = plugin;
        // No one may remain on the server between visits. Keep only the touched
        // chunks available until the match starts, without taking over base tickets.
        for (var chunk : original.keySet().stream().map(Block::getChunk).distinct().toList()) {
            if (chunk.addPluginChunkTicket(plugin)) tickets.add(chunk);
        }
    }

    private void replace(Block block, Material material) {
        // The new glass can overlap the old room. Keep the pre-preview data only.
        original.computeIfAbsent(block, Block::getBlockData);
        block.setType(material, false);
    }

    private void place(int cx, int cz, int bedY) {
        int top = world.getMinHeight();
        for (int dx = -EDGE; dx <= EDGE; dx++) {
            for (int dz = -EDGE; dz <= EDGE; dz++) {
                top = Math.max(top, world.getHighestBlockYAt(cx + dx, cz + dz, HeightMap.WORLD_SURFACE));
            }
        }
        int floor = Math.max(bedY + 60, top + 12);
        if (floor + 4 >= world.getMaxHeight()) throw new IllegalStateException("地图上方没有安全候场空间");
        for (int dx = -EDGE; dx <= EDGE; dx++) {
            for (int dz = -EDGE; dz <= EDGE; dz++) {
                int ring = Math.max(Math.abs(dx), Math.abs(dz));
                Block base = world.getBlockAt(cx + dx, floor, cz + dz);
                if (ring == EDGE) {
                    replace(base, Material.POLISHED_DEEPSLATE);
                    replace(base.getRelative(0, 1, 0), Material.GLASS);
                    replace(base.getRelative(0, 2, 0), Material.GLASS);
                } else {
                    replace(base, ring == EDGE - 1 ? Material.SEA_LANTERN : Material.LIGHT_BLUE_STAINED_GLASS);
                }
            }
        }
        boolean hollow = top <= world.getMinHeight();
        spawn = new Location(world, cx + .5, floor + 1, cz + .5, hollow ? -45 : 0, hollow ? 55 : 65);
    }

    private void frame(ArenaMap map, int cx, int cz) {
        // Send the outlying bases without raising simulation distance or changing client options.
        int reach = 0;
        for (var base : map.bases()) {
            reach = Math.max(reach, Math.max(Math.abs(base.bedX() - cx), Math.abs(base.bedZ() - cz)));
        }
        for (var ores : List.of(map.diamonds(), map.emeralds())) {
            for (var ore : ores) {
                reach = Math.max(reach, (int) Math.ceil(Math.max(Math.abs(ore.x() - cx), Math.abs(ore.z() - cz))));
            }
        }
        int range = Math.clamp(Math.ceilDiv(reach, 16) + 2, 6, 12);
        if (range > previousView) world.setViewDistance(range);
        if (range > previousSend) world.setSendViewDistance(range);
    }

    void remove() {
        original.forEach((block, data) -> block.setBlockData(data, false));
        original.clear();
        for (var chunk : tickets) chunk.removePluginChunkTicket(owner);
        tickets.clear();
        if (world.getSendViewDistance() != previousSend) world.setSendViewDistance(previousSend);
        if (world.getViewDistance() != previousView) world.setViewDistance(previousView);
    }
}
