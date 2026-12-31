package cn.caotaicup.lobby;

import cn.caotaicup.menu.ArcadeCatalog.Game;
import cn.caotaicup.replay.MenuRoom;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Set;
import java.util.logging.Logger;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.World;
import org.bukkit.configuration.ConfigurationSection;
import org.bukkit.configuration.file.FileConfiguration;
import org.bukkit.event.block.Action;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.inventory.EquipmentSlot;

import static cn.caotaicup.replay.MenuRoom.inject;
import static org.mockito.Mockito.*;

public final class LobbyMenuTest {
    public static void main(String[] args) throws Exception {
        try (var room = new MenuRoom()) {
            var lobby = mock(CaotaiCupLobby.class, CALLS_REAL_METHODS);
            var visitor = room.player("Visitor", false);
            var host = room.player("Host", true);
            var modes = new LinkedHashMap<String, String>();
            modes.put("bedwars", "起床战争");
            modes.put("chain", "连锁爆破");
            inject(lobby, "members", Set.of(visitor.getUniqueId(), host.getUniqueId()));
            inject(lobby, "menu", room.route);
            doReturn(new java.io.File(".")).when(lobby).getDataFolder();
            when(room.route.games()).thenReturn(modes);
            when(room.route.currentGame()).thenReturn("起床战争");
            when(room.route.supports(anyString())).thenAnswer(call -> modes.containsKey(call.getArgument(0)));
            var requests = new ArrayList<String>();
            when(room.route.switchAction()).thenReturn((actor, key) -> requests.add(key));
            when(room.route.arcadeSelection()).thenReturn((actor, game) -> requests.add(game.key()));
            var compass = mock(PlayerInteractEvent.class);
            when(compass.getHand()).thenReturn(EquipmentSlot.HAND);
            when(compass.getAction()).thenReturn(Action.RIGHT_CLICK_AIR);
            when(compass.getMaterial()).thenReturn(Material.COMPASS);
            for (int pass = 1; pass <= 2; pass++) {
                when(compass.getPlayer()).thenReturn(visitor);
                lobby.use(compass);
                var before = room.current(visitor);
                room.click(visitor, 23, lobby::click);
                assert requests.isEmpty() && before == room.current(visitor) : "预览不应关闭菜单";
                room.click(visitor, 21, lobby::click);
                verify(room.route, times(pass)).travel(visitor, false);
                when(compass.getPlayer()).thenReturn(host);
                lobby.use(compass);
                room.click(host, 23, lobby::click);
                assert requests.equals(List.of("chain"));
                requests.clear();
            }

            var config = mock(FileConfiguration.class);
            var landing = mock(ConfigurationSection.class);
            when(config.getConfigurationSection("halls.team")).thenReturn(landing);
            when(landing.isInt(anyString())).thenReturn(true);
            doReturn(config).when(lobby).getConfig();
            var log = Logger.getAnonymousLogger();
            log.setUseParentHandlers(false);
            doReturn(log).when(lobby).getLogger();
            var halls = new ArcadeHalls(lobby, mock(World.class));
            when(host.getLocation()).thenReturn(mock(Location.class));
            inject(lobby, "halls", halls);
            inject(lobby, "catalog", List.of(
                    new Game("bedwars", "team", true, "起床战争", "RED_BED", "守家", "规则", 0),
                    new Game("chain", "arena", true, "连锁爆破", "TNT", "躲避", "规则", 0),
                    new Game("terrain", "arena", true, "地形武器", "GRASS_BLOCK", "跳跃", "规则", 0),
                    new Game("duel", "team", false, "战桥", "GOLD_BLOCK", "抢点", "规则", 38)));
            lobby.use(compass);
            var page = (ArcadePage) room.current(host).getHolder();
            assert page.action(10, true) == null && page.action(12, true) != null;
            room.click(host, 10, lobby::click);
            assert room.current(host).getItem(4) == null : "没有配置主题厅时，不应展示传送按钮";
            assert room.current(host).getItem(12) == null : "未登记的玩法不应出现在原创分类";
            room.click(host, 11, lobby::click);
            assert requests.equals(List.of("chain"));
            lobby.use(compass);
            room.click(host, 12, lobby::click);
            assert room.current(host).getItem(4) != null && room.current(host).getItem(11) == null;
            room.click(host, 45, lobby::click);
            room.click(host, 28, lobby::click);
            assert room.title(host, 22).contains("暂时没有开放");
            System.out.println("PASS: 大厅指南针、普通与管理操作、已登记玩法、分类与主题厅");
        }
    }
}
