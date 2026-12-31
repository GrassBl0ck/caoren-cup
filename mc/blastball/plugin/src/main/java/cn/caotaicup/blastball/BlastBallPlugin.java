package cn.caotaicup.blastball;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.core.ChatIcon;
import cn.caotaicup.core.Effect;
import cn.caotaicup.venue.MapVote;
import cn.caotaicup.venue.Skyline;
import cn.caotaicup.menu.CaotaiCupMenu;
import cn.caotaicup.players.CaotaiCupPlayers;
import java.io.IOException;
import java.util.ArrayList;
import java.util.Collections;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.Set;
import java.util.UUID;
import java.util.logging.Level;
import net.kyori.adventure.text.Component;
import org.bukkit.Bukkit;
import org.bukkit.command.CommandSender;
import org.bukkit.entity.Player;
import org.bukkit.plugin.java.JavaPlugin;

import static net.kyori.adventure.text.format.NamedTextColor.*;

public final class BlastBallPlugin extends JavaPlugin {
    static final String ID = "blastball";
    static final String ADMIN = "caotaicup.manage.match";
    private static final int COUNTDOWN = 100;
    final Map<UUID, Player> players = new LinkedHashMap<>();
    final Set<UUID> ready = new LinkedHashSet<>();
    final Set<UUID> teamChat = new HashSet<>();
    CaotaiCupMenu route;
    CaotaiCupCore core;
    Participants visits;
    GameMenu menu;
    Presentation display;
    Match game;
    private Arena arena;
    MapVote maps;
    private int countdown;
    private int generation;
    private int idleTicks;
    private boolean failed;
    private boolean bound;

    @Override public void onEnable() {
        try {
            String mode = System.getProperty("caotaicup.mode");
            if (mode != null && !ID.equals(mode)) {
                getLogger().info("[草台杯] 非爆破球后端，跳过加载");
                Bukkit.getPluginManager().disablePlugin(this);
                return;
            }
            route = getPlugin(CaotaiCupMenu.class);
            if (mode != null && System.getProperty("caotaicup.games") != null && !route.supports(ID)) {
                throw new IOException("注册清单不含爆破球");
            }
            core = getPlugin(CaotaiCupCore.class);
            maps = new MapVote(this,
                    new MapVote.Option("霓虹主场", "瞄准侧边绿灯墙，反弹加速", org.bukkit.Material.LIME_STAINED_GLASS, Skyline.Style.METRO),
                    new MapVote.Option("潮涌水殿", "青色喷泉把球弹高，弹坑会压住喷泉", org.bukkit.Material.PRISMARINE, Skyline.Style.TIDE),
                    new MapVote.Option("熔炉切角", "瞄准四角黄线，斜墙把球折回", org.bukkit.Material.MAGMA_BLOCK, Skyline.Style.FOUNDRY));
            arena = new Arena(this);
            arena.create();
            arena.select(maps.cursor(), maps.option(maps.cursor()));
            var snapshots = getPlugin(CaotaiCupPlayers.class).open(ID);
            visits = new Participants(this, snapshots, arena);
            display = new Presentation(core, arena, players.values());
            menu = new GameMenu(this);
            route.bind(this, menu::open, menu::back);
            bound = true;
            route.switchHandler(this::checkpoint, this::prepareSwitch);
            core.teamChat(this::sendTeam);
            var command = Objects.requireNonNull(getCommand(ID));
            command.setExecutor(menu);
            command.setTabCompleter(menu);
            Bukkit.getPluginManager().registerEvents(visits, this);
            Bukkit.getPluginManager().registerEvents(menu, this);
            Bukkit.getScheduler().runTaskTimer(this, () -> safely(this::pulse), 1, 1);
            for (Player player : Bukkit.getOnlinePlayers()) {
                visits.enter(player);
                if (failed) return;
            }
            route.available(true);
            getLogger().info("[草台杯] 爆破球已就绪：" + arena.world().getName());
        } catch (Exception error) {
            fail(error);
        }
    }

    String checkpoint() {
        if (!bound || failed) return null;
        // The host keeps non-waiting backends alive through an empty-team reconnect window.
        return game == null && countdown > 0 ? "countdown:" + generation : menuState();
    }

    String menuState() {
        // Starting or cancelling a countdown does not invalidate a live waiting-room menu.
        return (game == null ? "waiting:" : "playing:") + generation;
    }

    private void clearQueue() {
        ready.clear();
        countdown = 0;
        players.values().forEach(visits::readyItem);
        menu.refreshWaiting();
    }

    private boolean prepareSwitch() {
        if (!bound || failed) return false;
        safely(() -> {
            if (game != null) finish(null, "切换玩法，爆破球已中止，本局无效");
            else clearQueue();
        });
        return !failed;
    }

    void safely(Runnable action) {
        if (failed) return;
        try {
            action.run();
        } catch (RuntimeException error) {
            fail(error);
        }
    }

    void fail(Exception error) {
        getLogger().log(Level.SEVERE, "[草台杯] 爆破球已停用，保留未恢复的快照", error);
        if (failed) return;
        failed = true;
        if (isEnabled()) Bukkit.getPluginManager().disablePlugin(this);
    }

