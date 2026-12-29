package cn.caotaicup.lobby;

import java.util.UUID;
import static cn.caotaicup.lobby.HandGame.Hand.*;

public final class HandGameTests {
    public static void main(String[] args) {
        if (!HandGameTests.class.desiredAssertionStatus()) throw new IllegalStateException("Use -ea");
        UUID a = new UUID(1, 0), b = new UUID(2, 0), other = new UUID(3, 0);
        assert ROCK.versus(SHEARS) == 1 && SHEARS.versus(PAPER) == 1 && PAPER.versus(ROCK) == 1;
        for (var first : HandGame.Hand.values()) {
            for (var second : HandGame.Hand.values()) {
                var round = new HandGame(a, b, 100);
                assert !round.choose(a, first, 100) && !round.accept(a, 100);
                assert round.secondsLeft(100) == 15 && round.secondsLeft(119) == 15;
                assert round.secondsLeft(120) == 14 && round.secondsLeft(399) == 1;
                assert round.accept(b, 399) && !round.accept(b, 400);
                assert round.secondsLeft(399) == 15 && round.secondsLeft(699) == 0;
                assert !round.choose(other, first, 401);
                assert round.choose(a, first, 410) && !round.choose(a, second, 411);
                try {
                    round.opponent(b);
                    throw new AssertionError("A private hand leaked");
                } catch (IllegalStateException expected) {
                    assert !round.finished();
                }
                assert round.choose(b, second, 697) && round.finished();
                assert !round.choose(b, first, 698);
                assert round.own(a) == round.opponent(b) && round.own(b) == round.opponent(a);
                assert first.versus(second) == -second.versus(first);
                assert (first.versus(second) == 0) == (first == second);
            }
        }
        var expired = new HandGame(a, b, 0);
        assert !expired.accept(b, 300);
        var solo = HandGame.practice(a, ROCK, 0);
        assert solo.choose(a, PAPER, 1) && solo.finished() && solo.opponent(a) == ROCK;
        var idle = HandGame.practice(a, ROCK, 0);
        assert !idle.choose(a, PAPER, 300);
        System.out.println("PASS: 9 hand pairs, commitment, no premature reveal, timeout, solo");
    }
}
