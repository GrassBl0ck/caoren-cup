package cn.caotaicup.bedwars;

import java.nio.file.Files;
import java.nio.file.Path;
import java.sql.DriverManager;
import java.sql.SQLException;
import static cn.caotaicup.bedwars.MatchHistory.Scope.*;
import java.util.List;
import java.util.UUID;
import java.util.concurrent.Executors;

public final class HistoryTests {
    private static final UUID A = UUID.randomUUID();
    private static final UUID B = UUID.randomUUID();
    private static final UUID C = UUID.randomUUID();
    private static long now;

    private static BedWarsMatch started() {
        return started(false);
    }

    private static BedWarsMatch started(boolean retro) {
        BedWarsMatch match = new BedWarsMatch(List.of("r", "b"), () -> now, () -> now, retro);
        match.join(A, false);
        match.name(A, "A");
        match.join(B, false);
        match.name(B, "B");
        match.join(C, true);
        match.choose(A, "r");
        match.choose(B, "b");
        assert match.startNow(true);
        return match;
    }

    public static void main(String[] args) throws Exception {
        Path db = Files.createTempDirectory("bw-history-").resolve("test.db");
        MatchHistory store = new MatchHistory(db);
        BedWarsMatch match = started();
        match.add(A, BedWarsMatch.Metric.LOOT, 38);
        match.breakBed(A, "b");
        now += 13_000;
        match.die(B, A);
        var game = match.history("test", now);
        assert game.scores().size() == 2;
        try (var pool = Executors.newFixedThreadPool(2)) {
            var left = pool.submit(() -> store.record(game));
            var right = pool.submit(() -> store.record(game));
            assert left.get() != right.get();
        }
        assert !new MatchHistory(db).record(game);
        assert store.totals(A, ALL).wins() == 1 && store.totals(A, ALL).loot() == 38;
        assert store.totals(A, ALL).beds() == 1 && store.totals(A, ALL).finals() == 1;
        assert store.totals(B, ALL).bedless() == 13 && store.totals(B, ALL).finalDeaths() == 1;
        assert store.recent(C, ALL).isEmpty();
        assert store.best(MatchHistory.Ranking.BEDS, ALL).getFirst().name().equals("A");

        UUID duplicate = UUID.randomUUID();
        var row = game.scores().getFirst();
        try {
            store.record(new MatchHistory.Game(duplicate, "invalid", now, CLASSIC, List.of(row, row)));
            throw new AssertionError("duplicate player");
        } catch (SQLException expected) {
            assert store.totals(A, ALL).wins() == 1;
        }
        assert store.record(new MatchHistory.Game(duplicate, "retry", now, CLASSIC, List.of(row)));

        match = started();
        match.withdraw(A, false);
        store.record(match.history("exit", now));
        assert store.totals(A, ALL).losses() == 1;
        match = started();
        match.withdraw(A, true);
        store.record(match.history("removed", now));
        assert store.totals(A, ALL).losses() == 1 && store.totals(A, ALL).wins() == 2;
        assert store.recent(A, ALL).getFirst().outcome() == MatchHistory.Outcome.REMOVED;
        match = started();
        match.addSubstitute(C, "r");
        match.withdraw(A, false);
        match.withdraw(B, false);
        assert match.history("edited", now) == null;

        assert store.totals(A, CLASSIC).equals(store.totals(A, ALL));
        assert store.totals(A, RETRO).wins() == 0;
        match = started(true);
        match.withdraw(B, false);
        var retro = match.history("same", now);
        assert retro.mode() == RETRO && store.record(retro);
        assert !store.record(retro);
        assert store.totals(A, ALL).wins() == 3;
        assert store.totals(A, RETRO).wins() == 1;
        assert store.best(MatchHistory.Ranking.WINS, RETRO).getFirst().value() == 1;
        assert store.best(MatchHistory.Ranking.WINS, CLASSIC).getFirst().value() == 2;
        for (int i = 0; i < 55; i++) {
            match = started();
            now += 1_800_000;
            match.tick();
            store.record(match.history("draw-" + i, now));
        }
        assert store.totals(A, ALL).draws() == 55;
        assert store.recent(A, ALL).size() == 50 && store.recent(A, ALL).getLast().map().equals("draw-5");
        assert store.recent(A, ALL).getFirst().map().equals("draw-54");
        assert store.recent(A, CLASSIC).equals(store.recent(A, ALL));
        assert store.recent(A, RETRO).size() == 1;
        assert store.recent(A, RETRO).getFirst().map().equals("same");
        verifyLegacy();
        System.out.println("PASS: history atomicity, concurrent retries, outcomes, independent top & last 50, legacy totals");
    }

    private static void verifyLegacy() throws SQLException, java.io.IOException {
        Path file = Files.createTempDirectory("bw-old-").resolve("test.db");
        var first = new MatchHistory(file);
        var match = started();
        match.withdraw(B, false);
        var old = match.history("复古 · same", now);
        assert first.record(old);
        // Recreate the pre-2.10 layout: only settled, totals and recent existed.
        try (var connection = DriverManager.getConnection("jdbc:sqlite:" + file);
             var sql = connection.createStatement()) {
            for (String table : List.of("retro_recent", "classic_recent", "retro_totals", "classic_totals")) {
                sql.executeUpdate("DROP TABLE " + table);
            }
        }
        var reopened = new MatchHistory(file);
        assert !reopened.record(old);
        assert reopened.totals(A, ALL).wins() == 1;
        assert reopened.recent(A, ALL).size() == 1;
        var legacy = reopened.recent(A, ALL).getFirst();
        assert legacy.map().equals("复古 · same") && legacy.mapLabel().equals("复古：same");
        for (var scope : List.of(CLASSIC, RETRO)) {
            assert reopened.recent(A, scope).isEmpty();
            assert reopened.totals(A, scope).wins() == 0;
            assert reopened.best(MatchHistory.Ranking.WINS, scope).isEmpty();
        }
    }
}
