package cn.caotaicup.bedwars;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.core.CaotaiCupCore.MusicScene;
import cn.caotaicup.players.CaotaiCupPlayers;
import cn.caotaicup.players.SnapshotStore;
import io.papermc.paper.event.player.AsyncPlayerSpawnLocationEvent;
import java.io.IOException;
import java.nio.file.Path;
import java.util.HashMap;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;
import java.util.logging.Level;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.GameMode;
import org.bukkit.Location;
import org.bukkit.World;
import org.bukkit.configuration.file.YamlConfiguration;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.player.PlayerJoinEvent;
import org.bukkit.event.player.PlayerQuitEvent;
import org.bukkit.plugin.java.JavaPlugin;

import static cn.caotaicup.bedwars.BedWarsMatch.Phase.*;
import static cn.caotaicup.bedwars.BedWarsMatch.Reason;

/** The permanent world is a safe transfer point while a disposable arena is loading. */
public final class BedWarsPlugin extends JavaPlugin implements Listener {
    private final Map<UUID, Player> members = new HashMap<>();
    private SnapshotStore snapshots;
    private ArenaMap primary;
    private ArenaMap lastLoaded;
    private ArenaMap map;
    private MapRotation rotation;
    final RetroEconomy economy = new RetroEconomy();
    private final Map<String, ArenaMap> maps = new java.util.LinkedHashMap<>();
    private final Map<String, Path> folders = new HashMap<>();
    private Location waiting;
    private boolean previewEnabled;
    private WaitingDeck deck;
    private ArenaWorld arena;
    private BedWarsMatch match;
    private RoundEvents events;
    private GameMenu menu;
    private HistoryMenu history;
    private Cosmetics cosmetics;
    private CompassMenu compass;
    private Administration administration;
    private final java.util.Set<UUID> teamChat = new java.util.HashSet<>();
    private boolean playing;
    private boolean loadingSelection;
    private boolean manualSelection;
    // A map change must not enroll someone who opted out of the upcoming match.
    private final java.util.Set<UUID> previewSpectators = new java.util.HashSet<>();
    private boolean failed;
    private long gameMillis;
    private long celebrationEnd;
    private CompletableFuture<Void> transition;

    @Override public void onEnable() {
        try {
            Path file = getDataFolder().toPath().resolve("arena.yml");
            var config = new YamlConfiguration();
            config.load(file.toFile());
            if (!config.getBoolean("enabled")) {
                getLogger().info("[草台杯] 起床战争未启用");
                return;
            }
            previewEnabled = config.getBoolean("waiting-preview", false);
            primary = ArenaMap.load(config);
            map = primary;
            registerMap(map, getDataFolder().toPath());
            Path optional = getDataFolder().toPath().resolve("maps");
            if (java.nio.file.Files.isDirectory(optional)) {
                try (var entries = java.nio.file.Files.list(optional)) {
                    for (Path folder : entries.sorted().toList()) {
                        if (!java.nio.file.Files.isRegularFile(folder.resolve("arena.yml"))) continue;
                        var extra = new YamlConfiguration();
                        try {
                            extra.load(folder.resolve("arena.yml").toFile());
                            if (extra.getBoolean("enabled")) registerMap(ArenaMap.load(extra), folder);
                        } catch (Exception error) {
                            getLogger().warning("跳过无效可选地图 " + folder.getFileName() + "：" + error.getMessage());
                        }
                    }
                }
            }
            resetRotation();
            World lobby = Bukkit.getWorlds().getFirst();
            if (!lobby.getName().equals(config.getString("waiting-world"))) {
                throw new IOException("等待世界不匹配");
            }
            cn.caotaicup.core.CaotaiCupCore.configureMinigame(lobby);
            waiting = lobby.getSpawnLocation().toCenterLocation();
            waiting.setY(lobby.getSpawnLocation().getBlockY());
            lobby.addPluginChunkTicket(waiting.getBlockX() >> 4, waiting.getBlockZ() >> 4, this);
            var block = waiting.getBlock();
            if (!block.getRelative(0, -1, 0).getType().isSolid()
                    || !block.isPassable() || !block.getRelative(0, 1, 0).isPassable()) {
                throw new IOException("等待区出生点不安全");
            }
            snapshots = getPlugin(CaotaiCupPlayers.class).open("bedwars");
            history = new HistoryMenu(this);
            cosmetics = new Cosmetics(this);
            compass = new CompassMenu(this, config.getBoolean("team-spectators-only"));
            menu = new GameMenu(this);
            getPlugin(cn.caotaicup.core.CaotaiCupCore.class).teamChat(this::sendTeam);
            events = new RoundEvents(this);
            administration = new Administration(this, events);
            var route = getPlugin(cn.caotaicup.menu.CaotaiCupMenu.class);
            route.bind(this, menu::show, menu::leave);
            route.switchHandler(this::switchCheckpoint, () -> ready() && match.abort(Reason.SWITCH));
            Bukkit.getPluginManager().registerEvents(this, this);
            Bukkit.getPluginManager().registerEvents(menu, this);
            Bukkit.getPluginManager().registerEvents(events, this);
            prepare();
            Bukkit.getScheduler().runTaskTimer(this, this::pulse, 1, 1);
            for (Player player : Bukkit.getOnlinePlayers()) enter(player);
        } catch (Exception error) {
            fail(error);
        }
    }

