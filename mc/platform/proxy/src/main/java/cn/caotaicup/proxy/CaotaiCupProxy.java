package cn.caotaicup.proxy;

import cn.caotaicup.routing.Switchboard;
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
import java.util.stream.Collectors;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;

public final class CaotaiCupProxy {
    static Component notice(NamedTextColor channel, String text) {
        return Component.text("[草台杯] ", channel).append(Component.text(text, NamedTextColor.WHITE));
    }

    private static final MinecraftChannelIdentifier ROUTE = MinecraftChannelIdentifier.from("caotaicup:route");
    private static final MinecraftChannelIdentifier CHAT = MinecraftChannelIdentifier.from("caotaicup:chat");
    private final ProxyServer proxy;
    private final PrivateChat privateChat;
    private final Map<UUID, Long> waiting = new ConcurrentHashMap<>();
    private record Transfer(RegisteredServer target, UUID token) {}
    private final Map<UUID, Transfer> connecting = new ConcurrentHashMap<>();
    private final Set<UUID> failover = ConcurrentHashMap.newKeySet();
    private final Logger log = Logger.getLogger("CaotaiCupProxy");
    private RegisteredServer lobby;
    private RegisteredServer game;
    private Path control;
    private Set<UUID> whitelist = Set.of();
    private volatile boolean started;
    private Switchboard board;
    private Rotation rotation;

    @Inject public CaotaiCupProxy(ProxyServer proxy) {
        this.proxy = proxy;
        privateChat = new PrivateChat(proxy);
    }

    @Subscribe public void initialize(ProxyInitializeEvent event) {
        try {
            control = Path.of(System.getProperty("caotaicup.control")).toRealPath();
            board = new Switchboard(control);
            lobby = proxy.getServer("lobby").orElseThrow();
            game = proxy.getServer("bedwars").orElseThrow();
            if (!proxy.getConfiguration().isOnlineMode() || !Files.isRegularFile(control.resolve("lobby.ready"))) {
                throw new IOException("正版验证或大厅未就绪");
            }
            whitelist = Files.readAllLines(control.resolve("whitelist.txt")).stream()
                    .map(String::strip).filter(line -> !line.isEmpty()).map(UUID::fromString).collect(Collectors.toUnmodifiableSet());
            proxy.getChannelRegistrar().register(ROUTE, CHAT);
            var commands = proxy.getCommandManager();
            commands.register(commands.metaBuilder("msg").aliases("r").plugin(this).build(), privateChat);
            started = true;
            proxy.getScheduler().buildTask(this, this::poll).repeat(Duration.ofSeconds(1)).schedule();
            log.info("[草台杯] 正版入口已就绪");
        } catch (Exception error) {
            log.severe("[草台杯] 入口初始化失败，拒绝登录：" + error.getMessage());
        }
    }

    private static Component message(String text) {
        return notice(NamedTextColor.GREEN, text);
    }

    @Subscribe public void login(LoginEvent event) {
        Player player = event.getPlayer();
        if (!started || !player.isOnlineMode() || !whitelist.contains(player.getUniqueId())) {
            event.setResult(ResultedEvent.ComponentResult.denied(message("请使用白名单中的正版账号")));
        } else if (player.getProtocolVersion() != ProtocolVersion.MINECRAFT_26_4_1) {
            event.setResult(ResultedEvent.ComponentResult.denied(message("请使用 Java 26.4.1")));
        }
    }

    @Subscribe public void initial(PlayerChooseInitialServerEvent event) {
        if (started) event.setInitialServer(lobby);
    }

