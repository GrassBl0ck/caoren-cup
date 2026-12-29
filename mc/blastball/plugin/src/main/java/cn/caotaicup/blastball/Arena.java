package cn.caotaicup.blastball;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.venue.MapVote;
import cn.caotaicup.venue.Skyline;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.Comparator;
import java.util.List;
import java.util.Set;
import java.util.UUID;
import org.bukkit.Bukkit;
import org.bukkit.GameRules;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.World;
import org.bukkit.WorldCreator;
import org.bukkit.WorldType;
import org.bukkit.plugin.Plugin;

import static cn.caotaicup.blastball.Court.*;
import static org.bukkit.Material.*;

/** All gameplay writes are inside one uniquely owned disposable dimension. */
final class Arena {
    static final int FLOOR = 96;
    private static final int DECK = EDGE + 4;
    private final String name = "ctcball_" + UUID.randomUUID().toString().replace("-", "");
    private final Plugin plugin;
    private Path directory;
    private World world;
    private Set<Cell> holes = Set.of();
    private int layout = -1;
    private Skyline skyline;

    Arena(Plugin plugin) {
        this.plugin = plugin;
    }

    World world() {
        return world;
    }

    void create() throws IOException {
        var root = Bukkit.getWorldContainer().toPath().resolve(Bukkit.getWorlds().getFirst().getName())
                .resolve("dimensions/minecraft").toRealPath();
        directory = root.resolve(name);
        if (Bukkit.getWorld(name) != null || Files.exists(directory)) throw new IOException("球场目录冲突");
        Files.createDirectory(directory);
        Files.writeString(directory.resolve(".blastball-owner"), name);
        var creator = new WorldCreator(name).type(WorldType.FLAT).generateStructures(false).generatorSettings("""
                {"layers":[{"block":"minecraft:air","height":1}],"biome":"minecraft:the_void","structure_overrides":[]}
                """);
        World created = Bukkit.createWorld(creator);
        if (created == null || !directory.equals(created.getWorldFolder().toPath().toRealPath())) {
            throw new IOException("球场维度路径错误");
        }
        world = created;
        world.setAutoSave(false);
        CaotaiCupCore.configureMinigame(world);
        world.setGameRule(GameRules.ADVANCE_TIME, false);
        world.setTime(6000);
        for (int cx = -2; cx <= 1; cx++) {
            for (int cz = -2; cz <= 1; cz++) world.addPluginChunkTicket(cx, cz, plugin);
        }
        skyline = new Skyline(world, FLOOR);
        world.setSpawnLocation(deck());
    }

    Location at(double x, double y, double z) {
        return new Location(world, x + .5, FLOOR + y, z + .5);
    }

    Location deck() {
        Location result = at(0, 4, DECK);
        result.setYaw(180);
        result.setPitch(18);
        return result;
    }

    Location spawn(Match.Seat seat) {
        if (seat == null) return deck();
        var side = seat.side;
        int distance = seat.position < 3 ? 5 : 11;
        int z = switch (seat.position % 3) {
            case 1 -> -5;
            case 2 -> 5;
            default -> 0;
        };
        int x = -side.attack * distance;
        while (holes.contains(new Cell(x, z))) x += side.attack;
        var point = at(x, 0, z);
        point.setYaw(-90 * side.attack);
        return point;
    }

    boolean allowed(Location point, Match.Seat seat) {
        double x = point.getX() - .5;
        double z = point.getZ() - .5;
        double y = point.getY() - FLOOR;
        if (point.getWorld() != world) return false;
        if (seat == null) {
            return Math.abs(x) <= 10.3 && Math.abs(z - DECK) <= 1.3 && y >= 3 && y <= 9;
        }
        if (layout == 2 && Math.abs(x) + Math.abs(z) > CORNER + .05) return false;
        return Math.abs(x) <= END + .4
                && Math.abs(z) <= EDGE + .4 && y >= -1.5 && y <= 7;
    }

    private void set(int x, int y, int z, Material block) {
        var target = world.getBlockAt(x, FLOOR + y, z);
        if (target.getType() != block) target.setType(block, false);
    }

    void select(int index, MapVote.Option option) {
        update(Set.of());
        if (index == layout) return;
        layout = index;
        skyline.show(option.style());
        build();
        skyline.deck(option.style(), 3, DECK - 2, DECK + 2, 11);
    }

    private Material tile(int x, int z) {
        int i = Math.abs(x), j = Math.abs(z);
        int radius = i * i + j * j;
        if (i == 0) return j % 3 == 0 ? Material.SEA_LANTERN : Material.WHITE_CONCRETE;
        if (layout == 1 && spring(x, z)) {
            return i == 8 && j == 4 ? SEA_LANTERN : CYAN_GLAZED_TERRACOTTA;
        }
        if (layout == 2 && i + j == CORNER) return YELLOW_CONCRETE;
        if (radius >= 13 && radius <= 18) return Material.SMOOTH_QUARTZ;
        if (i == END || j == EDGE || i == 13 && j <= 5 || i >= 13 && j == 5) {
            return x < 0 ? Material.ORANGE_CONCRETE : Material.LIGHT_BLUE_CONCRETE;
        }
        if (layout == 1) {
            if ((i + j / 3) % 4 == 0) return x < 0 ? PINK_CONCRETE : CYAN_CONCRETE;
            return x < 0 ? STRIPPED_MANGROVE_WOOD : PRISMARINE_BRICKS;
        }
        if (layout == 2) {
            if (i > 2 && (i - j) % 5 == 0) return POLISHED_BLACKSTONE;
            return x < 0 ? RED_NETHER_BRICKS : WARPED_PLANKS;
        }
        boolean band = (i / 3) % 2 == 0;
        return x < 0 ? (band ? Material.RED_CONCRETE : Material.RED_TERRACOTTA)
                : (band ? Material.BLUE_CONCRETE : Material.BLUE_TERRACOTTA);
    }

