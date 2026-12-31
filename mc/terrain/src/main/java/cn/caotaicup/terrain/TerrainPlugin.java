package cn.caotaicup.terrain;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.core.ChatIcon;
import cn.caotaicup.core.Effect;
import cn.caotaicup.venue.MapVote;
import cn.caotaicup.venue.Skyline;
import org.bukkit.Material;
import cn.caotaicup.menu.CaotaiCupMenu;
import cn.caotaicup.players.CaotaiCupPlayers;
import cn.caotaicup.players.SnapshotStore;
import java.io.IOException;
import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import java.util.logging.Level;
import net.kyori.adventure.bossbar.BossBar;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.title.Title;
import org.bukkit.Bukkit;
import org.bukkit.GameMode;
import org.bukkit.Location;
import org.bukkit.Sound;
import org.bukkit.attribute.Attribute;
import org.bukkit.command.Command;
import org.bukkit.command.CommandSender;
import org.bukkit.command.ConsoleCommandSender;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.player.PlayerJoinEvent;
import org.bukkit.event.player.PlayerQuitEvent;
import org.bukkit.plugin.java.JavaPlugin;
import org.bukkit.util.Vector;

import static cn.caotaicup.core.CaotaiCupCore.MusicScene;
import static cn.caotaicup.core.CaotaiCupCore.notice;
import static cn.caotaicup.terrain.Match.Side;
import static cn.caotaicup.terrain.Match.State;
import static net.kyori.adventure.text.format.NamedTextColor.*;

public final class TerrainPlugin extends JavaPlugin implements Listener {
    static final String PERMISSION = "caotaicup.manage.match";
    final Map<UUID, Player> members = new HashMap<>();
    final Set<UUID> ready = new HashSet<>();
    private final BossBar bar = BossBar.bossBar(Component.empty(), 1, BossBar.Color.BLUE, BossBar.Overlay.PROGRESS);
    private SnapshotStore snapshots;
    CaotaiCupCore core;
    CaotaiCupMenu route;
    Arena arena;
    MapVote maps;
    Controls controls;
    Match match;
    Weapons tools;
    private boolean failed;
    private int serial;

    @Override public void onEnable() {
        try {
            if (!"terrain".equals(System.getProperty("caotaicup.mode", "terrain"))) {
                throw new IOException("独立后端玩法标识不匹配");
            }
            snapshots = getPlugin(CaotaiCupPlayers.class).open("terrain");
            core = getPlugin(CaotaiCupCore.class);
            route = getPlugin(CaotaiCupMenu.class);
            maps = new MapVote(this,
                    new MapVote.Option("风车云港", "踩绿垫跃回上一层，潜行可绕过", Material.FEATHER, Skyline.Style.WIND),
                    new MapVote.Option("赤砂矿道", "击中金矿额外回收 4 份建材", Material.RAW_GOLD, Skyline.Style.QUARRY),
                    new MapVote.Option("极光裂谷", "淡蓝冰桥中弹会整段碎裂", Material.BLUE_ICE, Skyline.Style.FROST));
            arena = new Arena(this);
            arena.show(maps.cursor(), maps.option(maps.cursor()));
            controls = new Controls(this);
            Bukkit.getPluginManager().registerEvents(this, this);
            Bukkit.getPluginManager().registerEvents(controls, this);
            route.bind(this, controls::open, this::back);
            route.switchHandler(this::checkpoint, () -> {
                if (failed || !isEnabled()) return false;
                if (match != null) finish("切换玩法，地形武器本局中止");
                return !failed;
            });
            core.teamChat(this::teamChat);
            for (Player player : Bukkit.getOnlinePlayers()) enter(player);
            Bukkit.getScheduler().runTaskTimer(this, this::pulse, 1, 1);
            if (!failed) {
                route.available(true);
                getLogger().info("[草台杯] 地形武器已就绪：" + arena.world.getName());
            }
        } catch (Exception error) {
            fail(error);
            Bukkit.getPluginManager().disablePlugin(this);
        }
    }

    String checkpoint() {
        if (failed || !isEnabled()) return null;
        if (match == null) return "waiting:" + serial;
        return match.state.name().toLowerCase(java.util.Locale.ROOT) + ":" + serial + ":" + match.round;
    }

    private void fail(Exception error) {
        failed = true;
        getLogger().log(Level.SEVERE, "[草台杯] 地形武器停止，保留未恢复快照", error);
        try {
            if (route != null) route.available(false);
        } catch (IOException markerError) {
            getLogger().log(Level.SEVERE, "[草台杯] 无法撤销就绪标记", markerError);
        }
        Bukkit.shutdown();
    }

