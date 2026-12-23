package cn.caotaicup.players;

import java.io.IOException;
import java.nio.channels.FileChannel;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.nio.file.StandardOpenOption;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.util.Arrays;
import java.util.UUID;
import org.bukkit.entity.Player;

/**
 * The pre-game state outlives the server process. A reconnect point, on the other
 * hand, is meaningful only until its match ends. Based on Spirit Sky's Snapshots.
 */
public final class SnapshotStore {
    private final Path directory;

    SnapshotStore(Path directory) throws IOException {
        this.directory = Files.createDirectories(directory);
    }

    private Path file(UUID id) {
        return directory.resolve(id + ".snapshot");
    }

    public boolean pending(UUID id) {
        return !Files.notExists(file(id));
    }

    private static byte[] digest(byte[] data) {
        try {
            return MessageDigest.getInstance("SHA-256").digest(data);
        } catch (NoSuchAlgorithmException error) {
            throw new IllegalStateException(error);
        }
    }

    public void capture(Player player) throws IOException {
        UUID id = player.getUniqueId();
        if (pending(id)) throw new IOException("上一次状态尚未恢复");
        byte[] data = PlayerState.capture(player).encode();
        Path temp = Files.createTempFile(directory, id + "-", ".pending");
        try (var stream = Files.newOutputStream(temp)) {
            stream.write(digest(data));
            stream.write(data);
        }
        try (var channel = FileChannel.open(temp, StandardOpenOption.WRITE)) {
            channel.force(true);
        }
        Files.move(temp, file(id), StandardCopyOption.ATOMIC_MOVE);
    }

    public void restore(Player player) throws IOException {
        UUID id = player.getUniqueId();
        if (!pending(id)) return;
        Path path = file(id);
        byte[] bytes = Files.readAllBytes(path);
        if (bytes.length <= 32) throw new IOException("玩家快照不完整");
        byte[] data = Arrays.copyOfRange(bytes, 32, bytes.length);
        if (!MessageDigest.isEqual(Arrays.copyOf(bytes, 32), digest(data))) {
            throw new IOException("玩家快照校验失败");
        }
        PlayerState state = PlayerState.decode(data, id);
        state.apply(player, state.location());
        player.saveData();
        // Only retire a snapshot after replacement and save, never on partial failure.
        Files.move(path, directory.resolve(id + ".restored"), StandardCopyOption.ATOMIC_MOVE,
                StandardCopyOption.REPLACE_EXISTING);
    }
}