    @Subscribe public void checkTarget(ServerPreConnectEvent event) {
        var target = event.getOriginalServer();
        UUID id = event.getPlayer().getUniqueId();
        Transfer transfer = connecting.get(id);
        boolean requested = transfer != null && transfer.target == target;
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
            Component broadcast = notice(NamedTextColor.RED, "[全局] " + player.getUsername() + "：" + text);
            proxy.getAllPlayers().forEach(recipient -> recipient.sendMessage(broadcast));
            return;
        }
        if (backend.getServer() != lobby && backend.getServer() != game) return;
        if (data.length > 2) {
            requestSwitch(player, data);
            return;
        }
        if (data.length != 2 || data[0] != 1) return;
        if (rotation != null && data[1] != 2) {
            player.sendMessage(message("玩法切换中，请稍候"));
            return;
        }
        UUID id = player.getUniqueId();
        if (data[1] == 2 && (backend.getServer() == game || backend.getServer() == lobby)) {
            player.disconnect(message("已被管理员断开连接"));
        } else if (data[1] == 0 && backend.getServer() == game) {
            connect(player, lobby);
        } else if (data[1] == 1 && backend.getServer() == lobby && !connecting.containsKey(id)) {
            waiting.putIfAbsent(id, System.nanoTime() + Duration.ofMinutes(2).toNanos());
        }
    }

    private enum Step { APPROVING, RETURNING, STARTING }

    private static final class Rotation {
        final String id = Switchboard.token();
        final Player actor;
        final String target;
        final Map<UUID, Player> followers = new java.util.HashMap<>();
        Step step = Step.APPROVING;
        long deadline = System.nanoTime() + Duration.ofSeconds(30).toNanos();

        Rotation(Player actor, String target) {
            this.actor = actor;
            this.target = target;
        }
    }

    private boolean at(Player player, RegisteredServer server) {
        return player.getCurrentServer().map(ServerConnection::getServer).orElse(null) == server;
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

    private void requestSwitch(Player actor, byte[] data) {
        if (data.length > 160 || board.modes().size() < 2) return;
        String[] fields = new String(data, java.nio.charset.StandardCharsets.US_ASCII).split(" ", -1);
        if (fields.length != 4 || !"switch".equals(fields[0]) || !board.modes().containsKey(fields[3])) return;
        try {
            if (!actor.isActive() || !manager(actor.getUniqueId())) {
                actor.sendMessage(message("没有切换玩法的权限"));
                return;
            }
            if (rotation != null || !connecting.isEmpty() || !waiting.isEmpty()) {
                actor.sendMessage(message("切服处理中，请稍后再操作"));
                return;
            }
            var source = board.current();
            if (!source.epoch().equals(fields[1]) || !board.checkpoint(source).equals(fields[2])
                    || source.mode().equals(fields[3]) || !Files.isRegularFile(control.resolve("lobby.ready"))) {
                actor.sendMessage(message("对局或玩法已变化，请重新选择"));
                return;
            }
            var next = new Rotation(actor, fields[3]);
            for (Player player : proxy.getAllPlayers()) {
                if (at(player, game)) next.followers.put(player.getUniqueId(), player);
            }
            if (!source.running() && !next.followers.isEmpty()) {
                actor.sendMessage(message("游戏服正在恢复，请稍后再试"));
                return;
            }
            long expiry = System.currentTimeMillis() + 30_000;
            board.write("switch.prepare", next.id + " " + source.epoch() + " " + fields[2]
                    + " " + next.target + " " + expiry);
            rotation = next;
            if (!source.running()) returnGroup(next);
        } catch (IOException | IllegalArgumentException error) {
            actor.sendMessage(message("无法确认当前玩法状态，请稍后再试"));
        }
    }

    private void returnGroup(Rotation change) {
        change.step = Step.RETURNING;
        Component broadcast = notice(NamedTextColor.RED, "正在切换至" + board.modes().get(change.target)
                + "，游戏服全员先回大厅，原大厅玩家不跟随");
        proxy.getAllPlayers().forEach(player -> player.sendMessage(broadcast));
        for (Player player : java.util.List.copyOf(change.followers.values())) {
            if (at(player, game)) connect(player, lobby);
        }
    }

    private void finishSwitch(Rotation change, String failure) throws IOException {
        board.write("switch.prepare", "");
        rotation = null;
        if (failure != null) {
            change.actor.sendMessage(message(failure));
            if (change.step != Step.APPROVING) {
                for (Player player : change.followers.values()) {
                    if (player != change.actor) player.sendMessage(message(failure));
                }
            }
            return;
        }
        Component broadcast = notice(NamedTextColor.RED, board.modes().get(change.target)
                + "已就绪，原游戏服玩家正在进入");
        proxy.getAllPlayers().forEach(player -> player.sendMessage(broadcast));
        for (Player player : java.util.List.copyOf(change.followers.values())) {
            if (player.isActive() && proxy.getPlayer(player.getUniqueId()).orElse(null) == player
                    && at(player, lobby)) connect(player, game);
        }
    }

    private void advanceSwitch(Rotation change) throws IOException {
        if (System.nanoTime() >= change.deadline) {
            finishSwitch(change, "玩法切换超时，不再自动带队，请在大厅重新选择");
            return;
        }
        if (change.step == Step.APPROVING) {
            String reply = board.read("switch.prepared");
            if (reply.equals(change.id + " denied")) {
                finishSwitch(change, "对局状态已变化，本次切换已取消");
            } else if (reply.equals(change.id + " ok")) {
                returnGroup(change);
            }
            return;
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
            change.step = Step.STARTING;
            change.deadline = System.nanoTime() + Duration.ofMinutes(3).toNanos();
            return;
        }
        String result = board.read("switch.result");
        if (result.equals(change.id + " failed")) {
            finishSwitch(change, "目标玩法启动失败，已留在大厅，请重新选择");
        } else if (result.startsWith(change.id + " ok ")) {
            var slot = board.current();
            if (slot.mode().equals(change.target) && result.equals(change.id + " ok " + slot.epoch())
                    && slot.running() && slot.pid().equals(board.read("game.ready"))) {
                finishSwitch(change, null);
            }
        }
    }

    private void connect(Player player, RegisteredServer server) {
        UUID id = player.getUniqueId();
        Transfer transfer = new Transfer(server, UUID.randomUUID());
        if (connecting.putIfAbsent(id, transfer) != null) return;
        failover.remove(id);
        try {
            player.createConnectionRequest(server).connect().whenComplete((result, error) -> {
                if (!connecting.remove(id, transfer)) return;
                if (error != null || !result.isSuccessful()) player.sendMessage(message("切换失败，请稍后重试"));
            });
        } catch (RuntimeException error) {
            connecting.remove(id, transfer);
            player.sendMessage(message("切换失败，请稍后重试"));
        }
    }

    @Subscribe public synchronized void disconnect(DisconnectEvent event) {
        UUID id = event.getPlayer().getUniqueId();
        if (rotation != null) rotation.followers.remove(id, event.getPlayer());
        privateChat.remove(id);
        failover.remove(id);
        waiting.remove(id);
        connecting.remove(id);
    }

    @Subscribe public void kicked(KickedFromServerEvent event) {
        if (started && event.getServer() == game && !event.kickedDuringServerConnect()) {
            failover.add(event.getPlayer().getUniqueId());
            event.setResult(KickedFromServerEvent.RedirectPlayer.create(lobby, message("游戏服连接中断，已回大厅")));
        }
    }

    private synchronized void poll() {
        try {
            if (rotation != null) advanceSwitch(rotation);
            boolean ready = Files.isRegularFile(control.resolve("game.ready"));
            if (ready && board.modes().size() > 1 && !waiting.isEmpty()) {
                var slot = board.current();
                ready = slot.running() && slot.pid().equals(board.read("game.ready"));
            }
            for (var entry : waiting.entrySet()) {
                UUID id = entry.getKey();
                Player player = proxy.getPlayer(id).orElse(null);
                if (player == null || player.getCurrentServer().map(ServerConnection::getServer).orElse(null) != lobby) {
                    waiting.remove(id, entry.getValue());
                } else if (System.nanoTime() >= entry.getValue()) {
                    if (waiting.remove(id, entry.getValue())) player.sendMessage(message("启动超时，已留在大厅"));
                } else if (ready && waiting.remove(id, entry.getValue())) {
                    connect(player, game);
                }
            }
            Path staging = control.resolve("presence.tmp");
            String line = proxy.getPlayerCount() + " " + game.getPlayersConnected().size() + " "
                    + (waiting.size() + connecting.size() + (rotation == null ? 0 : 1));
            Files.writeString(staging, line);
            Files.move(staging, control.resolve("presence"), StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
        } catch (IOException error) {
            log.warning("[草台杯] 无法更新在线状态：" + error.getMessage());
        }
    }
}
