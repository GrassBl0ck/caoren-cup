package cn.caotaicup.bedwars;

import java.time.Duration;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.Set;
import java.util.UUID;
import java.util.function.LongSupplier;

/**
 * One match, owned by the game thread. Use a monotonic millisecond clock.
 * Disconnection changes presence; it is not an instruction to leave the game.
 */
public final class BedWarsMatch {
    public enum Phase { WAITING, PLAYING, ENDED }
    public enum State { WAITING, ALIVE, RESPAWNING, ELIMINATED, WITHDRAWN, REMOVED, SPECTATOR }
    public enum Reason { LAST_TEAM, TIME_LIMIT, OFFLINE_TIMEOUT, SWITCH, STOP, RESTART, CRASH, FORCED_WIN, FORCED_DRAW }

    public record Result(UUID matchId, Reason reason, String winningTeam, boolean recordStats) {}
    public record Participant(String team, State state, boolean online, boolean ready) {
        boolean competing() { return state == State.ALIVE || state == State.RESPAWNING; }
    }

    record LobbyStatus(int entrants, int prepared, boolean canStart) {
        String startHint() {
            if (entrants < 2) return "还需 " + (2 - entrants) + " 人参赛";
            return canStart ? "" : "至少要分成两队";
        }
    }

    private static final long RESPAWN = Duration.ofSeconds(5).toMillis();
    private static final long OFFLINE_LIMIT = Duration.ofMinutes(10).toMillis();


    private static final class Player {
        String team;
        State state = State.WAITING;
        boolean ready;
        boolean online = true;
        long respawnAt;
        long protectedUntil;
        int deaths;
        int kills;
        int finalKills;
        int brokenBeds;
        int collected;
        int placed;
        int mined;
        int voidDeaths;
        int fireballs;
        int tnt;
        long lostBedAt = -1;
        long survived;
        String name;
        UUID lastAttacker;
        Hit lastHit = Hit.MELEE;
        long hitAt;

        boolean competing() {
            return state == State.ALIVE || state == State.RESPAWNING;
        }
    }

    private final UUID id = UUID.randomUUID();
    private final LongSupplier clock;
    private final LongSupplier offlineClock;
    private List<String> teams;
    private final Map<UUID, Player> players = new LinkedHashMap<>();
    private final Set<String> beds = new HashSet<>();
    private Phase phase = Phase.WAITING;
    private final Timeline timeline;
    private final MatchHistory.Scope historyMode;
    private final long respawnDelay;
    private long offlineEnd = Long.MAX_VALUE;
    private boolean adminChangedRoster;
    private Result result;

    public BedWarsMatch(List<String> teams, LongSupplier clock) {
        this(teams, clock, clock);
    }

    BedWarsMatch(List<String> teams, LongSupplier clock, LongSupplier offlineClock) {
        this(teams, clock, offlineClock, false);
    }

    BedWarsMatch(List<String> teams, LongSupplier clock, LongSupplier offlineClock, boolean retro) {
        historyMode = retro ? MatchHistory.Scope.RETRO : MatchHistory.Scope.CLASSIC;
        respawnDelay = retro ? 3000 : RESPAWN;
        this.offlineClock = Objects.requireNonNull(offlineClock);
        this.teams = List.copyOf(teams);
        this.clock = Objects.requireNonNull(clock);
        timeline = new Timeline(clock, retro);
        if (!Set.of(2, 4, 8).contains(teams.size()) || Set.copyOf(teams).size() != teams.size()
                || teams.stream().anyMatch(String::isBlank)) {
            throw new IllegalArgumentException("地图必须包含 2、4 或 8 个不同的阵营");
        }
    }

    public UUID id() { return id; }
    Timeline timeline() { return timeline; }
    public Phase phase() { return phase; }
    public Result result() { return result; }
    public boolean contending(String team) {
        return players.values().stream().anyMatch(player -> player.competing() && team.equals(player.team));
    }

    public Set<String> beds() { return Set.copyOf(beds); }

