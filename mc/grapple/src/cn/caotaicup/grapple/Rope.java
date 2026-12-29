package cn.caotaicup.grapple;

import org.bukkit.util.Vector;

final class Rope {
    /** Dampen only motion along the rope: a swing must keep its tangential speed. */
    static Vector swing(Vector velocity, Vector toHook) {
        if (toHook.lengthSquared() < .01) return velocity;
        double distance = toHook.length();
        Vector axis = toHook.clone().multiply(1 / distance);
        double radial = velocity.dot(axis);
        double drive = Math.min(.36, distance * .045);
        double delta = Math.clamp(drive - Math.max(0, radial - .82) * .55, -.25, .36);
        Vector result = velocity.clone().add(axis.multiply(delta));
        if (result.lengthSquared() > 3.61) result.normalize().multiply(1.9);
        return result;
    }

    static boolean through(Vector before, Vector now, int centerZ) {
        if ((before.getX() < .5) == (now.getX() < .5)) return false;
        double t = (.5 - before.getX()) / (now.getX() - before.getX());
        double z = before.getZ() + t * (now.getZ() - before.getZ());
        double y = before.getY() + t * (now.getY() - before.getY());
        return Math.abs(z - (.5 + centerZ)) <= 2.2 && y >= 0 && y <= 3.2;
    }
}
