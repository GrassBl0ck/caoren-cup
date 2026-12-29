package cn.caotaicup.legacy;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.core.ChatIcon;
import cn.caotaicup.menu.ArcadeCatalog;
import cn.caotaicup.menu.ArcadeActivity;
import java.io.IOException;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import net.kyori.adventure.inventory.Book;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.GameMode;
import org.bukkit.GameRules;
import org.bukkit.Material;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.entity.PlayerDeathEvent;
import org.bukkit.event.player.PlayerCommandPreprocessEvent;
import org.bukkit.event.player.PlayerInteractEntityEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.player.PlayerJoinEvent;
import org.bukkit.event.player.PlayerQuitEvent;
import org.bukkit.event.player.PlayerTeleportEvent;
import org.bukkit.scoreboard.Criteria;
import org.bukkit.scoreboard.Objective;
import org.bukkit.scoreboard.Scoreboard;

public final class PartyHub extends LegacyEntry {
    private static final Set<String> WORLDS = Set.of("lobby", "parkourworld", "airworld",
            "dropperworld", "golfworld", "killerworld");
    private static final String MANAGE = "caotaicup.manage.match";
    private final Map<String, ArcadeCatalog.Game> catalog = new HashMap<>();
    private final Map<UUID, Visit> visits = new HashMap<>();
    private Scoreboard board;
    private Objective guard;
    private WaitingCompass compass;

    private record Member(UUID player, String team, int group, int role, GameMode mode,
                          String game, int round, boolean active) {}
    private Set<Member> snapshot = Set.of();
    private long generation;
    private String lastCheckpoint;

    private enum Phase { ARRIVING, HALL, WAITING, IN_GAME }

    private static final class Visit {
        ArcadeGame game;
        Phase phase = Phase.ARRIVING;
        int attempts;
        boolean played;
        boolean fieldOpen;
        boolean lateArrival;
        boolean departing;
        Page waitingPage;
        int shownCount;
        boolean shownManager;
        boolean shownHost;
        String shownStart;
        GameMode lastMode;

        Visit(ArcadeGame game) { this.game = game; }
    }

    @Override protected void prepare() {
        var dimensions = new HashSet<String>();
        for (var world : Bukkit.getWorlds()) {
            if (world.getKey().getNamespace().equals("minecraft")) dimensions.add(world.getKey().getKey());
        }
        if (!dimensions.containsAll(WORLDS)) throw new IllegalStateException("小游戏合集缺少玩法维度");
        board = Bukkit.getScoreboardManager().getMainScoreboard();
        guard = board.getObjective("cc.arcade");
        if (guard != null) guard.getScore("#enabled").resetScore();
        try {
            var games = ArcadeCatalog.load();
            if (games.isEmpty()) return;
            for (var game : games) {
                if (game.quickplay() == 0) continue;
                var rule = ArcadeGame.BY_KEY.get(game.key());
                if (rule == null || rule.id() != game.quickplay() || catalog.put(game.key(), game) != null) {
                    throw new IllegalStateException("小游戏目录与地图版本不符：" + game.key());
                }
            }
        } catch (IOException e) {
            throw new IllegalStateException("无法读取小游戏目录", e);
        }
        if (catalog.size() != ArcadeGame.ALL.size()) throw new IllegalStateException("小游戏目录不全");
        if (guard == null) guard = board.registerNewObjective("cc.arcade", Criteria.DUMMY, Component.text("草台杯"));
        for (var name : Set.of("#join", "#start", "#manage")) guard.getScore(name).resetScore();
        guard.getScore("#enabled").setScore(1);
        compass = new WaitingCompass(this, this::open);
        normalizeTeamLabels();
        LegacySigns.install(this);
        Bukkit.getScheduler().runTaskTimer(this, () -> {
            if (menu.switching()) return;
            for (Player player : Bukkit.getOnlinePlayers()) {
                Visit visit = visits.get(player.getUniqueId());
                if (visit != null && !visit.departing && !player.isDead()) update(player, visit);
            }
        }, 5, 5);
        Bukkit.getScheduler().runTaskTimer(this, this::reportActivity, 10, 20);
    }

    // A vanilla selector also prints the scoreboard prefix. The player already
    // knows the game; keep public sides, not [W]/[P] codes or hidden roles.
    private void normalizeTeamLabels() {
        for (var team : board.getTeams()) {
            String name = team.getName();
            String side = switch (name) {
                case "play.duel.blue", "play.battle.b", "gemheist.blue", "ranch.blue" -> "蓝队";
                case "play.duel.yellow", "gemheist.yellow" -> "黄队";
                case "play.battle.r", "gemheist.red", "ranch.red" -> "红队";
                case "gemheist.green" -> "绿队";
                case "play.sheepwars.a" -> "A 队";
                case "play.sheepwars.b" -> "B 队";
                case "hide.play.ani" -> "躲藏者";
                case "hide.play.hun" -> "猎人";
                case "play.sur.zom" -> "僵尸";
                case "lobby", "job_pvp", "live.killer", "pacman.killer", "play.beli", "play.color",
                        "play.endwolf", "play.hotpot", "play.hotpot.k", "play.killer", "play.parkour",
                        "play.repel", "play.snow", "play.sur", "play.sw", "play.tntwars", "play.zombie",
                        "pw.play", "wolfpeople" -> "";
                default -> ArcadeGame.BY_TEAM.containsKey(name) ? "" : null;
            };
            if (side == null) continue;
            team.prefix(side.isEmpty() ? Component.empty() : Component.text(side + " "));
            if (name.equals("hide.wait")) team.suffix(Component.empty());
        }
    }

