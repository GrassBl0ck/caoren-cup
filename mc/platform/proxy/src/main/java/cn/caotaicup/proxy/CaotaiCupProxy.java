package cn.caotaicup.proxy;

import cn.caotaicup.core.ChatIcon;
import cn.caotaicup.routing.Switchboard;
import cn.caotaicup.menu.ArcadeCatalog;
import com.google.inject.Inject;
import com.velocitypowered.api.event.ResultedEvent;
import com.velocitypowered.api.event.Subscribe;
import com.velocitypowered.api.event.connection.DisconnectEvent;
import com.velocitypowered.api.event.connection.LoginEvent;
import com.velocitypowered.api.event.connection.PluginMessageEvent;
import com.velocitypowered.api.event.player.KickedFromServerEvent;
import com.velocitypowered.api.event.player.PlayerChooseInitialServerEvent;
import com.velocitypowered.api.event.player.ServerPreConnectEvent;
import com.velocitypowered.api.event.proxy.ProxyInitializeEvent;
import com.velocitypowered.api.network.ProtocolVersion;
import com.velocitypowered.api.proxy.Player;
import com.velocitypowered.api.proxy.ProxyServer;
import com.velocitypowered.api.proxy.ServerConnection;
import com.velocitypowered.api.proxy.messages.MinecraftChannelIdentifier;
import com.velocitypowered.api.proxy.server.RegisteredServer;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.time.Duration;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;
import java.util.logging.Logger;
import net.kyori.adventure.bossbar.BossBar;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;

public final class CaotaiCupProxy {
    static Component textNotice(NamedTextColor channel, String text) {
        return Component.text("[草台杯] ", channel).append(Component.text(text, NamedTextColor.WHITE));
    }

    private static final MinecraftChannelIdentifier ROUTE = MinecraftChannelIdentifier.from("caotaicup:route");
    private static final MinecraftChannelIdentifier CHAT = MinecraftChannelIdentifier.from("caotaicup:chat");
    private final ProxyServer proxy;
    private final PrivateChat privateChat;
    private final Map<UUID, PendingJoin> waiting = new ConcurrentHashMap<>();
    private String publishedPresence;
    private long nextHeartbeat;
    private record Transfer(RegisteredServer target, Player player, String ticketEpoch) {}
    private final Map<UUID, Transfer> connecting = new ConcurrentHashMap<>();
    private final Set<UUID> failover = ConcurrentHashMap.newKeySet();
    private final Logger log = Logger.getLogger("CaotaiCupProxy");
    private RegisteredServer lobby;
    private RegisteredServer game;
    private Path control;
    private volatile boolean started;
    private Switchboard board;
    private final Map<String, String> arcade = new java.util.HashMap<>();
    private final Map<String, String> gameNames = new java.util.HashMap<>();
    private volatile Rotation rotation;
    private static final Set<String> PRIVATE_MODES = Set.of("gooseduck", "quiet", "partyhub");

    @Inject public CaotaiCupProxy(ProxyServer proxy) {
        this.proxy = proxy;
        privateChat = new PrivateChat(proxy, this::canWhisper);
    }

    @Subscribe public void initialize(ProxyInitializeEvent event) {
        try {
            control = Path.of(System.getProperty("caotaicup.control")).toRealPath();
            board = new Switchboard(control);
            for (var entry : ArcadeCatalog.load()) {
                gameNames.put(entry.key(), entry.name());
                if (entry.quickplay() > 0) arcade.put(entry.key(), entry.name());
            }
            lobby = proxy.getServer("lobby").orElseThrow();
            game = proxy.getServer("bedwars").orElseThrow();
            if (!proxy.getConfiguration().isOnlineMode() || !Files.isRegularFile(control.resolve("lobby.ready"))) {
                throw new IOException("正版验证或大厅未就绪");
            }
            readWhitelist(); // Validate before declaring the proxy ready.
            proxy.getChannelRegistrar().register(ROUTE, CHAT);
            var commands = proxy.getCommandManager();
            commands.register(commands.metaBuilder("msg").aliases("r").plugin(this).build(), privateChat);
            commands.register(commands.metaBuilder("ccsource").plugin(this).build(),
                    (com.velocitypowered.api.command.SimpleCommand) call -> call.source().sendMessage(sourceLinks()));
            started = true;
            proxy.getScheduler().buildTask(this, this::poll).repeat(Duration.ofMillis(125)).schedule();
            log.info("[草台杯] 正版入口已就绪");
        } catch (Exception error) {
            log.severe("[草台杯] 入口初始化失败，拒绝登录：" + error.getMessage());
        }
    }

