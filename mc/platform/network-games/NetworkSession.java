package cn.caotaicup.network;

import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import java.util.function.BiConsumer;

/** Volatile network state only. The game engine owns teams, eligibility and the winner. */
final class NetworkSession {
    enum Exit { WITHDRAWN, REMOVED }
    enum Outcome { WIN, LOSS, DRAW, REMOVED }
    record Entrant(String name, String team) {}
    record Score(UUID player, String name, Outcome outcome, int actions) {}
    record Result(UUID id, long ended, List<Score> scores) {}

    private final Map<UUID, String> ready = new HashMap<>();
    private final Map<UUID, String> channels = new HashMap<>();
    private final BiConsumer<UUID, Boolean> publishChat;
    private final Runnable resetChat;
    private final Map<UUID, Exit> exits = new HashMap<>();
    private final Map<UUID, Integer> actions = new HashMap<>();
    private Map<UUID, Entrant> entrants = Map.of();
    private UUID round;
    private boolean rated;
    private int remaining;
    private int waitingDelay = -1;

    NetworkSession(BiConsumer<UUID, Boolean> publishChat, Runnable resetChat) {
        this.publishChat = publishChat;
        this.resetChat = resetChat;
    }

    // Allow the result cue to play, then retain the request until the engine actually returns.
    boolean resumeWaiting(boolean waiting, boolean cancelled) {
        if (cancelled) waitingDelay = -1;
        if (waitingDelay < 0) return false;
        if (waitingDelay > 0) waitingDelay--;
        if (!waiting || waitingDelay != 0) return false;
        waitingDelay = -1;
        return true;
    }

    boolean toggleChat(UUID id, String team) {
        boolean selected = channels.remove(id) == null && team != null;
        if (selected) channels.put(id, team);
        publishChat.accept(id, selected);
        return selected;
    }

    String channel(UUID id) { return channels.get(id); }

    boolean canDeliver(UUID sender, String recipientTeam) {
        return recipientTeam != null && recipientTeam.equals(channels.get(sender));
    }

    void changed(UUID id) {
        channels.remove(id);
        publishChat.accept(id, false);
        revokeReady(id);
    }

    boolean revokeReady(UUID id) {
        if (ready.remove(id) == null) return false;
        boolean counting = remaining > 0;
        remaining = 0;
        return counting;
    }

    void resetLobby() {
        ready.clear();
        channels.clear();
        resetChat.run();
        remaining = 0;
    }

    void cancelCountdown() {
        remaining = 0;
        ready.clear();
    }

    boolean prepared(UUID id) { return ready.containsKey(id); }
    int remaining() { return remaining; }

    boolean toggleReady(UUID id, String team) {
        remaining = 0;
        if (ready.remove(id) != null || team == null) return false;
        ready.put(id, team);
        return true;
    }

    boolean complete(Map<UUID, String> online, int size) {
        return size > 0 && ready.equals(online) && online.size() == 2 * size
                && online.values().stream().filter("RED"::equals).count() == size
                && online.values().stream().filter("BLUE"::equals).count() == size;
    }

    void countdown() { remaining = 100; }

    boolean tick(Map<UUID, String> online, int size) {
        if (remaining == 0) return false;
        if (!complete(online, size)) {
            remaining = 0;
            return false;
        }
        return --remaining == 0;
    }

    void start(Map<UUID, Entrant> players, boolean ranked) {
        if (round != null) throw new IllegalStateException("上一局尚未结束");
        ready.clear();
        remaining = 0;
        entrants = Map.copyOf(players);
        // Invalidate queued lobby messages, but keep an explicitly selected, still-valid team.
        channels.entrySet().removeIf(entry -> {
            Entrant player = entrants.get(entry.getKey());
            return player == null || !entry.getValue().equals(player.team());
        });
        resetChat.run();
        channels.keySet().forEach(id -> publishChat.accept(id, true));
        exits.clear();
        actions.clear();
        rated = ranked;
        waitingDelay = -1;
        round = UUID.randomUUID();
    }

    boolean playing(UUID id) { return entrants.containsKey(id) && !exits.containsKey(id); }

    void action(UUID id) {
        if (playing(id)) actions.merge(id, 1, Integer::sum);
    }

    void exit(UUID id, Exit reason) {
        if (playing(id)) exits.put(id, reason);
        changed(id);
    }

    Result finish(String winner) {
        Result result = null;
        if (round != null && rated && ("RED".equals(winner) || "BLUE".equals(winner) || "DRAW".equals(winner))) {
            var scores = entrants.entrySet().stream().map(entry -> {
                UUID id = entry.getKey();
                Entrant player = entry.getValue();
                Outcome outcome;
                if (exits.get(id) == Exit.REMOVED) outcome = Outcome.REMOVED;
                else if (exits.get(id) == Exit.WITHDRAWN) outcome = Outcome.LOSS;
                else if ("DRAW".equals(winner)) outcome = Outcome.DRAW;
                else outcome = winner.equals(player.team()) ? Outcome.WIN : Outcome.LOSS;
                return new Score(id, player.name(), outcome, actions.getOrDefault(id, 0));
            }).toList();
            result = new Result(round, System.currentTimeMillis(), scores);
        }
        waitingDelay = winner == null ? 1 : 60;
        round = null;
        entrants = Map.of();
        resetLobby();
        return result;
    }
}