    private void reportActivity() {
        if (menu.switching()) return;
        var rooms = new HashMap<String, ArcadeActivity>();
        for (Visit visit : visits.values()) {
            if (visit.game == null || visit.departing || visit.phase == Phase.ARRIVING || visit.phase == Phase.HALL) continue;
            rooms.merge(visit.game.key(), new ArcadeActivity(1, visit.phase == Phase.IN_GAME), ArcadeActivity::plus);
        }
        menu.reportActivity(rooms);
    }

    @Override protected boolean ready() {
        if (catalog.isEmpty()) return true;
        guard.getScore("#installed").resetScore();
        Bukkit.dispatchCommand(Bukkit.getConsoleSender(), "minecraft:function caotaicup:arcade/check");
        return guard.getScore("#installed").getScore() == 1;
    }

    @Override protected String checkpoint() {
        if (catalog.isEmpty()) return super.checkpoint();
        var members = new HashSet<Member>();
        boolean running = false;
        for (var player : Bukkit.getOnlinePlayers()) {
            var visit = visits.get(player.getUniqueId());
            if (visit == null || visit.departing || visit.phase == Phase.ARRIVING || player.isDead()) return null;
            var game = visit.game;
            boolean active = !inHall(player) && !waiting(player, game);
            running |= active;
            int round = game != null && game.groupStart() ? score("state", game.state()) : 0;
            members.add(new Member(player.getUniqueId(), team(player), score("team.id", player.getName()),
                    score("team.role", player.getName()), player.getGameMode(),
                    game == null ? "" : game.key(), round, active));
        }
        if (!members.equals(snapshot)) {
            snapshot = members;
            generation++;
        }
        lastCheckpoint = (running ? "running:" : "waiting:") + generation;
        return lastCheckpoint;
    }

    @Override protected boolean prepareSwitch() {
        if (catalog.isEmpty()) return true;
        String expected = lastCheckpoint;
        if (expected == null || !expected.equals(checkpoint())) return false;
        for (var player : Bukkit.getOnlinePlayers()) {
            if (!beforeTravel(player)) return false;
        }
        return true;
    }

    @Override protected boolean travelPending(Player player) {
        Visit visit = visits.get(player.getUniqueId());
        return visit != null && visit.departing;
    }

    @Override protected void travel(Player player) {
        if (catalog.isEmpty()) {
            super.travel(player);
            return;
        }
        Visit visit = visits.get(player.getUniqueId());
        if (visit == null || visit.departing) return;
        visit.departing = true;
        // Nested functions are queued while a network /leave command is being handled.
        // Run outside that command context so the hub branch finishes before verifying it.
        Bukkit.getScheduler().runTask(this, () -> {
            if (visits.get(player.getUniqueId()) != visit) return;
            if (menu.switching() || !menu.canTravel(player) || !beforeTravel(player)) {
                visit.departing = false;
                return;
            }
            super.travel(player);
            Bukkit.getScheduler().runTaskLater(this, () -> visit.departing = false, 40);
        });
    }

    private boolean beforeTravel(Player player) {
        if (player.isDead() || !player.isOnline()) return false;
        var done = guard.getScore("#left");
        done.resetScore();
        Bukkit.dispatchCommand(Bukkit.getConsoleSender(), "minecraft:execute as " + player.getUniqueId()
                + " at @s run function caotaicup:arcade/leave");
        if (done.getScore() != 1 || !inHall(player) || score("globle.game", player.getName()) != 0
                || player.getGameMode() != GameMode.ADVENTURE) {
            getLogger().warning("[草台杯] 原作回厅未完成：标记=" + done.getScore() + " 队伍=" + team(player)
                    + " 游戏记录=" + score("globle.game", player.getName()) + " 模式=" + player.getGameMode());
            CaotaiCupCore.commonReply(player, "还未退出本局，请稍后重试。");
            return false;
        }
        guard.getScore(player.getName()).resetScore();
        generation++;
        return true;
    }

    @Override protected void cleanup() {
        if (guard != null) guard.getScore("#enabled").resetScore();
        if (compass != null) Bukkit.getOnlinePlayers().forEach(compass::remove);
        visits.clear();
    }

    @EventHandler public void join(PlayerJoinEvent event) {
        Player player = event.getPlayer();
        if (catalog.isEmpty()) {
            Bukkit.getScheduler().runTaskLater(this, () -> {
                if (player.isOnline()) player.sendMessage(ChatIcon.PARTYHUB.line(NamedTextColor.GREEN,
                        "wifi-left 的小游戏合集，草台杯本机适配版。"));
            }, 15);
            return;
        }
        event.joinMessage(null);
        player.removeScoreboardTag("cc.arcade.late");
        generation++;
        guard.getScore(player.getName()).resetScore();
        String key = menu.takeArcade(player);
        visits.put(player.getUniqueId(), new Visit(ArcadeGame.BY_KEY.get(key)));
    }

    // Vanilla would announce every death to the entire process, including
    // unrelated games and waiting rooms. Each activity reports its own outcomes.
    @EventHandler(priority = EventPriority.HIGHEST, ignoreCancelled = true)
    public void suppressGlobalDeathMessage(PlayerDeathEvent event) {
        if (!catalog.isEmpty()) event.setShowDeathMessages(false);
    }

    // The map records eliminations at its respawn pads. A delayed client
    // acknowledgement must not let a dead player keep competing or win.
    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void onDeath(PlayerDeathEvent event) {
        Player player = event.getEntity();
        Visit visit = visits.get(player.getUniqueId());
        if (visit == null || visit.phase != Phase.IN_GAME || visit.departing
                || !Boolean.TRUE.equals(player.getWorld().getGameRuleValue(GameRules.IMMEDIATE_RESPAWN))) return;
        Bukkit.getScheduler().runTaskLater(this, () -> {
            if (visits.get(player.getUniqueId()) == visit && !visit.departing
                    && player.isOnline() && player.isDead()) {
                player.spigot().respawn();
            }
        }, 2L);
    }