    static Component sourceLinks() {
        return message("MC 源码与许可  ")
                .append(Component.text("查看对应版本", NamedTextColor.AQUA)
                        .clickEvent(net.kyori.adventure.text.event.ClickEvent.openUrl("https://caorencup.icu/source#mc")))
                .append(Component.text("  GitHub 仓库", NamedTextColor.GREEN)
                        .clickEvent(net.kyori.adventure.text.event.ClickEvent.openUrl("https://github.com/GrassBl0ck/caoren-cup")));
    }

    static Component message(String text) {
        return ChatIcon.CUP.line(NamedTextColor.GREEN, text);
    }

    // The launcher atomically publishes the entry list after the backends accept it.
    // Only authenticated logins read it, never a game tick or an existing connection.
    private Set<UUID> readWhitelist() throws IOException {
        Set<UUID> ids = new java.util.HashSet<>();
        for (String line : Files.readAllLines(control.resolve("whitelist.txt"))) {
            String value = line.strip();
            if (value.isEmpty()) continue;
            UUID id = UUID.fromString(value);
            if (!id.toString().equalsIgnoreCase(value)) throw new IOException("白名单 UUID 格式错误");
            ids.add(id);
        }
        return ids;
    }

    private boolean listed(UUID id) {
        try {
            return readWhitelist().contains(id);
        } catch (IOException | IllegalArgumentException error) {
            log.warning("[草台杯] 无法读取正版白名单，本次登录已拒绝。");
            return false;
        }
    }

    @Subscribe public void login(LoginEvent event) {
        Player player = event.getPlayer();
        if (!started || !player.isOnlineMode() || !listed(player.getUniqueId())) {
            event.setResult(ResultedEvent.ComponentResult.denied(textNotice(NamedTextColor.GREEN, "请使用白名单中的正版账号")));
        } else if (player.getProtocolVersion() != ProtocolVersion.MINECRAFT_26_4_1) {
            event.setResult(ResultedEvent.ComponentResult.denied(textNotice(NamedTextColor.GREEN, "请使用 Java 26.4.1")));
        }
    }

    @Subscribe public void initial(PlayerChooseInitialServerEvent event) {
        if (started) event.setInitialServer(lobby);
    }

    @Subscribe public void checkTarget(ServerPreConnectEvent event) {
        var target = event.getOriginalServer();
        UUID id = event.getPlayer().getUniqueId();
        Transfer transfer = connecting.get(id);
        boolean requested = transfer != null && transfer.player == event.getPlayer() && transfer.target == target;
        boolean returning = target == lobby && (event.getPreviousServer() == null || failover.remove(id));
        if (!started || !requested && !returning) event.setResult(ServerPreConnectEvent.ServerResult.denied());
    }

