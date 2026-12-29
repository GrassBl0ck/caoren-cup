package cn.caotaicup.blastball;

import java.util.ArrayList;
import java.util.List;
import java.util.Random;
import java.util.UUID;

import static cn.caotaicup.blastball.Match.*;
import static cn.caotaicup.blastball.Side.*;

public final class MatchTests {
    private static final UUID A = new UUID(0, 1);
    private static final UUID B = new UUID(0, 2);
    private static final UUID C = new UUID(0, 3);

    private static Match start() {
        Match game = new Match(List.of(A, B), false, RED);
        for (int i = 1; i < SERVE; i++) assert game.tick() == Event.NONE;
        assert game.tick() == Event.LAUNCH;
        return game;
    }

    private static void roster() {
        var roster = new ArrayList<UUID>();
        for (int i = 1; i <= 13; i++) {
            roster.add(new UUID(0, i));
            try {
                var game = new Match(roster, false, BLUE);
                assert i >= 2 && i <= MAX;
                assert roster.stream().filter(id -> game.seat(id).side == RED).count() == i / 2;
            } catch (IllegalArgumentException expected) {
                assert i == 1 || i == 13;
            }
        }
        try {
            new Match(List.of(A, A), false, RED);
            throw new AssertionError("duplicate player");
        } catch (IllegalArgumentException expected) {
            assert expected.getMessage().contains("重复");
        }
        assert new Match(List.of(A), true, BLUE).seat(A).side == RED;
    }

    private static void court() {
        var court = new Court();
        var ball = new Court.Ball(1, false);
        ball.x = Court.WALL_X - .1;
        ball.z = Court.WALL_Z - .1;
        ball.vx = ball.vz = 1.4;
        ball.step(court);
        assert ball.vx < 0 && ball.vz < 0 && ball.banked;
        court.blast(RED, -5, 0);
        court.blast(RED, -8, 0);
        court.blast(BLUE, 7, 9);
        court.blast(RED, -14, -8);
        assert !court.pit(-4, 0) && court.pit(-7, 0) && court.pit(-14, -8);
        court.blast(BLUE, 13, 7);
        assert !court.pit(-7, 0) && court.pit(7, 9);
        court.blast(RED, -.1, 0);
        assert court.pit(-1, 0) && !court.pit(0, 0) && !court.pit(1, 0);
        ball = new Court.Ball(1, false);
        ball.x = -1;
        ball.z = 0;
        ball.y = -.5;
        ball.vy = -.3;
        ball.step(court);
        assert ball.popped && ball.vy > .4 && ball.vx > .2;
        ball = new Court.Ball(1, false);
        ball.x = -12;
        for (int i = 0; i < 100; i++) ball.step(new Court());
        assert ball.lastHalf == BLUE : "stalled ball must return across centre";
        var random = new Random(210);
        for (int i = 0; i < 100_000; i++) {
            if (i % 31 == 0) ball.shoot(random.nextDouble() * 360, random.nextDouble() * 180 - 90,
                    random.nextDouble(), i % 2 == 0);
            ball.step(court);
            assert Math.abs(ball.x) <= Court.WALL_X && Math.abs(ball.z) <= Court.WALL_Z;
            assert ball.y >= Court.RADIUS - 1 && ball.y < 10;
        }
    }

    private static void courts() {
        for (int sign : List.of(1, -1)) {
            var ball = new Court.Ball(1, false);
            ball.x = sign * 7;
            ball.z = Court.WALL_Z - .05;
            ball.vz = .65;
            ball.step(new Court(0));
            assert ball.banked && ball.vz < -.7;
            ball.x = sign * 8;
            ball.z = 4;
            ball.vz = 0;
            ball.y = .47;
            ball.vy = -.04;
            ball.step(new Court(1));
            assert ball.popped && ball.vy > .55;
            ball.x = sign * 13;
            ball.z = 6.98;
            ball.vx = sign * .7;
            ball.vz = 0;
            ball.step(new Court(2));
            assert ball.banked && ball.vz < -.6 && Math.abs(ball.vx) < .01;
        }
        for (int index = 0; index < 3; index++) {
            var court = new Court(index);
            var ball = new Court.Ball(2, true);
            var random = new Random(210 + index);
            for (int i = 0; i < 50_000; i++) {
                if (i % 43 == 1) ball.shoot(random.nextDouble() * 360, -35, 1, false);
                if (i % 250 == 5) court.blast(ball.x < 0 ? RED : BLUE, ball.x, ball.z);
                ball.step(court);
                assert Math.abs(ball.x) <= Court.WALL_X && Math.abs(ball.z) <= Court.WALL_Z;
                if (index == 2) assert Math.abs(ball.x) + Math.abs(ball.z) <= Court.CORNER + .001;
                assert ball.y >= Court.RADIUS - 1 && ball.y < 10;
            }
        }
    }