    // A runner can enter the last portal while falling. /tp preserves this
    // distance; the first landing in the next round must not inherit it.
    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void onDropperTeleport(PlayerTeleportEvent event) {
        Player player = event.getPlayer();
        Visit visit = visits.get(player.getUniqueId());
        if (visit == null || visit.departing || visit.game == null || visit.game.kind() != ArcadeGame.Kind.DROP) return;
        if (event.getCause() != PlayerTeleportEvent.TeleportCause.COMMAND) return;
        var to = event.getTo();
        if (to.getWorld().getKey().getKey().equals("dropperworld") && (to.getY() >= 50 || to.getZ() > 30)) {
            player.setFallDistance(0);
        }
    }

    @EventHandler public void quit(PlayerQuitEvent event) {
        if (visits.remove(event.getPlayer().getUniqueId()) != null) {
            event.quitMessage(null);
            event.getPlayer().removeScoreboardTag("cc.arcade.late");
            compass.remove(event.getPlayer());
            guard.getScore(event.getPlayer().getName()).resetScore();
            generation++;
        }
    }

    private String team(Player player) {
        var team = board.getEntryTeam(player.getName());
        return team == null ? "" : team.getName();
    }

    private int score(String objective, String key) {
        var target = board.getObjective(objective);
        return target == null ? 0 : target.getScore(key).getScore();
    }

    private boolean inHall(Player player) { return team(player).equals("lobby"); }

    private boolean waiting(Player player, ArcadeGame game) {
        if (game == null || !game.waitingTeam().equals(team(player))
                || player.getGameMode() != GameMode.ADVENTURE || player.isDead()) return false;
        var location = player.getLocation();
        Visit visit = visits.get(player.getUniqueId());
        if (game.field() && visit != null && visit.fieldOpen) return false;
        return switch (game.kind()) {
            case DROP -> location.getWorld().getKey().getKey().equals("dropperworld")
                    && location.getZ() > 30 && location.getY() < -40;
            case BRIDGE -> !player.getScoreboardTags().contains("bw.bridge.started");
            case COURSE -> true;
            case JOBS -> true;
            default -> board.getObjective("state") != null && score("state", game.state()) <= 0;
        };
    }

    private void update(Player player, Visit visit) {
        // The map can admit an observer as a contestant at a later stage.
        // Their next death must not look like another late arrival.
        if (player.getGameMode() != GameMode.SPECTATOR && player.getScoreboardTags().contains("cc.arcade.late")) {
            player.removeScoreboardTag("cc.arcade.late");
            visit.lateArrival = false;
        }
        String current = team(player);
        if (visit.phase == Phase.ARRIVING) {
            // First let the world handle survival -> lobby, reconnects and team invitations.
            if (++visit.attempts < 3) return;
            if ((current.isEmpty() || score("leave", player.getName()) > 0
                    || player.getGameMode() == GameMode.SURVIVAL) && visit.attempts < 40) return;
            if (current.equals("lobby") && visit.game != null) {
                enter(player, visit.game);
                current = team(player);
            }
        }
        // Upstream team/api/can_join may pull a member before their own ticket is processed.
        // An active map reconnect can take precedence over a newly issued
        // ticket. Zombie players skip the waiting team entirely on reconnect.
        boolean zombieRejoin = visit.phase == Phase.ARRIVING && current.equals("play.zombie");
        var actual = zombieRejoin ? ArcadeGame.BY_KEY.get("zombieever") : ArcadeGame.BY_TEAM.get(current);
        if (zombieRejoin || visit.phase == Phase.ARRIVING && current.equals("wait.wolfpeople")
                && actual != visit.game && score("state", "twolf.state") > 0) {
            String message = "你已回到还在进行的" + catalog.get(actual.key()).name() + "。";
            if (visit.game != null && visit.game != actual) {
                message += "要改玩" + catalog.get(visit.game.key()).name() + "，请先退出本局。";
            }
            player.sendMessage(ChatIcon.PARTYHUB.line(NamedTextColor.GREEN, message));
        }
        if (actual != null && actual != visit.game) {
            visit.game = actual;
            visit.played = false;
            visit.fieldOpen = false;
            visit.phase = Phase.ARRIVING;
        }
        if (visit.phase == Phase.ARRIVING && visit.game != null && visit.game.field()
                && current.equals(visit.game.waitingTeam())) {
            // A late arrival may join an already opened field. Never open one by arriving.
            for (Player other : Bukkit.getOnlinePlayers()) {
                Visit peer = visits.get(other.getUniqueId());
                if (peer != null && peer.game == visit.game && peer.fieldOpen && !peer.departing && !inHall(other)) {
                    openField(player, visit);
                    break;
                }
            }
        }
        Phase next = current.equals("lobby") || current.isEmpty() ? Phase.HALL
                : waiting(player, visit.game) ? Phase.WAITING : Phase.IN_GAME;
        if (visit.phase != next) {
            visit.lateArrival = visit.phase == Phase.ARRIVING && next == Phase.IN_GAME
                    && canWatch(player, visit.game);
        }
        if (next == Phase.WAITING || next == Phase.HALL || visit.lateArrival && canWatch(player, visit.game)) {
            compass.give(player, visit.phase != next);
        } else {
            compass.remove(player);
        }
        boolean modeChanged = visit.lastMode != player.getGameMode();
        visit.lastMode = player.getGameMode();
        if (visit.phase == next) {
            if (modeChanged && next == Phase.IN_GAME) {
                resetConfirmation(player);
                // The map uses spectator mode for countdowns, respawns and results too.
                // A five-tick poll must not close a freshly opened exit choice.
                if (visit.lateArrival && player.getOpenInventory().getTopInventory().getHolder() instanceof Page page
                        && !page.exitPrompt()) open(player);
            }
            if (next == Phase.WAITING && visit.waitingPage != null) refreshWaiting(player, visit);
            return;
        }
        visit.waitingPage = null;
        resetConfirmation(player);
        // The map's course timer runs from a tick function, not a pressure plate event.
        // It may award checkpoints and finishes only after the manager opens this field.
        if (visit.game == null || next == Phase.HALL
                || visit.game.kind() == ArcadeGame.Kind.COURSE && !visit.fieldOpen) {
            guard.getScore(player.getName()).resetScore();
        } else {
            guard.getScore(player.getName()).setScore(visit.game.id());
        }
        boolean returned = next == Phase.HALL && visit.phase != Phase.ARRIVING;
        boolean retry = visit.phase == Phase.IN_GAME && next == Phase.WAITING
                && !visit.game.groupStart();
        visit.phase = next;
        generation++;
        if (returned || next == Phase.HALL && visit.game == null) {
            // An upstream exit (including a map trigger) is a return, not a second lobby.
            travel(player);
        } else if (next == Phase.IN_GAME) {
            visit.played = true;
            if (visit.lateArrival) {
                open(player);
                return;
            }
            if (player.getOpenInventory().getTopInventory().getHolder() instanceof Page page
                    && !page.exitPrompt()) player.closeInventory();
        } else if (!retry) {
            open(player);
        }
    }

