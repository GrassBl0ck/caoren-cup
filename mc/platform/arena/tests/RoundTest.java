package cn.caotaicup.arena;

import java.util.List;
import java.util.UUID;

public final class RoundTest {
    public static void main(String[] args) {
        UUID a = UUID.randomUUID(), b = UUID.randomUUID(), c = UUID.randomUUID();
        var game = new Round(List.of(a, b), false);
        assert game.hit(a, b);
        assert game.fall(a).equals(b);
        assert !game.hit(a, b);
        assert game.hit(a, a);
        assert game.seats.get(b).knockouts == 1;
        game.elapsed = 41;
        assert game.hit(a, b);
        game.elapsed += 122;
        assert game.fall(a) == null;
        game.leave(b, false, 200);
        game.leave(b, false, 201);
        assert game.seats.get(b).lives == 2;
        assert game.phase(799) == Round.Phase.WAITING;
        assert game.rejoin(b, 799);
        assert !game.rejoin(b, 799);
        assert game.phase(800) == Round.Phase.PLAYING;
        game.leave(b, false, 810);
        assert !game.rejoin(b, 1410);
        assert game.phase(1410) == Round.Phase.FINISHED && game.winner().equals(a);
        var training = new Round(List.of(c), true);
        for (int i = 0; i < 12; i++) training.fall(c);
        assert training.seats.get(c).lives == 3;
        training.leave(c, true, 5);
        assert training.phase(6) == Round.Phase.CANCELLED;
        var tie = new Round(List.of(a, b), false);
        tie.elapsed = Round.LIMIT;
        assert tie.phase(0) == Round.Phase.FINISHED && tie.winner() == null;
        for (int i = 0; i < 3; i++) {
            tie.fall(a);
            tie.fall(b);
        }
        assert tie.winner() == null;
        var empty = new Round(List.of(a, b), false);
        empty.leave(a, false, 1);
        empty.leave(b, false, 1);
        assert empty.phase(1) == Round.Phase.CANCELLED;
        System.out.println("轮次：连击归属、重生保护、一次掉线只扣一命、重连边界、平局和单人训练通过");
    }
}