    private static void contact() {
        for (boolean first : List.of(true, false)) {
            var game = start();
            for (UUID id : first ? List.of(A, B) : List.of(B, A)) {
                game.pose(id, new Pose(id.equals(A) ? -2 : 2, 0, 0, id.equals(A) ? -90 : 90, 0, false));
                game.input(id, Action.SWING);
            }
            game.tick();
            assert game.hit.id().equals(A) && game.ball.vx > .6;
            assert game.seat(A).hits == 1 && game.seat(B).hits == 0;
        }
        var roster = new ArrayList<UUID>();
        for (int i = 12; i >= 1; i--) roster.add(new UUID(0, i));
        Match crowd = new Match(roster, false, RED);
        for (int i = 0; i < SERVE; i++) crowd.tick();
        for (UUID id : roster) {
            crowd.pose(id, new Pose(-2, 0, 0, -90, 0, false));
            crowd.input(id, Action.SWING);
        }
        crowd.tick();
        assert crowd.hit.id().equals(A);
        assert roster.stream().mapToInt(id -> crowd.seat(id).hits).sum() == 1;
        var game = start();
        game.pose(A, new Pose(-3, 0, 0, -90, 0, false));
        game.pose(B, new Pose(2, 0, 0, 90, 0, false));
        game.input(A, Action.SWING);
        game.input(B, Action.SWING);
        game.tick();
        assert game.hit.id().equals(B) : "nearest wins";
        game = start();
        game.pose(A, new Pose(-2, 0, 0, 90, 0, false));
        game.pose(B, new Pose(7, 0, 0, 90, 0, false));
        game.input(A, Action.SWING);
        game.input(B, Action.SWING);
        game.tick();
        assert game.hit == null;
        for (int i = 1; i <= WINDUP; i++) {
            game.pose(A, new Pose(-2, 0, game.ball.z, -90, -40, true));
            if (i == WINDUP) game.input(A, Action.SWING);
            game.tick();
        }
        assert game.ball.vx > 1.2 && game.ball.vy > .4;
        assert game.seat(A).charge == 0 && game.seat(A).cooldown > 0;
        assert game.seat(A).feedback == Feedback.SMASH;
        for (int i = 0; i <= OVERHEAT; i++) {
            game.pose(A, new Pose(-2, 0, 0, -90, 0, true));
            game.tick();
        }
        assert game.seat(A).power() == 0;
        game = start();
        game.ball.vx = -.8;
        game.pose(A, new Pose(-3.5, 0, 0, -90, 0, false));
        game.input(A, Action.PARRY);
        game.tick();
        assert game.hit == null;
        game.pose(A, new Pose(-3.5, 0, 0, -90, 0, false));
        game.tick();
        assert game.hit.action() == Action.PARRY && game.seat(A).blocks == 1 && game.ball.vx > .9;
        assert game.seat(A).feedback == Feedback.BLOCK && game.hit.power() == 0;
    }

    private static void controls() {
        var game = start();
        var seat = game.seat(A);
        for (int i = 0; i < PARRY_WINDOW; i++) {
            game.pose(A, new Pose(-2, 0, game.ball.z, -90, 0, true));
            if (i == 0) {
                game.input(A, Action.PARRY);
                game.input(A, Action.SWING);
            }
            game.tick();
            assert game.hit == null && seat.guard == PARRY_WINDOW - i && seat.charge == 0;
        }
        game.pose(A, new Pose(-2, 0, game.ball.z, -90, 0, false));
        game.tick();
        assert seat.feedback == Feedback.NO_BALL && !game.lit;
        game.pose(A, new Pose(-2, 0, game.ball.z, -90, 0, false));
        game.input(A, Action.PARRY);
        game.tick();
        assert seat.feedback == Feedback.WAIT && seat.guard == 0;
        game.pose(A, new Pose(-2, 0, game.ball.z, -90, 0, false));
        game.input(A, Action.SWING);
        assert game.tick() == Event.IGNITE;
        assert seat.feedback == Feedback.HIT && game.ball.vx > .6 && game.ball.vx < .8;
        game.disconnect(A, false);
        assert seat.feedback == null && seat.feedbackTicks == 0 && seat.blockCooldown == 0;

        game = start();
        seat = game.seat(A);
        for (int i = 1; i <= OVERHEAT + 1; i++) {
            game.pose(A, new Pose(-2, 0, game.ball.z, -90, 0, true));
            game.tick();
            if (i >= WINDUP && i <= OVERHEAT) assert seat.power() == 1;
        }
        assert seat.power() == 0;
        game.pose(A, new Pose(-2, 0, game.ball.z, -90, 0, false));
        game.tick();
        assert seat.charge == 0;
        game.pose(A, new Pose(-6, 0, game.ball.z, -90, 0, false));
        game.input(A, Action.SWING);
        game.tick();
        assert seat.feedback == Feedback.MISSED;
        for (int i = 1; i <= WINDUP / 2; i++) {
            game.pose(A, new Pose(-2, 0, game.ball.z, -90, 0, true));
            if (i == WINDUP / 2) game.input(A, Action.SWING);
            game.tick();
        }
        assert seat.feedback == Feedback.DRIVE && game.hit.power() == .5;
        game.fuse = 1;
        game.tick();
        assert seat.feedback == null && seat.feedbackTicks == 0;
    }

