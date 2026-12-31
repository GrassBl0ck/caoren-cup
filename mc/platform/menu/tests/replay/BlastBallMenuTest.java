package cn.caotaicup.blastball;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.replay.MenuRoom;
import java.util.HashSet;
import java.util.LinkedHashMap;
import org.bukkit.Material;

import static cn.caotaicup.replay.MenuRoom.inject;
import static org.mockito.Mockito.*;

public final class BlastBallMenuTest {
    public static void main(String[] args) throws Exception {
        try (var room = new MenuRoom()) {
            var game = mock(BlastBallPlugin.class, CALLS_REAL_METHODS);
            inject(game, "bound", true);
            inject(game, "players", new LinkedHashMap<>());
            inject(game, "ready", new HashSet<>());
            inject(game, "teamChat", new HashSet<>());
            game.core = mock(CaotaiCupCore.class);
            game.display = mock(Presentation.class);
            game.maps = room.maps;
            game.route = room.route;
            game.visits = new Participants(game, null, null);
            game.menu = new GameMenu(game);
            var first = room.player("First", false);
            var last = room.player("Last", true);
            game.players.put(first.getUniqueId(), first);
            game.players.put(last.getUniqueId(), last);
            game.menu.open(first);
            game.menu.open(last);
            for (int pass = 0; pass < 2; pass++) {
                room.click(first, 22, game.menu::click);
                room.click(last, 22, game.menu::click);
                assert game.checkpoint().startsWith("countdown:");
                assert room.title(first, 22).contains("取消准备");
                room.click(first, 22, game.menu::click);
                assert game.checkpoint().startsWith("waiting:") : "第一次取消不能被倒计时吞掉";
                assert room.hand(first, 7) == Material.LIGHT_GRAY_DYE;
                assert room.title(last, 22).equals("取消准备（1/2）");
                room.click(last, 22, game.menu::click);
                assert game.ready.isEmpty();

                room.click(first, 22, game.menu::click);
                room.click(last, 22, game.menu::click);
                game.stop(last);
                assert room.title(first, 22).equals("准备（0/2）") && room.title(last, 22).equals("准备（0/2）");
                room.click(first, 22, game.menu::click);
                room.click(last, 22, game.menu::click);
                game.menu.back(first); // The proxy has not acknowledged the transfer.
                assert room.hand(first, 7) == Material.LIGHT_GRAY_DYE;
                assert room.title(last, 22).equals("取消准备（1/2）");
                room.click(last, 22, game.menu::click);
            }
            verify(room.route, times(2)).travel(first, true);
            inject(game, "generation", 1);
            room.click(first, 22, game.menu::click);
            assert game.ready.isEmpty() : "旧局按钮不能作用于下一局";
            System.out.println("PASS: 爆破球首击取消、管理员叫停、回厅延迟、旧局失效");
        }
    }
}
