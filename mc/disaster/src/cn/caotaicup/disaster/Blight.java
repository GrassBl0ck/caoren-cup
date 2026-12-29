package cn.caotaicup.disaster;

import java.util.HashSet;
import java.util.List;
import java.util.Set;
import org.bukkit.util.Vector;

/** A warning front advances only through still connected, destructible tiles. */
final class Blight {
    record Tile(int x, int z) {
        List<Tile> neighbours() {
            return List.of(new Tile(x + 1, z), new Tile(x - 1, z), new Tile(x, z + 1), new Tile(x, z - 1));
        }
    }

    final Set<Tile> deck = new HashSet<>();
    final Set<Tile> active = new HashSet<>();
    final Set<Tile> warning = new HashSet<>();

    void cut(Tile tile) {
        deck.remove(tile);
        active.remove(tile);
        warning.remove(tile);
    }

    Set<Tile> spread() {
        Set<Tile> next = new HashSet<>(warning);
        active.addAll(next);
        warning.clear();
        for (Tile tile : next) {
            for (Tile neighbour : tile.neighbours()) {
                if (deck.contains(neighbour) && !active.contains(neighbour)) warning.add(neighbour);
            }
        }
        return next;
    }

    // Pick a real player position at the densest cluster, not a midpoint over empty air.
    static Vector target(Vector storm, List<Vector> players) {
        int best = -1;
        Vector closest = storm;
        for (Vector p : players) {
            int count = 0;
            for (Vector neighbour : players) if (neighbour.distanceSquared(p) <= 25) count++;
            if (count > best || count == best && storm.distanceSquared(p) < storm.distanceSquared(closest)) {
                closest = p;
                best = count;
            }
        }
        return closest;
    }
}
