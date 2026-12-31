package cn.caotaicup.terrain;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.players.SnapshotStore;
import cn.caotaicup.replay.MenuRoom;
import java.util.HashMap;
import java.util.HashSet;
import org.bukkit.Material;
import org.bukkit.event.player.PlayerQuitEvent;

import static cn.caotaicup.replay.MenuRoom.inject;
import static org.mockito.Mockito.*;

public final class TerrainMenuTest {
    // Stop at the first map selection rather than generating a world.
    private static final class Starting extends Error {}

    public static void main(String[] args) throws Exception {
        try (var room = new MenuRoom()) {
            var game = mock(TerrainPlugin.class, CALLS_REAL_METHODS);
            inject(game, "members", new HashMap<>());
            inject(game, "ready", new HashSet<>());
            inject(game, "snapshots", mock(SnapshotStore.class));
            game.maps = room.maps;
            game.route = room.route;
            game.core = mock(CaotaiCupCore.class);
            game.controls = new Controls(game);
            doReturn(true).when(game).isEnabled();
            doThrow(Starting.class).when(room.maps).take(any());
            var first = room.player("First", false);
            var host = room.player("Host", true);
            var third = room.player("Third", false);
            game.members.put(first.getUniqueId(), first);
            game.members.put(host.getUniqueId(), host);
            game.members.put(third.getUniqueId(), third);
            game.controls.open(first);
            game.controls.open(host);
            room.click(first, 22, game.controls::click);
            room.click(host, 22, game.controls::click);
            assert room.title(host, 22).contains("2/3");
            game.back(first);
            assert room.hand(first, 7) == Material.LIGHT_GRAY_DYE && room.title(host, 22).contains("1/3")
                    : "回厅尚未到达时，准备人数和热栏应同步";
            room.click(first, 22, game.controls::click);

            var quit = mock(PlayerQuitEvent.class);
            when(quit.getPlayer()).thenReturn(third);
            when(room.route.arcadeEnabled()).thenReturn(true);
            game.quit(quit);
            verify(room.maps, never()).take(any());
            assert room.title(host, 22).contains("2/2");
            game.members.put(third.getUniqueId(), third);
            when(room.route.arcadeEnabled()).thenReturn(false);
            try {
                game.quit(quit);
                throw new AssertionError("剩余两人已准备，普通版应进入开局流程");
            } catch (Starting expected) {
                verify(room.maps).take(any());
            }

            for (int index = 0; index < 11; index++) {
                var extra = room.player("P" + index, false);
                game.members.put(extra.getUniqueId(), extra);
            }
            game.run(first, "ready");
            assert !game.ready.contains(first.getUniqueId()) : "超出容量时应允许取消准备";
            game.run(first, "ready");
            assert !game.ready.contains(first.getUniqueId());
            System.out.println("PASS: 地形武器回厅、候场人数变化、分类与普通两种开局、超员取消");
        }
    }
}
