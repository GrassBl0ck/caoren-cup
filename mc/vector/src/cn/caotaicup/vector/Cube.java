package cn.caotaicup.vector;

import org.bukkit.util.Vector;

/**
 * The six flat collision rooms are local views of the same hollow cube.
 * "up" points inward. Each trip rotates by changing basis, never by zeroing velocity.
 */
enum Cube {
    BOTTOM("底面", new Vector(0, 1, 0), new Vector(0, 0, 1)),
    EAST("东面", new Vector(-1, 0, 0), new Vector(0, 0, 1)),
    NORTH("北面", new Vector(0, 0, 1), new Vector(0, -1, 0)),
    TOP("顶面", new Vector(0, -1, 0), new Vector(0, 0, -1)),
    WEST("西面", new Vector(1, 0, 0), new Vector(0, 0, 1)),
    SOUTH("南面", new Vector(0, 0, -1), new Vector(0, 1, 0));

    static final double RADIUS = 10.5;
    static final int STRIDE = 28;
    private static final Cube[] ROUTE = values();
    final String title;
    private final Vector up;
    private final Vector right;
    private final Vector forward;

    Cube(String title, Vector up, Vector forward) {
        this.title = title;
        this.up = up;
        this.forward = forward;
        right = up.clone().crossProduct(forward);
    }

    static Cube objective(int tick, int layout) {
        int shift = Math.max(0, tick - 1) / 300;
        return ROUTE[Math.floorMod(layout == 2 ? -shift : shift, ROUTE.length)];
    }

    Vector local(Vector vector) {
        return new Vector(vector.dot(right), vector.dot(up), vector.dot(forward));
    }

    Vector absolute(Vector local) {
        return right.clone().multiply(local.getX()).add(up.clone().multiply(local.getY()))
                .add(forward.clone().multiply(local.getZ()));
    }

    // Relative to the room centre. Off centre, the nearest wall need not be
    // perpendicular to the strongest component of the look direction.
    Cube aimedWall(Vector feet, Vector look) {
        double tx = travelToWall(feet.getX(), look.getX());
        double tz = travelToWall(feet.getZ(), look.getZ());
        return wall(tx < tz ? new Vector(look.getX(), 0, 0) : new Vector(0, 0, look.getZ()));
    }

    private static double travelToWall(double offset, double speed) {
        return speed == 0 ? Double.POSITIVE_INFINITY : (Math.copySign(RADIUS, speed) - offset) / speed;
    }

    Cube wall(Vector look) {
        Vector direction = Math.abs(look.getX()) > Math.abs(look.getZ())
                ? new Vector(Math.copySign(1, look.getX()), 0, 0)
                : new Vector(0, 0, Math.copySign(1, look.getZ()));
        Vector nextUp = absolute(direction).multiply(-1);
        for (Cube face : ROUTE) if (face.up.equals(nextUp)) return face;
        throw new IllegalStateException("找不到相邻面");
    }

    Vector direction(Cube goal) { return local(goal.up).multiply(-1); }

    Vector destination(Cube next, Vector feet) {
        // Feet are relative to the floor centre, not the cube centre.
        Vector offset = feet.clone().setY(feet.getY() - RADIUS);
        Vector result = next.local(absolute(offset));
        return result.setX(Math.clamp(result.getX(), -9.5, 9.5))
                .setZ(Math.clamp(result.getZ(), -9.5, 9.5))
                .setY(Math.clamp(result.getY() + RADIUS, .1, 18.5));
    }
}
