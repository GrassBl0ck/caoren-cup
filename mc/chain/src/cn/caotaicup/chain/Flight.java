package cn.caotaicup.chain;

import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.util.Vector;

/** Sweep a TNT cube against the one-block-thick, destructible arena floor. */
final class Flight {
    static final float SIDE = .62f;
    // Model half-width plus one unit of network position precision.
    static final double HALF = SIDE / 2 + 1.0 / 4096;

    interface Floor {
        Material tile(int x, int z);
    }

    /** Move the centre and update velocity. Only a top landing triggers a tile. */
    static Material step(Location at, Vector velocity, int floor, Floor tiles) {
        double dx = velocity.getX(), dz = velocity.getZ();
        double dy = velocity.getY() - .044;
        velocity.setY(dy);
        double top = floor + 1 + HALF, bottom = floor - HALF;
        double y = at.getY();
        // A spawn can rebuild a tile under an existing bomb between two ticks.
        if (y < top && y >= floor + 1 && support(at.getX(), at.getZ(), tiles) != Material.AIR) {
            at.setY(top);
            y = top;
        }
        if (Math.min(y, y + dy) > top || Math.max(y, y + dy) < bottom) {
            at.add(velocity);
            return Material.AIR;
        }

        // Use the footprint at the instant the cube reaches the floor, not its
        // centre at the end of the tick. Allow a hole only if the whole cube fits.
        if (dy < 0 && y >= top) {
            double t = (top - y) / dy;
            double x = at.getX() + dx * t, z = at.getZ() + dz * t;
            Material tile = support(x, z, tiles);
            if (tile != Material.AIR) {
                velocity.multiply(.64);
                velocity.setY(velocity.getY() < -.10 ? -velocity.getY() * .56 : 0);
                if (tile == Material.CYAN_CONCRETE) {
                    double target = Math.clamp(.5 - x, -.66, .66);
                    velocity.setX(velocity.getX() + Math.clamp(target - velocity.getX(), -.24, .24));
                }
                at.set(x + velocity.getX() * (1 - t), top, z + velocity.getZ() * (1 - t));
                return tile;
            }
        }
        if (dy > 0 && y <= bottom) {
            double t = (bottom - y) / dy;
            if (support(at.getX() + dx * t, at.getZ() + dz * t, tiles) != Material.AIR) {
                at.add(dx, bottom - y, dz);
                velocity.setY(0);
                return Material.AIR;
            }
        }

        // A bomb in a gap may hit a vertical face but must not bounce back up
        // through the floor. Clip the horizontal motion at the first such face.
        double x = at.getX(), z = at.getZ(), stop = 1;
        for (int i = cell(Math.min(x, x + dx) - HALF); i <= cell(Math.max(x, x + dx) + HALF); i++) {
            for (int j = cell(Math.min(z, z + dz) - HALF); j <= cell(Math.max(z, z + dz) + HALF); j++) {
                if (tiles.tile(i, j) == Material.AIR) continue;
                double t = Math.max(entry(x, dx, i), entry(z, dz, j));
                if (t < 0 || t > stop || y + dy * t > top || y + dy * t < bottom) continue;
                if (Math.abs(x + dx * t - (i + .5)) > .5 + HALF + 1e-9
                        || Math.abs(z + dz * t - (j + .5)) > .5 + HALF + 1e-9) continue;
                stop = t;
            }
        }
        at.add(dx * stop, dy, dz * stop);
        if (stop < 1) velocity.setX(0).setZ(0);
        return Material.AIR;
    }

    private static double entry(double origin, double delta, int block) {
        if (delta == 0) return Double.NEGATIVE_INFINITY;
        return ((delta > 0 ? block - HALF : block + 1 + HALF) - origin) / delta;
    }

    // A coloured neighbour cannot redirect a bomb centred on ordinary wood.
    private static Material support(double x, double z, Floor tiles) {
        Material best = Material.AIR;
        double distance = Double.POSITIVE_INFINITY;
        // Merely touching a vertical face does not provide support on the next tick.
        for (int i = cell(x - HALF + 1e-9); i <= cell(x + HALF - 1e-9); i++) {
            for (int j = cell(z - HALF + 1e-9); j <= cell(z + HALF - 1e-9); j++) {
                Material tile = tiles.tile(i, j);
                if (tile == Material.AIR) continue;
                double dx = x - (i + .5), dz = z - (j + .5);
                double d = dx * dx + dz * dz;
                if (d < distance) {
                    best = tile;
                    distance = d;
                }
            }
        }
        return best;
    }

    private static int cell(double n) { return (int) Math.floor(n); }
}
