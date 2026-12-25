package com.caoren.cushionwars.probe;

import java.util.HashSet;
import java.util.Set;
import java.util.UUID;

/** The engine sets one 1200-tick deadline at the full-round boundary, never per request. */
final class TurnPause {
    private final Set<UUID> spent = new HashSet<>();
    private final Set<UUID> requests = new HashSet<>();

    boolean requested(UUID id) { return requests.contains(id); }
    boolean available(UUID id) { return !spent.contains(id); }
    boolean pending() { return !requests.isEmpty(); }

    boolean request(UUID id) {
        if (!spent.add(id)) return false;
        requests.add(id);
        return true;
    }

    boolean cancel(UUID id) { return requests.remove(id); }
    void clear() { requests.clear(); }

    void reset() {
        clear();
        spent.clear();
    }
}