    private void enter(Player player, ArcadeGame game) {
        if (!inHall(player) || player.getGameMode() != GameMode.ADVENTURE) return;
        if (groupedChess(player, game)) {
            CaotaiCupCore.commonReply(player, "先退出小队，再分别进入棋室。");
            return;
        }
        invoke(player, "#join", game, game.function("join"));
        if (game.kind() == ArcadeGame.Kind.BRIDGE && waiting(player, game)) {
            // The map clears the entire bag before supplying its three materials.
            // Do this before the compass goes in, not on the tick after the menu opens.
            invoke(player, "#join", game, game.function("give_items"));
        }
    }

    private void invoke(Player player, String gate, ArcadeGame game, String function) {
        // The adapter overlay checks this scope. No console starts, OP grants or synthetic player counts.
        var permit = guard.getScore(gate);
        permit.setScore(game.id());
        try {
            String dimension = gate.equals("#join") ? " in minecraft:overworld" : "";
            Bukkit.dispatchCommand(Bukkit.getConsoleSender(), "minecraft:execute as " + player.getUniqueId()
                    + " at @s" + dimension + " run function " + function);
        } finally {
            permit.resetScore();
        }
    }

    @Override protected void open(Player player) {
        if (catalog.isEmpty()) {
            Page page = new Page(player, "小游戏合集");
            page.button(20, Material.CHEST, "选择小游戏", () -> player.performCommand("minecraft:trigger quickplay set -1"));
            page.button(22, Material.PLAYER_HEAD, "和朋友组队", () -> player.performCommand("minecraft:trigger team"));
            page.button(24, Material.COMPASS, "回到合集出生点", () -> player.performCommand("minecraft:trigger hub"));
            page.show();
            return;
        }
        Visit visit = visits.get(player.getUniqueId());
        if (visit == null || visit.departing || menu.switching() || visit.phase == Phase.ARRIVING) return;
        resetConfirmation(player);
        ArcadeGame game = visit.game;
        if (inHall(player) || game == null) {
            Page page = new Page(player, game == null ? "请回主厅选择游戏" : catalog.get(game.key()).name());
            if (game != null) {
                if (groupedChess(player, game)) {
                    page.button(22, Material.OAK_SIGN, "退出小队，再进入棋室", () -> leaveForChess(player, game));
                } else {
                    page.button(31, Material.LIME_DYE, visit.played ? "再玩一局" : "重新加入", () -> enter(player, game));
                    teamButton(page, player, game);
                }
            }
            page.show();
            return;
        }
        var info = catalog.get(game.key());
        if (!waiting(player, game)) {
            boolean spectator = player.getGameMode() == GameMode.SPECTATOR;
            boolean watching = spectator && (visit.lateArrival || player.getScoreboardTags().contains("GLOBAL.SPEC")
                    || player.getScoreboardTags().contains("cc.arcade.late"));
            Page page = new Page(player, info.name() + (watching ? "  旁观中" : "  进行中"));
            if (visit.lateArrival && canWatch(player, game)) {
                boolean race = game.key().equals("parkourrace");
                // Story mode equips and revives a newcomer immediately. Normal
                // mode can revive spectators after a wave; expert mode cannot.
                int zombieMode = game.key().equals("zombieever") ? score("board", "zombie.mode") : 0;
                boolean joining = race || zombieMode == 1;
                String label = joining ? "中途加入" : zombieMode == 2 ? "旁观并等待复活" : "旁观本局";
                page.button(22, joining ? Material.FEATHER : Material.SPYGLASS, label, () -> {
                    if (visit.lateArrival && canWatch(player, game)) {
                        invoke(player, "#start", game, game.function(race ? "jointhegame" : "spec"));
                    } else open(player);
                });
            } else if (game.kind() == ArcadeGame.Kind.COURSE && visit.fieldOpen && !spectator) {
                page.button(22, Material.CARROT_ON_A_STICK, "回到记录点", () -> {
                    if (visit.fieldOpen && team(player).equals(game.waitingTeam())) {
                        player.performCommand("minecraft:trigger parkour set 1");
                    }
                });
            }
            ruleButton(player, visit, page);
            page.show();
            return;
        }
        boolean manager = player.hasPermission(MANAGE);
        Page page = new Page(player, info.name() + (visit.played ? "  下一局" : "  候场"));
        visit.waitingPage = page;
        visit.shownManager = manager;
        status(player, visit, waitingCount(game));
        teamButton(page, player, game);
        ruleButton(player, visit, page);
        if (manager && (!ArcadeOption.forGame(game.key()).isEmpty()
                || !ArcadeSetting.extra(game.key()).isEmpty())) {
            page.button(40, Material.COMPARATOR, "管理对局", () -> manage(player, game));
        }
        page.show();
    }

