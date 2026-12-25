package cn.caotaicup.lobby;

import static cn.caotaicup.lobby.LobbyChallenge.*;
import java.util.HashSet;
import java.util.Random;

/** Run with -ea, no server or player data needed. */
public final class LobbyTests {
    private static Event stand(LobbyChallenge game, Point floor, long time) {
        return game.step(floor.x() + .5, floor.y() + 1, floor.z() + .5, true, time);
    }

    private static void parkour() {
        var game = new LobbyChallenge(new Random(0));
        assert ISLANDS.size() == 17 && new HashSet<>(ISLANDS).size() == 17;
        assert stand(game, ISLANDS.getLast(), 0) == Event.NONE;
        assert stand(game, START, 100) == Event.START;
        assert stand(game, START, 300) == Event.NONE;
        assert game.step(565, 131, -336.5, true, 500) == Event.NONE;
        assert game.step(565, 125, -339, true, 550) == Event.FALL;
        assert game.checkpoint().equals(START);
        assert stand(game, START, 600) == Event.NONE;
        assert game.step(565.5, 134, -342.5, true, 700) == Event.NONE;
        assert game.step(565.5, 133, -342.5, false, 800) == Event.NONE;
        assert stand(game, ISLANDS.get(1), 900) == Event.NONE;
        for (int i = 0; i < ISLANDS.size(); i++) {
            long time = 1000 + 500L * i;
            Point next = ISLANDS.get(i);
            assert game.next().equals(next);
            assert game.passed() == i;
            boolean last = i == ISLANDS.size() - 1;
            assert stand(game, next, time) == (last ? Event.FINISH : Event.CHECKPOINT);
            assert game.passed() == i + 1 && game.checkpoint().equals(next);
            if (!last) {
                assert game.step(next.x(), 110, next.z(), true, time + 100) == Event.FALL;
                assert stand(game, next, time + 200) == Event.NONE;
                assert game.elapsed(time + 200) == time + 100;
            }
        }
        assert game.elapsed(9000) == 8900;
        assert game.phase() == Phase.IDLE;
        assert stand(game, ISLANDS.getLast(), 9050) == Event.NONE;
        assert stand(game, START, 9100) == Event.START;
        assert game.passed() == 0;
        assert stand(game, LANDING, 9200) == Event.CANCEL;
        assert stand(game, START, 9300) == Event.START;
        game.cancel();
        assert stand(game, ISLANDS.getFirst(), 9400) == Event.NONE;
        assert game.phase() == Phase.IDLE;
    }

    private static void launch() {
        var game = new LobbyChallenge(new Random(1));
        assert stand(game, PAD, 100) == Event.LAUNCH;
        assert stand(game, PAD, 150) == Event.NONE;
        assert game.step(565, 138, -317, true, 500) == Event.NONE;
        assert stand(game, LANDING, 1100) == Event.LAND;
        assert stand(game, PAD, 1200) == Event.NONE;
        assert stand(game, PAD, 3100) == Event.NONE; // No repeated bounce while standing still.
        assert stand(game, LANDING, 3200) == Event.NONE;
        assert stand(game, PAD, 3300) == Event.LAUNCH;
        game.cancel();
        assert stand(game, LANDING, 3400) == Event.NONE;
        assert stand(game, PAD, 3500) == Event.NONE;
        assert stand(game, LANDING, 3600) == Event.NONE;
        assert stand(game, PAD, 6300) == Event.LAUNCH;
        assert stand(game, PAD, 9100) == Event.LAND;
        assert stand(game, ISLANDS.getLast(), 9200) == Event.NONE;
        assert game.passed() == 0;
    }

    private static void shooting() {
        var first = new LobbyChallenge(new Random(2));
        var second = new LobbyChallenge(new Random(3));
        assert !first.fire(TARGETS.getFirst(), 0);
        assert stand(first, LINE, 100) == Event.READY;
        assert stand(second, LINE, 100) == Event.READY;
        assert stand(first, LINE, 40_000) == Event.NONE; // Looking does not start the clock.
        assert !first.fire(null, 41_000);
        assert first.phase() == Phase.SHOOT;
        Point lit = first.target();
        assert first.fire(lit, 41_500);
        assert !lit.equals(first.target()) && !first.fire(lit, 41_600);
        assert first.fire(first.target(), 70_999);
        assert !first.fire(first.target(), 71_000);
        assert stand(first, LINE, 71_001) == Event.TIME_UP;
        assert first.hits() == 2 && second.hits() == 0;
        assert stand(first, LINE, 71_500) == Event.NONE;
        assert first.fire(first.target(), 72_000) && first.hits() == 1;
        assert stand(first, START, 72_500) == Event.CANCEL;
        assert first.hits() == 0 && first.phase() == Phase.IDLE;
        assert second.fire(second.target(), 72_500);
        assert second.leave(72_501) == Event.CANCEL;
        assert second.hits() == 0;
        assert stand(second, LINE, 103_000) == Event.READY;
        assert !second.fire(null, 104_000);
        assert stand(second, LINE, 134_000) == Event.TIME_UP && second.hits() == 0;
    }

    private static void shootingDeadline() {
        for (long elapsed : new long[]{29_999, 30_000, 30_001, 30_040}) {
            for (boolean teleport : new boolean[]{false, true}) {
                var game = new LobbyChallenge(new Random(8));
                assert stand(game, LINE, 0) == Event.READY;
                assert game.fire(game.target(), 1_000);
                assert game.step(565, 134, -271.1, true, 30_990) == Event.NONE;
                long now = 1_000 + elapsed;
                Event result = teleport ? game.leave(now) : game.step(565, 134, -270.9, true, now);
                boolean completed = elapsed >= ROUND_MS;
                assert result == (completed ? Event.TIME_UP : Event.CANCEL) : elapsed;
                assert game.hits() == (completed ? 1 : 0);
                assert game.phase() == Phase.IDLE;
                if (completed) {
                    assert improves(false, 0L, game.hits());
                    assert !improves(false, 1L, game.hits());
                    assert !improves(false, 2L, game.hits());
                }
                // A quit/teleport and the next tick cannot settle or revive this round.
                assert game.leave(now) == Event.NONE;
                assert game.step(565, 134, -270.9, true, now + 50) == Event.NONE;
                assert stand(game, LINE, now + 100) == Event.READY;
                assert !game.fire(null, now + 120) && game.hits() == 0;
                assert stand(game, LINE, now + 120 + ROUND_MS) == Event.TIME_UP;
                assert game.leave(now + 120 + ROUND_MS) == Event.NONE;
            }
        }
        System.out.println("PASS: R8 walk/teleport/quit at 29999, 30000, 30001, 30040 ms, no duplicate score");
    }

    public static void main(String[] args) {
        if (!LobbyTests.class.desiredAssertionStatus()) throw new IllegalStateException("Use -ea");
        parkour();
        launch();
        shooting();
        shootingDeadline();
        assert improves(true, null, 2000) && improves(true, 2000L, 1999);
        assert !improves(true, 2000L, 2000) && !improves(true, 2000L, 2010);
        assert improves(false, null, 0) && improves(false, 2L, 3);
        assert !improves(false, 3L, 2) && !improves(false, 3L, 3);
        System.out.println("PASS: 17 islands, drops, skips, pad, range, timing, isolation, cancellation, bests");
    }
}