    @Override public void onDisable() {
        if (core != null) core.teamChat((sender, text) -> false);
        for (var player : List.copyOf(members.values())) restore(player);
        try {
            if (route != null) route.available(false);
            if (arena != null) arena.close();
        } catch (IOException | RuntimeException error) {
            getLogger().log(Level.WARNING, "[草台杯] 停服时保留现场", error);
        }
    }

    static void tell(CommandSender recipient, String text) {
        recipient.sendMessage(recipient instanceof Player ? ChatIcon.TERRAIN.line(GREEN, text) : notice(GREEN, text));
    }

    private void announceCommon(String text) {
        CaotaiCupCore.commonAnnouncement(members.values(), text);
        Bukkit.getConsoleSender().sendMessage(notice(RED, text));
    }

    void announce(String text) {
        var message = ChatIcon.TERRAIN.line(RED, text);
        members.values().forEach(player -> player.sendMessage(message));
        Bukkit.getConsoleSender().sendMessage(notice(RED, text));
    }

    private boolean teamChat(Player sender, String text) {
        if (match == null || !match.eligible(sender.getUniqueId())) return false;
        var side = match.teams.get(sender.getUniqueId());
        var message = notice(YELLOW, side.label + "队 " + sender.getName() + " » " + text);
        members.forEach((id, player) -> {
            if (match.eligible(id) && match.teams.get(id) == side) player.sendMessage(message);
        });
        return true;
    }

    @EventHandler public void join(PlayerJoinEvent event) { enter(event.getPlayer()); }

    private void enter(Player player) {
        UUID id = player.getUniqueId();
        if (members.get(id) == player) return;
        try {
            snapshots.restore(player);
            if (failed) {
                player.kick(notice(GREEN, "房间暂不可用"));
                return;
            }
            snapshots.capture(player);
            members.put(id, player);
            if (match == null) {
                waiting(player);
                controls.refreshPlayers();
            } else {
                watch(player);
                player.showBossBar(bar);
                core.setTeamChatIntent(id, match.eligible(id));
                if (match.training) tell(player, "有人正在练习，结束后可以一起玩。");
                else tell(player, match.eligible(id) ? "已回到对局，下一轮归队。" : "本局已开始，可以先观战。");
            }
        } catch (Exception error) {
            fail(error);
            player.kick(notice(GREEN, "无法载入玩家状态，已保留快照"));
        }
    }

    @EventHandler public void quit(PlayerQuitEvent event) {
        Player player = event.getPlayer();
        if (!member(player)) return;
        if (match != null) match.leave(player.getUniqueId(), false);
        restore(player);
        if (match != null || failed || !isEnabled() || Bukkit.isStopping() || route.switching()) return;
        try {
            checkReadyRoster();
        } catch (RuntimeException error) {
            fail(error);
        }
    }

    private void checkReadyRoster() {
        // The last unready player can leave without anyone pressing the ready button again.
        if (!route.arcadeEnabled() && members.size() >= 2 && members.size() <= 12
                && ready.containsAll(members.keySet())) begin(false);
        else controls.refreshPlayers();
    }

    private void restore(Player player) {
        UUID id = player.getUniqueId();
        if (!members.remove(id, player)) return;
        ready.remove(id);
        maps.leave(id);
        controls.forget(player);
        player.hideBossBar(bar);
        core.music(player, MusicScene.SILENT);
        core.setTeamChatIntent(id, false);
        try {
            snapshots.restore(player);
        } catch (IOException | RuntimeException error) {
            fail(error);
        }
    }

    boolean member(Player player) { return members.get(player.getUniqueId()) == player; }

    boolean combat(Player player) {
        return member(player) && !failed && match != null && match.state == State.LIVE
                && match.missing == 0 && match.alive.contains(player.getUniqueId())
                && player.getWorld() == arena.world && !route.switching();
    }

