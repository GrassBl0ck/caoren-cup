package cn.caotaicup.arena;

import java.util.ArrayDeque;
import java.util.HashSet;
import org.bukkit.Material;

public final class PathsTest {
    record Cell(int x, int z) {}
    public static void main(String[] args) {
        for (boolean gravity : new boolean[]{false, true}) {
            for (int map = 0; map < 3; map++) {
                for (int size = 10; size <= 16; size++) check(gravity, map, size);
            }
        }
        System.out.println("PASS: six arenas, seven shrink states, all spawn rings 2-10 players");
    }

    static void check(boolean gravity, int map, int size) {
        var queue = new ArrayDeque<Cell>();
        var seen = new HashSet<Cell>();
        queue.add(new Cell(0, 0));
        while (!queue.isEmpty()) {
            Cell c = queue.removeFirst();
            if (Field.tile(gravity, map, size, c.x, c.z) == Material.AIR || !seen.add(c)) continue;
            for (int sign : new int[]{-1, 1}) {
                queue.add(new Cell(c.x + sign, c.z));
                queue.add(new Cell(c.x, c.z + sign));
            }
        }
        for (int n = 2; n <= 10; n++) {
            for (int index = 0; index < n; index++) {
                double angle = index * 2 * Math.PI / n;
                var spawn = new Cell((int) Math.round(9 * Math.cos(angle)), (int) Math.round(9 * Math.sin(angle)));
                assert seen.contains(spawn) : spawn;
            }
        }
        for (int x = -size; x <= size; x++) for (int z = -size; z <= size; z++) {
            Material tile = Field.tile(gravity, map, size, x, z);
            assert tile == Field.tile(gravity, map, size, -x, -z);
            if (tile != Material.AIR) assert seen.contains(new Cell(x,z)) : "unreachable floor";
        }
    }
}
