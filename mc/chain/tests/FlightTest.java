package cn.caotaicup.chain;

import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.util.Vector;

public final class FlightTest {
    private static final int FLOOR = 96;
    private static final double TOP = FLOOR + 1 + Flight.HALF;

    public static void main(String[] args) {
        Flight.Floor plank = (x, z) -> x == 0 && z == 0 ? Material.OAK_PLANKS : Material.AIR;
        // The end centre misses the last tile, but the moving cube hits the top first.
        Location at = new Location(null, .82, TOP + .08, .5);
        Vector v = new Vector(1.02, -.88, 0);
        assert Flight.step(at, v, FLOOR, plank) == Material.OAK_PLANKS;
        assert at.getY() == TOP && v.getY() > 0;

        // A partially overhanging cube stays on the lip. The physical and visible bottoms agree.
        at.set(1.25, TOP + .2, .5);
        v.setX(0).setY(-.25);
        for (int i = 0; i < 60; i++) {
            Flight.step(at, v, FLOOR, plank);
            assert at.getY() - Flight.SIDE / 2 >= FLOOR + 1;
        }
        assert v.getY() == 0;
        Flight.step(at, v, FLOOR, (x, z) -> Material.AIR);
        assert at.getY() < TOP : "support was destroyed";
        assert Flight.step(at, v, FLOOR, plank) == Material.OAK_PLANKS;
        assert at.getY() == TOP : "floor restored under bomb";

        // Actual gap; a side collision must not boost the bomb back onto the planks.
        at.set(-.55, TOP + .03, .5);
        v.setX(.84).setY(-.6);
        assert Flight.step(at, v, FLOOR, plank) == Material.AIR;
        assert at.getY() < TOP && at.getX() <= -Flight.SIDE / 2;
        assert v.getX() == 0 && v.getY() < 0;
        at.set(-.55, TOP, .5);
        v.setX(.84).setY(0);
        for (int i = 0; i < 10; i++) Flight.step(at, v, FLOOR, plank);
        assert at.getY() < FLOOR - Flight.HALF : "snapped up after hitting the side";
        at.set(.5, FLOOR - .5, .5);
        v.setY(.8);
        assert Flight.step(at, v, FLOOR, plank) == Material.AIR;
        assert at.getY() + Flight.SIDE / 2 <= FLOOR && v.getY() == 0;

        // Use the material at impact, never the far-side lane. Then check gradual steering.
        at.set(.9, TOP + .01, .5);
        v.setX(.9).setY(-.5);
        assert Flight.step(at, v, FLOOR, (x, z) -> x == 0 ? Material.OAK_PLANKS : Material.CYAN_CONCRETE)
                == Material.OAK_PLANKS;
        at.set(7.5, TOP, .5);
        v.setX(.9).setY(0);
        Flight.Floor lane = (x, z) -> Material.CYAN_CONCRETE;
        Flight.step(at, v, FLOOR, lane);
        assert v.getX() > 0 : "lane reversed a throw in one tick";
        for (int i = 0; i < 8; i++) Flight.step(at, v, FLOOR, lane);
        assert v.getX() < 0 && at.getX() < 7.5;

        Flight.Floor dock = (x, z) -> x == 0 && z == 0 ? Material.AIR : Material.OAK_PLANKS;
        at.set(.5, TOP, .5);
        v.zero();
        for (int i = 0; i < 10; i++) Flight.step(at, v, FLOOR, dock);
        assert at.getY() < FLOOR - Flight.HALF;
        // Sweep across the hole from every direction, at both throw and return speeds.
        for (int degrees = 0; degrees < 360; degrees++) {
            double angle = Math.toRadians(degrees);
            for (int i = 0; i <= 20; i++) {
                at.set(.5, TOP + i * .04, .5);
                v.setX(Math.cos(angle) * 1.02).setY(-.96).setZ(Math.sin(angle) * 1.02);
                Flight.step(at, v, FLOOR, dock);
                if (at.getY() < TOP) {
                    assert Math.abs(at.getX() - .5) + Flight.SIDE / 2 <= .5;
                    assert Math.abs(at.getZ() - .5) + Flight.SIDE / 2 <= .5;
                }
            }
        }
        System.out.println("连锁：实心地板、边沿、真洞、侧面、底面、蓝色地板及 7560 条斜向路径通过");
    }
}