    public Participant participant(UUID playerId) {
        Player player = players.get(playerId);
        if (player == null) return new Participant(null, State.SPECTATOR, false, false);
        return new Participant(player.team, player.state, player.online, player.ready);
    }

    public record CombatStats(int kills, int finalKills, int deaths) {}

    public CombatStats combatStats(UUID playerId) {
        Player player = players.get(playerId);
        return player == null ? new CombatStats(0, 0, 0) : new CombatStats(player.kills, player.finalKills, player.deaths);
    }

    void name(UUID id, String name) {
        Player player = players.get(id);
        if (player != null) player.name = name;
    }

    enum Metric { LOOT, BUILD, MINE, VOID, FIREBALL, TNT }

    void add(UUID id, Metric metric, int count) {
        Player player = players.get(id);
        if (player == null || player.team == null || count <= 0) return;
        switch (metric) {
            case LOOT -> player.collected += count;
            case BUILD -> player.placed += count;
            case MINE -> player.mined += count;
            case VOID -> player.voidDeaths += count;
            case FIREBALL -> player.fireballs += count;
            case TNT -> player.tnt += count;
        }
    }

    int brokenBeds(UUID id) {
        var player = players.get(id);
        return player == null ? 0 : player.brokenBeds;
    }

    int remaining(String team) {
        return (int) players.values().stream().filter(p -> p.competing() && team.equals(p.team)).count();
    }

    private void loseBed(String team) {
        if (!beds.remove(team)) return;
        long now = clock.getAsLong();
        for (Player player : players.values()) {
            if (player.competing() && team.equals(player.team)) player.lostBedAt = now;
        }
    }

    private void stopSurvival(Player player) {
        if (player.lostBedAt < 0) return;
        player.survived += Math.max(0, clock.getAsLong() - player.lostBedAt);
        player.lostBedAt = -1;
    }

    MatchHistory.Game history(String map, long timestamp) {
        if (result == null || !result.recordStats()) return null;
        var scores = new java.util.ArrayList<MatchHistory.Score>();
        for (var entry : players.entrySet()) {
            Player player = entry.getValue();
            if (player.team == null) continue;
            var outcome = switch (player.state) {
                case WITHDRAWN -> MatchHistory.Outcome.LOSS;
                case REMOVED -> MatchHistory.Outcome.REMOVED;
                default -> result.winningTeam() == null ? MatchHistory.Outcome.DRAW
                        : result.winningTeam().equals(player.team) ? MatchHistory.Outcome.WIN : MatchHistory.Outcome.LOSS;
            };
            scores.add(new MatchHistory.Score(entry.getKey(), Objects.requireNonNullElse(player.name, entry.getKey().toString()),
                    outcome, player.kills, player.finalKills, player.deaths, player.state == State.ELIMINATED ? 1 : 0,
                    player.brokenBeds, player.collected, player.placed, player.mined, player.voidDeaths,
                    player.fireballs, player.tnt, (int) (player.survived / 1000)));
        }
        return new MatchHistory.Game(id, map, timestamp, historyMode, scores);
    }

    enum Finish { NORMAL, CRITICAL, VOID }

    enum Hit {
        MELEE, ARROW, TRIDENT, SPEAR, MACE, FIREBALL, TNT, WIND, EGG, GOLEM, SILVERFISH,
        FALL, VOID, FIRE, DROWN, LIGHTNING, SUFFOCATION, OTHER;

        boolean meleeImpact(Finish finish) {
            return finish == Finish.CRITICAL && (this == MELEE || this == MACE);
        }
    }

    String playerName(UUID id) {
        Player player = players.get(id);
        return player == null || player.name == null ? "玩家" : player.name;
    }

    Hit lastHit(UUID id) {
        return players.get(id).lastHit;
    }

    public void recordHit(UUID victim, UUID attacker) {
        recordHit(victim, attacker, Hit.MELEE);
    }

    void recordHit(UUID victim, UUID attacker, Hit cause) {
        Player target = players.get(victim);
        Player source = players.get(attacker);
        if (phase != Phase.PLAYING || source == null || target == null || !target.online
                || target.state != State.ALIVE || source.team == null || source.team.equals(target.team)) return;
        target.lastAttacker = attacker;
        target.lastHit = cause;
        target.hitAt = clock.getAsLong();
    }

