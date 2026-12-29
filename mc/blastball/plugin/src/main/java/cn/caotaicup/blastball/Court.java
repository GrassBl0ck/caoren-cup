package cn.caotaicup.blastball;

import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

/** Integer (0,0) is the centre of the white block. Y=0 is the intact floor. */
final class Court {
    static final int END = 16;
    static final int EDGE = 10;
    static final int CORNER = 20;
    final int layout;

    Court() { this(0); }
    Court(int layout) { this.layout = layout; }

    static boolean spring(int x, int z) {
        int dx = Math.abs(x) - 8, dz = Math.abs(z) - 4;
        return dx * dx + dz * dz <= 4;
    }

    static boolean accelerator(int x) {
        return Math.abs(x) >= 4 && Math.abs(x) <= 10;
    }

    static boolean corner(int x, int z) {
        return Math.abs(x) + Math.abs(z) > CORNER;
    }
    static final double RADIUS = .46;
    static final double WALL_X = END + .5 - RADIUS;
    static final double WALL_Z = EDGE + .5 - RADIUS;

    record Cell(int x, int z) {
        static Cell at(double x, double z) {
            return new Cell((int) Math.floor(x + .5), (int) Math.floor(z + .5));
        }
    }

    private record Crater(Side side, Set<Cell> tiles) {}

    private final List<Crater> craters = new ArrayList<>();
    private final Set<Cell> holes = new HashSet<>();

    Set<Cell> holes() {
        return Set.copyOf(holes);
    }

    boolean pit(double x, double z) {
        return holes.contains(Cell.at(x, z));
    }

    void blast(Side side, double x, double z) {
        // A line decision still damages only the losing half. Never erase the white line.
        double centre = -side.attack * Math.max(1, Math.abs(x));
        Set<Cell> tiles = new HashSet<>();
        for (int i = -END; i <= END; i++) {
            if (Side.half(i) != side) continue;
            for (int j = -EDGE; j <= EDGE; j++) {
                if (layout == 2 && corner(i, j)) continue;
                if (Math.hypot(i - centre, j - z) <= 2.6) tiles.add(new Cell(i, j));
            }
        }
        var sameSide = craters.stream().filter(c -> c.side == side).toList();
        if (sameSide.size() >= 2) craters.remove(sameSide.getFirst());
        if (craters.size() >= 3) craters.removeFirst();
        craters.add(new Crater(side, tiles));
        // Overlapping craters own shared tiles until both have expired.
        holes.clear();
        for (var crater : craters) holes.addAll(crater.tiles);
    }

    static final class Ball {
        double x, y = 1.6, z;
        double vx, vy, vz;
        Side lastHalf;
        int residence;
        boolean banked;
        boolean popped;

        Ball(int serve, boolean practice) {
            vz = (serve % 2 == 0 ? 1 : -1) * .19;
            vx = practice ? -.28 : 0;
        }

        boolean hot() {
            return lastHalf != null && residence >= 50;
        }

        void shoot(double yaw, double pitch, double charge, boolean intercept) {
            double horizontal = intercept ? .94 : .72 + .61 * charge;
            double elevation = Math.clamp(-pitch / 45, -.7, 1);
            vx = -Math.sin(Math.toRadians(yaw)) * horizontal;
            vz = Math.cos(Math.toRadians(yaw)) * horizontal;
            vy = intercept ? .15 : Math.clamp(.19 + elevation * .24 + .10 * charge, .07, .52);
        }

        // Mirror around the 45-degree face, not the individual voxel stair steps.
        private void deflectCorner() {
            double excess = Math.abs(x) + Math.abs(z) - CORNER;
            if (excess <= 0) return;
            double sx = Math.signum(x), sz = Math.signum(z);
            x -= sx * excess / 2;
            z -= sz * excess / 2;
            double outward = vx * sx + vz * sz;
            if (outward <= 0) return;
            vx = (vx - sx * outward) * .96;
            vz = (vz - sz * outward) * .96;
            banked = true;
        }

        void step(Court court) {
            banked = false;
            popped = false;
            // No possession: a ball kept on one side comes under mounting return pressure.
            if (hot()) {
                int direction = lastHalf.attack;
                if (vx * direction < .46) vx += direction * .075;
            }
            vy -= .049;
            double maxSpeed = Math.max(Math.abs(vy), Math.max(Math.abs(vx), Math.abs(vz)));
            int steps = Math.max(1, (int) Math.ceil(maxSpeed / .18));
            for (int i = 0; i < steps; i++) {
                boolean belowFloor = y < RADIUS;
                x += vx / steps;
                z += vz / steps;
                y += vy / steps;
                if (Math.abs(x) > WALL_X) {
                    x = Math.clamp(x, -WALL_X, WALL_X);
                    vx *= -.86;
                    banked = true;
                }
                if (Math.abs(z) > WALL_Z) {
                    z = Math.clamp(z, -WALL_Z, WALL_Z);
                    if (court.layout == 0 && accelerator(Cell.at(x, z).x())) {
                        vz = Math.clamp(-vz * 1.22, -1.4, 1.4);
                        vx = Math.clamp(vx * 1.14, -1.4, 1.4);
                    } else vz *= -.86;
                    banked = true;
                }
                if (court.layout == 2) deflectCorner();
                boolean pit = court.pit(x, z);
                if (y < RADIUS - (pit ? 1 : 0)) {
                    boolean escapedLedge = !pit && belowFloor;
                    y = RADIUS - (pit ? 1 : 0);
                    if (pit || escapedLedge) {
                        // A pit bottom or rim launches the ball back above the playing surface.
                        vy = .61;
                        vx = Math.copySign(Math.max(.34, Math.abs(vx) * .82), -x);
                        popped = true;
                    } else if (court.layout == 1 && spring(Cell.at(x, z).x(), Cell.at(x, z).z())) {
                        vy = .58;
                        popped = true;
                    } else if (vy < 0) {
                        vy = -vy * .62;
                    }
                }
            }
            double drag = y <= RADIUS + .04 ? .976 : .995;
            vx *= drag;
            vz *= drag;
            if (Math.hypot(vx, vz) < .14) vz = Math.copySign(.16, vz);
            Side side = Side.half(x);
            if (side != null && side != lastHalf) {
                lastHalf = side;
                residence = 0;
            }
            if (lastHalf != null) residence++;
        }
    }
}
