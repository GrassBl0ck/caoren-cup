package cn.caotaicup.proxy;

import com.velocitypowered.api.command.CommandManager;
import com.velocitypowered.api.command.CommandMeta;
import com.velocitypowered.api.command.SimpleCommand;
import cn.caotaicup.routing.Switchboard;
import com.velocitypowered.api.event.connection.DisconnectEvent;
import com.velocitypowered.api.event.connection.LoginEvent;
import com.velocitypowered.api.event.connection.PluginMessageEvent;
import com.velocitypowered.api.event.player.KickedFromServerEvent;
import com.velocitypowered.api.event.player.ServerPreConnectEvent;
import com.velocitypowered.api.event.proxy.ProxyInitializeEvent;
import com.velocitypowered.api.network.ProtocolVersion;
import com.velocitypowered.api.proxy.ConnectionRequestBuilder;
import com.velocitypowered.api.proxy.Player;
import com.velocitypowered.api.proxy.ProxyServer;
import com.velocitypowered.api.proxy.ServerConnection;
import com.velocitypowered.api.proxy.config.ProxyConfig;
import com.velocitypowered.api.proxy.messages.ChannelRegistrar;
import com.velocitypowered.api.proxy.messages.MinecraftChannelIdentifier;
import com.velocitypowered.api.proxy.server.RegisteredServer;
import com.velocitypowered.api.scheduler.Scheduler;
import java.lang.reflect.Proxy;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.List;
import java.util.Optional;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;
import java.util.function.BiFunction;
import net.kyori.adventure.text.Component;

/** API event integration without a real account or a listening socket. */
public final class ProxyTests {
    private static Runnable poll;
    private static SimpleCommand chat;
    private static final List<Player> online = new ArrayList<>();
    private static final RegisteredServer lobby = server();
    private static final RegisteredServer game = server();

    private static <T> T stub(Class<T> type, BiFunction<String, Object[], Object> call) {
        return type.cast(Proxy.newProxyInstance(type.getClassLoader(), new Class<?>[] {type},
                (instance, method, args) -> switch (method.getName()) {
                    case "hashCode" -> System.identityHashCode(instance);
                    case "equals" -> instance == args[0];
                    case "toString" -> type.getSimpleName();
                    default -> call.apply(method.getName(), args);
                }));
    }

    private static RegisteredServer server() {
        return stub(RegisteredServer.class, (method, args) -> method.equals("getPlayersConnected") ? List.of() : null);
    }

    private static final class Client {
        final UUID id = UUID.randomUUID();
        final List<String> messages = new ArrayList<>();
        final Player player;
        ServerConnection backend;
        CaotaiCupProxy liveRoute;
        boolean disconnected;
        boolean verified = true;
        int transfers;
        ProtocolVersion version = ProtocolVersion.MINECRAFT_26_4_1;

        Client(String name, RegisteredServer origin) {
            player = stub(Player.class, (method, args) -> switch (method) {
                case "isOnlineMode" -> verified;
                case "isActive" -> true;
                case "getUsername" -> name;
                case "getProtocolVersion" -> version;
                case "getUniqueId" -> id;
                case "getCurrentServer" -> current();
                case "sendMessage" -> { messages.add(args[0].toString()); yield null; }
                case "createConnectionRequest" -> connection((RegisteredServer) args[0]);
                case "disconnect" -> { disconnected = true; yield null; }
                default -> null;
            });
            backend = backend(origin);
            online.add(player);
        }

        ServerConnection backend(RegisteredServer origin) {
            return stub(ServerConnection.class, (method, args) -> switch (method) {
                case "getPlayer" -> player;
                case "getServer" -> origin;
                default -> null;
            });
        }

        Optional<ServerConnection> current() { return Optional.of(backend); }

        ConnectionRequestBuilder connection(RegisteredServer target) {
            return stub(ConnectionRequestBuilder.class, (method, args) -> {
                if (!method.equals("connect")) return null;
                transfers++;
                if (liveRoute == null) {
                    return CompletableFuture.failedFuture(new IllegalStateException("test: backend unavailable"));
                }
                var event = new ServerPreConnectEvent(player, target, backend.getServer());
                liveRoute.checkTarget(event);
                assert event.getResult().isAllowed();
                backend = backend(target);
                var success = stub(ConnectionRequestBuilder.Result.class, (key, data) -> key.equals("isSuccessful"));
                return CompletableFuture.completedFuture(success);
            });
        }

