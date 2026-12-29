package cn.caotaicup.arena;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.venue.MapVote;
import cn.caotaicup.venue.Skyline;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.UUID;
import org.bukkit.Bukkit;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.World;
import org.bukkit.WorldCreator;
import org.bukkit.WorldType;
import org.bukkit.plugin.java.JavaPlugin;

/** The deck, observation gallery and floor are only built in our own void dimension. */
final class Field {
    static final int Y = 96;
    final World world;
    private final boolean gravity;
    private final int galleryHeight;
    private int size;
    private int layout;
    private final Skyline skyline;

    Field(JavaPlugin plugin, String id) throws IOException {
        gravity = id.equals("gravity");
        // The ricochet court has a seven-block wall between the gallery and the ball.
        galleryHeight = id.equals("ricochet") ? 16 : 7;
        Path marker = Files.createDirectories(plugin.getDataFolder().toPath()).resolve("arena.id");
        if (Files.notExists(marker)) Files.writeString(marker, UUID.randomUUID().toString(),
                java.nio.file.StandardOpenOption.CREATE_NEW);
        var token = UUID.fromString(Files.readString(marker).strip());
        String name = "cup_" + id + "_" + token.toString().replace("-", "");
        var creator = new WorldCreator(name).type(WorldType.FLAT).generateStructures(false)
                .generatorSettings("""
                    {"layers":[{"block":"minecraft:air","height":1}],"biome":"minecraft:the_void","structure_overrides":[]}
                    """);
        world = Bukkit.createWorld(creator);
        if (world == null || !world.getName().equals(name)) throw new IOException("未能创建独立竞技场");
        world.setAutoSave(false);
        CaotaiCupCore.configureMinigame(world);
        world.setTime(6000);
        world.setGameRule(org.bukkit.GameRules.ADVANCE_TIME, false);
        for (int x = -2; x <= 1; x++) {
            for (int z = -2; z <= 1; z++) world.addPluginChunkTicket(x, z, plugin);
        }
        for (int x = -5; x <= 5; x++) {
            for (int z = 18; z <= 23; z++) {
                boolean edge = Math.abs(x) == 5 || z == 18 || z == 23;
                block(x, Y + galleryHeight, z, edge ? Material.SEA_LANTERN : Material.TINTED_GLASS);
                if (edge) {
                    block(x, Y + galleryHeight + 1, z, Material.GLASS);
                    block(x, Y + galleryHeight + 2, z, Material.GLASS);
                }
            }
        }
        skyline = new Skyline(world, Y);
    }

    int layout() { return layout; }

    void select(int index, MapVote.Option map) {
        layout = index;
        skyline.show(map.style());
        skyline.deck(map.style(), galleryHeight, 18, 23, 5);
    }

    void clearSkyline() { skyline.clear(); }

    Location deck() {
        return new Location(world, 0.5, Y + galleryHeight + 1, 20.5, 180, galleryHeight > 7 ? 40 : 23);
    }

    Location spawn(int index, int count) {
        double angle = index * 2 * Math.PI / count;
        int x = (int) Math.round(9 * Math.cos(angle));
        int z = (int) Math.round(9 * Math.sin(angle));
        for (int dx = -1; dx <= 1; dx++) {
            for (int dz = -1; dz <= 1; dz++) {
                if (inside(x + dx, z + dz, size)) paint(x + dx, z + dz);
            }
        }
        return new Location(world, x + 0.5, Y + 1.1, z + 0.5, (float) Math.toDegrees(angle) + 90, 5);
    }

    private static boolean inside(int x, int z, int edge) {
        return Math.max(Math.abs(x), Math.abs(z)) <= edge && Math.abs(x) + Math.abs(z) <= edge * 3 / 2;
    }

    private void block(int x, int y, int z, Material material) {
        var b = world.getBlockAt(x, y, z);
        if (b.getType() != material) b.setType(material, false);
    }

    private void paint(int x, int z) {
        Material material = tile(gravity, layout, size, x, z);
        if (world.getBlockAt(x, Y, z).getType() != material) block(x, Y, z, material);
    }

    private static boolean highBeacon(int u, int v) {
        return u == 10 && v % 5 == 0 || v == 10 && u % 5 == 0;
    }