    @Subscribe public synchronized void route(PluginMessageEvent event) {
        boolean chat = CHAT.equals(event.getIdentifier());
        if (!chat && !ROUTE.equals(event.getIdentifier())) return;
        event.setResult(PluginMessageEvent.ForwardResult.handled());
        if (!started || !(event.getSource() instanceof ServerConnection backend)) return;
        Player player = backend.getPlayer();
        if (player != event.getTarget() || player.getCurrentServer().orElse(null) != backend) return;
        byte[] data = event.getData();
        if (chat) {
            if (data.length == 0 || data.length > 2048 || backend.getServer() != lobby && backend.getServer() != game) return;
            String text = new String(data, java.nio.charset.StandardCharsets.UTF_8).strip();
            if (text.isBlank() || text.codePoints().anyMatch(Character::isISOControl)) return;
            Component broadcast = textNotice(NamedTextColor.RED, player.getUsername() + " » " + text);
            boolean isolated = isolatedGame();
            if (isolated && backend.getServer() == game) return;
            for (Player recipient : proxy.getAllPlayers()) {
                if (!isolated || at(recipient, lobby)) recipient.sendMessage(broadcast);
            }
            return;
        }
        if (backend.getServer() != lobby && backend.getServer() != game) return;
        if (data.length > 2) {
            if (data.length > 220) return;
            String[] fields = new String(data, java.nio.charset.StandardCharsets.US_ASCII).split(" ", -1);
            if ("join".equals(fields[0]) && backend.getServer() == lobby) requestArcade(player, fields);
            else requestSwitch(player, fields);
            return;
        }
        if (data.length != 2 || data[0] != 1) return;
        if (data[1] == 0 && backend.getServer() == lobby) {
            // The lobby's usual return action only cancels this player's unstarted join.
            // It cannot undo a group switch, an active connection or anyone else's selection.
            UUID id = player.getUniqueId();
            var join = waiting.get(id);
            if (join != null && join.player == player && waiting.remove(id, join)) {
                join.close();
                player.sendMessage(message("已取消进入，留在大厅"));
            }
            return;
        }
        if (rotation != null && data[1] != 2) {
            player.sendMessage(message("玩法切换中，请稍候"));
            return;
        }
        UUID id = player.getUniqueId();
        if (data[1] == 2 && (backend.getServer() == game || backend.getServer() == lobby)) {
            player.disconnect(textNotice(NamedTextColor.GREEN, "已被管理员断开连接"));
        } else if (data[1] == 0 && backend.getServer() == game) {
            connect(player, lobby);
        } else if (data[1] == 1 && backend.getServer() == lobby && !connecting.containsKey(id)) {
            if (waiting.containsKey(id)) return;
            try {
                // Legacy single-mode installations may not publish a game slot.
                var source = board.modes().size() == 1 && Files.notExists(control.resolve("game.slot"))
                        ? null : board.current();
                String mode = source == null ? "bedwars" : source.mode();
                if (!gameNames.isEmpty() && "partyhub".equals(mode)) {
                    player.sendMessage(message("请从大厅选择具体的小游戏"));
                    return;
                }
                String name = gameNames.isEmpty() ? null : gameNames.getOrDefault(mode, board.modes().get(mode));
                queueJoin(player, "", source, name);
            } catch (IOException unavailable) {
                player.sendMessage(message("暂时无法进入，请重新选择"));
            }
        }
    }

    private void queueJoin(Player player, String key, Switchboard.Slot source, String name) {
        var join = new PendingJoin(player, key, source, name);
        waiting.put(player.getUniqueId(), join);
        join.show(); // A warm backend may already be ready at the first poll.
    }

    // Without the arcade manifest, keep the original per-phase progress bar.
    private static final class Progress {
        final BossBar bar;
        final Component notice;
        final long started = System.nanoTime();
        private long displayed = -1;
        private String phase;

        Progress(String gameName) {
            notice = gameName == null ? null : message("正在进入" + gameName);
            bar = notice == null ? BossBar.bossBar(Component.empty(), 0, BossBar.Color.GREEN, BossBar.Overlay.PROGRESS) : null;
        }

        void show(Player player) {
            if (notice != null) player.sendMessage(notice);
            else player.showBossBar(bar);
        }

        void hide(Player player) {
            if (bar != null) player.hideBossBar(bar);
        }

        void stage(String next, float progress) {
            if (bar == null) return;
            phase = next;
            displayed = -1;
            bar.progress(progress);
            update();
        }

