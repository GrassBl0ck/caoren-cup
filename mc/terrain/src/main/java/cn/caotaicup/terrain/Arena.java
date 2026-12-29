package cn.caotaicup.terrain;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.venue.MapVote;
import cn.caotaicup.venue.Skyline;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.Comparator;
import java.util.UUID;
import org.bukkit.Bukkit;
import org.bukkit.GameRules;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.World;
import org.bukkit.WorldCreator;
import org.bukkit.WorldType;
import org.bukkit.plugin.Plugin;
import static cn.caotaicup.terrain.Field.Cell;

/** A new, owned void dimension per backend process. No writes to existing maps. */
final class Arena {
    private final Path folder;
    private final String name = "ctcterrain_" + UUID.randomUUID().toString().replace("-", "");
    final World world;
    final Field field;
    final Skyline skyline;
    String title;

    Arena(Plugin owner) throws IOException {
        Path dimensions = Bukkit.getWorldContainer().toPath().resolve(Bukkit.getWorlds().getFirst().getName())
                .resolve("dimensions/minecraft").toRealPath();
        folder = dimensions.resolve(name);
        if (Bukkit.getWorld(name) != null || !Files.notExists(folder)) throw new IOException("竞技场目录冲突");
        Files.createDirectory(folder);
        Files.writeString(folder.resolve(".terrain-owner"), name);
        world = Bukkit.createWorld(new WorldCreator(name).type(WorldType.FLAT).generateStructures(false)
                .generatorSettings("""
                        {"layers":[{"block":"minecraft:air","height":1}],"biome":"minecraft:the_void","structure_overrides":[]}
                        """));
        if (world == null || !world.getWorldFolder().toPath().toRealPath().equals(folder)) {
            throw new IOException("竞技场路径与 Purpur 26.4.1 不符");
        }
        world.setAutoSave(false);
        CaotaiCupCore.configureMinigame(world);
        world.setGameRule(GameRules.ADVANCE_TIME, false);
        world.setGameRule(GameRules.IMMEDIATE_RESPAWN, true);
        world.setTime(2000);
        for (int x = -2; x <= 1; x++) {
            for (int z = -2; z <= 1; z++) world.addPluginChunkTicket(x, z, owner);
        }
        skyline = new Skyline(world, Field.TOP);
        field = new Field((cell, tile) -> world.getBlockAt(cell.x(), cell.y(), cell.z()).setType(tile, false));
        for (int x = -6; x <= 6; x++) {
            for (int z = -24; z <= -18; z++) {
                boolean edge = Math.abs(x) == 6 || z == -24 || z == -18;
                Material tile = x == 0 ? Material.SEA_LANTERN : Material.SMOOTH_QUARTZ;
                world.getBlockAt(x, 87, z).setType(tile, false);
                if (edge) world.getBlockAt(x, 88, z).setType(Material.GLASS, false);
            }
        }
    }

    void show(int index, MapVote.Option option) {
        field.select(index);
        skyline.show(option.style());
        skyline.deck(option.style(), 8, -24, -18, 6);
        title = option.title();
    }

    Location stand(Cell floor, float yaw) {
        return new Location(world, floor.x() + 0.5, floor.y() + 1, floor.z() + 0.5, yaw, 6);
    }

    Location waiting() { return new Location(world, 0.5, 88, -21.5, 0, 23); }
    Location watch() { return new Location(world, 0.5, 85, -12, 0, 35); }

    static Cell floor(Location location) {
        return new Cell(location.getBlockX(), location.getBlockY() - 1, location.getBlockZ());
    }

    void close() throws IOException {
        if (!world.getPlayers().isEmpty() || !Bukkit.unloadWorld(world, false)) {
            throw new IOException("竞技场仍在使用，保留现场");
        }
        if (!folder.toRealPath().equals(folder) || !folder.getFileName().toString().equals(name)
                || !Files.readString(folder.resolve(".terrain-owner")).equals(name)) {
            throw new IOException("世界归属不匹配");
        }
        try (var paths = Files.walk(folder)) {
            var owned = paths.sorted(Comparator.reverseOrder()).toList();
            for (var entry : owned) {
                if (Files.isSymbolicLink(entry) || !entry.toRealPath().startsWith(folder)) {
                    throw new IOException("世界中存在外部路径");
                }
            }
            for (var entry : owned) Files.delete(entry);
        }
    }
}