    private void build() {
        for (int x = -END; x <= END; x++) {
            for (int z = -EDGE; z <= EDGE; z++) {
                set(x, -2, z, (x + z) % 3 == 0 ? Material.SHROOMLIGHT : Material.CUT_COPPER);
                boolean cut = layout == 2 && corner(x, z);
                set(x, -1, z, cut ? POLISHED_BLACKSTONE : tile(x, z));
                // All three layers must be removed when rotating out of the clipped court.
                set(x, 0, z, cut ? CUT_COPPER : AIR);
                set(x, 1, z, cut ? (Math.abs(x) + Math.abs(z) == CORNER + 1
                        ? SHROOMLIGHT : ORANGE_STAINED_GLASS) : AIR);
                set(x, 2, z, cut ? BARRIER : AIR);
            }
        }
        for (int x = -END - 1; x <= END + 1; x++) {
            for (int z : List.of(-EDGE - 1, EDGE + 1)) rail(x, z, x);
        }
        for (int z = -EDGE; z <= EDGE; z++) {
            for (int x : List.of(-END - 1, END + 1)) rail(x, z, z);
        }
        // Two mirrored illuminated chevrons above the end boards.
        for (int sign : List.of(-1, 1)) {
            for (int z = -6; z <= 6; z++) {
                int x = sign * (END + 2);
                for (int y = 0; y <= 6; y++) {
                    boolean stripe = Math.abs(z) + y == 5 || Math.abs(z) + y == 3;
                    Material color = sign < 0 ? Material.RED_CONCRETE : Material.LIGHT_BLUE_CONCRETE;
                    set(x, y, z, stripe ? Material.SEA_LANTERN : y == 6 ? color : Material.POLISHED_DEEPSLATE);
                }
            }
        }
        for (int x = -11; x <= 11; x++) {
            for (int z = DECK - 2; z <= DECK + 2; z++) {
                boolean edge = Math.abs(x) == 11 || Math.abs(z - DECK) == 2;
                set(x, 3, z, edge ? Material.SEA_LANTERN : Material.POLISHED_BLACKSTONE);
                if (edge) {
                    set(x, 4, z, Material.GLASS);
                    set(x, 5, z, Material.BARRIER);
                }
            }
        }
    }

    private void rail(int x, int z, int offset) {
        set(x, -1, z, Material.POLISHED_DEEPSLATE);
        set(x, 0, z, offset % 4 == 0 ? Material.SEA_LANTERN : Material.POLISHED_BLACKSTONE);
        set(x, 1, z, x == 0 ? Material.WHITE_STAINED_GLASS :
                x < 0 ? Material.RED_STAINED_GLASS : Material.LIGHT_BLUE_STAINED_GLASS);
        if (layout == 0 && Math.abs(z) == EDGE + 1 && accelerator(x)) {
            set(x, 0, z, SEA_LANTERN);
            set(x, 1, z, LIME_STAINED_GLASS);
        }
        set(x, 2, z, Material.BARRIER);
        if (Math.abs(x) == END + 1 && Math.abs(z) == EDGE + 1) {
            for (int y = 2; y < 7; y++) set(x, y, z, Material.POLISHED_DEEPSLATE);
            set(x, 7, z, Material.SEA_LANTERN);
        }
    }

    void update(Set<Cell> next) {
        for (var cell : holes) {
            if (!next.contains(cell)) set(cell.x(), -1, cell.z(), tile(cell.x(), cell.z()));
        }
        for (var cell : next) {
            if (!holes.contains(cell)) set(cell.x(), -1, cell.z(), Material.AIR);
        }
        holes = next;
    }

    void close() throws IOException {
        if (world == null) return;
        world.removePluginChunkTickets(plugin);
        if (!world.getPlayers().isEmpty() || !Bukkit.unloadWorld(world, false)) {
            throw new IOException("球场仍在使用，保留临时维度");
        }
        world = null;
        if (!directory.toRealPath().equals(directory) || !directory.getFileName().toString().equals(name)
                || !Files.readString(directory.resolve(".blastball-owner")).equals(name)) {
            throw new IOException("不清理归属不符的球场");
        }
        List<Path> owned;
        try (var paths = Files.walk(directory)) {
            owned = paths.sorted(Comparator.reverseOrder()).toList();
        }
        for (Path entry : owned) {
            if (Files.isSymbolicLink(entry) || !entry.toRealPath().startsWith(directory)) {
                throw new IOException("临时球场包含外部路径");
            }
        }
        for (Path entry : owned) Files.delete(entry);
    }
}
