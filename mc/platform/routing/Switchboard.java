package cn.caotaicup.routing;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.NoSuchFileException;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.UUID;

/** Same local protocol on the proxy and both Paper endpoints. No client-supplied paths or rosters. */
public final class Switchboard {
    public record Slot(String epoch, String mode, String pid) {
        public boolean running() { return !pid.equals("0"); }
    }

    private final Path root;
    private final Map<String, String> modes;

    public Switchboard(Path root) {
        this.root = root;
        var catalog = new LinkedHashMap<String, String>();
        for (String entry : System.getProperty("caotaicup.games", "bedwars=经典起床战争").split(",")) {
            String[] fields = entry.split("=", 2);
            if (fields.length != 2 || !fields[0].matches("[a-z][a-z0-9_]{0,23}") || fields[1].isBlank()
                    || catalog.putIfAbsent(fields[0], fields[1]) != null) {
                throw new IllegalArgumentException("玩法清单无效");
            }
        }
        modes = Collections.unmodifiableMap(catalog);
    }

    public Map<String, String> modes() { return modes; }

    public String read(String name) throws IOException {
        try {
            return Files.readString(root.resolve(name), StandardCharsets.US_ASCII).strip();
        } catch (NoSuchFileException absent) {
            return "";
        }
    }

    public void write(String name, String value) throws IOException {
        Path temp = Files.createTempFile(root, name, ".pending");
        try {
            Files.writeString(temp, value, StandardCharsets.US_ASCII);
            Files.move(temp, root.resolve(name), StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
        } finally {
            Files.deleteIfExists(temp);
        }
    }

    public Slot current() throws IOException {
        String[] fields = read("game.slot").split(" ");
        if (fields.length != 3 || !fields[0].matches("[a-f0-9]{32}")
                || !modes.containsKey(fields[1]) || !fields[2].matches("[0-9]+")) {
            throw new IOException("游戏服状态尚未就绪");
        }
        return new Slot(fields[0], fields[1], fields[2]);
    }

    public String checkpoint(Slot slot) throws IOException {
        if (!slot.running()) return "idle";
        String[] fields = read("game.round").split(" ");
        if (!slot.pid().equals(read("game.ready")) || fields.length != 2
                || !slot.epoch().equals(fields[0]) || !fields[1].matches("[a-zA-Z0-9:_-]{1,80}")) {
            throw new IOException("游戏服正在准备或结算");
        }
        return fields[1];
    }

    /** Only the proxy issues these, immediately before it connects a particular player. */
    public void issueArcade(UUID player, Slot slot, String key) throws IOException {
        if (!"partyhub".equals(slot.mode()) || !slot.running()) throw new IOException("小游戏未启动");
        write("arcade." + player, slot.epoch() + " " + (System.currentTimeMillis() + 60_000) + " " + key);
    }

    public String takeArcade(UUID player, String instance) throws IOException {
        String name = "arcade." + player;
        Path claim = root.resolve(name + "." + token());
        try {
            Files.move(root.resolve(name), claim, StandardCopyOption.ATOMIC_MOVE);
        } catch (NoSuchFileException missing) {
            return "";
        }
        try {
            String[] fields = Files.readString(claim, StandardCharsets.US_ASCII).split(" ", -1);
            if (fields.length != 3 || !fields[0].equals(instance) || !fields[1].matches("[0-9]{13}")
                    || Long.parseLong(fields[1]) < System.currentTimeMillis()) return "";
            return fields[2];
        } finally {
            Files.deleteIfExists(claim);
        }
    }

    public static String token() {
        return UUID.randomUUID().toString().replace("-", "");
    }

    public static byte[] request(Slot source, String checkpoint, String target) {
        return ("switch " + source.epoch() + " " + checkpoint + " " + target)
                .getBytes(StandardCharsets.US_ASCII);
    }
}