    private String switchCheckpoint() {
        if (!ready() || match.phase() == ENDED) return null;
        return match.id() + ":" + match.phase();
    }

    private void registerMap(ArenaMap candidate, Path folder) throws IOException {
        if (!java.nio.file.Files.isDirectory(folder.resolve("template/region"))
                || maps.putIfAbsent(candidate.id(), candidate) != null) {
            throw new IOException("重复地图或模板缺失：" + candidate.id());
        }
        folders.put(candidate.id(), folder);
    }

    boolean retro() { return map.retro(); }

    static MapRotation.Format format(ArenaMap map) {
        return new MapRotation.Format(map.retro(), map.bases().size());
    }

    private void resetRotation() {
        rotation = new MapRotation(maps.values().stream()
                .map(entry -> new MapRotation.Entry(entry.id(), format(entry))).toList());
    }

    void select(Player actor, MapRotation.Format selected, String id) {
        if (!ready() || !active(actor) || !actor.hasPermission("caotaicup.manage.match")
                || match.phase() != WAITING) return;
        ArenaMap next = maps.get(id);
        if (next == null || !format(next).equals(selected)) {
            CaotaiCupCore.commonReply(actor, "这张地图已不可用，请重新选择");
            return;
        }
        if (map == next) {
            if (rotation.mode() == MapRotation.Mode.FIXED) {
                CaotaiCupCore.commonReply(actor, "已是当前地图");
            } else {
                rotation.setMode(MapRotation.Mode.FIXED);
                menu.refreshWaiting();
                announceCommon("已固定地图：" + map.id());
            }
            return;
        }
        try {
            getPlugin(cn.caotaicup.menu.CaotaiCupMenu.class).available(false);
            for (UUID playerId : members.keySet()) {
                if (match.participant(playerId).state() == BedWarsMatch.State.SPECTATOR) {
                    previewSpectators.add(playerId);
                }
            }
            match.abort(Reason.SWITCH);
            for (Player player : members.values()) waitHere(player);
            events.clear();
            deck = null;
            transition = arena.retire();
            arena = null;
            map = next;
            resetRotation();
            manualSelection = true;
        } catch (IOException error) {
            fail(error);
        }
    }

