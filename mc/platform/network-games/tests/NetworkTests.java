package cn.caotaicup.network;

import java.nio.file.Path;
import java.util.Map;
import java.util.UUID;
import static cn.caotaicup.network.NetworkSession.*;

public final class NetworkTests {
    private static final UUID RED = UUID.randomUUID();
    private static final UUID BLUE = UUID.randomUUID();
    private static final Map<UUID, Entrant> ROSTER = Map.of(
            RED, new Entrant("Red", "RED"), BLUE, new Entrant("Blue", "BLUE"));

    public static void main(String[] args) throws Exception {
        readiness();
        chatGenerations();
        delayedDeparture();
        music();
        history(Path.of(args[0]));
        System.out.println("PASS: network roster, channels, music, exits, SQLite atomicity and isolation");
    }

    private static void chatGenerations() {
        record Intent(boolean team) {}
        var published = new java.util.HashMap<UUID, Intent>();
        var session = new NetworkSession((id, team) -> published.put(id, new Intent(team)), published::clear);
        session.toggleChat(RED, "RED");
        Intent queued = published.get(RED);
        assert queued.team();
        session.start(ROSTER, true);
        assert published.get(RED) != queued && published.get(RED).team();
        assert session.canDeliver(RED, "RED");
        session.exit(RED, Exit.WITHDRAWN);
        assert !published.get(RED).team() && session.channel(RED) == null;
        session.toggleChat(BLUE, "BLUE");
        session.finish("RED");
        assert published.isEmpty() && session.channel(BLUE) == null;
        session.toggleChat(RED, "RED");
        session.changed(RED);
        assert !published.get(RED).team();
        session.toggleChat(RED, "BLUE");
        session.start(ROSTER, true);
        assert !published.containsKey(RED) && !session.canDeliver(RED, "BLUE");
        session.finish(null);
        session.toggleChat(RED, "RED");
        session.resetLobby();
        assert published.isEmpty() && session.channel(RED) == null;
    }

    private static void delayedDeparture() {
        var session = new NetworkSession((id, team) -> {}, () -> {});
        var teams = Map.of(RED, "RED", BLUE, "BLUE");
        session.toggleReady(RED, "RED");
        session.toggleReady(BLUE, "BLUE");
        session.countdown();
        for (int i = 0; i < 99; i++) assert !session.tick(teams, 1);
        assert !session.revokeReady(UUID.randomUUID()) && session.remaining() == 1;
        assert session.revokeReady(RED);
        assert !session.tick(teams, 1) && !session.tick(teams, 1);
        assert !session.revokeReady(RED) && !session.prepared(RED) && session.prepared(BLUE);
        assert !session.complete(teams, 1);
        session.toggleReady(RED, "RED");
        assert session.complete(teams, 1);
        assert !session.revokeReady(RED) && !session.prepared(RED);
    }

    private static void readiness() {
        var session = new NetworkSession((id, team) -> {}, () -> {});
        var teams = Map.of(RED, "RED", BLUE, "BLUE");
        assert session.channel(RED) == null;
        assert !session.toggleChat(BLUE, null);
        assert session.toggleChat(RED, "RED");
        assert "RED".equals(session.channel(RED)) && session.channel(BLUE) == null;
        assert session.canDeliver(RED, "RED") && !session.canDeliver(RED, "BLUE");
        assert !session.canDeliver(RED, null) && !session.canDeliver(BLUE, "RED");
        assert session.toggleReady(RED, "RED");
        assert !session.complete(teams, 1);
        assert session.toggleReady(BLUE, "BLUE");
        assert !session.complete(teams, 2);
        assert session.complete(teams, 1);
        session.countdown();
        assert !session.toggleReady(RED, "RED") && session.remaining() == 0;
        session.toggleReady(RED, "RED");
        session.countdown();
        assert !session.tick(Map.of(BLUE, "BLUE"), 1) && session.remaining() == 0;
        session.changed(RED);
        assert session.channel(RED) == null && !session.prepared(RED);
        session.toggleReady(RED, "RED");
        session.countdown();
        for (int i = 0; i < 99; i++) assert !session.tick(teams, 1);
        assert session.tick(teams, 1) && !session.tick(teams, 1);
        session.start(ROSTER, true);
        assert !session.prepared(BLUE);
        assert !session.canDeliver(RED, "RED");
        session.finish(null);
        assert session.remaining() == 0 && !session.playing(RED);
    }