    // Spawn ring (radius 9) always connects to four unbroken spokes, even at minimum size.
    static Material tile(boolean gravity, int layout, int size, int x, int z) {
        if (!inside(x, z, size)) return Material.AIR;
        int u = Math.abs(x), v = Math.abs(z), r2 = u * u + v * v;
        int low = Math.min(u, v), high = Math.max(u, v);
        if (r2 <= 4 || highBeacon(u, v) && !(layout == 1 && !gravity && v == 5)) return gravity ? Material.SEA_LANTERN : Material.SHROOMLIGHT;
        boolean rim = !inside(x, z, size - 1);
        boolean spoke = low == 0 || high == low;
        if (gravity) {
            return switch (layout) {
                case 0 -> {
                    if (r2 > 25 && r2 < 56 && low > 1 && high - low > 1) yield Material.AIR;
                    if (r2 >= 30 && r2 <= 43) yield Material.LIGHT_BLUE_CONCRETE;
                    if (rim || spoke) yield Material.WARPED_PLANKS;
                    yield (u / 4 + v / 4) % 2 == 0 ? Material.CYAN_TERRACOTTA : Material.BLUE_TERRACOTTA;
                }
                case 1 -> {
                    if (low == 4 && high <= 6 || low == 5 && high == 5) yield Material.AIR;
                    if (low <= 1 && high >= 5 && high <= 7) yield Material.PINK_CONCRETE;
                    if (rim || low == 2 || high == 7) yield Material.DARK_OAK_PLANKS;
                    yield (high + low) % 5 == 0 ? Material.CHERRY_PLANKS : Material.SMOOTH_QUARTZ;
                }
                default -> {
                    if (high >= 4 && high <= 6 && low >= 2 && low <= 3) yield Material.AIR;
                    if (r2 <= 36 && !spoke) yield Material.PURPLE_CONCRETE;
                    if (rim || spoke) yield Material.PURPUR_PILLAR;
                    yield high % 3 == 0 ? Material.PURPUR_BLOCK : Material.POLISHED_BLACKSTONE;
                }
            };
        }
        return switch (layout) {
            case 0 -> {
                if (low <= 1 && high >= 5 && high <= 7) yield Material.YELLOW_CONCRETE;
                if (rim || spoke) yield Material.CUT_COPPER;
                yield (u / 4 + v / 4) % 2 == 0 ? Material.DEEPSLATE_TILES : Material.POLISHED_BLACKSTONE_BRICKS;
            }
            case 1 -> {
                if (u >= 4 && u <= 6 && v == 3 || u == 2 && v >= 4 && v <= 6) yield Material.AIR;
                if (v >= 4 && v <= 5 && u <= 10) yield Material.CYAN_CONCRETE;
                if (rim || u % 5 == 0) yield Material.DARK_OAK_PLANKS;
                yield v % 2 == 0 ? Material.BIRCH_PLANKS : Material.OAK_PLANKS;
            }
            default -> {
                if (low == 2 && high >= 3 && high <= 5) yield Material.AIR;
                if (high == 6 && low <= 6) yield Material.RED_CONCRETE;
                if (rim || low == 1 || high == 12) yield Material.POLISHED_BLACKSTONE_BRICKS;
                yield high < 6 ? Material.RED_NETHER_BRICKS : Material.NETHER_BRICKS;
            }
        };
    }

    void reset() {
        size = 16;
        for (int x = -size; x <= size; x++)
            for (int z = -size; z <= size; z++) if (inside(x, z, size)) paint(x, z);
    }

    void shrink() {
        if (size <= 10) return;
        int oldSize = size--;
        for (int x = -oldSize; x <= oldSize; x++) {
            for (int z = -oldSize; z <= oldSize; z++) {
                if (!inside(x, z, oldSize)) continue;
                if (!inside(x, z, size)) block(x, Y, z, Material.AIR);
                else if (!inside(x, z, size - 1) && !world.getBlockAt(x, Y, z).isEmpty()) paint(x, z);
            }
        }
    }

    void crater(Location center, double radius) {
        int px = center.getBlockX(), pz = center.getBlockZ();
        int r = (int) Math.ceil(radius);
        for (int x = px - r; x <= px + r; x++) {
            for (int z = pz - r; z <= pz + r; z++) {
                if (!inside(x, z, size) || x * x + z * z <= 4) continue;
                if (center.distanceSquared(new Location(world, x + .5, Y + .9, z + .5)) <= radius * radius)
                    block(x, Y, z, Material.AIR);
            }
        }
    }
}