    public UUID voidAttacker(UUID victim) {
        Player target = players.get(victim);
        if (target == null || target.lastAttacker == null || clock.getAsLong() - target.hitAt > 15_000) return null;
        Player attacker = players.get(target.lastAttacker);
        return attacker != null && !attacker.team.equals(target.team) ? target.lastAttacker : null;
    }

    private void creditKill(UUID playerId, boolean finalKill) {
        Player player = players.get(playerId);
        if (player == null) return;
        player.kills++;
        if (finalKill) player.finalKills++;
    }

    public int deaths(UUID playerId) {
        Player player = players.get(playerId);
        return player == null ? 0 : player.deaths;
    }

    public int secondsRemaining(UUID playerId) {
        Player player = players.get(playerId);
        long deadline = player != null && player.state == State.RESPAWNING ? player.respawnAt : 0;
        return (int) Math.max(0, (deadline - clock.getAsLong() + 999) / 1000);
    }

    public boolean protectedFromDamage(UUID id) {
        Player player = players.get(id);
        return player != null && player.state == State.ALIVE && clock.getAsLong() < player.protectedUntil;
    }

    public void attack(UUID id) {
        Player player = players.get(id);
        if (player != null && player.state == State.ALIVE) player.protectedUntil = 0;
    }

    public void join(UUID playerId, boolean spectator) {
        Objects.requireNonNull(playerId);
        tick();
        if (phase == Phase.ENDED) return;
        Player player = players.get(playerId);
        if (player != null) {
            if (player.online) return;
            player.online = true;
            if (player.competing()) {
                // A player who disconnected during a pending respawn already paid for that death.
                registerDeath(player, RESPAWN * 2);
            }
            return;
        }
        player = new Player();
        players.put(playerId, player);
        if (spectator || phase == Phase.PLAYING) {
            player.state = State.SPECTATOR;
        }
    }

    public boolean waitingSpectator(UUID playerId, boolean spectator) {
        if (phase != Phase.WAITING) return false;
        Player player = players.get(playerId);
        if (player == null || !player.online) return false;
        player.state = spectator ? State.SPECTATOR : State.WAITING;
        player.team = null;
        player.ready = false;
        return true;
    }

    public boolean choose(UUID playerId, String team) {
        Player player = players.get(playerId);
        if (phase != Phase.WAITING || player == null || !player.online || !teams.contains(team)) return false;
        // A spectator rejoins only by picking a valid team, never by browsing the menu.
        player.state = State.WAITING;
        if (!team.equals(player.team)) {
            player.team = team;
            player.ready = false;
        }
        return true;
    }

    public boolean setReady(UUID playerId, boolean ready) {
        Player player = players.get(playerId);
        if (!waiting(player)) return false;
        player.ready = ready;
        return true;
    }

    private boolean waiting(Player player) {
        return phase == Phase.WAITING && player != null && player.state == State.WAITING;
    }

    LobbyStatus lobbyStatus() {
        int entrants = 0;
        int prepared = 0;
        boolean auto = false;
        Set<String> selected = new HashSet<>();
        for (Player player : players.values()) {
            if (!waiting(player)) continue;
            entrants++;
            if (player.ready) prepared++;
            if (player.team == null) auto = true;
            else selected.add(player.team);
        }
        // Unassigned players fill the smallest teams, but only when the host starts.
        return new LobbyStatus(entrants, prepared, entrants >= 2 && (auto || selected.size() >= 2));
    }

    List<String> waitingNames(String team) {
        return players.entrySet().stream()
                .filter(e -> waiting(e.getValue()) && Objects.equals(e.getValue().team, team))
                .map(e -> playerName(e.getKey())).toList();
    }

