package cn.caotaicup.bedwars;

import java.nio.file.Files;
import java.nio.file.Path;
import java.sql.SQLException;
import java.util.List;
import java.util.UUID;
import java.util.concurrent.Executors;

public final class HistoryTests {
    private static final UUID A = UUID.randomUUID();
    private static final UUID B = UUID.randomUUID();
    private static final UUID C = UUID.randomUUID();
    private static long now;

    private static BedWarsMatch started() {
        BedWarsMatch match = new BedWarsMatch(List.of("r", "b"), () -> now);
        match.join(A, false);
        match.name(A, "A");
        match.join(B, false);
        match.name(B, "B");
        match.join(C, true);
        match.choose(A, "r");
        match.choose(B, "b");
        assert match.startNow();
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
        assert store.totals(A).wins() == 1 && store.totals(A).loot() == 38;
        assert store.totals(A).beds() == 1 && store.totals(A).finals() == 1;
        assert store.totals(B).bedless() == 13 && store.totals(B).finalDeaths() == 1;
        assert store.recent(C).isEmpty();
        assert store.best(MatchHistory.Ranking.BEDS).getFirst().name().equals("A");

        UUID duplicate = UUID.randomUUID();
        var row = game.scores().getFirst();
        try {
            store.record(new MatchHistory.Game(duplicate, "invalid", now, List.of(row, row)));
            throw new AssertionError("duplicate player");
        } catch (SQLException expected) {
            assert store.totals(A).wins() == 1;
        }
        assert store.record(new MatchHistory.Game(duplicate, "retry", now, List.of(row)));

        match = started();
        match.withdraw(A, false);
        store.record(match.history("exit", now));
        assert store.totals(A).losses() == 1;
        match = started();
        match.withdraw(A, true);
        store.record(match.history("removed", now));
        assert store.totals(A).losses() == 1 && store.totals(A).wins() == 2;
        assert store.recent(A).getFirst().outcome() == MatchHistory.Outcome.REMOVED;
        match = started();
        match.addSubstitute(C, "r");
        match.withdraw(A, false);
        match.withdraw(B, false);
        assert match.history("edited", now) == null;

        for (int i = 0; i < 55; i++) {
            match = started();
            now += 1_800_000;
            match.tick();
            store.record(match.history("draw-" + i, now));
        }
        assert store.totals(A).draws() == 55;
        assert store.recent(A).size() == 50 && store.recent(A).getLast().map().equals("draw-5");
        assert store.recent(A).getFirst().map().equals("draw-54");
        System.out.println("PASS: history atomicity, concurrent retries, outcomes, rankings, latest 50");
    }
}