    static Component personal(String message) {
        return CaotaiCupCore.notice(GREEN, message);
    }

    static void tell(CommandSender recipient, String message) {
        recipient.sendMessage(recipient instanceof Player ? ChatIcon.BLASTBALL.line(GREEN, message) : personal(message));
    }

    Match.Seat seat(Player player) {
        return game == null ? null : game.seat(player.getUniqueId());
    }

    private boolean sendTeam(Player sender, String text) {
        Match.Seat seat = seat(sender);
        if (seat == null || !visits.member(sender) || !teamChat.contains(sender.getUniqueId())) return false;
        Component message = CaotaiCupCore.notice(YELLOW, seat.side.label + "队 " + sender.getName() + " » " + text);
        for (Player player : players.values()) {
            Match.Seat other = seat(player);
            if (other != null && other.side == seat.side) player.sendMessage(message);
        }
        return true;
    }

    void toggleChat(Player player) {
        UUID id = player.getUniqueId();
        if (seat(player) == null) {
            CaotaiCupCore.commonReply(player, "分队后才能使用团队聊天");
            return;
        }
        if (!teamChat.remove(id)) teamChat.add(id);
        core.setTeamChatIntent(id, teamChat.contains(id));
        CaotaiCupCore.commonReply(player, teamChat.contains(id) ? "已切换到团队聊天\n在消息前加 ! 可发给所有人" : "已切换到全局聊天");
    }

    void forget(UUID id) {
        maps.leave(id);
        ready.remove(id);
        if (ready.size() < 2) countdown = 0;
        teamChat.remove(id);
        core.setTeamChatIntent(id, false);
    }

    void admit(Player player) {
        if (game != null) {
            boolean back = game.reconnect(player.getUniqueId());
            display.show(player);
            if (back) CaotaiCupCore.commonReply(player, "已回到" + seat(player).side.label + "队");
            else CaotaiCupCore.commonReply(player, game.practice
                    ? "有人正在练习，结束后可以一起玩。" : "本局已开始，先在看台观战。");
        }
        visits.equip(player);
        menu.refreshWaiting();
    }

    void depart(Player player, boolean voluntary) {
        UUID id = player.getUniqueId();
        if (voluntary) {
            forget(id);
            if (game == null) {
                // A transfer request may fail without a quit event.
                visits.readyItem(player);
                menu.refreshWaiting();
                return;
            }
        }
        if (seat(player) == null) return;
        game.disconnect(id, voluntary);
        if (voluntary && game.practice) {
            finish(null, "练习已结束");
        } else if (voluntary) {
            visits.equip(player);
            CaotaiCupCore.commonReply(player, "你已退出，本局只能观战");
        }
    }

    void toggle(Player player) {
        if (game != null || route.switching()) {
            CaotaiCupCore.commonReply(player, "本局已开始或正在切换玩法");
            return;
        }
        UUID id = player.getUniqueId();
        if (!ready.remove(id)) {
            if (ready.size() >= Match.MAX) {
                CaotaiCupCore.commonReply(player, "本局 12 人已满");
                return;
            }
            ready.add(id);
        }
        visits.readyItem(player);
        menu.refreshWaiting();
        CaotaiCupCore.commonReply(player, ready.contains(id) ? "已准备" : "已取消准备");
        if (ready.size() < 2) countdown = 0;
        else if (!route.arcadeEnabled() && countdown == 0) {
            countdown = COUNTDOWN;
            display.announceCommon("5 秒后开局，未准备的玩家将观战");
        }
    }

    void start(CommandSender sender, boolean practice) {
        if (game != null || route.switching()) {
            CaotaiCupCore.commonReply(sender, "已有对局或正在切换玩法");
            return;
        }
        if (practice && (players.size() != 1 || !(sender instanceof Player))) {
            CaotaiCupCore.commonReply(sender, "仅一人在场时可以开练习");
            return;
        }
        var roster = new ArrayList<>(practice || ready.isEmpty() ? players.keySet() : ready);
        if (!practice && (roster.size() < 2 || roster.size() > Match.MAX)) {
            CaotaiCupCore.commonReply(sender, ready.size() == 1
                    ? "只有一人准备。再请一位玩家准备，或请这位玩家取消准备后全员参赛。"
                    : "比赛需要 2～12 名玩家");
            return;
        }
        if (roster.stream().anyMatch(id -> players.get(id).isDead())) {
            CaotaiCupCore.commonReply(sender, "请等参赛玩家复活后重试");
            return;
        }
        Collections.shuffle(roster);
        generation++;
        int map = maps.take(roster);
        var option = maps.option(map);
        arena.select(map, option);
        game = new Match(roster, practice, generation % 2 == 0 ? Side.RED : Side.BLUE, map);
        ready.clear();
        countdown = 0;
        core.resetTeamChatIntents();
        String notice = (practice ? "开始练习：" : "比赛开始：") + option.title() + "\n" + option.tip();
        display.announce(notice);
        if (!(sender instanceof Player)) tell(sender, notice);
        for (Player player : players.values()) {
            visits.equip(player);
            display.show(player);
            var seat = seat(player);
            if (seat == null) CaotaiCupCore.commonReply(player, "本局观战，下一局可以准备");
            else {
                Presentation.title(player, "你是" + seat.side.label + "队",
                        "让 TNT 在" + seat.side.other().label + "色地面上方爆炸就得分", seat.side);
            }
        }
        display.frame(game);
    }

