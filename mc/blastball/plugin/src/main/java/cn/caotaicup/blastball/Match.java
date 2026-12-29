package cn.caotaicup.blastball;

import java.util.Comparator;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

/** A single game. One call to tick = one simulated server tick. No Bukkit or wall clock. */
final class Match {
    static final int LIMIT = 10 * 60 * 20;
    static final int GRACE = 15 * 20;
    static final int SERVE = 60;
    static final int CONTEST = 6 * 20;
    static final int EXTRA_ATTEMPTS = 3;
    static final int GOAL = 5;
    static final int MAX = 12;
    static final int WINDUP = 18;
    static final int OVERHEAT = 36;
    static final int PARRY_COOLDOWN = 26;
    static final int PARRY_WINDOW = 6;
    static final int FEEDBACK_TICKS = 10;
    static final double REACH = 3.85;

    enum Event { NONE, LAUNCH, IGNITE, POINT, REPLAY, EXTRA, DRAW, FINISH, ABORT }
    enum Action { SWING, PARRY }
    enum Feedback { HIT, DRIVE, SMASH, BLOCK, MISSED, NO_BALL, WAIT }
    record Pose(double x, double y, double z, double yaw, double pitch, boolean sneaking) {}
    record Hit(UUID id, Action action, double distance, double alignment, double power) {}
    // All inputs see the same ball. No packet order, inventory order or random tie break.
    private static final Comparator<Hit> PRIORITY = Comparator.comparingDouble(Hit::distance)
            .thenComparing(Comparator.comparingDouble(Hit::alignment).reversed()).thenComparing(Hit::id);

    static final class Seat {
        final Side side;
        final int position;
        boolean connected = true;
        boolean left;
        int charge;
        int cooldown;
        int guard;
        int blockCooldown;
        int hits;
        int blocks;
        int rescues;
        Feedback feedback;
        int feedbackTicks;

        Seat(Side side, int position) {
            this.side = side;
            this.position = position;
        }

        void resetHands() {
            charge = cooldown = guard = blockCooldown = 0;
            feedback = null;
            feedbackTicks = 0;
        }

        void signal(Feedback result) {
            feedback = result;
            feedbackTicks = FEEDBACK_TICKS;
        }

        double power() {
            return charge > OVERHEAT ? 0 : Math.min(1, (double) charge / WINDUP);
        }
    }

    final Court court;
    final boolean practice;
    private final Map<UUID, Seat> seats = new LinkedHashMap<>();
    private final Map<UUID, Action> inputs = new HashMap<>();
    private final Map<UUID, Pose> poses = new HashMap<>();
    int red, blue;
    int elapsed;
    int absence;
    private int emptyRed, emptyBlue;
    int serving = SERVE;
    int fuse;
    int fuseLength;
    boolean lit;
    int serves;
    boolean extra;
    int missedExtra;
    boolean ended;
    Court.Ball ball;
    Hit hit;
    Side conceded;
    private int lock;

    Match(List<UUID> roster, boolean practice, Side first) {
        this(roster, practice, first, 0);
    }

    Match(List<UUID> roster, boolean practice, Side first, int map) {
        court = new Court(map);
        if (practice ? roster.size() != 1 : roster.size() < 2 || roster.size() > MAX) {
            throw new IllegalArgumentException("人数不符");
        }
        this.practice = practice;
        for (int i = 0; i < roster.size(); i++) {
            var side = practice ? Side.RED : (i % 2 == 0 ? first : first.other());
            if (seats.putIfAbsent(roster.get(i), new Seat(side, i / 2)) != null) {
                throw new IllegalArgumentException("玩家重复");
            }
        }
    }

    Seat seat(UUID id) {
        Seat seat = seats.get(id);
        return seat == null || seat.left ? null : seat;
    }

    void disconnect(UUID id, boolean voluntary) {
        Seat seat = seat(id);
        if (seat == null) return;
        seat.connected = false;
        seat.left = voluntary;
        seat.resetHands();
        inputs.remove(id);
        poses.remove(id);
    }

    boolean reconnect(UUID id) {
        Seat seat = seat(id);
        if (seat == null || ended || seat.connected) return false;
        seat.connected = true;
        return true;
    }

    boolean empty(Side side) {
        for (var seat : seats.values()) {
            if (seat.side == side && seat.connected) return false;
        }
        return true;
    }

    void pose(UUID id, Pose pose) {
        Seat seat = seat(id);
        if (seat != null && seat.connected) poses.put(id, pose);
    }

    void input(UUID id, Action action) {
        Seat seat = seat(id);
        if (ended || serving > 0 || absence > 0 || seat == null || !seat.connected) return;
        // One choice per player per tick. A deliberate parry takes precedence over a swing animation.
        if (action == Action.PARRY || !inputs.containsKey(id)) inputs.put(id, action);
    }

