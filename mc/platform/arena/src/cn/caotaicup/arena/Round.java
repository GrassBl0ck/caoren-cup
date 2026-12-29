package cn.caotaicup.arena;

import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

/** All eliminations for one tick are applied before deciding the winner. */
final class Round {
    static final int LIMIT = 150 * 20;
    static final int GRACE = 30 * 20;
    static final int CAPACITY = 10;
    private static final int CREDIT_WINDOW = 6 * 20;
    final Map<UUID, Seat> seats = new LinkedHashMap<>();
    final boolean practice;
    final Objective objective;
    int elapsed;

    static final class Seat {
        int lives = 3;
        int knockouts;
        int points;
        int immuneUntil;
        int returnBefore;
        int lastHit;
        UUID attacker;

        boolean playing() { return lives > 0 && returnBefore == 0; }

        void protect(int now) {
            attacker = null;
            immuneUntil = now + 40;
        }
    }

    Round(List<UUID> lineup, boolean practice) {
        this(lineup, practice, Objective.LIVES);
    }

    Round(List<UUID> lineup, boolean practice, Objective objective) {
        this.objective = objective;
        if (lineup.isEmpty() || practice != (lineup.size() == 1) || lineup.size() > CAPACITY)
            throw new IllegalArgumentException("参赛人数不符");
        for (UUID id : lineup) {
            if (seats.put(id, new Seat()) != null) throw new IllegalArgumentException("重复报名");
        }
        this.practice = practice;
    }

    boolean playing(UUID id) {
        var seat = seats.get(id);
        return seat != null && seat.playing();
    }

    boolean hit(UUID victim, UUID source) {
        if (!playing(victim)) return false;
        Seat seat = seats.get(victim);
        if (!victim.equals(source)) {
            if (elapsed < seat.immuneUntil) return false;
            seat.attacker = source;
            seat.lastHit = elapsed;
        }
        return true;
    }

    UUID fall(UUID id) {
        if (!playing(id)) return null;
        Seat seat = seats.get(id);
        if (!practice && objective != Objective.POINTS) seat.lives--;
        UUID credit = elapsed - seat.lastHit <= CREDIT_WINDOW ? seat.attacker : null;
        if (credit != null && seats.containsKey(credit)) seats.get(credit).knockouts++;
        seat.protect(elapsed);
        return credit;
    }

    void leave(UUID id, boolean voluntary, int now) {
        if (!playing(id)) return;
        var seat = seats.get(id);
        if (!voluntary) fall(id);
        if (practice || voluntary) seat.lives = 0;
        if (seat.lives > 0) seat.returnBefore = now + GRACE;
    }

    boolean rejoin(UUID id, int now) {
        Seat seat = seats.get(id);
        if (seat == null || seat.returnBefore <= now || seat.lives == 0) return false;
        seat.returnBefore = 0;
        seat.protect(elapsed);
        return true;
    }

    enum Phase { PLAYING, WAITING, FINISHED, CANCELLED }

    Phase phase(int now) {
        int present = 0;
        int alive = 0;
        for (var seat : seats.values()) {
            if (seat.returnBefore > 0 && now >= seat.returnBefore) seat.lives = 0;
            if (seat.playing()) present++;
            if (seat.lives > 0) alive++;
        }
        if (present == 0 && (alive > 0 || practice)) return Phase.CANCELLED;
        if (objective == Objective.RESCUE)
            return alive == 0 || elapsed >= LIMIT ? Phase.FINISHED : Phase.PLAYING;
        if (!practice && alive <= 1 || elapsed >= LIMIT) return Phase.FINISHED;
        if (!practice && present < 2) return Phase.WAITING;
        return Phase.PLAYING;
    }

    UUID winner() {
        Comparator<Seat> order = objective == Objective.POINTS
                ? Comparator.comparingInt(s -> s.points)
                : Comparator.<Seat>comparingInt(s -> s.lives).thenComparingInt(s -> s.knockouts);
        var contenders = seats.entrySet().stream().filter(e -> e.getValue().playing())
                .sorted(Map.Entry.comparingByValue(order.reversed())).toList();
        if (contenders.isEmpty() || contenders.size() > 1 &&
                order.compare(contenders.get(0).getValue(), contenders.get(1).getValue()) == 0) return null;
        return contenders.getFirst().getKey();
    }
}
