package cn.caotaicup.vector;

import java.util.HashSet;
import org.bukkit.util.Vector;

public final class CubeTest {
    public static void main(String[] args) {
        for (var source : Cube.values()) {
            var seen = new HashSet<Cube>();
            for (int sign : new int[]{-1, 1}) {
                Vector right = new Vector(sign, 0, 0);
                Vector forward = new Vector(0, 0, sign);
                Vector diagonal = new Vector(sign * 2, 0, sign * 4);
                assert source.aimedWall(new Vector(), diagonal) == source.wall(forward);
                assert source.aimedWall(new Vector(sign * 9, 0, 0), diagonal) == source.wall(right);
                assert source.aimedWall(new Vector(sign * 9, 0, 0), forward) == source.wall(forward);
                assert source.aimedWall(new Vector(0, 0, sign * 9), right) == source.wall(right);
            }
            for (Vector direction : new Vector[]{new Vector(1,0,0), new Vector(-1,0,0),
                    new Vector(0,0,1), new Vector(0,0,-1)}) {
                var next = source.wall(direction);
                assert seen.add(next) && next != source;
                var velocity = new Vector(.82, -.34, .22);
                Vector out = next.local(source.absolute(velocity));
                assert Math.abs(out.length() - velocity.length()) < .000001;
                assert source.local(next.absolute(out)).equals(velocity);
                assert next.local(source.absolute(direction)).getY() == -1;
                for (int i = -10; i <= 10; i++) {
                    var arrival = source.destination(next, direction.clone().multiply(i));
                    assert arrival.getY() >= .1 && arrival.getY() <= 18.5;
                    assert Math.abs(arrival.getX()) <= 9.5 && Math.abs(arrival.getZ()) <= 9.5;
                    assert Math.abs(arrival.getY() - Math.min(18.5, 10.5 - i)) < .0001;
                }
            }
        }
        for (int layout = 0; layout < 3; layout++) {
            var seen = new HashSet<Cube>();
            for (int tick = 1; tick <= 1800; tick += 300) {
                Cube face = Cube.objective(tick, layout);
                assert seen.add(face);
                assert face.direction(Cube.objective(tick + 300, layout)).getY() == 0;
            }
        }
        System.out.println("PASS: all 24 oriented edges, 504 transfers, velocity, wall-to-floor rotation and route");
    }
}