    private Hit attempt(UUID id, Seat seat, Pose pose) {
        if (seat.feedbackTicks > 0 && --seat.feedbackTicks == 0) seat.feedback = null;
        if (seat.cooldown > 0) seat.cooldown--;
        if (seat.blockCooldown > 0) seat.blockCooldown--;
        if (seat.guard > 0 && --seat.guard == 0) seat.signal(Feedback.NO_BALL);
        seat.charge = pose.sneaking && seat.guard == 0 ? Math.min(OVERHEAT + 1, seat.charge + 1) : 0;
        Action action = inputs.get(id);
        if (action == Action.PARRY && seat.guard == 0) {
            if (seat.blockCooldown > 0 || seat.cooldown > 0) {
                seat.signal(Feedback.WAIT);
                return null;
            }
            seat.guard = PARRY_WINDOW;
            seat.blockCooldown = PARRY_COOLDOWN;
            seat.charge = 0;
        }
        if (seat.guard > 0) action = Action.PARRY;
        else if (action != Action.SWING) return null;
        if (seat.cooldown > 0 || lock > 0) return null;
        // A winning swing replaces this feedback after resolving simultaneous contacts.
        if (action == Action.SWING) seat.signal(Feedback.MISSED);
        double dx = ball.x - pose.x;
        double dz = ball.z - pose.z;
        double dy = ball.y - (pose.y + 1.1);
        double flat = Math.hypot(dx, dz);
        double distance = Math.hypot(flat, dy);
        double yaw = Math.toRadians(pose.yaw);
        double aim = (-Math.sin(yaw) * dx + Math.cos(yaw) * dz) / Math.max(flat, .01);
        if (distance > REACH || (flat > 1.35 && aim < .24)) return null;
        if (action == Action.PARRY) {
            if (distance > 3.25 || ball.vx * dx + ball.vz * dz >= -.03) return null;
        }
        return new Hit(id, action, distance, aim, seat.power());
    }

    private void strike() {
        if (lock > 0) lock--;
        for (var entry : poses.entrySet()) {
            UUID id = entry.getKey();
            Hit candidate = attempt(id, seat(id), entry.getValue());
            if (candidate != null && (hit == null || PRIORITY.compare(candidate, hit) < 0)) hit = candidate;
        }
        if (hit == null) return;
        Seat striker = seat(hit.id);
        Pose pose = poses.get(hit.id);
        boolean block = hit.action == Action.PARRY;
        ball.shoot(pose.yaw, pose.pitch, hit.power, block);
        striker.guard = 0;
        striker.charge = 0;
        striker.cooldown = block ? 11 : 9;
        if (block) striker.signal(Feedback.BLOCK);
        else if (hit.power == 1) striker.signal(Feedback.SMASH);
        else striker.signal(hit.power > 0 ? Feedback.DRIVE : Feedback.HIT);
        striker.hits++;
        if (block) striker.blocks++;
        if (lit && fuse <= 40 && ball.lastHalf == striker.side && ball.vx * striker.side.attack > 0) {
            striker.rescues++;
        }
        lock = 2;
    }

    private void nextServe() {
        serving = SERVE;
        lock = 0;
        seats.values().forEach(Seat::resetHands);
    }

    private Event advance() {
        if (serving > 0) {
            if (--serving > 0) return Event.NONE;
            ball = new Court.Ball(++serves, practice);
            fuseLength = extra ? 160 : Math.max(180, 280 - (red + blue) * 16);
            lit = practice;
            fuse = lit ? fuseLength : CONTEST;
            return Event.LAUNCH;
        }
        strike();
        ball.step(court);
        // Waiting on the stripe until the last instant must not grant a free point.
        // Only the first real entry into either half starts the full explosive fuse.
        if (!lit && ball.lastHalf != null) {
            lit = true;
            fuse = fuseLength;
            return Event.IGNITE;
        }
        if (--fuse > 0) return Event.NONE;
        nextServe();
        conceded = ball.lastHalf;
        if (conceded == null) return Event.REPLAY;
        court.blast(conceded, ball.x, ball.z);
        if (conceded == Side.RED) blue++;
        else red++;
        return Event.POINT;
    }

    Event tick() {
        hit = null;
        conceded = null;
        if (ended) return Event.NONE;
        // Each side gets its own grace period, even if the two outages overlap.
        emptyRed = empty(Side.RED) ? emptyRed + 1 : 0;
        emptyBlue = !practice && empty(Side.BLUE) ? emptyBlue + 1 : 0;
        absence = Math.max(emptyRed, emptyBlue);
        if (absence > 0) {
            poses.clear();
            inputs.clear();
            if (absence < GRACE) return Event.NONE;
            ended = true;
            return Event.ABORT;
        }
        elapsed++;
        var event = advance();
        poses.clear();
        inputs.clear();
        if (Math.max(red, blue) >= GOAL || (elapsed >= LIMIT && red != blue)) {
            ended = true;
            return Event.FINISH;
        }
        if (!extra && elapsed >= LIMIT) {
            extra = true;
            nextServe();
            return Event.EXTRA;
        }
        if (extra && event == Event.REPLAY && ++missedExtra >= EXTRA_ATTEMPTS) {
            ended = true;
            return Event.DRAW;
        }
        return event;
    }
}
