package cn.caotaicup.bedwars;

import java.util.ArrayList;
import java.util.List;
import java.util.function.LongSupplier;

/** Monotonic match events; editing the current timer never rolls back delivered events. */
final class Timeline {
    static final List<Integer> ENDS = List.of(240, 480, 720, 960, 1200, 1500, 1800);
    private static final List<Integer> ALERTS = List.of(1140, 1170, 1190, 1440, 1470, 1490);
    private final LongSupplier clock;
    private long origin;
    private int highWater;
    private int delivered;

    Timeline(LongSupplier clock) { this.clock = clock; }

    void start() {
        origin = clock.getAsLong();
        highWater = 0;
        delivered = 0;
    }

    static final int GRACE = 5;

    static int boundaryAt(int startRadius, int seconds) {
        int duration = 270 - GRACE;
        int elapsed = Math.clamp(seconds - 1500, 0, duration);
        if (elapsed == duration) return 7;
        return Math.max(8, startRadius - (int) Math.ceil((startRadius - 7) * elapsed / (double) duration));
    }

    static int radiusAt(int startRadius, int seconds) {
        return boundaryAt(startRadius, seconds - GRACE);
    }

    int seconds() {
        return (int) Math.clamp((clock.getAsLong() - origin) / 1000, 0, 1800);
    }

    int progress() {
        highWater = Math.max(highWater, seconds());
        return highWater;
    }

    long end() { return origin + 1_800_000; }

    int stage() {
        int elapsed = seconds();
        int stage = 0;
        while (stage < ENDS.size() && elapsed >= ENDS.get(stage)) stage++;
        return stage;
    }

    int remaining() {
        int index = stage();
        return index == ENDS.size() ? 0 : ENDS.get(index) - seconds();
    }

    boolean setRemaining(int seconds) {
        int index = stage();
        if (index == ENDS.size() || seconds < 0) return false;
        int start = index == 0 ? 0 : ENDS.get(index - 1);
        int end = ENDS.get(index);
        if (seconds > end - start) return false;
        progress();
        origin = clock.getAsLong() - (end - seconds) * 1000L;
        return true;
    }

    void resetStage() {
        int index = stage();
        if (index < ENDS.size()) setRemaining(ENDS.get(index) - (index == 0 ? 0 : ENDS.get(index - 1)));
    }

    boolean jump(int target) {
        if (!ENDS.contains(target) || target <= seconds()) return false;
        origin = clock.getAsLong() - target * 1000L;
        return true;
    }

    List<Integer> drain() {
        int now = progress();
        if (now <= delivered) return List.of();
        List<Integer> events = new ArrayList<>();
        for (int end : ENDS) {
            if (end > delivered && end <= now) events.add(end);
        }
        // A delayed tick can skip an exact second. Never replay expired
        // warnings after a jump, or flood the player with several at once.
        for (int alert : ALERTS.reversed()) {
            int deadline = alert < 1200 ? 1200 : 1500;
            if (alert > delivered && alert <= now && now < deadline) {
                events.add(alert);
                break;
            }
        }
        delivered = now;
        return events;
    }
}