        void send(String command, String... words) {
            chat.execute(stub(SimpleCommand.Invocation.class, (method, args) -> switch (method) {
                case "alias" -> command;
                case "source" -> player;
                case "arguments" -> words;
                default -> null;
            }));
        }
    }

    private static ProxyServer proxy() {
        var commands = stub(CommandManager.class, (method, args) -> {
            if (method.equals("register")) chat = (SimpleCommand) args[1];
            if (method.equals("metaBuilder")) return builder();
            return null;
        });
        var scheduler = stub(Scheduler.class, (method, args) -> {
            poll = (Runnable) args[1];
            return task();
        });
        return stub(ProxyServer.class, (method, args) -> switch (method) {
            case "getServer" -> Optional.of("lobby".equals(args[0]) ? lobby : game);
            case "getConfiguration" -> stub(ProxyConfig.class, (key, data) -> key.equals("isOnlineMode"));
            case "getChannelRegistrar" -> stub(ChannelRegistrar.class, (key, data) -> null);
            case "getCommandManager" -> commands;
            case "getScheduler" -> scheduler;
            case "getAllPlayers" -> online;
            case "getPlayerCount" -> online.size();
            case "getPlayer" -> online.stream().filter(p -> p.getUniqueId().equals(args[0])
                    || p.getUsername().equals(args[0])).findFirst();
            default -> null;
        });
    }

    private static CommandMeta.Builder builder() {
        return stub(CommandMeta.Builder.class, (method, args) -> method.equals("build") ? null : builder());
    }

    private static Scheduler.TaskBuilder task() {
        return stub(Scheduler.TaskBuilder.class, (method, args) -> method.equals("schedule") ? null : task());
    }

    private static boolean allowed(CaotaiCupProxy plugin, Client client) {
        var event = new LoginEvent(client.player, "integration");
        plugin.login(event);
        return event.getResult().isAllowed();
    }

