package cn.caotaicup.arena;

import java.util.List;
import java.util.UUID;

public class ObjectiveTest {
    public static void main(String[] args) {
        UUID a = UUID.randomUUID(), b = UUID.randomUUID();
        var rescue = new Round(List.of(a, b), false, Objective.RESCUE);
        for (int i = 0; i < 3; i++) rescue.fall(a);
        assert rescue.phase(1) == Round.Phase.PLAYING : "last survivor must wait for rescue";
        rescue.elapsed = Round.LIMIT;
        assert rescue.phase(2) == Round.Phase.FINISHED;
        var points = new Round(List.of(a, b), false, Objective.POINTS);
        points.seats.get(a).points = 6;
        for (int i = 0; i < 5; i++) points.fall(a);
        assert points.phase(1) == Round.Phase.PLAYING;
        assert points.winner().equals(a);
        points.seats.get(b).points = 6;
        assert points.winner() == null;
        points.leave(a, true, 2);
        assert points.phase(2) == Round.Phase.FINISHED;
        assert points.winner().equals(b);
        System.out.println("PASS: rescue, score, tie, fall, withdrawal");
    }
}
