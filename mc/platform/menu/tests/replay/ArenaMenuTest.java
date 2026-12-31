package cn.caotaicup.arena;

import cn.caotaicup.chain.ChainPlugin;
import cn.caotaicup.replay.MenuRoom;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import org.bukkit.Material;

import static cn.caotaicup.replay.MenuRoom.inject;
import static org.mockito.Mockito.*;

public final class ArenaMenuTest {
    public static void main(String[] args) throws Exception {
        try (var room = new MenuRoom()) {
            var first = room.player("First", false);
            var host = room.player("Host", true);
            var game = mock(ChainPlugin.class, CALLS_REAL_METHODS);
            var type = ArenaPlugin.class;
            var ready = new HashSet<UUID>();
            inject(game, type, "joined", Set.of(first.getUniqueId(), host.getUniqueId()));
            inject(game, type, "ready", ready);
            inject(game, type, "title", "连锁爆破");
            inject(game, type, "id", "chain");
            inject(game, type, "returning", new HashMap<>());
            inject(game, type, "pausedAt", new HashMap<>());
            inject(game, type, "maps", room.maps);
            inject(game, type, "menu", room.route);
            doAnswer(call -> {
                Map<Integer, String> actions = call.getArgument(1);
                actions.put(10, "map1");
                return null;
            }).when(room.maps).display(any(), any(), any());
            var tick = type.getDeclaredMethod("tick");
            tick.setAccessible(true);

            game.onCommand(first, null, "chain", new String[0]);
            game.onCommand(host, null, "chain", new String[0]);
            for (int pass = 0; pass < 2; pass++) {
                room.click(first, 22, game::click);
                room.click(host, 22, game::click);
                assert ready.size() == 2;
                tick.invoke(game);
                game.onCommand(host, null, "chain", new String[]{"stop"});
                assert ready.isEmpty();
                assert room.title(first, 22).contains("未准备") && room.hand(first, 7) == Material.LIGHT_GRAY_DYE
                        : "叫停倒计时后，热栏和菜单都应显示未准备";
                room.click(first, 22, game::click);
                assert ready.contains(first.getUniqueId()) : "中止后原菜单应可直接再准备";
                game.onCommand(first, null, "chain", new String[]{"lobby"});
                assert room.hand(first, 7) == Material.LIGHT_GRAY_DYE && room.title(host, 4).contains("0/2");
            }
            verify(room.route, times(2)).travel(first, true);
            game.onCommand(host, null, "chain", new String[]{"admin"});
            game.onCommand(host, null, "chain", new String[]{"ready"});
            room.click(first, 22, game::click);
            tick.invoke(game);
            assert room.title(host, 22).contains("取消开局倒计时");
            room.click(host, 22, game::click);
            room.click(first, 22, game::click);
            assert room.title(host, 22).equals("开始对局") : "已取消的倒计时不应留有中止确认";
            System.out.println("PASS: 七款共用候场菜单，倒计时中止、重开、回厅未到达、管理确认失效");
        }
    }
}