    private void ruleButton(Player player, Visit visit, Page page) {
        var game = visit.game;
        var info = catalog.get(game.key());
        var details = new ArrayList<String>();
        details.add(info.goal());
        if (waiting(player, game)) details.addAll(settingsSummary(game));
        page.button(24, Material.WRITTEN_BOOK, "游戏规则", () -> {
            Bukkit.getScheduler().runTask(this, () -> {
                if (player.isOnline() && !menu.switching() && !visit.departing && visit.game == game
                        && !inHall(player)) rules(player, game);
            });
        }, details.toArray(String[]::new));
    }

    private void refreshWaiting(Player player, Visit visit) {
        if (player.getOpenInventory().getTopInventory() != visit.waitingPage.getInventory()) {
            visit.waitingPage = null;
            return;
        }
        if (visit.shownManager != player.hasPermission(MANAGE)) {
            open(player);
            return;
        }
        int players = waitingCount(visit.game);
        String label = startBlock(visit.game, players);
        if (label == null) label = visit.game.startLabel(players);
        if (visit.shownManager && !label.equals(visit.shownStart)) {
            // Use a new container id: an old solo click must never start a group match.
            open(player);
        } else if (!label.equals(visit.shownStart) || players != visit.shownCount
                || !visit.shownManager && hostPresent(visit.game) != visit.shownHost) {
            boolean rosterChanged = players != visit.shownCount;
            status(player, visit, players);
            if (rosterChanged) ruleButton(player, visit, visit.waitingPage);
        }
    }

    private ArcadeSetting.WolfRoles wolfRoles(int players) {
        return ArcadeSetting.WolfRoles.count(players, setting -> score("state", setting.score));
    }

    private String startBlock(ArcadeGame game, int players) {
        int minimum = game.minimumPlayers(score("board", "ranch.cfg.min_players"));
        if (players < minimum) return "还差 " + (minimum - players) + " 人";
        if (game.key().equals("twolf")) {
            if (players > 24) return "最多 24 人参加";
            if (score("state", "wolf.auto") == 2) {
                return wolfRoles(players).problem(players, score("state", "wolf.mode") == 1);
            }
        }
        if (game.key().equals("battle") && players % 2 != 0) return "需要偶数人才能分队";
        return null;
    }

    private void status(Player player, Visit visit, int players) {
        var game = visit.game;
        Page page = visit.waitingPage;
        visit.shownCount = players;
        String reason = startBlock(game, players);
        visit.shownStart = reason == null ? game.startLabel(players) : reason;
        visit.shownHost = visit.shownManager || hostPresent(game);
        String count = "当前有 " + players + " 人参赛";
        if (reason != null) {
            boolean hostAction = !visit.shownManager && game.key().equals("twolf") && players >= 3 && players <= 24;
            page.info(visit.shownManager ? 31 : 13, Material.CLOCK, hostAction ? "等待管理员调整身份" : reason, count);
        } else if (visit.shownManager) {
            page.button(31, Material.GOLDEN_SWORD, game.startLabel(players), () -> start(player, game, players), count);
        } else {
            if (visit.shownHost) page.info(13, Material.CLOCK, "等待管理员开局", count);
            else page.info(13, Material.CLOCK, "这里还没有管理员", count, "需要管理员进入同一游戏开局");
        }
    }

    // Several old start signs also handled late arrivals. Keep that action for
    // newly arriving players only, not for participants who re-open the menu.
    private boolean canWatch(Player player, ArcadeGame game) {
        if (game == null || !team(player).equals(game.waitingTeam()) || player.getGameMode() != GameMode.ADVENTURE) return false;
        int state = score("state", game.state());
        return switch (game.key()) {
            case "believer", "color", "hotpotever", "poolwar", "tntwars", "duel", "zombieever", "small_games/chess" -> state > 0;
            case "parkourrace" -> state == 1;
            default -> false;
        };
    }

    private boolean groupedChess(Player player, ArcadeGame game) {
        return game.key().equals("small_games/chess") && score("board", "team.disabled") != 1
                && score("team.id", player.getName()) > 0;
    }

    private void leaveForChess(Player player, ArcadeGame game) {
        if (!inHall(player) || !groupedChess(player, game)) return;
        player.performCommand("minecraft:trigger team set 6");
        Bukkit.getScheduler().runTaskLater(this, () -> {
            if (!player.isOnline() || menu.switching() || !inHall(player)) return;
            if (groupedChess(player, game)) open(player);
            else enter(player, game);
        }, 3);
    }

    private void teamButton(Page page, Player player, ArcadeGame game) {
        if ((!game.groupStart() && game.kind() != ArcadeGame.Kind.JOBS)
                || score("board", "team.disabled") == 1) return;
        switch (game.key()) {
            case "small_games/chess", "elytra", "desk", "bomb", "golf", "rhythm", "sweeper", "blueprint",
                    "workshop", "random_parkour", "parkourrace" -> { return; }
        }
        String teamLabel = score("team.id", player.getName()) > 0 ? "查看我的小队" : "和朋友组队";
        page.button(22, Material.PLAYER_HEAD, teamLabel, () -> {
            if (inHall(player) || waiting(player, game)) player.performCommand("minecraft:trigger team");
        });
    }

