package cn.caotaicup.network;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.replay.MenuRoom;
import java.util.HashMap;
import java.util.function.Supplier;
import java.util.logging.Logger;
import org.bukkit.Material;
import org.bukkit.event.player.PlayerJoinEvent;
import org.bukkit.plugin.java.JavaPlugin;

import static cn.caotaicup.replay.MenuRoom.inject;
import static org.mockito.Mockito.*;

public final class CushionMenuTest {
    public static void main(String[] args) throws Exception {
        try (var room = new MenuRoom()) {
            var red = room.player("Red", false);
            var blue = room.player("Blue", false);
            var mode = mock(NetworkGame.Mode.class);
            when(mode.waitingForPlayers()).thenReturn(true);
            when(mode.canReady(any())).thenReturn(true);
            when(mode.team(red)).thenReturn("RED");
            when(mode.team(blue)).thenReturn("BLUE");
            when(room.route.currentGame()).thenReturn("坐垫战争 回合制");
            var game = mock(NetworkGame.class, CALLS_REAL_METHODS);
            var session = new NetworkSession((id, enabled) -> {}, () -> {});
            var plugin = mock(JavaPlugin.class);
            var log = Logger.getAnonymousLogger();
            log.setUseParentHandlers(false);
            when(plugin.getLogger()).thenReturn(log);
            inject(game, "owner", plugin);
            inject(game, "core", mock(CaotaiCupCore.class));
            inject(game, "menu", room.route);
            inject(game, "mode", mode);
            inject(game, "session", session);
            inject(game, "command", "cw");
            inject(game, "state", (Supplier<String>) () -> "waiting:0:0:RED");
            inject(game, "managers", new HashMap<>());
            game.cushionMenu(() -> 1, (player, page) -> {});
            game.compass(8, player -> true, item -> item);
            game.open(red);
            game.open(blue);
            room.click(red, 22, game::click);
            room.click(blue, 22, game::click);
            assert session.remaining() == 100 && room.title(red, 22).contains("取消");

            var late = room.player("Visitor", false);
            var join = mock(PlayerJoinEvent.class);
            when(join.getPlayer()).thenReturn(late);
            game.join(join);
            game.open(late);
            room.refresh();
            assert session.remaining() == 0 && !session.prepared(red.getUniqueId());
            assert room.hand(red, 7) == Material.LIGHT_GRAY_DYE;
            assert room.title(red, 22).contains("未准备") && room.title(blue, 22).contains("未准备")
                    : "倒计时取消后，仍打开的队员菜单应与热栏同步";
            assert room.title(late, 22).contains("已满") : "未选队的玩家不能收到队员的准备按钮";
            room.click(red, 22, game::click);
            room.click(blue, 22, game::click);
            assert session.remaining() == 100 : "原菜单应能一次点击重新准备";
            System.out.println("PASS: 坐垫候场加入、倒数取消、准备按钮与染料同步、原位重新准备");
        }
    }
}