    void stop(CommandSender sender) {
        if (game == null && countdown > 0) {
            clearQueue();
            String text = "爆破球开局倒计时已取消，请重新准备";
            display.announceCommon(text);
            if (!(sender instanceof Player)) tell(sender, text);
            return;
        }
        if (game == null) {
            CaotaiCupCore.commonReply(sender, "当前没有进行中的爆破球对局");
            return;
        }
        finish(null, "爆破球已中止，本局无效");
    }

    private void finish(Side winner, String result) {
        display.announce(result);
        display.clear();
        Match ended = game;
        game = null;
        countdown = 0;
        ready.clear();
        teamChat.clear();
        core.resetTeamChatIntents();
        for (Player player : players.values()) {
            var seat = ended.seat(player.getUniqueId());
            visits.equip(player);
            if (winner != null) {
                if (!ended.practice && seat != null && seat.side == winner) core.effects().personal(player, Effect.VICTORY);
                Presentation.title(player, winner.label + "队胜", ended.red + " : " + ended.blue, winner);
                if (seat != null) tell(player, "本局共击球 " + seat.hits + " 次，其中挡回 " + seat.blocks
                        + " 次\n最后两秒救球 " + seat.rescues + " 次");
            }
        }
        arena.select(maps.cursor(), maps.option(maps.cursor()));
        getLogger().info("[草台杯] 爆破球 #" + generation + " " + result);
    }

    private void waitForPlayers() {
        if (countdown > 0 && --countdown == 0) {
            start(Bukkit.getConsoleSender(), false);
            return;
        }
        if (++idleTicks % 10 != 0) return;
        for (Player player : players.values()) {
            String next = countdown > 0 ? (countdown + 19) / 20 + " 秒后开局" : maps.option(maps.cursor()).title();
            if (players.size() > 1) player.sendActionBar(Component.text("已准备 " + ready.size() + " / " + players.size() + "    " + next, GREEN));
        }
    }

    private void pulse() {
        if (route.switching() || !Bukkit.getServerTickManager().isRunningNormally()) return;
        if (game == null) {
            waitForPlayers();
            return;
        }
        for (Player player : players.values()) visits.sample(player, game);
        Match.Event event = game.tick();
        if (game.hit != null) {
            Player striker = players.get(game.hit.id());
            if (striker != null) core.effects().personal(striker, Effect.ACTION);
        }
        if (game.conceded != null) {
            display.boom(game);
            if (event == Match.Event.POINT) {
                Side scoring = game.conceded.other();
                for (Player player : players.values()) {
                    Presentation.title(player, scoring.label + "队 +1", game.red + " : " + game.blue, scoring);
                }
            }
        }
        if (event == Match.Event.ABORT) {
            finish(null, "一队无人回场，爆破球已中止，本局无效");
            return;
        }
        if (event == Match.Event.DRAW) {
            String score = game.red + " : " + game.blue;
            finish(null, "加赛三次都没打出白线，双方平局\n" + score);
            for (Player player : players.values()) Presentation.title(player, "平局", score, null);
            return;
        }
        if (event == Match.Event.FINISH) {
            var winner = game.red > game.blue ? Side.RED : Side.BLUE;
            finish(winner, (game.practice ? "练习结束，" : "比赛结束，") + winner.label
                    + "队获胜\n红队 " + game.red + " : " + game.blue + " 蓝队");
            return;
        }
        if (event == Match.Event.POINT || event == Match.Event.REPLAY || event == Match.Event.EXTRA) {
            display.removeBall();
            arena.update(game.court.holes());
            for (Player player : players.values()) {
                Match.Seat participant = seat(player);
                if (participant == null) continue;
                visits.lineUp(player);
                if (event == Match.Event.POINT) {
                    core.effects().personal(player, participant.side == game.conceded ? Effect.HIT : Effect.ACTION);
                }
            }
            if (event == Match.Event.EXTRA) display.announce("时间到，双方打平\n下一分决胜，连续三次没打出白线就算平局");
            if (event == Match.Event.REPLAY) display.announce("球没打出白线，重新发球");
        }
        display.frame(game);
    }

    @Override public void onDisable() {
        if (bound) {
            bound = false;
            try {
                route.available(false);
            } catch (IOException error) {
                getLogger().log(Level.SEVERE, "[草台杯] 就绪标记撤销失败", error);
            }
            core.teamChat((player, text) -> false);
        }
        if (display != null) display.clear();
        for (Player player : List.copyOf(players.values())) visits.restore(player);
        if (arena != null) {
            try {
                arena.update(Set.of());
                arena.close();
            } catch (IOException | RuntimeException error) {
                getLogger().log(Level.SEVERE, "[草台杯] 保留异常球场以备检查", error);
            }
        }
    }
}