        void update() {
            if (bar == null) return;
            long seconds = (System.nanoTime() - started) / 1_000_000_000L;
            if (seconds == displayed) return;
            displayed = seconds;
            bar.name(message(phase + "（" + seconds + " 秒）"));
        }
    }

    private static final class PendingJoin {
        final Player player;
        final Progress progress;
        boolean visible;
        long lastHint;

        final String key;
        final Switchboard.Slot source;

        PendingJoin(Player player, String key, Switchboard.Slot source, String name) {
            this.progress = new Progress(name);
            this.player = player;
            this.key = key;
            this.source = source;
        }

        boolean matches(Switchboard.Slot current) {
            if (source == null || source.equals(current)) return true;
            // The host changes the epoch when starting a cold game. A second idle
            // generation instead means boot failed; never follow a reset into BedWars.
            return key.isEmpty() && !source.running() && current != null && current.running()
                    && source.mode().equals(current.mode());
        }

        void show() {
            if (!visible) {
                progress.stage("正在启动游戏", 0.5f);
                progress.show(player);
                visible = true;
            } else {
                progress.update();
                long elapsed = System.nanoTime() - progress.started;
                if (elapsed - lastHint >= Duration.ofSeconds(3).toNanos()) {
                    player.sendActionBar(Component.text("正在准备游戏，按 Esc 选「返回大厅」可取消等待", NamedTextColor.AQUA));
                    lastHint = elapsed;
                }
            }
        }

        void close() {
            if (lastHint != 0) player.sendActionBar(Component.empty());
            if (visible) progress.hide(player);
        }
    }

    private enum Step { APPROVING, RETURNING, STARTING }

    private static final class Rotation {
        final String id = Switchboard.token();
        final Player actor;
        final Switchboard.Slot source;
        final Progress progress;
        final String target;
        final Map<UUID, Player> followers = new java.util.HashMap<>();
        Step step = Step.APPROVING;
        long deadline = System.nanoTime() + Duration.ofSeconds(30).toNanos();

        final String key;
        final String label;

        Rotation(Player actor, Switchboard.Slot source, String target, String key, String label, boolean legacy) {
            this.source = source;
            this.progress = new Progress(legacy ? null : label);
            this.key = key;
            this.label = label;
            this.actor = actor;
            this.target = target;
        }
    }

    private boolean at(Player player, RegisteredServer server) {
        return player.getCurrentServer().map(ServerConnection::getServer).orElse(null) == server;
    }

    // Only the active process can open cross-server chat. Stale or missing state stays private.
    private boolean isolatedGame() {
        if (board == null || java.util.Collections.disjoint(board.modes().keySet(), PRIVATE_MODES)) return false;
        if (rotation != null) return true;
        try {
            var slot = board.current();
            if (!PRIVATE_MODES.contains(slot.mode())) return false;
            return !slot.running() || !slot.pid().equals(board.read("game.ready"))
                    || !slot.epoch().equals(board.read("game.chat"));
        } catch (IOException error) {
            return true;
        }
    }

    private boolean canWhisper(Player sender, Player recipient) {
        return !isolatedGame() || at(sender, lobby) && at(recipient, lobby);
    }

    private boolean manager(UUID id) throws IOException {
        var roles = new java.util.Properties();
        Path path = control.resolve("roles.properties");
        if (!Files.isRegularFile(path)) return false;
        try (var reader = Files.newBufferedReader(path)) {
            roles.load(reader);
        }
        return Set.of("MANAGER", "SUPER").contains(roles.getProperty(id.toString(), "").strip());
    }

