package cn.caotaicup.players;

import java.io.IOException;
import java.nio.file.Path;
import org.bukkit.plugin.java.JavaPlugin;

public final class CaotaiCupPlayers extends JavaPlugin {
    public SnapshotStore open(String game) throws IOException {
        if (!game.matches("[a-z][a-z0-9_-]*")) throw new IllegalArgumentException("玩法标识无效");
        Path directory = getDataFolder().toPath().resolve(game);
        return new SnapshotStore(directory);
    }
}
