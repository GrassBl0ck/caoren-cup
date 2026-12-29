package cn.caotaicup.legacy;

import java.util.List;
import java.util.Map;
import java.util.function.Function;
import java.util.stream.Collectors;

/** Fixed upstream registry at a6cd13e. Never interpolate a ticket or a display string into a command. */
record ArcadeGame(int id, String key, String waitingTeam, String state, Kind kind) {
    enum Kind { MATCH, TEST, SOLO, DROP, BRIDGE, COURSE, JOBS }

    static final List<ArcadeGame> ALL = List.of(
            new ArcadeGame(3, "repel", "wait.repel", "repel", Kind.MATCH),
            new ArcadeGame(4, "chair", "chair", "chair.state", Kind.MATCH),
            new ArcadeGame(5, "believer", "wait.beli", "beli.state", Kind.TEST),
            new ArcadeGame(6, "color", "wait.color", "color.state", Kind.TEST),
            new ArcadeGame(7, "hideseek", "hide.wait", "hide.state", Kind.MATCH),
            new ArcadeGame(8, "colorstorm", "colorstorm", "colorstorm.state", Kind.MATCH),
            new ArcadeGame(9, "hotpotever", "wait.hotpot", "hotpot.state", Kind.TEST),
            new ArcadeGame(10, "poolwar", "pw.wait", "pw.state", Kind.TEST),
            new ArcadeGame(11, "small_games/chess", "chestgame", "chess.state", Kind.TEST),
            new ArcadeGame(12, "sneak", "sneak", "sneak.state", Kind.MATCH),
            new ArcadeGame(13, "pacman", "pacman", "pacman.state", Kind.MATCH),
            new ArcadeGame(14, "live", "live", "live.state", Kind.MATCH),
            new ArcadeGame(15, "miner", "miner", "miner.state", Kind.MATCH),
            new ArcadeGame(16, "fishing", "fishing", "fishing.state", Kind.MATCH),
            new ArcadeGame(17, "mining", "mining", "mining.state", Kind.MATCH),
            new ArcadeGame(18, "snow", "wait.snow", "snow.state", Kind.MATCH),
            new ArcadeGame(19, "jumpice", "jumpice", "jumpice.state", Kind.MATCH),
            new ArcadeGame(20, "tntwars", "wait.tntwars", "tnt.state", Kind.MATCH),
            new ArcadeGame(21, "killerever", "wait.killer", "killer.state", Kind.TEST),
            new ArcadeGame(22, "one_arrow", "one_arrow", "one_arrow.state", Kind.MATCH),
            new ArcadeGame(23, "twolf", "wait.wolfpeople", "twolf.state", Kind.MATCH),
            new ArcadeGame(24, "ballgame", "ballgame", "ballgame.state", Kind.MATCH),
            new ArcadeGame(25, "finder", "finder", "finder.state", Kind.MATCH),
            new ArcadeGame(26, "build_guess", "build_guess", "build_guess.state", Kind.MATCH),
            new ArcadeGame(27, "t_says", "t_says", "t_says.state", Kind.SOLO),
            new ArcadeGame(28, "build_parkour", "build_parkour", "build_parkour.state", Kind.MATCH),
            new ArcadeGame(29, "blockrace", "blockrace", "blockrace.state", Kind.MATCH),
            new ArcadeGame(30, "firstoutwins", "firstoutwins", "firstoutwins.state", Kind.SOLO),
            new ArcadeGame(31, "auction", "auction", "auction.state", Kind.MATCH),
            new ArcadeGame(32, "ranch", "ranch", "ranch.state", Kind.MATCH),
            new ArcadeGame(33, "sculk", "sculk", "sculk.state", Kind.MATCH),
            new ArcadeGame(34, "platform_drop", "platform_drop", "platform_drop.state", Kind.MATCH),
            new ArcadeGame(35, "disaster/snow", "disaster.snow", "disaster.snow.state", Kind.MATCH),
            new ArcadeGame(36, "gemheist", "gemheist.wait", "gemheist.state", Kind.MATCH),
            new ArcadeGame(37, "sheepwars", "wait.sheepwars", "sheepwars.state", Kind.MATCH),
            new ArcadeGame(38, "duel", "wait.duel", "duel.state", Kind.TEST),
            new ArcadeGame(39, "pigfight", "pigfight", "pigfight.state", Kind.MATCH),
            new ArcadeGame(40, "battle", "wait.battle", "battle.state", Kind.TEST),
            new ArcadeGame(41, "endless_wolf", "wait.endwolf", "endwolf.state", Kind.MATCH),
            new ArcadeGame(42, "job_pvp", "wait.jobpvp", "", Kind.JOBS),
            new ArcadeGame(43, "hunger", "hunger", "hunger.state", Kind.MATCH),
            new ArcadeGame(44, "blaze", "blaze.wait", "blaze.state", Kind.MATCH),
            new ArcadeGame(45, "cloud", "wait.sw", "sw.state", Kind.MATCH),
            new ArcadeGame(46, "pillar", "pillar", "pillar.state", Kind.MATCH),
            new ArcadeGame(47, "surgame", "wait.sur", "sur.state", Kind.MATCH),
            new ArcadeGame(49, "bridge_practice", "bw.bridge", "", Kind.BRIDGE),
            new ArcadeGame(50, "elytra", "elytra", "elytra.state", Kind.SOLO),
            new ArcadeGame(51, "desk", "deskgame", "desk.state", Kind.MATCH),
            new ArcadeGame(52, "bomb", "boom", "boom.state", Kind.SOLO),
            new ArcadeGame(53, "golf", "golf", "golf.state", Kind.SOLO),
            new ArcadeGame(54, "dropper", "dropper", "", Kind.DROP),
            new ArcadeGame(55, "rhythm", "rhythm", "rhythm.state", Kind.SOLO),
            new ArcadeGame(56, "sweeper", "sweeper", "sweeper.state", Kind.SOLO),
            new ArcadeGame(57, "quizzer", "quizzer", "quizzer.state", Kind.SOLO),
            new ArcadeGame(58, "blueprint", "blueprint", "blueprint.state", Kind.SOLO),
            new ArcadeGame(59, "workshop", "workshop", "workshop.state", Kind.SOLO),
            new ArcadeGame(60, "zombieever", "wait.zombie", "zombie.state", Kind.SOLO),
            new ArcadeGame(61, "stronghold", "stronghold", "stronghold.state", Kind.SOLO),
            new ArcadeGame(62, "mutouren", "mutouren", "mutouren.state", Kind.SOLO),
            new ArcadeGame(63, "random_parkour", "random_parkour", "random_parkour.state", Kind.SOLO),
            new ArcadeGame(64, "parkourrace", "wait.parkour", "park.state", Kind.SOLO),
            new ArcadeGame(65, "lpark", "parkour", "", Kind.COURSE));

