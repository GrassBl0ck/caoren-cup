package cn.caotaicup.bedwars;

import cn.caotaicup.replay.MenuRoom;
import java.sql.SQLException;
import java.util.logging.Logger;
import java.util.stream.IntStream;

import static cn.caotaicup.replay.MenuRoom.inject;
import static org.mockito.Mockito.*;

public final class BedWarsMenuTest {
    public static void main(String[] args) throws Exception {
        try (var room = new MenuRoom()) {
            var player = room.player("Player", false);
            var plugin = mock(BedWarsPlugin.class);
            var log = Logger.getAnonymousLogger();
            log.setUseParentHandlers(false);
            when(plugin.getLogger()).thenReturn(log);
            when(plugin.isEnabled()).thenReturn(true);
            var menu = mock(HistoryMenu.class, CALLS_REAL_METHODS);
            var history = mock(MatchHistory.class);
            inject(menu, "plugin", plugin);
            inject(menu, "history", history);
            inject(menu, "io", room.worker);
            var totals = mock(MatchHistory.Summary.class);
            var recent = IntStream.range(0, 50).mapToObj(i ->
                    new MatchHistory.Recent("地图" + i, 1000, MatchHistory.Outcome.WIN, 1, 0, 0)).toList();
            when(history.totals(any(), any())).thenReturn(totals);
            when(history.recent(any(), any())).thenReturn(recent);
            when(history.recent(any(), eq(MatchHistory.Scope.RETRO))).thenReturn(recent)
                    .thenThrow(new SQLException("模拟失败")).thenReturn(recent);
            menu.show(player);
            room.completeQuery();
            room.click(player, 2, menu::clicked);
            room.completeQuery();
            room.click(player, 53, menu::clicked);
            room.completeQuery();
            assert room.current(player) != null : "读取第二页失败后不应关闭战绩";
            assert room.title(player, 22).contains("重试") && room.title(player, 49).contains("返回");
            room.click(player, 22, menu::clicked);
            room.completeQuery();
            assert room.title(player, 9).contains("地图36") && room.title(player, 2).contains("当前");
            room.click(player, 47, menu::clicked);
            room.completeQuery();
            room.click(player, 47, menu::clicked);
            room.completeQuery();
            assert room.title(player, 9).contains("地图36") && room.title(player, 2).contains("当前");
            System.out.println("PASS: 起床复古第二页重试、排行榜来回保留模式和页码");
        }
    }
}
