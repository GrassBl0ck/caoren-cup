package cn.caotaicup.devour;

import org.bukkit.util.Vector;

final class Mass {
    static final int CAP = 12;
    private int amount;
    private final Vector inertia = new Vector();

    int amount() { return amount; }

    boolean eat() {
        if (amount == CAP) return false;
        amount++;
        return true;
    }

    boolean spend(int cost) {
        if (amount < cost) return false;
        amount -= cost;
        return true;
    }

    double scale() { return 1 + amount * .055; }

    double impact() { return .48 + amount * .1; }

    // Heavier bodies take longer to reverse their movement, not the camera.
    Vector steer(Vector input) {
        double turn = .74 / (1 + amount * .48);
        inertia.multiply(1 - turn).add(input.clone().multiply(turn));
        return inertia.clone().multiply(amount * .013);
    }

    static Vector recoil(Vector aim) {
        Vector kick = aim.clone().multiply(-1.15);
        return kick.setY(Math.max(-.2, kick.getY() + .18));
    }
}
