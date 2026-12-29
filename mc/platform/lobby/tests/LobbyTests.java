package cn.caotaicup.lobby;

import static cn.caotaicup.lobby.LobbyChallenge.*;
import java.util.HashSet;
import java.util.Random;

/** Run with -ea, no server or player data needed. */
public final class LobbyTests {
    private static Event stand(LobbyChallenge game, Point floor, long time) {
        return game.step(floor.x() + .5, floor.y() + 1, floor.z() + .5, true, time);
    }

    private static void arcadeNavigation() {
        assert ArcadePlayers.soloAvailable("random_parkour") && !ArcadePlayers.canPractice("random_parkour");
        assert ArcadePlayers.soloAvailable("chain") && ArcadePlayers.canPractice("chain");
        assert !ArcadePlayers.soloAvailable("platform_drop") && !ArcadePlayers.soloAvailable("twolf");
        assert ArcadePlayers.title("mutouren", "一二三木头人").equals("一二三木头人（1+）");
        assert ArcadePlayers.title("random_parkour", "随机跑酷").equals("随机跑酷（1+）");
        assert ArcadePlayers.title("platform_drop", "高台占水").equals("高台占水（2+）");
        assert ArcadePlayers.minimum("twolf") == 3 && ArcadePlayers.minimum("quiet") == 4;
        assert ArcadePlayers.minimum("gooseduck") == 4 && ArcadePlayers.minimum("spiritsky") == 8;
        assert ArcadePlayers.minimum("chain") == 2 && ArcadePlayers.detail("chain").contains("单人只能练习");
        assert ArcadePlayers.minimum("disaster/snow") == 2 && ArcadePlayers.detail("disaster/snow").contains("至少 2 人");
        var categories = ArcadeCategory.values();
        assert categories.length == 8 && categories[0] == ArcadeCategory.ORIGINAL;
        var slots = new HashSet<Integer>();
        var keys = new HashSet<String>();
        for (var category : categories) {
            assert category.slot >= 9 && category.slot < 45 && slots.add(category.slot);
            assert keys.add(category.key);
            if (category == ArcadeCategory.ORIGINAL) continue;
            assert ArcadeCategory.primary(category.key) == category;
            for (boolean original : new boolean[]{false, true}) {
                int views = 0;
                for (var view : categories) {
                    if (view.includes(category.key, original)) views++;
                }
                assert category.includes(category.key, original);
                assert ArcadeCategory.ORIGINAL.includes(category.key, original) == original;
                assert views == (original ? 2 : 1);
            }
        }
        assert slots.equals(java.util.Set.of(10, 12, 14, 16, 28, 30, 32, 34));
        assert keys.equals(java.util.Set.of("original", "team", "arena", "race", "party", "mystery", "survival", "mind"));
        slots.clear();
        for (int i = 0; i < 28; i++) {
            int slot = ArcadeCategory.gameSlot(i);
            assert slot >= 10 && slot <= 43 && slot % 9 != 0 && slot % 9 != 8 && slots.add(slot);
        }
        assert ArcadeCategory.gameSlot(7) == 19;
        assert ArcadeCategory.gameSlot(14) == 28;
        try {
            ArcadeCategory.gameSlot(28);
            throw new AssertionError("game overlaps navigation row");
        } catch (IllegalArgumentException expected) {
            // An oversized category must not overwrite the return button.
        }
        System.out.println("PASS: eight categories, original aliases, reserved navigation slots");
    }

    private static void credits() {
        var book = new StringBuilder("\uFEFF");
        for (int i = 1; i <= 64; i++) {
            if (i > 1) book.append("---\r\n");
            book.append("第 ").append(i).append(" 页\r\n\r\n署名---保留\r\n");
        }
        var pages = ArcadeCredits.pages(book.toString());
        assert pages.size() == 64;
        for (int i = 1; i <= 64; i++) {
            assert pages.get(i - 1).equals("第 " + i + " 页\n\n署名---保留");
        }
        assert ArcadeCredits.pages("甲\n---\n乙").equals(java.util.List.of("甲", "乙"));
        System.out.println("PASS: 64 credit pages, BOM, CRLF, LF, embedded dashes and blank lines");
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
        assert stand(game, new Point(565, 133, -323), 9200) == Event.CANCEL;
        assert stand(game, START, 9300) == Event.START;
        game.cancel();
        assert stand(game, ISLANDS.getFirst(), 9400) == Event.NONE;
        assert game.phase() == Phase.IDLE;
    }

    private static void landingAndAim() {
        var game = new LobbyChallenge(new Random(1));
        assert stand(game, new Point(565, 133, -308), 0) == Event.NONE;
        assert stand(game, START, 50) == Event.START;
        var first = ISLANDS.getFirst();
        assert game.step(563.5, 133, -342.5, false, 100) == Event.NONE;
        assert game.step(563.5, 133, -342.5, true, 150) == Event.CHECKPOINT;
        assert game.elapsed(150) == 100;
        assert game.step(565, 131.4, -348, false, 200) == Event.FALL;
        game.cancel();
        assert game.phase() == Phase.IDLE;
        var target = TARGETS.get(1);
        assert aimedAt(target,565.5,135.4,-273,0,0,1,12);
        assert aimedAt(target,566.1,135.4,-273,0,0,1,12);
        assert !aimedAt(target,566.3,135.4,-273,0,0,1,12);
        assert !aimedAt(target,565.5,135.4,-273,0,0,1,9);
        assert !aimedAt(target,565.5,135.4,-273,0,0,-1,12);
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
        var licenseBook = SourceGuide.book(java.util.List.of());
        assert licenseBook.pages().size() == 6;
        assert licenseBook.pages().getFirst().children().get(0).clickEvent() != null;
        assert licenseBook.pages().getFirst().children().get(1).clickEvent() != null;
        if (!LobbyTests.class.desiredAssertionStatus()) throw new IllegalStateException("Use -ea");
        arcadeNavigation();
        credits();
        parkour();
        landingAndAim();
        shooting();
        shootingDeadline();
        assert improves(true, null, 2000) && improves(true, 2000L, 1999);
        assert !improves(true, 2000L, 2000) && !improves(true, 2000L, 2010);
        assert improves(false, null, 0) && improves(false, 2L, 3);
        assert !improves(false, 3L, 2) && !improves(false, 3L, 3);
        System.out.println("PASS: 17 islands, drops, skips, landing, edge aim, range, timing, isolation, cancellation, bests");
    }
}