    private void resetPlayer(Player player, GameMode mode, Location target) {
        if (player.getGameMode() == GameMode.SPECTATOR) player.setSpectatorTarget(null);
        player.closeInventory();
        player.clearActiveItem();
        player.setItemOnCursor(null);
        player.getInventory().clear();
        player.getEnderChest().clear();
        player.getActivePotionEffects().forEach(effect -> player.removePotionEffect(effect.getType()));
        player.setGameMode(mode);
        if (mode != GameMode.SPECTATOR) {
            player.setFlying(false);
            player.setAllowFlight(false);
        }
        player.setInvulnerable(true);
        player.setCollidable(false);
        player.setGravity(true);
        player.setFireTicks(0);
        player.setFreezeTicks(0);
        player.setAbsorptionAmount(0);
        player.getAttribute(Attribute.MAX_HEALTH).setBaseValue(20);
        player.setHealth(20);
        player.setFoodLevel(20);
        player.setExp(0);
        player.setLevel(0);
        player.setVelocity(new Vector());
        player.setFallDistance(0);
        if (!player.teleport(target)) throw new IllegalStateException("场内传送被拒绝");
    }

    void waiting(Player player) {
        if (player.isDead()) {
            player.hideBossBar(bar);
            core.setTeamChatIntent(player.getUniqueId(), false);
            return;
        }
        resetPlayer(player, GameMode.ADVENTURE, arena.waiting());
        player.hideBossBar(bar);
        core.setTeamChatIntent(player.getUniqueId(), false);
        core.music(player, MusicScene.WAITING);
        controls.equipWaiting(player);
    }

    void watch(Player player) {
        resetPlayer(player, GameMode.SPECTATOR, arena.watch());
        core.music(player, MusicScene.SILENT);
    }

    void back(Player player) {
        if (!member(player) || route.switching()) return;
        if (match != null && !match.training && match.eligible(player.getUniqueId())) {
            controls.confirmExit(player);
            return;
        }
        exit(player);
    }

    void exit(Player player) {
        if (!member(player) || route.switching() || !route.canTravel(player)) return;
        withdraw(player);
        route.travel(player, true);
    }

    void withdraw(Player player) {
        UUID id = player.getUniqueId();
        ready.remove(id);
        if (match == null) {
            maps.leave(id);
            controls.equipWaiting(player);
            controls.refreshPlayers();
        } else if (match.eligible(id)) {
            if (match.training) {
                finish("练习结束");
                return;
            }
            match.leave(id, true);
            core.setTeamChatIntent(id, false);
            watch(player);
            announceCommon(player.getName() + " 已退赛");
        }
    }

    private void begin(boolean training) {
        var roster = new ArrayList<>(members.keySet());
        Collections.shuffle(roster);
        int map = maps.take(roster);
        arena.show(map, maps.option(map));
        match = new Match(roster, training);
        serial++;
        ready.clear();
        String objective = training ? "先打上层的靶，地板会逐层坍塌。"
                : "打掉对手脚下的地板，让他们掉出最底层。先赢三轮就获胜。";
        announce(maps.introduction(map) + "\n" + objective);
        setupRound();
    }

    private void setupRound() {
        match.alive.removeIf(id -> members.get(id).isDead());
        tools = new Weapons(arena, match, core.effects());
        arena.field.reset();
        if (match.training) arena.field.trainingTargets();
        int red = 0;
        int blue = 0;
        for (var entry : match.teams.entrySet()) {
            var id = entry.getKey();
            if (!match.alive.contains(id)) continue;
            Player player = members.get(id);
            boolean left = entry.getValue() == Side.RED;
            int lane = Field.SPAWNS[left ? red++ : blue++];
            var floor = new Field.Cell(left ? -12 : 12, Field.TOP, lane);
            resetPlayer(player, GameMode.ADVENTURE, arena.stand(floor, left ? -90 : 90));
            controls.equipGun(player, left);
            core.setTeamChatIntent(id, !match.training);
            core.music(player, MusicScene.START);
            player.showBossBar(bar);
            player.showTitle(Title.title(Component.text(match.training ? "自由练习" : entry.getValue().label + "队",
                    left ? RED : BLUE), Component.empty()));
            if (match.round == 1 && !match.training) {
                CaotaiCupCore.commonReply(player, "默认队聊，消息前加 ! 发往全局");
            }
        }
        updateBar();
    }

    private void finish(String reason) {
        if (match == null) return;
        announce(reason);
        if (match.training) {
            for (var player : members.values()) {
                Kit kit = tools.kit(player);
                if (kit != null) tell(player, "打碎标靶 " + arena.field.targetsHit + "/" + arena.field.targetsTotal
                        + "，拆地 " + kit.shotsHit + " 次，搭建 " + kit.placed + " 格，自救 " + kit.saves + " 次");
            }
        }
        Match ended = match;
        match = null;
        tools = null;
        ready.clear();
        for (Player player : members.values()) {
            waiting(player);
            UUID id = player.getUniqueId();
            if (ended.state == State.FINISHED && !ended.training && ended.winner != null
                    && ended.eligible(id) && ended.teams.get(id) == ended.winner) {
                core.effects().personal(player, Effect.VICTORY);
            }
        }
        arena.show(maps.cursor(), maps.option(maps.cursor()));
        serial++;
    }

