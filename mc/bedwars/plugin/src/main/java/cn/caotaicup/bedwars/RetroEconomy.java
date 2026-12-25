package cn.caotaicup.bedwars;

import java.util.HashMap;
import java.util.Map;
import java.util.function.IntPredicate;

/** Intervals are match ticks per unit. The team multiplier does not change the base interval. */
final class RetroEconomy {
    enum Resource {
        COPPER("铜", 20), SILVER("银", 200), GOLD("金", 600);
        final String label;
        final int ticks;
        Resource(String label, int ticks) {
            this.label = label;
            this.ticks = ticks;
        }
    }

    static final class Generator {
        private double credit;

        int advance(int interval, int level) {
            credit += (level + 1.0) / interval;
            int amount = (int) (credit + 1e-9);
            credit -= amount;
            return amount;
        }
    }

    private final Map<Resource, Integer> intervals = new java.util.EnumMap<>(Resource.class);
    private final Map<String, Integer> levels = new HashMap<>();

    int interval(Resource resource) { return intervals.getOrDefault(resource, resource.ticks); }

    int adjust(Resource resource, int delta) {
        int ticks = delta == 0 ? resource.ticks : Math.clamp((long) interval(resource) + delta, 1, Integer.MAX_VALUE);
        intervals.put(resource, ticks);
        return ticks;
    }

    int level(String team) { return levels.getOrDefault(team, 0); }
    static int capacity(int level) { return 128 + level * 64; }
    static int price(int level) { return level >= 3 ? 0 : 4 << level; }

    boolean upgrade(String team, int quotedLevel, IntPredicate debit) {
        if (quotedLevel != level(team) || price(quotedLevel) == 0 || !debit.test(price(quotedLevel))) return false;
        levels.put(team, quotedLevel + 1);
        return true;
    }

    void clearRound() { levels.clear(); }
}