    private static void scores() {
        var game = start();
        for (int i = game.fuse; i > 1; --i) {
            assert game.tick() == Event.NONE;
            assert game.ball.x == 0 && !game.ball.popped : "flat centre bounce cannot produce a pit kick";
        }
        assert game.tick() == Event.REPLAY && game.court.holes().isEmpty();
        assert game.red == 0 && game.blue == 0;
        game = start();
        game.fuse = 1;
        game.ball.x = .65;
        assert game.tick() == Event.IGNITE;
        assert game.lit && game.fuse == game.fuseLength && game.blue == 0 && game.red == 0;
        game.ball.vx = -.5;
        game.fuse = 1;
        assert game.tick() == Event.POINT && game.red == 1 && game.conceded == BLUE;
        assert Math.abs(game.ball.x) < .5 && game.court.pit(1, 0);
        game = start();
        game.elapsed = LIMIT - 1;
        assert game.tick() == Event.EXTRA;
        for (int i = 0; i < SERVE; i++) game.tick();
        game.ball.x = -1;
        assert game.tick() == Event.IGNITE && game.fuse == 160;
        game.fuse = 1;
        assert game.tick() == Event.FINISH && game.blue == 1 && game.red == 0;
        assert game.tick() == Event.NONE && game.blue == 1;
        game = start();
        game.elapsed = LIMIT - 1;
        game.red = 2;
        assert game.tick() == Event.FINISH && game.red == 2;
        for (int cycle = 0; cycle < 2; cycle++) {
            game = start();
            assert game.court.holes().isEmpty();
            while (!game.ended) {
                if (game.serving == 0) {
                    game.ball.x = 3;
                    game.fuse = 1;
                }
                game.tick();
            }
            assert game.red == GOAL && game.blue == 0 && game.serves == GOAL;
        }
    }

    private static void finiteOvertime() {
        var idle = new Match(List.of(A, B), false, RED);
        for (int tick = 1; tick < LIMIT; tick++) {
            idle.tick();
            assert !idle.ended && !idle.extra;
        }
        assert idle.tick() == Event.EXTRA;
        int waiting = EXTRA_ATTEMPTS * (SERVE + CONTEST);
        for (int tick = 1; tick < waiting; tick++) {
            idle.tick();
            assert !idle.ended;
        }
        assert idle.tick() == Event.DRAW && idle.ended && idle.red == 0 && idle.blue == 0;
        assert idle.elapsed == LIMIT + 540 && idle.tick() == Event.NONE;

        var last = start();
        last.elapsed = LIMIT - 1;
        last.red = last.blue = 2;
        assert last.tick() == Event.EXTRA;
        for (int tick = 1; tick < waiting; tick++) last.tick();
        assert last.missedExtra == 2 && last.fuse == 1;
        last.pose(A, new Pose(-2, 0, last.ball.z, -90, 0, false));
        last.input(A, Action.SWING);
        assert last.tick() == Event.IGNITE && last.fuse == 160;
        for (int tick = 1; tick < 160; tick++) {
            last.tick();
            assert !last.ended;
        }
        assert last.tick() == Event.FINISH && Math.max(last.red, last.blue) == 3;
    }

    private static void returnRules() {
        var game = new Match(List.of(A, B, C), false, RED);
        game.disconnect(A, false);
        assert !game.empty(RED);
        game.disconnect(C, true);
        assert game.empty(RED) && !game.reconnect(C);
        assert game.seat(C) == null;
        for (int i = 1; i < GRACE; i++) assert game.tick() == Event.NONE;
        assert game.elapsed == 0 && game.reconnect(A);
        game.tick();
        assert game.elapsed == 1 && game.absence == 0;
        game.disconnect(A, false);
        for (int i = 1; i < GRACE; i++) game.tick();
        game.disconnect(B, false);
        assert game.reconnect(A);
        for (int i = 1; i < GRACE; i++) assert game.tick() == Event.NONE;
        assert game.absence == GRACE - 1;
        assert game.tick() == Event.ABORT && !game.reconnect(B);
    }

    public static void main(String[] args) {
        if (!MatchTests.class.desiredAssertionStatus()) throw new AssertionError("run with -ea");
        roster();
        court();
        courts();
        contact();
        controls();
        scores();
        finiteOvertime();
        returnRules();
        System.out.println("Blast Ball PASS: roster, 250000 physics steps, contact, swing, charge, parry, cooldown, scoring, overtime, 12540-tick draw, final-tick ignition, two games, reconnect");
    }
}