    // Reserve explicit picks first. An automatic pick must never displace a manual one.
    private Map<UUID, String> assignments() {
        Map<String, Integer> sizes = new HashMap<>();
        teams.forEach(team -> sizes.put(team, 0));
        Map<UUID, String> assigned = new LinkedHashMap<>();
        players.forEach((uuid, player) -> {
            if (waiting(player) && player.team != null) {
                assigned.put(uuid, player.team);
                sizes.merge(player.team, 1, Integer::sum);
            }
        });
        players.forEach((uuid, player) -> {
            if (waiting(player) && player.team == null) {
                String smallest = teams.stream().min(Comparator.comparingInt(sizes::get)).orElseThrow();
                assigned.put(uuid, smallest);
                sizes.merge(smallest, 1, Integer::sum);
            }
        });
        return assigned;
    }

    boolean startNow(boolean administrator) {
        if (!administrator || !lobbyStatus().canStart()) return false;
        Map<UUID, String> assigned = assignments();
        assigned.forEach((uuid, team) -> {
            Player player = players.get(uuid);
            player.team = team;
            player.state = State.ALIVE;
            player.ready = false;
            beds.add(team);
        });
        timeline.start();
        phase = Phase.PLAYING;
        return true;
    }

    void retarget(List<String> colors) {
        if (phase != Phase.PLAYING || colors.size() != teams.size()
                || Set.copyOf(colors).size() != colors.size()) throw new IllegalArgumentException("选图阵营不匹配");
        var replacements = colors.stream().filter(color -> !teams.contains(color)).iterator();
        var mapping = new HashMap<String, String>();
        for (String team : teams) mapping.put(team, colors.contains(team) ? team : replacements.next());
        beds.clear();
        for (var player : players.values()) {
            if (player.team == null) continue;
            player.team = mapping.get(player.team);
            beds.add(player.team);
        }
        teams = List.copyOf(colors);
    }

    void mapLoaded() {
        if (phase == Phase.PLAYING) timeline.start();
    }

    public boolean breakBed(UUID attacker, String team) {
        tick();
        Player player = players.get(attacker);
        if (phase != Phase.PLAYING || player == null || !player.online || player.state != State.ALIVE
                || player.team.equals(team) || !beds.contains(team)) return false;
        loseBed(team);
        player.brokenBeds++;
        return true;
    }

    public boolean die(UUID playerId) {
        return die(playerId, null);
    }

    public boolean die(UUID playerId, UUID killer) {
        tick();
        Player player = players.get(playerId);
        if (phase != Phase.PLAYING || player == null || !player.online || player.state != State.ALIVE) return false;
        registerDeath(player, respawnDelay);
        Player source = players.get(killer);
        if (source != null && source.team != null && !source.team.equals(player.team)) {
            creditKill(killer, player.state == State.ELIMINATED);
        }
        return true;
    }

    private void registerDeath(Player player, long delay) {
        player.lastAttacker = null;
        if (player.state == State.ALIVE) player.deaths++;
        if (beds.contains(player.team)) {
            player.state = State.RESPAWNING;
            player.respawnAt = clock.getAsLong() + delay;
        } else {
            stopSurvival(player);
            player.state = State.ELIMINATED;
        }
        evaluateTeams();
    }

    public void disconnect(UUID playerId) {
        tick();
        Player player = players.get(playerId);
        if (player == null || !player.online || phase == Phase.ENDED) return;
        if (phase != Phase.PLAYING) {
            players.remove(playerId);
            return;
        }
        player.online = false;
        player.lastAttacker = null;
        if (!player.competing()) return;
        if (beds.contains(player.team)) evaluateTeams();
        else registerDeath(player, 0);
    }

    boolean canRejoin(UUID id) {
        Player player = players.get(id);
        return phase == Phase.PLAYING && player != null && !player.online && player.competing();
    }

    public boolean withdraw(UUID playerId, boolean removedByAdmin) {
        tick();
        Player player = players.get(playerId);
        if (phase != Phase.PLAYING || player == null || !player.competing()) return false;
        stopSurvival(player);
        player.state = removedByAdmin ? State.REMOVED : State.WITHDRAWN;
        evaluateTeams();
        return true;
    }