    private void requestArcade(Player player, String[] fields) {
        if (fields.length != 3 || !arcade.containsKey(fields[2])) return;
        UUID id = player.getUniqueId();
        PendingJoin pending = waiting.get(id);
        if (pending != null && pending.source != null && pending.key.equals(fields[2])
                && pending.source.epoch().equals(fields[1])) return;
        if (rotation != null || connecting.containsKey(id) || pending != null) {
            player.sendMessage(message("请等本次切换结束后再选择"));
            return;
        }
        try {
            var slot = board.current();
            if ("partyhub".equals(slot.mode()) && slot.epoch().equals(fields[1])) {
                queueJoin(player, fields[2], slot, arcade.get(fields[2]));
                return;
            }
        } catch (IOException ignored) {
            // Never silently join another game after an idle shutdown or a concurrent switch.
        }
        player.sendMessage(message("当前玩法已变化，请重新选择"));
    }

    private void requestSwitch(Player actor, String[] fields) {
        if (board.modes().size() < 2 || !"switch".equals(fields[0])
                || (fields.length != 4 && fields.length != 5) || !board.modes().containsKey(fields[3])) return;
        String key = fields.length == 5 ? fields[4] : "";
        if (fields.length == 5 && (!"partyhub".equals(fields[3]) || !arcade.containsKey(key))) return;
        if (!arcade.isEmpty() && "partyhub".equals(fields[3]) && key.isEmpty()) {
            actor.sendMessage(message("请从大厅选择具体的小游戏"));
            return;
        }
        try {
            if (!actor.isActive() || !manager(actor.getUniqueId())) {
                actor.sendMessage(message("没有切换玩法的权限"));
                return;
            }
            if (rotation != null && rotation.actor == actor && rotation.target.equals(fields[3])
                    && rotation.key.equals(key)) return;
            if (rotation != null || !connecting.isEmpty() || !waiting.isEmpty()) {
                actor.sendMessage(message("正在切换玩法，请稍后再试"));
                return;
            }
            var source = board.current();
            if (!source.epoch().equals(fields[1]) || !board.checkpoint(source).equals(fields[2])
                    || source.mode().equals(fields[3]) || !Files.isRegularFile(control.resolve("lobby.ready"))) {
                actor.sendMessage(message("对局或玩法已变化，请重新选择"));
                return;
            }
            String label = key.isEmpty() ? gameNames.getOrDefault(fields[3], board.modes().get(fields[3])) : arcade.get(key);
            var next = new Rotation(actor, source, fields[3], key, label, gameNames.isEmpty());
            for (Player player : proxy.getAllPlayers()) {
                if (at(player, game)) next.followers.put(player.getUniqueId(), player);
            }
            if (!source.running() && !next.followers.isEmpty()) {
                actor.sendMessage(message("游戏正在恢复，请稍后再试"));
                return;
            }
            long expiry = System.currentTimeMillis() + 30_000;
            board.write("switch.prepare", next.id + " " + source.epoch() + " " + fields[2]
                    + " " + next.target + " " + expiry);
            // The initiator joins exactly once even if already in the game.
            // Do this after checking for a stale game roster on an idle slot.
            next.followers.put(actor.getUniqueId(), actor);
            rotation = next;
            next.progress.stage("准备切换至" + next.label, 0.25f);
            if (gameNames.isEmpty()) next.followers.values().forEach(next.progress::show);
            if (!source.running()) returnGroup(next);
        } catch (IOException | IllegalArgumentException error) {
            actor.sendMessage(message("无法确认当前玩法状态，请稍后再试"));
        }
    }

    private void returnGroup(Rotation change) {
        change.step = Step.RETURNING;
        // Do not announce a rejected choice to the players of the current game.
        if (!gameNames.isEmpty()) change.followers.values().forEach(change.progress::show);
        change.progress.stage("切换至" + change.label + "，正在集合", 0.5f);
        for (Player player : java.util.List.copyOf(change.followers.values())) {
            if (at(player, game)) connect(player, lobby);
        }
    }