    private static final String BOWLS_ROUNDS = "共 3 轮，最高分并列加赛";
    private static final String BOWLS_TURN = "每次出手限时 30 秒";

    private boolean bowls(ArcadeGame game) {
        return game.key().equals("ballgame") && score("state", "ballgame.type") == 2;
    }

    private List<ArcadeOption> activeOptions(ArcadeGame game) {
        var options = ArcadeOption.forGame(game.key());
        if (!bowls(game)) return options;
        return options.stream().filter(option -> option.score().equals("ballgame.type")).toList();
    }

    private List<String> settingsSummary(ArcadeGame game) {
        var settings = new ArrayList<String>();
        for (var option : activeOptions(game)) {
            if (option.map() && rotating(game)) continue;
            if (option.limitedByPlayers()) {
                int cap = score(option.objective(), option.score());
                settings.add(option.rosterLabel(cap, waitingCount(game)));
            } else {
                settings.add(optionLabel(game, option));
            }
        }
        if (bowls(game)) {
            settings.add(BOWLS_ROUNDS);
            settings.add(BOWLS_TURN);
        }
        for (var field : ArcadeSetting.extra(game.key())) {
            settings.add(field.label + "：" + field.display(score("state", field.score)));
        }
        return settings;
    }

    private void rules(Player player, ArcadeGame game) {
        var info = catalog.get(game.key());
        var pages = new ArrayList<Component>();
        pages.add(Component.text(info.name() + "\n\n" + info.goal(), NamedTextColor.DARK_GREEN));
        for (var section : info.rules().split("\\|")) {
            if (!section.isBlank()) pages.add(Component.text(section.strip()));
        }
        if (waiting(player, game)) {
            var settings = settingsSummary(game);
            if (!settings.isEmpty()) pages.add(Component.text("本局设置\n\n" + String.join("\n", settings)));
        }
        pages.add(Component.text("MiniGames\n原作：wifi_left\n\n草台杯适配：\n分类直达、候场菜单和管理入口。\n\n原地图采用 MiniGames 地图许可证 1.0。"));
        player.openBook(Book.book(Component.text(info.name()), Component.text("wifi_left"), pages));
    }

    private boolean eligible(Player player, ArcadeGame game) {
        Visit visit = visits.get(player.getUniqueId());
        return visit != null && visit.game == game && !visit.departing && waiting(player, game);
    }

    private boolean hostPresent(ArcadeGame game) {
        return Bukkit.getOnlinePlayers().stream().anyMatch(p -> p.hasPermission(MANAGE) && eligible(p, game));
    }

    private int waitingCount(ArcadeGame game) {
        return (int) Bukkit.getOnlinePlayers().stream().filter(p -> eligible(p, game)).count();
    }

    private boolean canManage(Player player, ArcadeGame game) {
        if (!player.hasPermission(MANAGE)) {
            CaotaiCupCore.commonReply(player, "你没有管理对局的权限。");
            return false;
        }
        Visit current = visits.get(player.getUniqueId());
        if (current != null && current.game == game && !current.departing && waiting(player, game)) return true;
        CaotaiCupCore.commonReply(player, "请等本局结束后再操作。");
        return false;
    }

    private void start(Player player, ArcadeGame game, long shownCount) {
        if (!canManage(player, game)) return;
        // The map counts everyone on its waiting team. A pending travel request
        // has not yet removed that player from the team on the current tick.
        var members = Bukkit.getOnlinePlayers().stream().filter(p -> waiting(p, game)).toList();
        if (members.stream().anyMatch(p -> !eligible(p, game))) {
            CaotaiCupCore.commonReply(player, "有人正在进出候场区，请稍后再开局。");
            open(player);
            return;
        }
        String reason = startBlock(game, members.size());
        if (reason != null) {
            CaotaiCupCore.commonReply(player, reason + "。");
            open(player);
            return;
        }
        if (game.canPlayAlone() && (shownCount == 1) != (members.size() == 1)) {
            CaotaiCupCore.commonReply(player, "候场人数变了，请重新确认开局方式。");
            open(player);
            return;
        }
        if (game.field() || game.kind() == ArcadeGame.Kind.DROP) {
            for (Player member : members) {
                Visit visit = visits.get(member.getUniqueId());
                if (visit == null || visit.departing || visit.game != game) continue;
                compass.remove(member);
                if (member.getOpenInventory().getTopInventory().getHolder() instanceof Page) member.closeInventory();
                if (game.field()) openField(member, visit);
                else invoke(member, "#start", game, game.start());
            }
            return;
        }
        for (Player member : members) compass.remove(member);
        invoke(player, "#start", game, game.start());
        if (waiting(player, game)) open(player);
    }

    private void openField(Player player, Visit visit) {
        visit.fieldOpen = true;
        switch (visit.game.kind()) {
            case BRIDGE -> {
                player.getInventory().setHeldItemSlot(1);
                player.sendActionBar(Component.text("放下第一块羊毛，开始计时。"));
            }
            case COURSE -> player.sendActionBar(Component.text("选一条路线，踏上金色压力板开始计时。"));
            case JOBS -> player.sendActionBar(Component.text("右键职业牌选择职业并进入战场。"));
            default -> throw new IllegalStateException("不是场地玩法");
        }
    }

    private boolean automaticWolfRule(ArcadeOption option) {
        // The match chooses its win rule from the roster at start, not the saved manual rule.
        return option.score().equals("wolf.mode") && score("state", "wolf.auto") == 1;
    }

    private String settingName(ArcadeOption option, int value) {
        if (option.limitedByPlayers() && value > 0) return option.label() + "上限";
        if (option.score().equals("ballgame.time")) {
            return score("state", "ballgame.type") == 3 ? "整场时限（分钟）" : "每轮时限（分钟）";
        }
        return option.label();
    }