    private static void switchTests() throws Exception {
        online.clear();
        var control = Files.createTempDirectory("group-switch-");
        System.setProperty("caotaicup.control", control.toString());
        System.setProperty("caotaicup.games", "bedwars=经典起床战争,other=另一玩法");
        var board = new Switchboard(control);
        Client host = new Client("Host", lobby);
        Client watcher = new Client("Watcher", game);
        Client member = new Client("Member", game);
        Client absent = new Client("Absent", game);
        Client bystander = new Client("Bystander", lobby);
        board.write("whitelist.txt", host.id.toString());
        board.write("lobby.ready", "103");
        board.write("roles.properties", host.id + "=MANAGER\n" + member.id + "=SUPER\n");
        var plugin = new CaotaiCupProxy(proxy());
        plugin.initialize(new ProxyInitializeEvent());
        for (var client : List.of(host, watcher, member, absent, bystander)) client.liveRoute = plugin;

        String first = Switchboard.token();
        board.write("game.slot", first + " bedwars 101");
        board.write("game.ready", "101");
        board.write("game.round", first + " round1:PLAYING");
        var channel = MinecraftChannelIdentifier.from("caotaicup:route");
        byte[] request = Switchboard.request(board.current(), "round1:PLAYING", "other");
        plugin.route(new PluginMessageEvent(watcher.backend, watcher.player, channel, request));
        plugin.route(new PluginMessageEvent(host.player, host.backend, channel, request));
        plugin.route(new PluginMessageEvent(host.backend, host.player, channel,
                Switchboard.request(board.current(), "previous", "other")));
        plugin.route(new PluginMessageEvent(host.backend, host.player, channel,
                Switchboard.request(board.current(), "round1:PLAYING", "minigames")));
        assert board.read("switch.prepare").isEmpty();

        plugin.route(new PluginMessageEvent(host.backend, host.player, channel, request));
        String id = board.read("switch.prepare").split(" ")[0];
        assert !id.isEmpty();
        plugin.route(new PluginMessageEvent(member.backend, member.player, channel, request));
        assert board.read("switch.prepare").startsWith(id + " ");
        board.write("switch.prepared", Switchboard.token() + " ok");
        poll.run();
        assert watcher.transfers == 0 && board.read("switch.start").isEmpty();
        board.write("switch.prepared", id + " ok");
        poll.run();
        assert member.backend.getServer() == lobby && watcher.backend.getServer() == lobby;
        assert member.transfers == 1 && watcher.transfers == 1 && host.transfers == 0;
        plugin.disconnect(new DisconnectEvent(absent.player, DisconnectEvent.LoginStatus.SUCCESSFUL_LOGIN));
        plugin.route(new PluginMessageEvent(bystander.backend, bystander.player, channel, new byte[]{1, 1}));
        poll.run();
        assert board.read("switch.start").equals(id);
        String second = Switchboard.token();
        board.write("switch.result", id + " ok " + second);
        board.write("game.slot", second + " other 102");
        poll.run();
        assert member.transfers == 1 : "old PID is not ready";
        board.write("game.ready", "102");
        board.write("game.round", second + " round2");
        poll.run();
        poll.run();
        assert watcher.transfers == 2 && member.transfers == 2;
        assert watcher.backend.getServer() == game && member.backend.getServer() == game;
        assert host.transfers == 0 && bystander.transfers == 0 && absent.transfers == 1;
        assert board.read("switch.prepare").isEmpty();

        // Replaying an old confirmation must not affect the new round.
        plugin.route(new PluginMessageEvent(host.backend, host.player, channel, request));
        assert board.read("switch.prepare").isEmpty();
        byte[] back = Switchboard.request(board.current(), "round2", "bedwars");
        plugin.route(new PluginMessageEvent(member.backend, member.player, channel, back));
        String denied = board.read("switch.prepare").split(" ")[0];
        board.write("switch.prepared", denied + " denied");
        poll.run();
        assert member.transfers == 2 && board.read("switch.prepare").isEmpty();

        // A failed return to the lobby must never authorize stopping a populated backend.
        watcher.liveRoute = null;
        plugin.route(new PluginMessageEvent(member.backend, member.player, channel, back));
        String interrupted = board.read("switch.prepare").split(" ")[0];
        board.write("switch.prepared", interrupted + " ok");
        poll.run();
        poll.run();
        assert watcher.backend.getServer() == game && !board.read("switch.start").equals(interrupted);
        assert board.read("switch.prepare").isEmpty();

        watcher.liveRoute = plugin;
        plugin.route(new PluginMessageEvent(member.backend, member.player, channel, back));
        String failure = board.read("switch.prepare").split(" ")[0];
        board.write("switch.prepared", failure + " ok");
        poll.run();
        poll.run();
        assert board.read("switch.start").equals(failure);
        board.write("switch.result", failure + " failed");
        poll.run();
        assert board.read("switch.prepare").isEmpty() && watcher.backend.getServer() == lobby;
        assert member.backend.getServer() == lobby && host.transfers == 0 && bystander.transfers == 0;
        // An administrator in an idle lobby may activate another mode, without joining it.
        board.write("game.slot", Switchboard.token() + " bedwars 0");
        int transfers = member.transfers + watcher.transfers;
        byte[] cold = Switchboard.request(board.current(), "idle", "other");
        plugin.route(new PluginMessageEvent(host.backend, host.player, channel, cold));
        poll.run();
        String boot = board.read("switch.prepare").split(" ")[0];
        assert !boot.isEmpty() && board.read("switch.start").equals(boot);
        String third = Switchboard.token();
        board.write("game.slot", third + " other 103");
        board.write("game.ready", "103");
        board.write("switch.result", boot + " ok " + third);
        poll.run();
        assert board.read("switch.prepare").isEmpty() && host.transfers == 0 && bystander.transfers == 0;
        assert transfers == member.transfers + watcher.transfers;
        System.out.println("PASS: group switch, permission, frozen roster, reconnect, stale PID, denial, drain failure, boot failure and idle lobby");
    }

