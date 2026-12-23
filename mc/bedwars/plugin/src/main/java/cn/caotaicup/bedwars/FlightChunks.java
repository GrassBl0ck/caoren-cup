package cn.caotaicup.bedwars;

import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import org.bukkit.Chunk;

// TNT and returning tridents can share a chunk. Release only our own force-loads
// and only after both have moved on, even if no player is still nearby.
final class FlightChunks {
    private final Map<Long, Chunk> pinned = new HashMap<>();
    private final Set<Long> occupied = new HashSet<>();

    void keepTicking(Chunk chunk) {
        long key = chunk.getChunkKey();
        occupied.add(key);
        if (!chunk.isForceLoaded()) {
            chunk.setForceLoaded(true);
            pinned.put(key, chunk);
        }
    }

    void releaseUnused() {
        pinned.entrySet().removeIf(entry -> {
            if (occupied.contains(entry.getKey())) return false;
            entry.getValue().setForceLoaded(false);
            return true;
        });
        occupied.clear();
    }

    void clear() {
        occupied.clear();
        releaseUnused();
    }
}
