package cn.caotaicup.core;

import java.lang.reflect.Proxy;
import java.util.ArrayList;
import java.util.List;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;
import org.bukkit.entity.Player;

/** Capture on a worker and defer main-thread delivery until after each state change. */
public final class ChatTests {
    private final Thread main = Thread.currentThread();
    private final UUID id = UUID.randomUUID();
    private final List<String> deliveries = new ArrayList<>();
    private Player player;
    private final ChatRouter router = new ChatRouter(
            (sender, text) -> deliveries.add("global:" + text),
            (sender, message) -> {
                assert sender == player;
                deliveries.add("private");
            });
    private boolean online = true;
    private String team = "red";

    private Player session() {
        return (Player) Proxy.newProxyInstance(Player.class.getClassLoader(), new Class<?>[]{Player.class},
                (proxy, method, args) -> switch (method.getName()) {
                    case "getUniqueId" -> id;
                    case "isOnline" -> {
                        assert Thread.currentThread() == main;
                        yield online;
                    }
                    default -> throw new AssertionError(method.getName());
                });
    }

    private boolean sendTeam(Player sender, String text) {
        assert Thread.currentThread() == main && sender == player;
        if (team == null) return false;
        deliveries.add(team + ":" + text);
        return true;
    }

    private Runnable queue(String text) {
        Player sender = player;
        var intent = CompletableFuture.supplyAsync(() -> router.capture(id)).join();
        return () -> router.deliver(sender, intent, text);
    }

    private void expect(Runnable delivery, String... expected) {
        deliveries.clear();
        delivery.run();
        assert deliveries.equals(List.of(expected)) : deliveries;
    }

    private void run() {
        player = session();
        router.join(player);
        expect(queue("lobby"), "global:lobby");
        router.bind(this::sendTeam);
        expect(queue("default"), "global:default");
        router.publish(id, true);
        expect(queue("control"), "red:control");
        expect(queue("! public"), "global:public");
        expect(queue("!  "));
        expect(queue("still red"), "red:still red");

        Runnable finish = queue("queued team text");
        team = null;
        router.reset();
        expect(finish, "private");
        expect(queue("after finish"), "global:after finish");

        team = "red";
        router.publish(id, true);
        Runnable move = queue("old team");
        team = "blue";
        router.publish(id, true);
        expect(move, "private");
        expect(queue("new team"), "blue:new team");
        Runnable toggle = queue("before toggle");
        router.publish(id, false);
        router.publish(id, true);
        expect(toggle, "private");
        Runnable nextRound = queue("previous round");
        router.reset();
        router.publish(id, true);
        expect(nextRound, "private");
        team = null;
        expect(queue("lost eligibility"), "private");
        team = "red";
        Runnable replace = queue("old handler");
        router.bind(this::sendTeam);
        expect(replace, "private");

        router.publish(id, true);
        Runnable offline = queue("offline");
        online = false;
        expect(offline);
        online = true;
        Runnable departed = queue("old connection");
        router.quit(player);
        router.publish(id, true);
        expect(departed);
        Player old = player;
        player = session();
        router.join(player);
        router.quit(old);
        expect(departed);
        expect(queue("rejoined"), "global:rejoined");
        router.publish(id, true);
        Runnable closed = queue("disabled");
        router.close();
        expect(closed);
        System.out.println("PASS: asynchronous capture, finish, team change, toggle, round reset, rejection, "
                + "handler change, quit/rejoin, shutdown, global and ! override");
    }

    public static void main(String[] args) {
        if (!ChatTests.class.desiredAssertionStatus()) throw new IllegalStateException("Run with -ea");
        new ChatTests().run();
    }
}