    private String optionLabel(ArcadeGame game, ArcadeOption option) {
        if (automaticWolfRule(option)) return option.label() + "：按开局人数决定";
        if (option.map() && rotating(game)) return "地图：连续换图";
        int value = score(option.objective(), option.score());
        return settingName(option, value) + "：" + option.value(value);
    }

    private void manage(Player player, ArcadeGame game) {
        if (!canManage(player, game)) return;
        Page page = new Page(player, "管理" + catalog.get(game.key()).name());
        int slot = 20;
        for (var option : activeOptions(game)) {
            String label = optionLabel(game, option);
            if (automaticWolfRule(option)) {
                page.info(slot, Material.BOOK, label, "手动分配角色时，可选择屠边或屠城。");
            } else if (option.opensPicker()) {
                page.button(slot, option.map() ? Material.FILLED_MAP : Material.COMPARATOR, label,
                        () -> choose(player, game, option));
            } else {
                page.button(slot, Material.REPEATER, label + "（切换）", () -> change(player, game, option, null));
            }
            slot += 2;
        }
        if (bowls(game)) page.info(slot, Material.BOOK, BOWLS_ROUNDS, BOWLS_TURN);
        int extraSlot = game.key().equals("twolf") ? 28 : 20;
        for (var setting : ArcadeSetting.extra(game.key())) {
            adjustButton(page, extraSlot, player, game, setting);
            extraSlot += 2;
        }
        if (game.key().equals("twolf") && score("state", "wolf.auto") == 2) {
            page.button(40, Material.PLAYER_HEAD, "分配各身份人数", () -> roles(player, game));
        }
        page.button(49, Material.ARROW, "返回候场菜单", () -> open(player));
        page.display();
    }

    private void roles(Player player, ArcadeGame game) {
        if (!canManage(player, game) || !game.key().equals("twolf")) return;
        if (score("state", "wolf.auto") != 2) {
            manage(player, game);
            return;
        }
        Page page = new Page(player, "各身份人数");
        int players = waitingCount(game);
        var plan = wolfRoles(players);
        String issue = plan.problem(players, score("state", "wolf.mode") == 1);
        page.info(4, issue == null ? Material.PAPER : Material.CLOCK,
                "已分配 " + plan.assigned() + " / " + players + " 人",
                issue == null ? "其余 " + (players - plan.assigned()) + " 人为平民" : issue);
        for (int i = 0; i < ArcadeSetting.ROLES.size(); i++) {
            adjustButton(page, 11 + i % 5 + 9 * (i / 5), player, game, ArcadeSetting.ROLES.get(i));
        }
        page.button(49, Material.ARROW, "返回管理菜单", () -> manage(player, game));
        page.display();
    }

    private void adjustButton(Page page, int slot, Player player, ArcadeGame game, ArcadeSetting setting) {
        String text = setting.label + "：" + setting.display(score("state", setting.score));
        if (setting.opensPicker()) {
            page.button(slot, Material.COMPARATOR, text, () -> chooseSetting(player, game, setting));
        } else if (setting.toggle()) {
            page.button(slot, Material.LEVER, text + "（切换）", () -> adjust(player, game, setting, null));
        } else {
            // Unique roles keep the existing quick add/remove controls.
            page.adjust(slot, text, () -> adjust(player, game, setting, 1),
                    () -> adjust(player, game, setting, 0));
        }
    }

    private boolean canAdjust(Player player, ArcadeGame game, ArcadeSetting setting) {
        if (!canManage(player, game)) return false;
        if (ArcadeSetting.ROLES.contains(setting) && score("state", "wolf.auto") != 2) {
            manage(player, game);
            return false;
        }
        return true;
    }

    private void chooseSetting(Player player, ArcadeGame game, ArcadeSetting setting) {
        if (!canAdjust(player, game, setting)) return;
        Page page = new Page(player, "选择" + setting.label);
        var values = setting.choices(score("state", "color.time"));
        int current = score("state", setting.score);
        for (int i = 0; i < values.size(); i++) {
            int value = values.get(i);
            choiceButton(page, i, values.size(), current == value, setting.display(value),
                    () -> adjust(player, game, setting, value));
        }
        if (ArcadeSetting.ROLES.contains(setting)) {
            page.button(49, Material.ARROW, "返回各身份人数", () -> roles(player, game));
        } else {
            page.button(49, Material.ARROW, "返回管理菜单", () -> manage(player, game));
        }
        page.display();
    }

    private void adjust(Player player, ArcadeGame game, ArcadeSetting setting, Integer target) {
        if (!canAdjust(player, game, setting)) return;
        var objective = board.getObjective("state");
        if (objective == null) return;
        var field = objective.getScore(setting.score);
        int previous = field.getScore();
        int updated = target == null ? (previous == 1 ? 0 : 1) : target;
        // Another manager may have shortened the countdown since the picker opened.
        if (!setting.choices(score("state", "color.time")).contains(updated)) {
            CaotaiCupCore.commonReply(player, "可选范围已变化，请重新选择。");
            chooseSetting(player, game, setting);
            return;
        }
        if (updated == previous) {
            CaotaiCupCore.commonReply(player, "当前已是" + setting.display(updated) + "。");
        } else {
            field.setScore(updated);
            String detail = setting.label + "改为" + setting.display(updated);
            if (setting == ArcadeSetting.TIME && score("state", "color.maxtime") >= updated) {
                objective.getScore("color.maxtime").setScore(updated - 1);
                detail += "，最多缩短 " + (updated - 1) + " 秒";
            }
            announce(game, detail);
        }
        if (ArcadeSetting.ROLES.contains(setting)) roles(player, game);
        else manage(player, game);
    }