    // Fall back only before admitting players. Never continue after a failed world unload.
    private void rejectOptional(Exception failure) throws IOException {
        if (map == primary) throw new IOException("主地图无法加载", failure);
        deck = null;
        String rejected = map.id();
        getLogger().log(Level.WARNING, "地图加载失败，停用 " + rejected, failure);
        maps.remove(rejected);
        folders.remove(rejected);
        loadingSelection = false;
        manualSelection = false;
        match.abort(Reason.SWITCH);
        events.clear();
        transition = arena == null ? CompletableFuture.completedFuture(null) : arena.discardFailedLoad();
        arena = null;
        map = lastLoaded != null && lastLoaded != map ? lastLoaded : primary;
        resetRotation();
        announceCommon("地图「" + rejected + "」不可用，已改回「" + map.id() + "」\n参赛者请重新选队和准备");
    }

    private void prepare() throws IOException {
        if (!loadingSelection) {
            match = new BedWarsMatch(map.bases().stream().map(ArenaMap.Base::team).toList(),
                    this::gameMillis, () -> System.nanoTime() / 1_000_000, retro());
        }
        arena = new ArenaWorld(this, waiting.getWorld(), match.id(), folders.get(map.id()));
        transition = arena.prepare();
    }

    boolean ready() { return !failed && transition == null && match != null; }
    boolean active(Player player) { return members.get(player.getUniqueId()) == player; }
    World world() { return arena == null ? null : arena.world(); }
    ArenaMap map() { return map; }
    MapRotation rotation() { return rotation; }
    BedWarsMatch match() { return match; }
    cn.caotaicup.core.CaotaiCupCore core() {
        return getPlugin(cn.caotaicup.core.CaotaiCupCore.class);
    }

    GameMenu menu() { return menu; }
    HistoryMenu history() { return history; }
    Cosmetics cosmetics() { return cosmetics; }
    RoundEvents events() { return events; }
    CompassMenu compass() { return compass; }
    Administration administration() { return administration; }

    void standby(Player player, boolean watching) {
        if (match.waitingSpectator(player.getUniqueId(), watching)) {
            resetChat(player.getUniqueId());
            menu.equip(player);
            menu.refreshWaiting();
            CaotaiCupCore.commonReply(player, watching ? "本局旁观，开局前可以选队参赛" : "已选择自动分队，开局时分配队伍");
        }
    }
    Location waiting() {
        return deck == null ? waiting.clone() : deck.location();
    }

    boolean teamChannel(Player player) {
        return teamChat.contains(player.getUniqueId());
    }

    void renewChat(UUID id) {
        core().setTeamChatIntent(id, teamChat.contains(id));
    }

    void resetChat(UUID id) {
        teamChat.remove(id);
        renewChat(id);
    }

    private void resetChats() {
        teamChat.clear();
        core().resetTeamChatIntents();
    }

    String chatTeam(Player player) {
        if (!ready() || !active(player) || match.phase() == ENDED
                || (match.phase() == PLAYING && !playing)) return null;
        var member = match.participant(player.getUniqueId());
        if (!member.online() || member.state() == BedWarsMatch.State.REMOVED
                || member.state() == BedWarsMatch.State.WITHDRAWN) return null;
        return member.team();
    }

    void toggleChat(Player player) {
        UUID id = player.getUniqueId();
        if (!ready() || match.phase() == ENDED) {
            CaotaiCupCore.commonReply(player, "当前没有可用队伍");
            return;
        }
        if (!teamChat.remove(id)) {
            if (chatTeam(player) == null) {
                CaotaiCupCore.commonReply(player, "选择队伍后才能切换团队聊天");
                return;
            }
            teamChat.add(id);
        }
        renewChat(id);
        CaotaiCupCore.commonReply(player, teamChat.contains(id)
                ? "已切换到团队聊天\n消息前加 ! 可发给所有人" : "已切换到全局聊天");
    }

    private boolean sendTeam(Player player, String text) {
        if (!teamChannel(player)) return false;
        String team = chatTeam(player);
        if (team == null) return false;
        var component = Messages.line(NamedTextColor.YELLOW, Component.text("[团队] ")
                .append(playerName(player.getUniqueId())).append(Component.text(" » " + text)));
        for (var member : members.values()) {
            if (member.isOnline() && team.equals(chatTeam(member))) member.sendMessage(component);
        }
        return true;
    }