    private static void music() {
        var session = new NetworkSession((id, team) -> {}, () -> {});
        for (String outcome : new String[]{"RED", null}) {
            session.start(ROSTER, true);
            session.finish(outcome);
            for (int i = 1; i < 100; i++) assert !session.resumeWaiting(false, false);
            assert session.resumeWaiting(true, false) : "Sky returns only after 100 ticks";
            assert !session.resumeWaiting(true, false);
        }
        for (int game = 0; game < 2; game++) {
            session.start(ROSTER, true);
            session.finish("DRAW");
            for (int i = 1; i < 60; i++) assert !session.resumeWaiting(true, false);
            assert session.resumeWaiting(true, false);
            assert !session.resumeWaiting(true, false);
        }
        session.finish(null);
        assert session.resumeWaiting(true, false);
        session.finish("RED");
        session.start(ROSTER, true);
        for (int i = 0; i < 110; i++) assert !session.resumeWaiting(true, false);
        session.finish("BLUE");
        assert !session.resumeWaiting(false, true);
        for (int i = 0; i < 110; i++) assert !session.resumeWaiting(true, false);
    }

    private static void history(Path folder) throws Exception {
        var db = new NetworkHistory(folder.resolve("turn.db"));
        var session = new NetworkSession((id, team) -> {}, () -> {});
        session.start(ROSTER, false);
        assert session.finish("RED") == null;
        session.start(ROSTER, true);
        session.exit(RED, Exit.WITHDRAWN);
        assert session.finish(null) == null;
        assert db.read(RED).recent().isEmpty();
        session.start(ROSTER, true);
        assert session.finish("ABORT") == null;
        session.start(ROSTER, true);
        session.action(RED);
        session.exit(RED, Exit.WITHDRAWN);
        session.exit(RED, Exit.REMOVED);
        session.action(RED);
        session.exit(BLUE, Exit.REMOVED);
        var first = session.finish("RED");
        assert session.finish("RED") == null;
        assert db.record(first) && !db.record(first);
        assert db.read(RED).losses() == 1 && db.read(RED).actions() == 1;
        var removed = db.read(BLUE);
        assert removed.recent().getFirst().outcome() == Outcome.REMOVED;
        assert removed.losses() + removed.wins() + removed.draws() == 0;
        try (var connection = java.sql.DriverManager.getConnection("jdbc:sqlite:" + folder.resolve("turn.db"));
             var sql = connection.createStatement()) {
            sql.execute("CREATE TRIGGER fail BEFORE INSERT ON recent BEGIN SELECT RAISE(ABORT,'fail'); END");
            session.start(ROSTER, true);
            var second = session.finish("DRAW");
            try {
                db.record(second);
                throw new AssertionError("write should fail");
            } catch (java.sql.SQLException expected) {
                assert db.read(RED).draws() == 0;
            }
            sql.execute("DROP TRIGGER fail");
            assert db.record(second);
        }
        for (int i = 0; i < 51; i++) {
            session.start(ROSTER, true);
            session.action(BLUE);
            assert db.record(session.finish("RED"));
        }
        var report = new NetworkHistory(folder.resolve("turn.db")).read(RED);
        assert report.wins() == 51 && report.losses() == 1 && report.draws() == 1;
        assert report.recent().size() == 50 && report.recent().stream().allMatch(row -> row.outcome() == Outcome.WIN);
        assert report.winners().getFirst().value() == 51;
        assert report.performers().getFirst().name().equals("Blue");
        assert new NetworkHistory(folder.resolve("sky.db")).read(RED).recent().isEmpty();
    }
}