    private void finishSwitch(Rotation change, String failure) throws IOException {
        board.write("switch.prepare", "");
        rotation = null;
        change.followers.values().forEach(change.progress::hide);
        if (failure != null) {
            for (Player player : change.followers.values()) {
                if (change.step != Step.APPROVING || player == change.actor) player.sendMessage(message(failure));
            }
            return;
        }
        for (Player player : java.util.List.copyOf(change.followers.values())) {
            if (player.isActive() && proxy.getPlayer(player.getUniqueId()).orElse(null) == player
                    && at(player, lobby)) enterGame(player, change.key, "");
        }
    }

    private void advanceSwitch(Rotation change) throws IOException {
        change.progress.update();
        if (System.nanoTime() >= change.deadline) {
            finishSwitch(change, "切换超时，请重新选择");
            return;
        }
        if (change.step != Step.STARTING && !change.source.equals(board.current())) {
            finishSwitch(change, "当前玩法已变化，请重新选择");
            return;
        }
        if (change.step == Step.APPROVING) {
            String reply = board.read("switch.prepared");
            if (reply.equals(change.id + " denied")) {
                finishSwitch(change, "对局状态已变化，本次切换已取消");
                return;
            }
            if (!reply.equals(change.id + " ok")) return;
            returnGroup(change);
        }
        if (change.step == Step.RETURNING) {
            if (!connecting.isEmpty()) return;
            if (change.followers.values().stream().anyMatch(p -> !at(p, lobby))) {
                finishSwitch(change, "未能让所有玩家安全回厅，已取消切换");
                return;
            }
            if (!game.getPlayersConnected().isEmpty() || proxy.getAllPlayers().stream().anyMatch(p -> at(p, game))) {
                return;
            }
            board.write("switch.start", change.id);
            // Wake the launcher even when the pending player count is unchanged.
            publishedPresence = null;
            change.step = Step.STARTING;
            change.progress.stage("正在加载" + change.label + "，即将进入", 0.75f);
            change.deadline = System.nanoTime() + Duration.ofMinutes(3).toNanos();
            return;
        }
        String result = board.read("switch.result");
        if (result.equals(change.id + " failed")) {
            finishSwitch(change, "启动失败，请重新选择");
        } else if (result.startsWith(change.id + " ok ")) {
            var slot = board.current();
            if (slot.mode().equals(change.target) && result.equals(change.id + " ok " + slot.epoch())
                    && slot.running() && slot.pid().equals(board.read("game.ready"))) {
                finishSwitch(change, null);
            }
        }
    }

    private void enterGame(Player player, String key, String expectedEpoch) {
        try {
            String ticketEpoch = null;
            if (!expectedEpoch.isEmpty() || !arcade.isEmpty()) {
                var slot = board.current();
                if (!slot.running() || !slot.pid().equals(board.read("game.ready"))
                        || !expectedEpoch.isEmpty() && !expectedEpoch.equals(slot.epoch())) {
                    player.sendMessage(message("当前玩法已变化，请重新选择"));
                    return;
                }
                if (!arcade.isEmpty() && "partyhub".equals(slot.mode())) {
                    if (!arcade.containsKey(key)) {
                        player.sendMessage(message("请重新选择要加入的小游戏"));
                        return;
                    }
                    board.issueArcade(player.getUniqueId(), slot, key);
                    ticketEpoch = slot.epoch();
                } else if (!key.isEmpty()) {
                    player.sendMessage(message("当前玩法已变化，请重新选择"));
                    return;
                }
            }
            connect(player, game, ticketEpoch);
        } catch (IOException failure) {
            player.sendMessage(message("暂时无法进入，请重新选择"));
        }
    }

    private void connect(Player player, RegisteredServer server) {
        connect(player, server, null);
    }

    private void connect(Player player, RegisteredServer server, String ticketEpoch) {
        UUID id = player.getUniqueId();
        Transfer transfer = new Transfer(server, player, ticketEpoch);
        if (connecting.putIfAbsent(id, transfer) != null) return;
        failover.remove(id);
        try {
            player.createConnectionRequest(server).connect().whenComplete((result, error) ->
                    complete(transfer, error == null && result != null && result.isSuccessful()));
        } catch (RuntimeException error) {
            complete(transfer, false);
        }
    }