    public static void main(String[] args) throws Exception {
        var control = Files.createTempDirectory("proxy-contract-");
        System.setProperty("caotaicup.control", control.toString());
        Client a = new Client("Alice", lobby);
        Client b = new Client("Bob", game);
        Client c = new Client("Cathy", lobby);
        Files.writeString(control.resolve("lobby.ready"), "ready");
        Files.writeString(control.resolve("whitelist.txt"), a.id + "\n" + b.id + "\n");
        var plugin = new CaotaiCupProxy(proxy());
        plugin.initialize(new ProxyInitializeEvent());
        assert allowed(plugin, a) && !allowed(plugin, c);
        a.verified = false;
        assert !allowed(plugin, a);
        a.verified = true;
        a.version = ProtocolVersion.MINECRAFT_26_3;
        assert !allowed(plugin, a);
        a.version = ProtocolVersion.MINECRAFT_26_4_1;

        var channel = MinecraftChannelIdentifier.from("caotaicup:chat");
        byte[] text = "全局内容".getBytes(StandardCharsets.UTF_8);
        var invalid = new PluginMessageEvent(a.player, a.backend, channel, text);
        plugin.route(invalid);
        assert !invalid.getResult().isAllowed() && b.messages.isEmpty();
        plugin.route(new PluginMessageEvent(a.backend, a.player, channel, text));
        assert a.messages.size() == 1 && b.messages.size() == 1 && c.messages.size() == 1;
        String global = b.messages.getFirst();
        assert global.contains("[草台杯]") && global.contains("全局内容") && !global.contains("[全局]");
        assert global.contains(a.player.getUsername() + " » ");
        a.send("msg", "Bob", "hello");
        b.send("r", "world");
        assert a.messages.size() == 3 && b.messages.size() == 3 && c.messages.size() == 1;
        assert a.messages.getLast().contains("world") && b.messages.get(1).contains("hello");

        var route = MinecraftChannelIdentifier.from("caotaicup:route");
        var direct = new ServerPreConnectEvent(a.player, game, lobby);
        plugin.checkTarget(direct);
        assert !direct.getResult().isAllowed();
        var unconfirmed = new ServerPreConnectEvent(b.player, lobby, game);
        plugin.checkTarget(unconfirmed);
        assert !unconfirmed.getResult().isAllowed();
        for (int i = 0; i < 3; i++) plugin.route(new PluginMessageEvent(a.backend, a.player, route, new byte[]{1, 1}));
        poll.run();
        assert Files.readString(control.resolve("presence")).equals("3 0 1");
        assert a.transfers == 0;
        Files.writeString(control.resolve("game.ready"), "ready");
        poll.run();
        assert a.transfers == 1 && c.transfers == 0;
        assert a.messages.getLast().contains("切换失败") && a.current().orElseThrow().getServer() == lobby;
        plugin.route(new PluginMessageEvent(b.backend, b.player, route, new byte[]{1, 0}));
        assert b.transfers == 1;
        var kick = new KickedFromServerEvent(b.player, game, Component.text("test"), Component.text("test"), false,
                KickedFromServerEvent.RedirectPlayer.create(game));
        plugin.kicked(kick);
        assert kick.getResult() instanceof KickedFromServerEvent.RedirectPlayer redirect && redirect.getServer() == lobby;
        var fallback = new ServerPreConnectEvent(b.player, lobby, game);
        plugin.checkTarget(fallback);
        assert fallback.getResult().isAllowed();
        var repeated = new ServerPreConnectEvent(b.player, lobby, game);
        plugin.checkTarget(repeated);
        assert !repeated.getResult().isAllowed();
        // A retry must consume the new request, not reuse the failed transfer.
        a.liveRoute = plugin;
        var oldLobby = a.backend;
        plugin.route(new PluginMessageEvent(a.backend, a.player, route, new byte[]{1, 1}));
        poll.run();
        assert a.transfers == 2 && a.backend.getServer() == game && c.transfers == 0;
        plugin.route(new PluginMessageEvent(oldLobby, a.player, route, new byte[]{1, 2}));
        plugin.route(new PluginMessageEvent(a.backend, b.player, route, new byte[]{1, 2}));
        assert !a.disconnected && !b.disconnected;
        plugin.route(new PluginMessageEvent(a.backend, a.player, route, new byte[]{1, 0}));
        assert a.transfers == 3 && a.backend.getServer() == lobby;
        plugin.route(new PluginMessageEvent(a.backend, a.player, route, new byte[]{1, 2}));
        assert a.disconnected && !b.disconnected && !c.disconnected;
        switchTests();
        System.out.println("PASS: proxy UUID, version, routing, failover, round trip, stale source, kick and chat scopes");
    }
}