    public boolean forceEliminate(UUID id) {
        tick();
        Player player = players.get(id);
        if (phase != Phase.PLAYING || player == null || !player.competing()) return false;
        stopSurvival(player);
        player.state = State.ELIMINATED;
        adminChangedRoster = true;
        evaluateTeams();
        return true;
    }

    public boolean forceRespawn(UUID id) {
        tick();
        Player player = players.get(id);
        if (phase != Phase.PLAYING || player == null || !player.online
                || player.state != State.ELIMINATED && player.state != State.RESPAWNING) return false;
        player.state = State.ALIVE;
        player.protectedUntil = clock.getAsLong() + 3000;
        player.lastAttacker = null;
        offlineEnd = Long.MAX_VALUE;
        adminChangedRoster = true;
        return true;
    }

    public boolean forceResult(String team) {
        tick();
        if (phase != Phase.PLAYING || team != null && !contending(team)) return false;
        finish(team == null ? Reason.FORCED_DRAW : Reason.FORCED_WIN, team);
        return true;
    }

    public boolean changeTeam(UUID playerId, String team) {
        tick();
        Player player = players.get(playerId);
        if (phase != Phase.PLAYING || player == null || !player.competing()
                || !teams.contains(team) || team.equals(player.team)) return false;
        player.lastAttacker = null;
        player.team = team;
        adminChangedRoster = true;
        evaluateTeams();
        return true;
    }

    public boolean addSubstitute(UUID playerId, String team) {
        tick();
        Player player = players.get(playerId);
        if (phase != Phase.PLAYING || player == null || !player.online
                || player.state != State.SPECTATOR || !teams.contains(team)) return false;
        player.team = team;
        player.state = State.ALIVE;
        adminChangedRoster = true;
        offlineEnd = Long.MAX_VALUE;
        return true;
    }

    private void evaluateTeams() {
        Set<String> remaining = new HashSet<>();
        boolean online = false;
        for (Player player : players.values()) {
            if (player.competing()) {
                remaining.add(player.team);
                online |= player.online;
            }
        }
        if (remaining.size() == 1) {
            finish(Reason.LAST_TEAM, remaining.iterator().next());
        } else if (online) {
            offlineEnd = Long.MAX_VALUE;
        } else if (offlineEnd == Long.MAX_VALUE) {
            offlineEnd = offlineClock.getAsLong() + OFFLINE_LIMIT;
        }
    }

    public void tick() {
        long now = clock.getAsLong();
        if (phase != Phase.PLAYING) return;

        // Only compare absolute deadlines on the same time base. When simulation
        // is stepped, a simultaneous natural finish takes precedence over timeout.
        long matchEnd = timeline.end();
        if (offlineEnd != Long.MAX_VALUE && offlineClock.getAsLong() >= offlineEnd
                && (now < matchEnd || clock == offlineClock && offlineEnd < matchEnd)) {
            finish(Reason.OFFLINE_TIMEOUT, null);
            return;
        }
        if (!beds.isEmpty() && timeline.progress() >= 1200) List.copyOf(beds).forEach(this::loseBed);
        if (now >= matchEnd) {
            finish(Reason.TIME_LIMIT, null);
            return;
        }
        for (Player player : players.values()) {
            if (player.online && player.state == State.RESPAWNING && now >= player.respawnAt) {
                player.state = State.ALIVE;
                player.protectedUntil = now + 3000;
            }
        }
    }

    public boolean abort(Reason reason) {
        Objects.requireNonNull(reason);
        if (phase == Phase.ENDED || reason == Reason.LAST_TEAM || reason == Reason.TIME_LIMIT
                || reason == Reason.OFFLINE_TIMEOUT || reason == Reason.FORCED_WIN || reason == Reason.FORCED_DRAW) return false;
        finish(reason, null);
        return true;
    }

    private void finish(Reason reason, String winner) {
        players.values().forEach(this::stopSurvival);
        boolean natural = reason == Reason.LAST_TEAM || reason == Reason.TIME_LIMIT;
        result = new Result(id, reason, winner, natural && !adminChangedRoster);
        phase = Phase.ENDED;
    }
}
