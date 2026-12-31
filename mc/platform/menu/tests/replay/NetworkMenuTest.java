package cn.caotaicup.network;

import cn.caotaicup.replay.MenuRoom;
import java.sql.SQLException;
import java.util.HashMap;
import java.util.List;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicReference;
import java.util.function.Supplier;
import java.util.logging.Logger;
import java.util.stream.IntStream;
import net.kyori.adventure.text.Component;
import org.bukkit.plugin.java.JavaPlugin;

import static cn.caotaicup.replay.MenuRoom.inject;
import static org.mockito.Mockito.*;

public final class NetworkMenuTest {
    public static void main(String[] args) throws Exception {
        try (var room = new MenuRoom()) {
            var player = room.player("Pilot", false);
            var plugin = mock(JavaPlugin.class);
            var log = Logger.getAnonymousLogger();
            log.setUseParentHandlers(false);
            when(plugin.getLogger()).thenReturn(log);
            var game = mock(NetworkGame.class, CALLS_REAL_METHODS);
            var mode = mock(NetworkGame.Mode.class);
            when(mode.waitingForPlayers()).thenReturn(true);
            when(mode.canReady(player)).thenReturn(true);
            when(mode.selection(player)).thenReturn("已选队伍与职业");
            when(room.route.currentGame()).thenReturn("灵空战锋");
            var status = new AtomicReference<>("waiting:1");
            var ready = new AtomicBoolean();
            when(player.performCommand("sss ready")).thenAnswer(call -> {
                ready.set(!ready.get());
                return true;
            });
            var history = mock(NetworkHistory.class);
            inject(game, "owner", plugin);
            inject(game, "menu", room.route);
            inject(game, "mode", mode);
            inject(game, "command", "sss");
            inject(game, "state", (Supplier<String>) status::get);
            inject(game, "managers", new HashMap<>());
            inject(game, "requests", new HashMap<>());
            inject(game, "history", history);
            inject(game, "metric", "部署哨站");
            inject(game, "worker", room.worker);
            inject(game, "session", new NetworkSession((id, enabled) -> {}, () -> {}));
            game.skyMenu(() -> false, viewer -> ready.get());
            for (int round = 1; round <= 2; round++) {
                status.set("waiting:" + round);
                ready.set(true);
                game.open(player);
                assert room.title(player, 22).contains("取消");
                status.set("countdown:100");
                room.click(player, 22, game::click);
                assert !ready.get() : "倒计时不应吞掉第一次取消";
            }
            ready.set(true);
            game.open(player);
            status.set("running:2");
            when(mode.waitingForPlayers()).thenReturn(false);
            room.click(player, 22, game::click);
            assert ready.get() : "旧菜单不能改变已开局比赛";
            verify(player, times(2)).performCommand("sss ready");

            status.set("waiting:3");
            when(mode.waitingForPlayers()).thenReturn(true);
            var leaders = List.of(new NetworkHistory.Leader("Pilot", 1));
            var recent = IntStream.range(0, 50)
                    .mapToObj(index -> new NetworkHistory.Recent(1000, NetworkSession.Outcome.WIN, index)).toList();
            var data = new NetworkHistory.Report(50, 0, 0, 17, recent, leaders, leaders);
            when(history.read(player.getUniqueId())).thenReturn(data, data)
                    .thenThrow(new SQLException("已取消"), new SQLException("重试")).thenReturn(data);
            for (int slot : new int[]{47, 51}) {
                game.open(player);
                room.click(player, 46, game::click);
                room.completeQuery();
                room.click(player, 53, game::click);
                assert room.title(player, 9).contains("27");
                room.click(player, slot, game::click);
                assert room.title(player, 0).contains("Pilot");
                status.set("countdown:" + slot);
                room.click(player, 49, game::click);
                assert room.queries.isEmpty() && room.title(player, 9) != null && room.title(player, 9).contains("27")
                        : "同一局内换阶段，仍能从排行榜返回原页";
            }
            game.open(player);
            room.click(player, 46, game::click);
            player.closeInventory();
            room.completeQuery();
            assert room.current(player) == null;
            verify(player, never()).sendMessage(any(Component.class));
            game.open(player);
            room.click(player, 46, game::click);
            room.completeQuery();
            assert room.title(player, 22).contains("重试");
            status.set("waiting:4");
            room.click(player, 22, game::click);
            room.completeQuery();
            assert room.title(player, 4).startsWith("50 胜");
            room.click(player, 47, game::click);
            game.resetLobby();
            room.click(player, 49, game::click);
            assert room.title(player, 46).contains("战绩") : "跨局后应回到本局的玩家菜单";
            room.click(player, 46, game::click);
            game.resetLobby();
            room.completeQuery();
            assert room.title(player, 46).contains("战绩") : "迟到的上局结果不能打开旧战绩";
            room.click(player, 46, game::click);
            room.click(player, 49, game::click);
            var current = room.current(player);
            room.completeQuery();
            assert current == room.current(player) : "主动返回后忽略旧请求";
            System.out.println("PASS: 灵空准备取消、网络战绩返回原页、关闭、错误重试");
        }
    }
}
