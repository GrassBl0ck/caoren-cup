package cn.caotaicup.lobby;

import java.util.List;
import java.util.random.RandomGenerator;

/** One visitor, one challenge. Time is measured in milliseconds supplied by the lobby game clock. */
final class LobbyChallenge {
    record Point(int x, int y, int z) {
        boolean under(double px, double py, double pz) {
            return Math.floor(px) == x && Math.floor(pz) == z && Math.abs(py - y - 1) < 0.01;
        }

        boolean landed(double px, double py, double pz) {
            // Include the outer steps, not just the lamp. The caller verifies ground contact.
            if (Math.floor(px) == x && Math.floor(pz) == z) return under(px, py, pz);
            return Math.abs(px - x - .5) <= 3.65 && Math.abs(pz - z - .5) <= 3.65
                    && py >= y && py <= y + 2.25;
        }
    }

    // Block coordinates, not feet. Dempedius has a lamp at the centre of every island.
    static final Point START = new Point(565, 133, -333);
    static final List<Point> ISLANDS = List.of(
            new Point(565, 132, -343), new Point(561, 132, -352), new Point(564, 133, -361),
            new Point(571, 133, -367), new Point(580, 134, -362), new Point(586, 135, -355),
            new Point(595, 136, -356), new Point(600, 136, -364), new Point(597, 137, -373),
            new Point(592, 138, -382), new Point(581, 139, -386), new Point(571, 140, -389),
            new Point(565, 141, -381), new Point(557, 141, -374), new Point(551, 142, -366),
            new Point(552, 140, -356), new Point(554, 136, -344));
    static final Point LINE = new Point(565, 133, -273);
    static final List<Point> TARGETS = List.of(
            new Point(563, 135, -261), new Point(565, 135, -261), new Point(567, 135, -261));
    static final long ROUND_MS = 30_000;

    enum Phase { IDLE, RUN, AIM, SHOOT }
    enum Event { NONE, START, CHECKPOINT, FALL, FINISH, READY, CANCEL, TIME_UP }

    private Phase phase = Phase.IDLE;
    private long started;
    private int passed;
    private int target;
    private int hits;
    private final RandomGenerator random;

    LobbyChallenge(RandomGenerator random) {
        this.random = random;
    }

    Phase phase() { return phase; }
    int passed() { return passed; }
    int hits() { return hits; }
    long elapsed(long now) { return now - started; }
    Point target() { return TARGETS.get(target); }
    Point checkpoint() { return passed == 0 ? START : ISLANDS.get(passed - 1); }
    Point next() { return ISLANDS.get(passed); }

    void cancel() {
        phase = Phase.IDLE;
        passed = 0;
        hits = 0;
    }

    private boolean shootingComplete(long now) {
        return phase == Phase.SHOOT && elapsed(now) >= ROUND_MS;
    }

    // A tick, movement and a teleport may all observe the same deadline.
    // Consume the round before reporting its score, keeping hits for the caller.
    Event leave(long now) {
        if (shootingComplete(now)) {
            phase = Phase.IDLE;
            return Event.TIME_UP;
        }
        boolean shooting = phase == Phase.SHOOT;
        cancel();
        return shooting ? Event.CANCEL : Event.NONE;
    }

    static boolean inRange(double x, double y, double z) {
        return x >= 563 && x < 568 && z >= -275 && z < -271 && y >= 133.4 && y < 136;
    }

    static boolean improves(boolean parkour, Long previous, long result) {
        return previous == null || (parkour ? result < previous : result > previous);
    }

    Event step(double x, double y, double z, boolean onFoot, long now) {
        switch (phase) {
            case RUN:
                // Allow the last two descending jumps, and the sloped edge before island one.
                int lower = Math.min(checkpoint().y(), next().y());
                if (y < (passed == 0 ? 130.75 : lower - 0.5)) return Event.FALL;
                if (z >= -329) {
                    cancel();
                    return Event.CANCEL;
                }
                if (onFoot && next().landed(x, y, z)) {
                    passed++;
                    if (passed == ISLANDS.size()) {
                        phase = Phase.IDLE;
                        return Event.FINISH;
                    }
                    return Event.CHECKPOINT;
                }
                break;
            case AIM:
            case SHOOT:
                if (!inRange(x, y, z)) return leave(now);
                if (shootingComplete(now)) {
                    phase = Phase.AIM;
                    return Event.TIME_UP;
                }
                break;
            case IDLE:
                if (onFoot && START.under(x, y, z)) {
                    phase = Phase.RUN;
                    started = now;
                    passed = 0;
                    return Event.START;
                }
                if (inRange(x, y, z)) {
                    phase = Phase.AIM;
                    target = random.nextInt(TARGETS.size());
                    return Event.READY;
                }
        }
        return Event.NONE;
    }

    // Use the front plane of the lit tile. A narrow margin covers edge clicks
    // without overlapping the next target, whose centre is two blocks away.
    static boolean aimedAt(Point target, double eyeX, double eyeY, double eyeZ,
                           double dx, double dy, double dz, double obstruction) {
        if (dz <= 0) return false;
        double distance = (target.z() - eyeZ) / dz;
        return distance > 0 && distance <= 18 && obstruction + 0.08 >= distance
                && Math.abs(eyeX + dx * distance - target.x() - .5) <= .63
                && Math.abs(eyeY + dy * distance - target.y() - .5) <= .63;
    }

    boolean fire(Point block, long now) {
        if (phase == Phase.AIM) {
            started = now;
            hits = 0;
            phase = Phase.SHOOT;
        }
        if (phase != Phase.SHOOT || elapsed(now) >= ROUND_MS || !target().equals(block)) return false;
        hits++;
        target = (target + 1 + random.nextInt(TARGETS.size() - 1)) % TARGETS.size();
        return true;
    }
}
