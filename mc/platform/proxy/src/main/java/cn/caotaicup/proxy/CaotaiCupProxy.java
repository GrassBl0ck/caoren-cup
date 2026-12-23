package cn.caotaicup.proxy;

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

    @Inject public CaotaiCupProxy(ProxyServer proxy) {
        this.proxy = proxy;
        privateChat = new PrivateChat(proxy);
    }

    @Subscribe public void initialize(ProxyInitializeEvent event) {
        try {
            control = Path.of(System.getProperty("caotaicup.control")).toRealPath();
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
        return Component.text("[草台杯] " + text, NamedTextColor.GREEN);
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

    @Subscribe public void route(PluginMessageEvent event) {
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
            Component broadcast = Component.text("[草台杯] [全局] " + player.getUsername() + "：" + text,
                    NamedTextColor.RED);
            proxy.getAllPlayers().forEach(recipient -> recipient.sendMessage(broadcast));
            return;
        }
        if (data.length != 2 || data[0] != 1) return;
        UUID id = player.getUniqueId();
        if (data[1] == 2 && (backend.getServer() == game || backend.getServer() == lobby)) {
            player.disconnect(message("已被管理员断开连接"));
        } else if (data[1] == 0 && backend.getServer() == game) {
            connect(player, lobby);
        } else if (data[1] == 1 && backend.getServer() == lobby && !connecting.containsKey(id)) {
            waiting.putIfAbsent(id, System.nanoTime() + Duration.ofMinutes(2).toNanos());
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

    @Subscribe public void disconnect(DisconnectEvent event) {
        UUID id = event.getPlayer().getUniqueId();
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

    private void poll() {
        try {
            boolean ready = Files.isRegularFile(control.resolve("game.ready"));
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
                    + (waiting.size() + connecting.size());
            Files.writeString(staging, line);
            Files.move(staging, control.resolve("presence"), StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
        } catch (IOException error) {
            log.warning("[草台杯] 无法更新在线状态：" + error.getMessage());
        }
    }
}
