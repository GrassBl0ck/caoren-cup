package cn.caotaicup.bedwars;

import java.util.List;
import java.util.random.RandomGenerator;

/** Operates on map identities only. Both the ruleset and team count must match. */
final class MapRotation {
    enum Mode {
        FIXED("固定"), RANDOM("随机"), SEQUENCE("顺序");

        final String label;
        Mode(String label) { this.label = label; }
    }
    record Format(boolean retro, int teams) {
        String label() { return (retro ? "复古" : "经典") + " " + teams + " 队"; }
    }

    record Entry(String id, Format format) {}
    record Page(Format format, int index, int total, List<String> entries) {}

    private static final int PAGE_SIZE = 36;

    private final List<Entry> maps;
    private Mode mode = Mode.FIXED;

    MapRotation(List<Entry> maps) {
        this.maps = List.copyOf(maps);
    }

    Mode mode() { return mode; }

    void setMode(Mode mode) {
        this.mode = mode;
    }

    Page page(Format format, int index) {
        var matches = compatible(format);
        int total = Math.max(1, Math.ceilDiv(matches.size(), PAGE_SIZE));
        int page = Math.clamp(index, 0, total - 1);
        int start = page * PAGE_SIZE;
        return new Page(format, page, total, matches.subList(start, Math.min(matches.size(), start + PAGE_SIZE)));
    }

    List<String> compatible(Format format) {
        return maps.stream().filter(map -> map.format().equals(format)).map(Entry::id).toList();
    }

    String choose(String current, Format format, RandomGenerator random) {
        List<String> pool = compatible(format);
        int index = pool.indexOf(current);
        if (index < 0) throw new IllegalArgumentException("当前地图不匹配");
        if (mode == Mode.FIXED) return current;
        if (mode == Mode.SEQUENCE) return pool.get((index + 1) % pool.size());
        return pool.get(random.nextInt(pool.size()));
    }
}
