package com.caoren.cushionwars.game;
import com.caoren.cushionwars.probe.*;
import java.util.*;
import net.kyori.adventure.bossbar.BossBar;
import net.kyori.adventure.text.Component;
import org.bukkit.Bukkit;
import org.bukkit.entity.Player;
import org.bukkit.scheduler.BukkitRunnable;
public final class GameHud extends BukkitRunnable {
    private final CushionWarsProbePlugin plugin;
    private int previousHolder;
    public GameHud(CushionWarsProbePlugin plugin){this.plugin=plugin;}
    public List<Component> lines(Player player) {
        GameManager game = plugin.game();
        UUID id = player.getUniqueId();
        Side side = plugin.state().sideOf(id);
        List<String> text = new ArrayList<>();
        text.add("状态：" + (game.editing(player) ? "地图编辑" : game.stage()));
        text.add("队伍：" + (side == null ? game.running() ? "旁观" : "未入队" : GameManager.name(side)));
        text.add("每队 " + plugin.state().teamSize() + " 人");
        String counts = "红 " + game.aliveCount(Side.RED) + "  蓝 " + game.aliveCount(Side.BLUE);
        if (!game.running()) {
            text.add("已入队：" + counts);
            if (side == null && !game.editing(player)) text.add("右键羊毛选队");
        } else {
            text.add("存活：" + counts);
            if (game.phase() == GamePhase.ACTION && side != null && !game.eliminated(id)) {
                text.add("个人行动点：" + plugin.state().personalAp(id));
                text.add("全队共享：" + plugin.state().sharedAp(side));
                text.add("生命：" + (int)Math.ceil(player.getHealth()));
            }
            if (game.eliminated(id)) text.add("已淘汰，正在旁观");
            if (game.round() >= 6 && MatchRules.radius(BoardLayout.half(plugin.state().teamSize()),
                    game.round() + 1) < plugin.arena().radius()) text.add("下一回合缩圈");
            if (game.phase() != GamePhase.INTRO) {
                text.add("中央：红 " + plugin.arena().centerCount(Side.RED) + "/9  蓝 "
                        + plugin.arena().centerCount(Side.BLUE) + "/9");
            }
        }
        return text.stream().<Component>map(Component::text).toList();
    }

    @Override public void run() {
        GameManager game = plugin.game();
        int holder = game.running() && game.phase() != GamePhase.INTRO ? plugin.arena().holder() : 0;
        if (holder != 0 && holder != previousHolder) {
            game.announce((holder == 1 ? "红队" : "蓝队") + "占满中央", "另一队还有一次完整行动可以夺回", 50, 80);
        }
        previousHolder = holder;
        for (Player player : Bukkit.getOnlinePlayers()) {
            if (!plugin.arena().inWorld(player.getLocation())) continue;
            game.enforceWaiting(player);
            plugin.lobby().sidebar(player, lines(player));
            if (!game.running()) continue;
            boolean action = game.phase() == GamePhase.ACTION;
            BossBar.Color color = !action ? BossBar.Color.YELLOW
                    : game.activeSide() == Side.RED ? BossBar.Color.RED : BossBar.Color.BLUE;
            String title = action ? "第 " + game.round() + " 回合  " + game.stage() : game.stage();
            plugin.lobby().bar(player, title + "  " + game.remainingSeconds() + " 秒", game.progress(), color);
            UUID id = player.getUniqueId();
            if (!action || game.eliminated(id) || plugin.state().sideOf(id) != game.activeSide()) continue;
            player.sendActionBar(Component.text(game.confirmed(id)
                    ? "正在等待队友，右键时钟可撤回"
                    : "空手右键己方空坐垫换座，右键时钟结束行动"));
        }
    }
}
