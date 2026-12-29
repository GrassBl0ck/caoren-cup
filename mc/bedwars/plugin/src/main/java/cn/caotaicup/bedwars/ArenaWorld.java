package cn.caotaicup.bedwars;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.Comparator;
import java.util.List;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CompletionException;
import org.bukkit.Bukkit;
import org.bukkit.World;
import org.bukkit.WorldCreator;
import org.bukkit.WorldType;
import org.bukkit.plugin.java.JavaPlugin;

/** One disposable 26.4.1 dimension. Only the game thread touches Bukkit. */
final class ArenaWorld {
    private final JavaPlugin plugin;
    private final String name;
    private final Path template;
    private final Path folder;
    private World world;

    ArenaWorld(JavaPlugin plugin, World lobby, UUID matchId, Path source) throws IOException {
        this.plugin = plugin;
        name = "ctcbw_" + matchId.toString().replace("-", "");
        template = source.resolve("template").toRealPath();
        if (!template.startsWith(plugin.getDataFolder().toPath().toRealPath())) throw new IOException("模板路径无效");
        Path dimensions = Bukkit.getWorldContainer().toPath().resolve(lobby.getName())
                .resolve("dimensions/minecraft").toRealPath();
        folder = dimensions.resolve(name);
        if (Files.exists(folder) || Bukkit.getWorld(name) != null || template.startsWith(dimensions)) {
            throw new IOException("临时地图路径不独立");
        }
    }

    World world() {
        return world;
    }

    CompletableFuture<Void> prepare() {
        return CompletableFuture.runAsync(() -> {
            try {
                Files.createDirectory(folder);
                Files.writeString(folder.resolve(".ctcbw-owner"), name);
                for (String type : List.of("region", "entities", "poi")) {
                    Path source = template.resolve(type);
                    if (!Files.exists(source) && !type.equals("region")) continue;
                    if (!source.toRealPath().getParent().equals(template) || Files.isSymbolicLink(source)) {
                        throw new IOException("拒绝模板目录链接");
                    }
                    Path target = Files.createDirectory(folder.resolve(type));
                    try (var files = Files.list(source)) {
                        for (Path file : files.toList()) {
                            String entry = file.getFileName().toString();
                            if (!entry.matches("(r\\.-?\\d+\\.-?\\d+\\.mca|c\\.-?\\d+\\.-?\\d+\\.mcc)")
                                    || Files.isSymbolicLink(file) || !Files.isRegularFile(file)) {
                                throw new IOException("模板区块文件无效：" + entry);
                            }
                            Files.copy(file, target.resolve(entry));
                        }
                    }
                }
            } catch (IOException error) {
                throw new CompletionException(error);
            }
        });
    }

    void load(ArenaMap map) throws IOException {
        if (world != null || Bukkit.getWorld(name) != null) throw new IOException("地图已加载");
        // Unpopulated region slots must stay void even when the main world uses normal terrain.
        var creator = new WorldCreator(name).type(WorldType.FLAT).generateStructures(false)
                .generatorSettings("""
                        {"layers":[{"block":"minecraft:air","height":1}],"biome":"minecraft:the_void","structure_overrides":[]}
                        """);
        world = Bukkit.createWorld(creator);
        if (world == null || !world.getWorldFolder().toPath().toRealPath().equals(folder)) {
            throw new IOException("服务端世界路径不符合 26.4.1 约定");
        }
        world.setAutoSave(false);
        cn.caotaicup.core.CaotaiCupCore.configureMinigame(world);
        map.validate(world);
        for (var base : map.bases()) {
            var spawn = base.spawn(world);
            world.addPluginChunkTicket(spawn.getBlockX() >> 4, spawn.getBlockZ() >> 4, plugin);
        }
    }

    CompletableFuture<Void> retire() throws IOException {
        if (world == null || !world.getPlayers().isEmpty() || !Bukkit.unloadWorld(world, false)) {
            throw new IOException("临时世界仍在使用，已停止开局");
        }
        world = null;
        return deleteOwnedCopy();
    }

    CompletableFuture<Void> discardFailedLoad() throws IOException {
        if (world != null) return retire();
        if (Bukkit.getWorld(name) != null) throw new IOException("临时世界尚未卸载");
        if (!Files.isRegularFile(folder.resolve(".ctcbw-owner"))) return CompletableFuture.completedFuture(null);
        return deleteOwnedCopy();
    }

    private CompletableFuture<Void> deleteOwnedCopy() {
        return CompletableFuture.runAsync(() -> {
            try {
                if (!folder.toRealPath().equals(folder) || !folder.getFileName().toString().equals(name)
                        || !Files.readString(folder.resolve(".ctcbw-owner")).equals(name)) {
                    throw new IOException("临时世界归属不匹配");
                }
                List<Path> owned;
                try (var paths = Files.walk(folder)) {
                    owned = paths.sorted(Comparator.reverseOrder()).toList();
                }
                for (Path entry : owned) {
                    if (Files.isSymbolicLink(entry) || !entry.toRealPath().startsWith(folder)) {
                        throw new IOException("临时世界包含外部路径");
                    }
                }
                for (Path entry : owned) Files.delete(entry);
            } catch (IOException error) {
                throw new CompletionException(error);
            }
        });
    }
}
