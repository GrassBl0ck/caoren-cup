package cn.caotaicup.bedwars;

import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import java.util.random.RandomGenerator;

/** Operates on map identities only. The current team count defines the entire candidate pool. */
final class MapRotation {
    enum Mode {
        FIXED("固定"), RANDOM("随机"), SEQUENCE("顺序"), VOTE("投票");

        final String label;
        Mode(String label) { this.label = label; }
    }
    record Entry(String id, int teams) {}

    private final List<Entry> maps;
    private final Map<UUID, String> votes = new HashMap<>();
    private Mode mode = Mode.FIXED;

    MapRotation(List<Entry> maps) {
        this.maps = List.copyOf(maps);
    }

    Mode mode() { return mode; }

    void setMode(Mode mode) {
        this.mode = mode;
        votes.clear();
    }

    List<String> compatible(int teams) {
        return maps.stream().filter(map -> map.teams() == teams).map(Entry::id).toList();
    }

    boolean vote(UUID voter, String id, int teams) {
        if (mode != Mode.VOTE || !compatible(teams).contains(id)) return false;
        votes.put(voter, id);
        return true;
    }

    void clearVotes() { votes.clear(); }

    void remove(UUID voter) { votes.remove(voter); }

    int count(String id) {
        return (int) votes.values().stream().filter(id::equals).count();
    }

    String choose(String current, int teams, RandomGenerator random) {
        List<String> pool = compatible(teams);
        int index = pool.indexOf(current);
        if (index < 0) throw new IllegalArgumentException("当前地图不匹配");
        if (mode == Mode.FIXED) return current;
        if (mode == Mode.SEQUENCE) return pool.get((index + 1) % pool.size());
        if (mode == Mode.VOTE) {
            int highest = pool.stream().mapToInt(this::count).max().orElseThrow();
            pool = pool.stream().filter(id -> count(id) == highest).toList();
        }
        return pool.get(random.nextInt(pool.size()));
    }
}