    static final Map<String, ArcadeGame> BY_KEY = index(ArcadeGame::key);
    static final Map<String, ArcadeGame> BY_TEAM = index(ArcadeGame::waitingTeam);

    private static Map<String, ArcadeGame> index(Function<ArcadeGame, String> key) {
        return ALL.stream().collect(Collectors.toUnmodifiableMap(key, Function.identity()));
    }

    String function(String action) {
        return key.equals("surgame") ? "surgame:" + action : "minecraft:" + key + "/" + action;
    }

    String start() {
        return switch (kind) {
            case MATCH, SOLO -> function("trystart");
            case TEST -> function("teststart");
            case DROP -> function("start");
            case JOBS, BRIDGE, COURSE -> throw new IllegalStateException("由场地操作开始：" + key);
        };
    }

    // Field activities use personal timers or class selectors rather than trystart.
    boolean field() { return kind == Kind.BRIDGE || kind == Kind.COURSE || kind == Kind.JOBS; }

    boolean canPlayAlone() { return kind == Kind.SOLO || kind == Kind.DROP || field(); }

    int minimumPlayers(int ranchMinimum) {
        return switch (key) {
            case "twolf" -> 3;
            case "ranch" -> Math.max(2, ranchMinimum);
            default -> canPlayAlone() ? 1 : 2;
        };
    }

    String startLabel(long players) {
        return canPlayAlone() && players == 1 ? "单人开局" : "开始对局";
    }

    boolean groupStart() { return !state.isEmpty(); }
}