    private synchronized void complete(Transfer transfer, boolean success) {
        Player player = transfer.player;
        UUID id = player.getUniqueId();
        if (connecting.get(id) != transfer) return;
        connecting.remove(id);
        if (success && at(player, transfer.target)) return;
        revokeTicket(transfer);
        // A failed group return is reported once by advanceSwitch to the entire group.
        if (rotation == null) player.sendMessage(message("切换失败，请稍后重试"));
    }

    private void revokeTicket(Transfer transfer) {
        if (transfer.ticketEpoch == null) return;
        try {
            board.takeArcade(transfer.player.getUniqueId(), transfer.ticketEpoch);
        } catch (IOException error) {
            log.warning("[草台杯] 清理小游戏选择失败：" + error.getMessage());
        }
    }

    @Subscribe public synchronized void disconnect(DisconnectEvent event) {
        UUID id = event.getPlayer().getUniqueId();
        if (rotation != null && rotation.followers.remove(id, event.getPlayer())) {
            rotation.progress.hide(event.getPlayer());
        }
        privateChat.remove(id);
        failover.remove(id);
        PendingJoin join = waiting.get(id);
        if (join != null && join.player == event.getPlayer() && waiting.remove(id, join)) join.close();
        Transfer transfer = connecting.get(id);
        if (transfer != null && transfer.player == event.getPlayer()) {
            connecting.remove(id);
            revokeTicket(transfer);
        }
    }

    @Subscribe public void kicked(KickedFromServerEvent event) {
        if (started && event.getServer() == game && !event.kickedDuringServerConnect()) {
            failover.add(event.getPlayer().getUniqueId());
            event.setResult(KickedFromServerEvent.RedirectPlayer.create(lobby, message("游戏连接中断，已回大厅")));
        }
    }

    private synchronized void poll() {
        try {
            if (rotation != null) advanceSwitch(rotation);
            boolean ready = !waiting.isEmpty() && Files.isRegularFile(control.resolve("game.ready"));
            Switchboard.Slot slot = null;
            if (waiting.values().stream().anyMatch(join -> join.source != null)) {
                try {
                    slot = board.current();
                    ready = ready && slot.running() && slot.pid().equals(board.read("game.ready"));
                } catch (IOException unavailable) {
                    ready = false;
                }
            }
            for (var entry : waiting.entrySet()) {
                UUID id = entry.getKey();
                PendingJoin join = entry.getValue();
                Player player = join.player;
                if (proxy.getPlayer(id).orElse(null) != player || !at(player, lobby)) {
                    waiting.remove(id, join);
                    join.close();
                } else if (!join.matches(slot)) {
                    waiting.remove(id, join);
                    join.close();
                    String reason = join.source.running() ? "当前玩法已变化" : "启动失败";
                    player.sendMessage(message(reason + "，请重新选择"));
                } else if (System.nanoTime() - join.progress.started >= Duration.ofMinutes(2).toNanos()) {
                    waiting.remove(id, join);
                    join.close();
                    player.sendMessage(message("启动超时，已留在大厅"));
                } else if (ready) {
                    waiting.remove(id, join);
                    join.close();
                    enterGame(player, join.key, slot == null ? "" : slot.epoch());
                } else {
                    join.show();
                }
            }
            Path staging = control.resolve("presence.tmp");
            String line = proxy.getPlayerCount() + " " + game.getPlayersConnected().size() + " "
                    + (waiting.size() + connecting.size() + (rotation == null ? 0 : 1));
            long now = System.nanoTime();
            if (line.equals(publishedPresence) && now < nextHeartbeat) return;
            Files.writeString(staging, line);
            Files.move(staging, control.resolve("presence"), StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
            publishedPresence = line;
            nextHeartbeat = now + Duration.ofSeconds(1).toNanos();
        } catch (IOException error) {
            log.warning("[草台杯] 无法更新在线状态：" + error.getMessage());
        }
    }
}