    void announceCommon(String message) {
        CaotaiCupCore.commonAnnouncement(members.values(), message);
    }

    void announce(String message) {
        announce(Component.text(message));
    }

    void announce(Component message) {
        Messages.announce(members.values(), message);
    }

    void announce(Component standard, Component chinese) {
        for (var viewer : members.values()) {
            Component body = viewer.locale().getLanguage().equals("zh") ? chinese : standard;
            viewer.sendMessage(Messages.system(NamedTextColor.RED, body));
        }
    }

    Component playerName(UUID id) {
        var player = Bukkit.getPlayer(id);
        return Component.text(player == null ? match.playerName(id) : player.getName(),
                TeamVisibility.color(match.participant(id).team()));
    }

    Component teamName(String team) {
        return Component.text(menu.label(team), TeamVisibility.color(team));
    }

    @EventHandler public void spawn(AsyncPlayerSpawnLocationEvent event) {
        event.setSpawnLocation(waiting.clone());
    }

    @EventHandler public void join(PlayerJoinEvent event) {
        enter(event.getPlayer());
    }

    private void enter(Player player) {
        if (active(player)) return;
        try {
            snapshots.restore(player);
            if (failed) {
                player.kick(Messages.personal("地图加载中"));
                return;
            }
            snapshots.capture(player);
            members.put(player.getUniqueId(), player);
            cosmetics.importLegacy(player);
            waitHere(player);
            if (ready()) {
                admit(player);
                menu.refreshWaiting();
            }
        } catch (Exception error) {
            fail(error);
            player.kick(Messages.personal("状态恢复失败，已保留快照"));
        }
    }

    private void waitHere(Player player) throws IOException {
        core().music(player, MusicScene.SILENT);
        resetChat(player.getUniqueId());
        RoundEvents.reset(player, GameMode.ADVENTURE);
        if (!player.teleport(waiting)) throw new IOException("无法进入等待区");
        menu.equip(player);
    }

    private void admit(Player player) throws IOException {
        UUID id = player.getUniqueId();
        boolean returning = match.canRejoin(id);
        match.join(id, previewSpectators.remove(id));
        match.name(id, player.getName());
        if (returning && match.participant(id).state() == BedWarsMatch.State.ELIMINATED) {
            announce(Component.empty().append(playerName(id)).append(Component.text(" 重连时床已被摧毁，已淘汰")));
            events.announceElimination(id);
        }
        if (match.phase() == PLAYING || match.phase() == ENDED) {
            core().music(player, MusicScene.SILENT);
            events.watch(player);
            if (match.phase() == PLAYING && match.participant(id).state() == BedWarsMatch.State.SPECTATOR) {
                CaotaiCupCore.commonReply(player, "对局已开始，右键指南针选择旁观目标。");
            }
        } else {
            if (deck != null && !player.teleport(deck.location())) {
                throw new IOException("无法到达地图上方的候场平台");
            }
            menu.equip(player);
            // Resend the final hotbar after the client switches from the transfer world.
            var round = match;
            Bukkit.getScheduler().runTask(this, () -> {
                if (ready() && match == round && match.phase() == WAITING && active(player)) {
                    player.updateInventory();
                }
            });
            core().music(player, MusicScene.WAITING);
        }
    }

    @EventHandler public void quit(PlayerQuitEvent event) {
        Player player = event.getPlayer();
        UUID id = player.getUniqueId();
        if (!members.remove(id, player)) return;
        core().music(player, MusicScene.SILENT);
        resetChat(id);
        if (ready() || loadingSelection) {
            var previous = match.participant(id).state();
            match.disconnect(id);
            if (previous != BedWarsMatch.State.ELIMINATED
                    && match.participant(id).state() == BedWarsMatch.State.ELIMINATED) {
                announce(Component.empty().append(playerName(id)).append(Component.text(" 无床掉线，已淘汰")));
                events.announceElimination(id);
            }
        }
        previewSpectators.remove(id);
        menu.forget(id);
        menu.refreshWaiting();
        compass.forget(id);
        events.forget(player);
        try {
            snapshots.restore(player);
        } catch (Exception error) {
            fail(error);
        }
    }

