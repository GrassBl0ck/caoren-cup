package cn.caotaicup.menu;

import cn.caotaicup.routing.Switchboard;
import java.io.IOException;
import java.util.HashMap;
import java.util.Map;

/** Anonymous lobby hints only. The game rechecks every admission and start. */
public record ArcadeActivity(int people, boolean playing) {
    private static final String FILE = "arcade.activity";

    public ArcadeActivity {
        if (people <= 0) throw new IllegalArgumentException("人数无效");
    }

    public ArcadeActivity plus(ArcadeActivity other) {
        return new ArcadeActivity(Math.addExact(people, other.people), playing || other.playing);
    }

    static void publish(Switchboard board, String instance, Map<String, ArcadeActivity> rooms) throws IOException {
        var data = new StringBuilder(instance);
        rooms.forEach((key, room) -> data.append('\n').append(key).append(' ')
                .append(room.people()).append(' ').append(room.playing() ? 1 : 0));
        board.write(FILE, data.toString());
    }

    static Map<String, ArcadeActivity> read(Switchboard board) {
        try {
            var slot = board.current();
            if (!slot.running() || !"partyhub".equals(slot.mode()) || !slot.pid().equals(board.read("game.ready"))) {
                return Map.of();
            }
            String[] lines = board.read(FILE).split("\\R");
            if (!slot.epoch().equals(lines[0])) return Map.of();
            Map<String, ArcadeActivity> rooms = new HashMap<>();
            for (int i = 1; i < lines.length; i++) {
                String[] row = lines[i].split(" ");
                if (row.length != 3 || !(row[2].equals("0") || row[2].equals("1"))) return Map.of();
                var room = new ArcadeActivity(Integer.parseInt(row[1]), row[2].equals("1"));
                if (rooms.put(row[0], room) != null) return Map.of();
            }
            return Map.copyOf(rooms);
        } catch (IOException | IllegalArgumentException unavailable) {
            // A missing or old preview must never block opening the actual menu.
            return Map.of();
        }
    }
}
