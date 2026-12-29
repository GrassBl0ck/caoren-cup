package cn.caotaicup.ricochet;

import org.bukkit.Material;
import org.bukkit.util.Vector;

final class Bank {
    static Vector reflect(Vector velocity, Vector normal, Material wall) {
        Vector reflected = velocity.clone().subtract(normal.clone().multiply(2 * velocity.dot(normal)));
        if (wall == Material.ORANGE_CONCRETE)
            reflected.normalize().multiply(Math.min(2.3, velocity.length() * 1.4));
        return reflected;
    }

    static int delay(Material wall) {
        return wall == Material.PURPLE_CONCRETE ? 12 : 0;
    }
}