    private void pulse() {
        if (failed || route.switching() || !Bukkit.getServerTickManager().isRunningNormally()) return;
        try {
            for (var player : members.values()) {
                UUID id = player.getUniqueId();
                if (player.isDead()) continue;
                Location loc = player.getLocation();
                if (match == null) {
                    if (loc.getY() < 86 || loc.getWorld() != arena.world) waiting(player);
                    if (members.size() > 1 && Bukkit.getCurrentTick() % 30 == 0) {
                        player.sendActionBar(Component.text("已准备 " + ready.size() + "/" + members.size(), GREEN));
                    }
                } else if (!match.alive.contains(id)) {
                    if (Bukkit.getCurrentTick() % 30 == 0) {
                        String label = match.training ? "练习结束后可参赛" : match.eligible(id) ? "下轮归队" : "下局可参赛";
                        player.sendActionBar(Component.text("正在观战，" + label, GREEN));
                    }
                    if (Math.abs(loc.getX()) > 36 || Math.abs(loc.getZ()) > 36
                            || loc.getY() < 48 || loc.getY() > 110 || loc.getWorld() != arena.world) watch(player);
                } else if (match.state == State.LIVE && match.missing == 0) {
                    if (loc.getY() < Field.OUT + 1 || loc.getWorld() != arena.world) {
                        eliminate(player);
                        continue;
                    }
                    tools.kit(player).reload(match.elapsed);
                    tools.jumpBuild(player);
                    tools.updraft(player);
                    if (match.elapsed % 4 == 0) tools.hud(player);
                }
            }
            if (match == null) return;
            switch (match.tick(members.keySet())) {
                case START -> {
                    if (!match.training) announce("第 " + match.round + " 轮开始");
                }
                case RESET -> setupRound();
                case HOLD -> announce("有一队全员离场，比赛暂停 10 秒");
                case RESUME -> announce("比赛继续");
                case ABORT -> finish(match.training ? "练习中止" : "队伍未返回，本局无效");
                case SCORE -> {
                    for (var id : match.alive) {
                        Player p = members.get(id);
                        if (p != null) {
                            p.getInventory().setItem(0, null);
                            p.getInventory().setItem(1, null);
                            p.sendActionBar(Component.empty());
                        }
                    }
                    announce(roundResult() + "\n4 秒后开始下一轮");
                }
                case FINISH -> finish(match.training ? "练习结束" : roundResult()
                        + (match.ties == 3 ? "\n累计三次平局，整场打平" : "\n" + match.winner.label + "队获胜！"));
                case NONE -> { }
            }
            if (match == null) return;
            if (match.missing == 0 && match.state == State.LIVE) shrink();
            if ((match.elapsed + match.delay + match.missing) % 5 == 0) updateBar();
        } catch (RuntimeException error) {
            fail(error);
        }
    }

    void eliminate(Player player) {
        if (match == null || !match.alive.remove(player.getUniqueId())) return;
        announce(player.getName() + " 坠落淘汰");
        if (!player.isDead()) {
            watch(player);
            core.effects().personal(player, Effect.DEATH);
        }
    }

    private String roundResult() {
        return "第 " + match.round + " 轮" + (match.winner == null ? "打平" : match.winner.label + "队胜")
                + "，比分 " + match.score();
    }

    private void shrink() {
        var next = arena.field.next();
        if (next == null) return;
        int remaining = next.second() * 20 - match.elapsed;
        if (remaining == 100) {
            arena.field.warn();
            announce("5 秒后" + next.warning() + "。离开橙色地板，往场地中间走！");
            for (Player player : members.values()) {
                player.playSound(player.getLocation(), Sound.BLOCK_NOTE_BLOCK_BELL, 1, 0.75f);
                if (next.second() == 74) core.music(player, MusicScene.DECISIVE);
            }
        }
        if (remaining <= 0) {
            arena.field.shrink();
            arena.world.playSound(arena.watch(), Sound.ENTITY_GENERIC_EXPLODE, 1, 0.8f);
        }
    }