    private void announce(ArcadeGame game, String detail) {
        var notice = ChatIcon.PARTYHUB.line(NamedTextColor.RED,
                catalog.get(game.key()).name() + "下一局的" + detail + "。");
        for (var member : Bukkit.getOnlinePlayers()) {
            if (!team(member).equals(game.waitingTeam())) continue;
            member.sendMessage(notice);
            Visit visit = visits.get(member.getUniqueId());
            if (visit != null && visit.game == game && visit.waitingPage != null
                    && member.getOpenInventory().getTopInventory() == visit.waitingPage.getInventory()) {
                ruleButton(member, visit, visit.waitingPage);
            }
        }
    }

    private void choose(Player player, ArcadeGame game, ArcadeOption option) {
        if (!canManage(player, game)) return;
        if (!activeOptions(game).contains(option)) {
            manage(player, game);
            return;
        }
        boolean rotating = option.map() && rotating(game);
        int current = score(option.objective(), option.score());
        String label = option.limitedByPlayers() ? option.label() + "上限" : settingName(option, current);
        Page page = new Page(player, rotating ? "选定单图后关闭连续换图" : "选择" + label);
        for (int i = 0; i < option.values().size(); i++) {
            int value = option.values().get(i);
            boolean selected = !rotating && current == value;
            choiceButton(page, i, option.values().size(), selected, option.value(value),
                    () -> change(player, game, option, value));
        }
        page.button(49, Material.ARROW, "返回管理菜单", () -> manage(player, game));
        page.display();
    }

    private void choiceButton(Page page, int index, int size, boolean selected, String choice, Runnable action) {
        // Use the top row for long lists so the last row stays reserved for Back.
        int slot = (size > 28 ? 1 : 10) + index / 7 * 9 + index % 7;
        if (selected) page.info(slot, Material.LIME_DYE, "已选：" + choice);
        else page.button(slot, Material.MAP, choice, action);
        String number = choice.replaceFirst(" 秒$", "");
        if (number.matches("[1-9][0-9]?")) {
            int amount = Integer.parseInt(number);
            if (amount <= 64) page.getInventory().getItem(slot).setAmount(amount);
        }
    }

    private boolean rotating(ArcadeGame game) {
        return (game.key().equals("bomb") || game.key().equals("golf"))
                && score("state", game.key() + ".allmap") == 1;
    }

    private void change(Player player, ArcadeGame game, ArcadeOption option, Integer target) {
        if (!canManage(player, game)) return;
        // A different manager may have switched modes while this menu was open.
        if (automaticWolfRule(option) || !activeOptions(game).contains(option)) {
            manage(player, game);
            return;
        }
        int previous = score(option.objective(), option.score());
        int current = previous;
        int steps = target == null ? 1 : option.values().size();
        for (int step = 0; step < steps; step++) {
            if (target != null && current == target) break;
            var action = option.step(target != null && target < current);
            invoke(player, "#manage", game, "caotaicup:arcade/" + game.key() + "/" + action);
            int updated = score(option.objective(), option.score());
            if (updated == current) break;
            current = updated;
        }
        boolean single = option.map() && target != null && current == target && rotating(game);
        if (single) {
            invoke(player, "#manage", game, "caotaicup:arcade/" + game.key() + "/settings/map_all");
            if (rotating(game)) {
                CaotaiCupCore.commonReply(player, "连续换图仍然开启，单图暂未生效。");
                manage(player, game);
                return;
            }
        }
        if (target != null && current != target || target == null && current == previous) {
            CaotaiCupCore.commonReply(player, "设置没有生效，当前" + optionLabel(game, option) + "。");
        }
        if (current != previous || single) {
            player.playSound(player.getLocation(), "ui.button.click", 1.0f, 1.0f);
            announce(game, settingName(option, current) + "改为" + option.value(current)
                    + (single ? "，已关闭连续换图" : ""));
        }
        manage(player, game);
    }

    @EventHandler(priority = EventPriority.HIGHEST, ignoreCancelled = true)
    public void trigger(PlayerCommandPreprocessEvent event) {
        if (catalog.isEmpty()) return;
        String[] parts = event.getMessage().substring(1).strip().split("\\s+");
        if (parts.length < 2 || !(parts[0].equalsIgnoreCase("trigger")
                || parts[0].equalsIgnoreCase("minecraft:trigger"))) return;
        switch (parts[1]) {
            case "quickplay", "rejoin" -> {
                event.setCancelled(true);
                open(event.getPlayer());
            }
            case "parkour" -> {
                if (parts.length == 4 && (parts[2].equals("set") || parts[2].equals("add")) && parts[3].matches("0*4")
                        && team(event.getPlayer()).equals("parkour")) {
                    event.setCancelled(true);
                    backFromMenu(event.getPlayer());
                }
            }
            case "hub" -> {
                event.setCancelled(true);
                backFromMenu(event.getPlayer());
            }
        }
    }

    // The upstream lobby is only a transit point. Its old signs and NPCs must not open another selector.
    @EventHandler public void interact(PlayerInteractEvent event) {
        if (catalog.isEmpty()) return;
        Player player = event.getPlayer();
        Visit visit = visits.get(player.getUniqueId());
        if (inHall(player) || visit != null && visit.game != null && visit.game.field()
                && !visit.fieldOpen && visit.phase == Phase.WAITING) event.setCancelled(true);
    }

    @EventHandler public void interactEntity(PlayerInteractEntityEvent event) {
        if (!catalog.isEmpty() && inHall(event.getPlayer())) event.setCancelled(true);
    }

    @Override protected boolean needsConfirmation(Player player) {
        if (inHall(player)) return false;
        Visit visit = visits.get(player.getUniqueId());
        return visit == null || !waiting(player, visit.game);
    }
}
