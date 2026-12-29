package cn.caotaicup.grapple;

import org.bukkit.util.Vector;

public final class RopeTest {
    public static void main(String[] args) {
        var initial = new Vector(.72, -.44, 0);
        var next = Rope.swing(initial, new Vector(0, 9, 0));
        assert next.getX() == initial.getX();
        assert next.getY() > initial.getY();
        for (int tick = 0; tick < 20; tick++) next = Rope.swing(next, new Vector(0, 9, 0));
        assert next.getY() > .8 && next.length() <= 1.9;
        assert Rope.through(new Vector(-1, 1, .5), new Vector(2, 2, .5), 0);
        assert !Rope.through(new Vector(-1, 1, 3), new Vector(2, 2, 3), 0);
        assert !Rope.through(new Vector(-1, 4, .5), new Vector(2, 4, .5), 0);
        System.out.println("PASS: rope pull, tangential speed, cap, gate aperture");
    }
}