    private void updateBar() {
        String left = match.training ? "打碎标靶 " + arena.field.targetsHit + "/" + arena.field.targetsTotal : match.score() + "  存活 "
                + match.survivors(Side.RED) + " : " + match.survivors(Side.BLUE);
        String right;
        var color = BossBar.Color.BLUE;
        if (match.missing > 0) {
            right = "暂停 " + (Match.GRACE - match.missing + 19) / 20 + "秒";
            color = BossBar.Color.RED;
        } else if (match.state == State.COUNTDOWN || match.state == State.BREAK) {
            right = (match.state == State.BREAK ? "下一轮 " : "准备 ") + (match.delay + 19) / 20;
        } else {
            right = (Match.DURATION - match.elapsed + 19) / 20 + "秒";
            var next = arena.field.next();
            if (next != null && next.second() * 20 - match.elapsed <= 100) {
                right += "  " + next.warning() + " " + (next.second() * 20 - match.elapsed + 19) / 20;
                color = BossBar.Color.RED;
            }
        }
        bar.name(Component.text(left + " ｜ " + right, WHITE)).color(color)
                .progress(1f - (float) match.elapsed / Match.DURATION);
    }

    @Override public boolean onCommand(CommandSender sender, Command command, String label, String[] args) {
        if (args.length > 1) usage(sender);
        else run(sender, args.length == 0 ? "menu" : args[0].toLowerCase(java.util.Locale.ROOT));
        return true;
    }

    private void usage(CommandSender sender) {
        String options = sender.hasPermission(PERMISSION) ? "|admin|start|stop" : "";
        tell(sender, "用法：/terrain [ready|practice|leave|back|status" + options + "]");
    }

    void run(CommandSender sender, String action) {
        if (failed || route.switching()) {
            CaotaiCupCore.commonReply(sender, "房间正在切换或关闭");
            return;
        }
        try {
            if (action.equals("status")) {
                String status = "地形武器，在线 " + members.size() + " 人";
                if (match == null) CaotaiCupCore.commonReply(sender, status + "，已准备 " + ready.size() + " 人");
                else tell(sender, status + "\n" + arena.title + (match.training ? "，单人练习"
                        : "，第 " + match.round + " 轮，" + match.score() + "，存活 " + match.alive.size() + " 人"));
            } else if (action.equals("start") || action.equals("stop")) {
                if (!(sender instanceof ConsoleCommandSender)
                        && (!(sender instanceof Player p) || !member(p) || !p.hasPermission(PERMISSION))) {
                    CaotaiCupCore.commonReply(sender, "需要对局管理权限");
                } else if (action.equals("start")) {
                    if (match != null) CaotaiCupCore.commonReply(sender, "已有对局或练习正在进行");
                    else if (members.size() < 2 || members.size() > 12) CaotaiCupCore.commonReply(sender, "对战需 2～12 人");
                    else begin(false);
                } else if (match == null) CaotaiCupCore.commonReply(sender, "当前没有对局");
                else finish("已中止地形武器，本局无效");
            } else if (sender instanceof Player player && member(player)) {
                UUID id = player.getUniqueId();
                switch (action) {
                    case "menu" -> controls.open(player);
                    case "admin" -> {
                        if (player.hasPermission(PERMISSION)) controls.admin(player);
                        else CaotaiCupCore.commonReply(player, "需要对局管理权限");
                    }
                    case "back" -> back(player);
                    case "leave" -> {
                        if (match != null && !match.training && match.eligible(id)) controls.confirmWithdraw(player);
                        else withdraw(player);
                    }
                    case "practice", "练习" -> {
                        if (match != null || members.size() != 1) CaotaiCupCore.commonReply(player, "练习仅在房间空闲且只有你时开放");
                        else begin(true);
                    }
                    case "ready", "准备" -> {
                        if (match != null) CaotaiCupCore.commonReply(player, "请等待本局结束");
                        else if (members.size() > 12 && !ready.contains(id)) CaotaiCupCore.commonReply(player, "房间超过 12 人，暂不能开局");
                        else {
                            if (!ready.add(id)) ready.remove(id);
                            controls.readyItem(player);
                            announceCommon(player.getName() + (ready.contains(id) ? " 已准备 " : " 已取消准备 ")
                                    + ready.size() + "/" + members.size());
                            checkReadyRoster();
                        }
                    }
                    default -> usage(player);
                }
            } else tell(sender, "控制台：terrain start / stop / status");
        } catch (RuntimeException error) {
            fail(error);
        }
    }
}
