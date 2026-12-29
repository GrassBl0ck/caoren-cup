package cn.caotaicup.terrain;

import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;

/** One series. Only the original roster can spawn in subsequent rounds. */
final class Match {
    enum Side {
        RED("红"), BLUE("蓝");
        final String label;
        Side(String label) { this.label = label; }
    }
    enum State { COUNTDOWN, LIVE, BREAK, FINISHED, ABORTED }
    enum Change { NONE, START, SCORE, RESET, FINISH, ABORT, HOLD, RESUME }

    static final int DURATION = 100 * 20;
    static final int GRACE = 10 * 20;
    final Map<UUID, Side> teams = new LinkedHashMap<>();
    final Set<UUID> alive = new HashSet<>();
    final Set<UUID> withdrawn = new HashSet<>();
    final boolean training;
    State state;
    int round;
    int red;
    int blue;
    int ties;
    int elapsed;
    int delay;
    int missing;
    Side winner;

    Match(List<UUID> shuffled, boolean training) {
        if ((training ? shuffled.size() != 1 : shuffled.size() < 2 || shuffled.size() > 12)
                || new HashSet<>(shuffled).size() != shuffled.size()) {
            throw new IllegalArgumentException("练习限 1 人，对战需 2～12 人");
        }
        this.training = training;
        for (int index = 0; index < shuffled.size(); index++) {
            teams.put(shuffled.get(index), index % 2 == 0 ? Side.RED : Side.BLUE);
        }
        reset(teams.keySet());
    }

    private void reset(Set<UUID> online) {
        round++;
        state = State.COUNTDOWN;
        elapsed = 0;
        delay = training ? 20 : 60;
        winner = null;
        alive.clear();
        for (UUID id : teams.keySet()) {
            if (online.contains(id) && !withdrawn.contains(id)) alive.add(id);
        }
    }

    boolean eligible(UUID id) {
        return teams.containsKey(id) && !withdrawn.contains(id);
    }

    void leave(UUID id, boolean permanent) {
        if (!teams.containsKey(id)) return;
        alive.remove(id);
        if (permanent) withdrawn.add(id);
    }

    int survivors(Side side) {
        int count = 0;
        for (UUID id : alive) if (teams.get(id) == side) count++;
        return count;
    }

    private boolean absent(Set<UUID> online, Side side) {
        for (var entry : teams.entrySet()) {
            UUID id = entry.getKey();
            if (entry.getValue() == side && online.contains(id) && !withdrawn.contains(id)) return false;
        }
        return true;
    }

    Change tick(Set<UUID> online) {
        if (state == State.FINISHED || state == State.ABORTED) return Change.NONE;
        if (absent(online, Side.RED) || !training && absent(online, Side.BLUE)) {
            if (training || ++missing >= GRACE) {
                state = State.ABORTED;
                return Change.ABORT;
            }
            return missing == 1 ? Change.HOLD : Change.NONE;
        }
        if (missing != 0) {
            missing = 0;
            return Change.RESUME;
        }
        if (state == State.COUNTDOWN) {
            if (--delay > 0) return Change.NONE;
            state = State.LIVE;
            return Change.START;
        }
        if (state == State.BREAK) {
            if (--delay > 0) return Change.NONE;
            reset(online);
            return Change.RESET;
        }
        elapsed++;
        int reds = survivors(Side.RED);
        int blues = survivors(Side.BLUE);
        if (reds > 0 && (training || blues > 0) && elapsed < DURATION) return Change.NONE;
        if (training) {
            state = State.FINISHED;
            return Change.FINISH;
        }
        if (reds == blues) {
            ties++;
        } else {
            winner = reds > blues ? Side.RED : Side.BLUE;
            if (winner == Side.RED) red++;
            else blue++;
        }
        if (red == 3 || blue == 3 || ties == 3) {
            state = State.FINISHED;
            return Change.FINISH;
        }
        state = State.BREAK;
        delay = 4 * 20;
        return Change.SCORE;
    }

    String score() { return "红 " + red + " : " + blue + " 蓝"; }
}