    long gameMillis() { return gameMillis; }

    private void pulse() {
        if (failed) return;
        try {
            // Bukkit still invokes scheduled tasks during /tick freeze. Count only
            // simulated ticks, including individual steps and every sprint tick.
            boolean advancing = Bukkit.getServerTickManager().isRunningNormally();
            if (advancing) gameMillis += 50;
            if (transition != null) {
                if (!transition.isDone()) return;
                // A failed unload is fatal; don't start another world on top of it.
                if (arena == null) {
                    transition.join();
                    try {
                        prepare();
                    } catch (Exception error) {
                        rejectOptional(error);
                    }
                    return;
                }
                try {
                    transition.join();
                    arena.load(map);
                    if (previewEnabled && !loadingSelection) {
                        deck = WaitingDeck.create(world(), map);
                        deck.pin(this);
                    }
                    lastLoaded = map;
                } catch (Exception error) {
                    rejectOptional(error);
                    return;
                }
                transition = null;
                getPlugin(cn.caotaicup.menu.CaotaiCupMenu.class).available(true);
                if (loadingSelection) {
                    for (Player player : members.values()) {
                        match.join(player.getUniqueId(), false);
                        match.name(player.getUniqueId(), player.getName());
                    }
                    match.mapLoaded();
                } else {
                    for (Player player : members.values()) admit(player);
                menu.refreshWaiting();
                }
                if (manualSelection) {
                    manualSelection = false;
                    announceCommon("下一局使用" + (retro() ? "复古" : "经典") + "地图「" + map.id()
                            + "」，共 " + map.bases().size() + " 队\n参赛者请重新选队和准备");
                }
                getLogger().info("[草台杯] 已就绪 " + map.id() + " " + match.id());
            }
            match.tick(); // The reconnect timeout still runs on wall time while frozen.
            if (!advancing && match.phase() != ENDED) {
                events.pauseBoundary();
                return;
            }
            if (match.phase() == ENDED) {
                conclude();
                return;
            }
            if (match.phase() == PLAYING) {
                if (!playing) {
                    if (!loadingSelection) {
                        resetChats();
                        if (loadSelection()) return;
                    }
                    loadingSelection = false;
                    playing = true;
                    events.start(members.values(), deck != null);
                    if (deck != null) {
                        deck.remove();
                        deck = null;
                    }
                    for (Player player : members.values()) core().music(player, MusicScene.START);
                    announceCommon("对局开始！");
                }
                events.update(members.values());
                if (match.phase() == PLAYING) compass.tick(members.values());
                return;
            }
        } catch (Exception error) {
            fail(error);
        }
    }

    // Automatic rotation applies to this match, unlike a manual lobby map change.
    // Preserve the roster and match identity while replacing only its terrain.
    private boolean loadSelection() throws IOException {
        String choice = rotation.choose(map.id(), format(map), java.util.concurrent.ThreadLocalRandom.current());
        if (choice.equals(map.id())) return false;
        ArenaMap next = maps.get(choice);
        match.retarget(next.bases().stream().map(ArenaMap.Base::team).toList());
        getPlugin(cn.caotaicup.menu.CaotaiCupMenu.class).available(false);
        if (deck != null) {
            for (Player player : members.values()) waitHere(player);
            deck = null;
        }
        transition = arena.retire();
        arena = null;
        loadingSelection = true;
        map = next;
        announceCommon("本局地图：" + choice + "，正在载入");
        return true;
    }

