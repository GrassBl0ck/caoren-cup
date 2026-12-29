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
    private static SimpleCommand chat, sourceCommand;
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
        final UUID id;
        final List<String> messages = new ArrayList<>();
        final Player player;
        ServerConnection backend;
        CaotaiCupProxy liveRoute;
        boolean disconnected;
        boolean arrive = true;
        CompletableFuture<ConnectionRequestBuilder.Result> pending;
        boolean verified = true;
        int transfers;
        final java.util.Set<Object> bars = new java.util.HashSet<>();
        ProtocolVersion version = ProtocolVersion.MINECRAFT_26_4_1;

        Client(String name, RegisteredServer origin) {
            this(name, origin, UUID.randomUUID());
        }

        Client(String name, RegisteredServer origin, UUID id) {
            this.id = id;
            player = stub(Player.class, (method, args) -> switch (method) {
                case "isOnlineMode" -> verified;
                case "isActive" -> true;
                case "showBossBar" -> { assert bars.add(args[0]); yield null; }
                case "hideBossBar" -> { assert bars.remove(args[0]); yield null; }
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
                if (pending != null) return pending;
                if (arrive) backend = backend(target);
                var success = stub(ConnectionRequestBuilder.Result.class, (key, data) -> key.equals("isSuccessful"));
                return CompletableFuture.completedFuture(success);
            });
        }

        void send(String command, String... words) {
            (command.equals("ccsource") ? sourceCommand : chat).execute(stub(SimpleCommand.Invocation.class, (method, args) -> switch (method) {
                case "alias" -> command;
                case "source" -> player;
                case "arguments" -> words;
                default -> null;
            }));
        }
    }

    private static ProxyServer proxy() {
        var commands = stub(CommandManager.class, (method, args) -> {
            if (method.equals("register")) {
                var meta = (CommandMeta) args[0];
                if (meta.getAliases().contains("ccsource")) sourceCommand = (SimpleCommand) args[1];
                else chat = (SimpleCommand) args[1];
            }
            if (method.equals("metaBuilder")) return builder((String) args[0]);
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

    private static CommandMeta.Builder builder(String name) {
        return stub(CommandMeta.Builder.class, (method, args) -> method.equals("build")
                ? stub(CommandMeta.class, (key, params) -> key.equals("getAliases") ? List.of(name) : null)
                : builder(name));
    }

    private static Scheduler.TaskBuilder task() {
        return stub(Scheduler.TaskBuilder.class, (method, args) -> method.equals("schedule") ? null : task());
    }

    private static boolean allowed(CaotaiCupProxy plugin, Client client) {
        var event = new LoginEvent(client.player, "integration");
        plugin.login(event);
        return event.getResult().isAllowed();
    }

    private static void chatIsolation(String mode) throws Exception {
        online.clear();
        var control = Files.createTempDirectory("isolated-chat-");
        System.setProperty("caotaicup.control", control.toString());
        System.setProperty("caotaicup.games", "bedwars=经典起床战争," + mode + "=推理玩法");
        var board = new Switchboard(control);
        Client a = new Client("Alice", lobby);
        Client b = new Client("Bob", game);
        Client c = new Client("Cara", lobby);
        board.write("whitelist.txt", a.id.toString());
        board.write("lobby.ready", "1");
        var plugin = new CaotaiCupProxy(proxy());
        plugin.initialize(new ProxyInitializeEvent());
        String epoch = Switchboard.token();
        board.write("game.slot", epoch + " " + mode + " 42");
        board.write("game.ready", "42");
        var channel = MinecraftChannelIdentifier.from("caotaicup:chat");
        byte[] text = "message".getBytes(StandardCharsets.UTF_8);
        board.write("game.chat", epoch);
        b.send("msg", "Alice", "before");
        assert a.messages.getLast().contains("before");
        board.write("game.chat", Switchboard.token());
        a.send("r", "leak");
        b.send("msg", "Alice", "leak");
        plugin.route(new PluginMessageEvent(a.backend, a.player, channel, text));
        plugin.route(new PluginMessageEvent(b.backend, b.player, channel, text));
        assert a.messages.size() == 3 && b.messages.size() == 2 && c.messages.size() == 1;
        assert a.messages.stream().noneMatch(m -> m.contains("leak"));
        assert b.messages.stream().noneMatch(m -> m.contains("leak") || m.contains("message"));
        a.send("msg", "Cara", "lobby");
        assert c.messages.getLast().contains("lobby");
        board.write("game.chat", epoch);
        plugin.route(new PluginMessageEvent(a.backend, a.player, channel, text));
        assert b.messages.getLast().contains("message");
        board.write("game.ready", "41");
        a.send("msg", "Bob", "wrong pid");
        assert b.messages.stream().noneMatch(m -> m.contains("wrong pid"));
        board.write("game.ready", "42");
        Files.delete(control.resolve("game.chat"));
        plugin.route(new PluginMessageEvent(b.backend, b.player, channel, "closed".getBytes(StandardCharsets.UTF_8)));
        assert a.messages.stream().noneMatch(m -> m.contains("closed"));
        board.write("game.chat", epoch);
        board.write("game.round", epoch + " waiting:2");
        board.write("roles.properties", a.id + "=MANAGER");
        plugin.route(new PluginMessageEvent(a.backend, a.player, MinecraftChannelIdentifier.from("caotaicup:route"),
                Switchboard.request(board.current(), "waiting:2", "bedwars")));
        a.send("msg", "Bob", "draining");
        assert b.messages.stream().noneMatch(m -> m.contains("draining"));
        board.write("switch.prepared", board.read("switch.prepare").split(" ")[0] + " denied");
        poll.run();
        board.write("game.slot", epoch + " bedwars 42");
        board.write("game.chat", "");
        b.send("msg", "Alice", "normal");
        assert a.messages.getLast().contains("normal");
        System.out.println("PASS: private game, global and reply isolation, reopen, other games");
    }

    private static void queueTests() throws Exception {
        online.clear();
        var control = Files.createTempDirectory("join-lifecycle-");
        System.setProperty("caotaicup.control", control.toString());
        System.setProperty("caotaicup.games", "bedwars=经典起床战争,other=另一玩法");
        var board = new Switchboard(control);
        Client visitor = new Client("Visitor", lobby);
        Client bystander = new Client("Bystander", lobby);
        board.write("whitelist.txt", visitor.id.toString());
        board.write("lobby.ready", "1");
        var plugin = new CaotaiCupProxy(proxy());
        plugin.initialize(new ProxyInitializeEvent());
        var channel = MinecraftChannelIdentifier.from("caotaicup:route");
        visitor.liveRoute = plugin;
        board.write("roles.properties", visitor.id + "=MANAGER");
        String source = Switchboard.token();
        board.write("game.slot", source + " other 40");
        board.write("game.round", source + " waiting");
        board.write("game.ready", "40");
        plugin.route(new PluginMessageEvent(visitor.backend, visitor.player, channel,
                Switchboard.request(board.current(), "waiting", "bedwars")));
        board.write("game.slot", Switchboard.token() + " bedwars 0");
        poll.run();
        assert board.read("switch.prepare").isEmpty() && board.read("switch.start").isEmpty();
        assert visitor.messages.getLast().contains("重新选择") && visitor.bars.isEmpty();
        Runnable join = () -> plugin.route(new PluginMessageEvent(visitor.backend, visitor.player, channel, new byte[]{1, 1}));

        // The host resets to idle BedWars when the selected game dies before the transfer.
        board.write("game.slot", Switchboard.token() + " other 41");
        join.run();
        board.write("game.slot", Switchboard.token() + " bedwars 0");
        poll.run();
        board.write("game.slot", Switchboard.token() + " bedwars 42");
        board.write("game.ready", "42");
        poll.run();
        assert visitor.transfers == 0 : "a stale selection entered BedWars";
        assert visitor.bars.isEmpty() && visitor.messages.getLast().contains("重新选择");

        // A failed cold start publishes a fresh idle generation. Do not queue another launch.
        board.write("game.slot", Switchboard.token() + " bedwars 0");
        Files.delete(control.resolve("game.ready"));
        join.run();
        poll.run();
        assert visitor.bars.size() == 1;
        board.write("game.slot", Switchboard.token() + " bedwars 0");
        poll.run();
        assert board.read("presence").equals("2 0 0") && visitor.bars.isEmpty();
        assert visitor.messages.getLast().contains("启动失败");

        // Cancel only this pending request, not a later visit or another player.
        join.run();
        poll.run();
        var cancel = new byte[]{1, 0};
        plugin.route(new PluginMessageEvent(bystander.backend, bystander.player, channel, cancel));
        poll.run();
        assert board.read("presence").equals("2 0 1");
        plugin.route(new PluginMessageEvent(visitor.backend, visitor.player, channel, cancel));
        plugin.route(new PluginMessageEvent(visitor.backend, visitor.player, channel, cancel));
        poll.run();
        assert visitor.bars.isEmpty() && board.read("presence").equals("2 0 0");
        assert visitor.messages.stream().filter(text -> text.contains("已取消进入")).count() == 1;
        board.write("game.slot", Switchboard.token() + " bedwars 38");
        board.write("game.ready", "38");
        poll.run();
        assert visitor.transfers == 0 && bystander.transfers == 0;
        board.write("game.slot", Switchboard.token() + " bedwars 0");
        Files.delete(control.resolve("game.ready"));

        // A successful cold start also changes the epoch, but publishes a running instance.
        join.run();
        join.run();
        poll.run();
        board.write("game.slot", Switchboard.token() + " bedwars 43");
        board.write("game.ready", "43");
        poll.run();
        assert visitor.transfers == 1 && visitor.backend.getServer() == game && visitor.bars.isEmpty();
        assert bystander.messages.isEmpty() && bystander.transfers == 0;
        System.out.println("PASS: dropped game, failed cold start, manual retry and no unintended transfer");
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
        assert host.bars.size() == 1 && watcher.bars.size() == 1 && bystander.bars.isEmpty();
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
        assert host.transfers == 1 && host.backend.getServer() == game;
        assert bystander.transfers == 0 && absent.transfers == 1;
        assert host.bars.isEmpty() && member.bars.isEmpty() && watcher.bars.isEmpty() && absent.bars.isEmpty();
        assert bystander.messages.size() == 1 && bystander.messages.getFirst().contains("切换中");
        assert board.read("switch.prepare").isEmpty();

        // Replaying an old switch request must not affect the new round.
        plugin.route(new PluginMessageEvent(host.backend, host.player, channel, request));
        assert board.read("switch.prepare").isEmpty();
        byte[] back = Switchboard.request(board.current(), "round2", "bedwars");
        plugin.route(new PluginMessageEvent(member.backend, member.player, channel, back));
        String denied = board.read("switch.prepare").split(" ")[0];
        board.write("switch.prepared", denied + " denied");
        poll.run();
        assert member.transfers == 2 && board.read("switch.prepare").isEmpty();
        assert member.bars.isEmpty() && host.bars.isEmpty();

        // A failed return to the lobby must never authorize stopping a populated backend.
        watcher.arrive = false; // nominal success without actual lobby arrival
        plugin.route(new PluginMessageEvent(member.backend, member.player, channel, back));
        String interrupted = board.read("switch.prepare").split(" ")[0];
        board.write("switch.prepared", interrupted + " ok");
        poll.run();
        poll.run();
        assert watcher.backend.getServer() == game && !board.read("switch.start").equals(interrupted);
        assert board.read("switch.prepare").isEmpty();

        watcher.arrive = true;
        plugin.route(new PluginMessageEvent(member.backend, member.player, channel, back));
        String failure = board.read("switch.prepare").split(" ")[0];
        board.write("switch.prepared", failure + " ok");
        poll.run();
        poll.run();
        assert board.read("switch.start").equals(failure);
        board.write("switch.result", failure + " failed");
        poll.run();
        assert board.read("switch.prepare").isEmpty() && watcher.backend.getServer() == lobby;
        assert member.backend.getServer() == lobby && host.transfers == 2 && bystander.transfers == 0;
        assert host.bars.isEmpty() && member.bars.isEmpty();
        // An idle lobby has no previous players to drain. Only the initiating admin joins.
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
        assert board.read("switch.prepare").isEmpty() && host.transfers == 3 && bystander.transfers == 0;
        assert host.backend.getServer() == game && host.bars.isEmpty();
        assert transfers == member.transfers + watcher.transfers;

        // A running but empty backend uses the same one-click entry. Duplicate clicks are inert.
        host.backend = host.backend(lobby);
        board.write("game.round", third + " waiting");
        var emptySwitch = Switchboard.request(board.current(), "waiting", "bedwars");
        plugin.route(new PluginMessageEvent(host.backend, host.player, channel, emptySwitch));
        String emptyId = board.read("switch.prepare").split(" ")[0];
        plugin.route(new PluginMessageEvent(host.backend, host.player, channel, emptySwitch));
        board.write("switch.prepared", emptyId + " ok");
        poll.run();
        assert board.read("switch.start").equals(emptyId);
        String fourth = Switchboard.token();
        board.write("game.slot", fourth + " bedwars 104");
        board.write("game.ready", "104");
        board.write("switch.result", emptyId + " ok " + fourth);
        poll.run();
        assert host.transfers == 4 && host.backend.getServer() == game && bystander.transfers == 0;
        assert host.bars.isEmpty();

        // Disconnecting while the server loads cancels only this connection's automatic entry.
        board.write("game.round", fourth + " waiting");
        plugin.route(new PluginMessageEvent(host.backend, host.player, channel,
                Switchboard.request(board.current(), "waiting", "other")));
        String last = board.read("switch.prepare").split(" ")[0];
        board.write("switch.prepared", last + " ok");
        poll.run();
        assert host.transfers == 5 && host.bars.size() == 1;
        plugin.disconnect(new DisconnectEvent(host.player, DisconnectEvent.LoginStatus.SUCCESSFUL_LOGIN));
        assert host.bars.isEmpty();
        String fifth = Switchboard.token();
        board.write("game.slot", fifth + " other 105");
        board.write("game.ready", "105");
        board.write("switch.result", last + " ok " + fifth);
        poll.run();
        assert host.transfers == 5 && bystander.transfers == 0;
        System.out.println("PASS: automatic initiator, empty and occupied switch, disconnect, no duplicate or stray bars");
        System.out.println("PASS: group switch, permission, frozen roster, reconnect, stale PID, denial, drain failure, boot failure and idle lobby");
    }

    private static void arcadeTests() throws Exception {
        online.clear();
        var control = Files.createTempDirectory("arcade-switch-");
        System.setProperty("caotaicup.control", control.toString());
        System.setProperty("caotaicup.games", "bedwars=起床战争,partyhub=小游戏合集");
        var board = new Switchboard(control);
        Client host = new Client("Host", lobby);
        Client watcher = new Client("Watcher", game);
        Client visitor = new Client("Visitor", lobby);
        board.write("whitelist.txt", host.id.toString());
        board.write("roles.properties", host.id + "=MANAGER\n");
        board.write("lobby.ready", "110");
        String header = "key\tcategory\toriginal\tname\ticon\tgoal\trules\tquickplay\n";
        String chair = "chair\tparty\tfalse\t抢板凳\tOAK_STAIRS\t目标\t规则\t4\n";
        String drop = "dropper\trace\tfalse\t星跳水立方\tWATER_BUCKET\t目标\t规则\t54\n";
        var manifest = control.resolve("arcade.tsv");
        Files.writeString(manifest, header + chair + chair);
        try {
            cn.caotaicup.menu.ArcadeCatalog.load();
            throw new AssertionError("duplicate key");
        } catch (java.io.IOException expected) {
            assert expected.getMessage().contains("第 3 行");
        }
        String beds = "bedwars\tteam\ttrue\t起床战争\tRED_BED\t目标\t规则\t0\n";
        Files.writeString(manifest, header + chair + drop + beds);
        var plugin = new CaotaiCupProxy(proxy());
        plugin.initialize(new ProxyInitializeEvent());
        for (var client : List.of(host, watcher, visitor)) client.liveRoute = plugin;
        var channel = MinecraftChannelIdentifier.from("caotaicup:route");
        String first = Switchboard.token();
        board.write("game.slot", first + " bedwars 111");
        board.write("game.ready", "111");
        board.write("game.round", first + " playing");
        var request = Switchboard.request(board.current(), "playing", "partyhub chair");
        plugin.route(new PluginMessageEvent(visitor.backend, visitor.player, channel, request));
        plugin.route(new PluginMessageEvent(host.backend, host.player, channel,
                Switchboard.request(board.current(), "playing", "partyhub boatwars")));
        plugin.route(new PluginMessageEvent(host.backend, host.player, channel,
                Switchboard.request(board.current(), "playing", "partyhub")));
        assert board.read("switch.prepare").isEmpty();
        assert visitor.messages.getLast().contains("没有切换玩法的权限");
        assert host.messages.getLast().contains("请从大厅选择");
        host.messages.clear();
        visitor.messages.clear();
        plugin.route(new PluginMessageEvent(host.backend, host.player, channel, request));
        String refused = board.read("switch.prepare").split(" ")[0];
        board.write("switch.prepared", refused + " denied");
        poll.run();
        assert host.messages.size() == 1 && host.messages.getFirst().contains("取消");
        assert watcher.messages.isEmpty() && visitor.messages.isEmpty();
        host.messages.clear();
        plugin.route(new PluginMessageEvent(host.backend, host.player, channel, request));
        plugin.route(new PluginMessageEvent(host.backend, host.player, channel, request));
        assert host.bars.isEmpty() && watcher.bars.isEmpty() && visitor.bars.isEmpty();
        String id = board.read("switch.prepare").split(" ")[0];
        assert !id.isEmpty();
        board.write("switch.prepared", id + " ok");
        poll.run();
        poll.run();
        assert board.read("switch.start").equals(id);
        String second = Switchboard.token();
        board.write("game.slot", second + " partyhub 112");
        board.write("game.ready", "112");
        board.write("switch.result", id + " ok " + second);
        poll.run();
        assert host.backend.getServer() == game && watcher.backend.getServer() == game;
        assert visitor.transfers == 0 && board.takeArcade(visitor.id, second).isEmpty();
        assert visitor.messages.isEmpty();
        for (Client client : List.of(host, watcher)) {
            assert client.messages.size() == 1 && client.messages.getFirst().contains("正在进入抢板凳");
            assert client.bars.isEmpty();
        }
        assert board.takeArcade(host.id, second).equals("chair");
        assert board.takeArcade(host.id, second).isEmpty();
        assert board.takeArcade(watcher.id, second).equals("chair");
        for (String invalid : List.of(first + " chair", second + " boatwars", second + " chair dropper")) {
            plugin.route(new PluginMessageEvent(visitor.backend, visitor.player, channel,
                    ("join " + invalid).getBytes(StandardCharsets.US_ASCII)));
        }
        poll.run();
        assert visitor.transfers == 0;
        visitor.messages.clear();
        for (String key : List.of("dropper", "dropper", "chair")) {
            plugin.route(new PluginMessageEvent(visitor.backend, visitor.player, channel,
                    ("join " + second + " " + key).getBytes(StandardCharsets.US_ASCII)));
        }
        poll.run();
        assert visitor.transfers == 1 && board.takeArcade(visitor.id, second).equals("dropper");
        assert visitor.bars.isEmpty() && visitor.messages.size() == 2;
        assert visitor.messages.getFirst().contains("正在进入星跳水立方");
        assert visitor.messages.getLast().contains("请等本次切换结束后再选择");
        board.issueArcade(visitor.id, board.current(), "chair");
        assert board.takeArcade(visitor.id, first).isEmpty();
        board.write("arcade." + visitor.id, second + " 1000000000000 chair");
        assert board.takeArcade(visitor.id, second).isEmpty();
        Client failed = new Client("Failed", lobby);
        plugin.route(new PluginMessageEvent(failed.backend, failed.player, channel,
                ("join " + second + " chair").getBytes(StandardCharsets.US_ASCII)));
        poll.run();
        assert failed.messages.getLast().contains("切换失败") && board.takeArcade(failed.id, second).isEmpty();
        // A late failure from a closed connection must not delete the next connection's choice.
        Client away = new Client("Away", lobby);
        away.liveRoute = plugin;
        away.pending = new CompletableFuture<>();
        plugin.route(new PluginMessageEvent(away.backend, away.player, channel,
                ("join " + second + " chair").getBytes(StandardCharsets.US_ASCII)));
        poll.run();
        assert away.transfers == 1 && !board.read("arcade." + away.id).isEmpty();
        plugin.disconnect(new DisconnectEvent(away.player, DisconnectEvent.LoginStatus.SUCCESSFUL_LOGIN));
        online.remove(away.player);
        assert board.read("arcade." + away.id).isEmpty();
        Client returned = new Client("Away", lobby, away.id);
        returned.liveRoute = plugin;
        returned.pending = new CompletableFuture<>();
        poll.run();
        assert returned.transfers == 0;
        plugin.route(new PluginMessageEvent(returned.backend, returned.player, channel,
                ("join " + second + " dropper").getBytes(StandardCharsets.US_ASCII)));
        poll.run();
        away.pending.completeExceptionally(new IllegalStateException("late callback"));
        assert returned.messages.size() == 1 && returned.transfers == 1;
        assert board.takeArcade(returned.id, second).equals("dropper");
        returned.backend = returned.backend(game);
        returned.pending.complete(stub(ConnectionRequestBuilder.Result.class, (method, ignored) -> method.equals("isSuccessful")));
        assert returned.messages.size() == 1;
        System.out.println("PASS: denied selection stays private, failed tickets removed, same UUID reconnect and late callback");
        Client late = new Client("Late", lobby);
        late.liveRoute = plugin;
        board.write("game.slot", Switchboard.token() + " bedwars 113");
        for (int i = 0; i < 3; i++) {
            plugin.route(new PluginMessageEvent(late.backend, late.player, channel, new byte[]{1, 1}));
            poll.run();
            assert late.bars.isEmpty() && late.transfers == 0;
        }
        board.write("game.ready", "113");
        poll.run();
        assert late.transfers == 1 && late.messages.size() == 1;
        assert late.messages.getFirst().contains("正在进入起床战争");
        System.out.println("PASS: arcade selection, single named notices, player scope, duplicate clicks, expiry and stale requests");
    }

    public static void main(String[] args) throws Exception {
        var links = CaotaiCupProxy.sourceLinks().children();
        assert links.get(links.size() - 2).clickEvent() != null;
        assert links.getLast().clickEvent() != null;
        var control = Files.createTempDirectory("proxy-contract-");
        System.setProperty("caotaicup.control", control.toString());
        Client a = new Client("Alice", lobby);
        Client b = new Client("Bob", game);
        Client c = new Client("Cathy", lobby);
        Files.writeString(control.resolve("lobby.ready"), "ready");
        Files.writeString(control.resolve("whitelist.txt"), a.id + "\n" + b.id + "\n");
        var plugin = new CaotaiCupProxy(proxy());
        plugin.initialize(new ProxyInitializeEvent());
        a.send("ccsource");
        assert a.messages.getLast().contains("caorencup.icu/source#mc") && b.messages.isEmpty();
        b.send("ccsource");
        assert b.messages.getLast().contains("github.com/GrassBl0ck/caoren-cup") && a.messages.size() == 1;
        a.messages.clear();
        b.messages.clear();
        assert allowed(plugin, a) && !allowed(plugin, c);
        var whitelist = control.resolve("whitelist.txt");
        String original = Files.readString(whitelist);
        Files.writeString(whitelist, original + c.id + "\n");
        assert allowed(plugin, c);
        Files.writeString(whitelist, c.id.toString());
        assert !allowed(plugin, a) && allowed(plugin, c);
        Files.writeString(whitelist, original + "bad-uuid\n");
        assert !allowed(plugin, a);
        Files.delete(whitelist);
        assert !allowed(plugin, a);
        Files.writeString(whitelist, original);
        assert allowed(plugin, a) && !allowed(plugin, c);
        System.out.println("PASS: live whitelist add/remove, fail closed and recover without proxy restart");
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
        assert !global.contains("caotaicup:chat");
        a.send("msg", "Bob", "hello");
        b.send("r", "world");
        assert a.messages.size() == 3 && b.messages.size() == 3 && c.messages.size() == 1;
        assert a.messages.getLast().contains("world") && b.messages.get(1).contains("hello");
        for (var player : List.of(a, b)) {
            assert player.messages.stream().allMatch(m -> m.contains("[草台杯]") && !m.contains("caotaicup:chat"));
        }
        a.send("msg", "Bob");
        assert a.messages.getLast().contains("caotaicup:chat") && a.messages.getLast().contains("用法");
        assert b.messages.size() == 3;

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
        assert a.transfers == 0 && a.bars.size() == 1;
        Files.writeString(control.resolve("game.ready"), "ready");
        poll.run();
        assert a.transfers == 1 && c.transfers == 0 && a.bars.isEmpty();
        assert a.messages.getLast().contains("切换失败") && a.current().orElseThrow().getServer() == lobby;
        assert a.messages.getLast().contains("caotaicup:chat");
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
        queueTests();
        switchTests();
        arcadeTests();
        chatIsolation("gooseduck");
        chatIsolation("quiet");
        chatIsolation("partyhub");
        System.out.println("PASS: proxy UUID, version, routing, failover, round trip, stale source, kick and chat scopes");
    }
}