    private void conclude() throws IOException {
        loadingSelection = false;
        if (celebrationEnd == 0) {
            var result = match.result();
            resetChats();
            events.stopCombat();
            compass.clear();
            history.settle(match.history(retro() ? "复古：" + map.id() : map.id(), System.currentTimeMillis()));
            getLogger().info("[草台杯] " + result);
            boolean normal = result.reason() == Reason.LAST_TEAM || result.reason() == Reason.TIME_LIMIT
                    || result.reason() == Reason.FORCED_WIN || result.reason() == Reason.FORCED_DRAW;
            if (normal) {
                cosmetics.announceResult(result.winningTeam());
                Component outcome = result.winningTeam() == null ? Component.text("本局平局")
                        : Component.empty().append(teamName(result.winningTeam())).append(Component.text("获胜"));
                boolean forced = result.reason() == Reason.FORCED_WIN || result.reason() == Reason.FORCED_DRAW;
                announce(Component.text(forced ? "指定结果：" : "").append(outcome)
                        .append(Component.text(result.recordStats() ? "！" : "，本局不计战绩")));
            }
            celebrationEnd = gameMillis + (normal ? 60_000L : 0L);
            for (Player player : members.values()) {
                core().music(player, normal ? MusicScene.END : MusicScene.SILENT);
                events.watch(player);
            }
        }
        if (gameMillis < celebrationEnd) {
            if (Bukkit.getServerTickManager().isRunningNormally()) cosmetics.celebrate(match.result().winningTeam());
            return;
        }
        if (!history.saved() || getPlugin(cn.caotaicup.menu.CaotaiCupMenu.class).switching()) return;
        for (Player player : members.values()) waitHere(player);
        getPlugin(cn.caotaicup.menu.CaotaiCupMenu.class).available(false);
        events.clear();
        compass.clear();
        deck = null;
        transition = arena.retire();
        arena = null;
        playing = false;
        celebrationEnd = 0;
    }

    void withdraw(Player player, boolean removedByAdmin) {
        if (match.withdraw(player.getUniqueId(), removedByAdmin)) {
            core().music(player, MusicScene.SILENT);
            resetChat(player.getUniqueId());
            events.announceElimination(player.getUniqueId());
            events.retirePlayer(player);
            try {
                events.watch(player);
            } catch (IOException error) {
                fail(error);
            }
        }
    }

    void skipCelebration() {
        if (celebrationEnd != 0) celebrationEnd = gameMillis;
    }

    void fail(Exception error) {
        if (failed) return;
        failed = true;
        try {
            getPlugin(cn.caotaicup.menu.CaotaiCupMenu.class).available(false);
        } catch (IOException signalError) {
            error.addSuppressed(signalError);
        }
        if (match != null) match.abort(Reason.CRASH);
        getLogger().log(Level.SEVERE, "[草台杯] 起床战争已停止接收玩家，保留现场", error);
        for (Player player : java.util.List.copyOf(members.values())) {
            core().music(player, MusicScene.SILENT);
            player.kick(Messages.personal("恢复异常，本局已停止"));
        }
    }

    @Override public void onDisable() {
        if (menu != null) getPlugin(cn.caotaicup.core.CaotaiCupCore.class).teamChat((p, text) -> false);
        if (match != null) match.abort(Reason.STOP);
        if (events != null) events.clear();
        if (history != null) history.close();
        for (Player player : members.values()) {
            try {
                core().music(player, MusicScene.SILENT);
                snapshots.restore(player);
            } catch (Exception error) {
                getLogger().log(Level.SEVERE, "[草台杯] 停服恢复失败，保留快照", error);
            }
        }
        members.clear();
        if (waiting != null) waiting.getWorld().removePluginChunkTickets(this);
        if (failed) return;
        try {
            if (transition != null) transition.join();
            if (world() != null) arena.retire().join();
        } catch (Exception error) {
            getLogger().log(Level.WARNING, "[草台杯] 清理未完成，保留临时世界", error);
        }
    }
}
