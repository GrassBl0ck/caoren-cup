package com.caoren.cushionwars.realtime;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.network.NetworkGame;
import com.caoren.cushionwars.realtime.rules.MatchEngine;
import org.bukkit.Material;
import org.bukkit.entity.Player;

public final class RealtimeNetwork extends CushionWarsRealtimePlugin {
    @Override protected String mapId() { return MAP_ID; }

    @Override public void onEnable() {
        super.onEnable();
        if (!active()) return;
        var network = new NetworkGame(this, "cushion_b", "cwb", "cushionwarsb.match");
        getServer().getScheduler().runTask(this, () -> {
            if (!active()) return;
            CaotaiCupCore.configureMinigame(arena().world());
            arena().world().setGameRule(org.bukkit.GameRules.RESPAWN_RADIUS, 0);
            arena().world().setSpawnLocation(arena().lobby());
            manager().switching(network::switching);
            network.compass(8, player -> manager().engine().phase() == MatchEngine.Phase.WAITING
                    && !manager().editing(player) && arena().inWorld(player.getLocation()),
                    item -> items().mark(item, "menu"));
            network.cushionMenu(manager()::teamSize, this::spawnButtons);
            network.ready(this::checkpoint, () -> {
                if (checkpoint() == null) return false;
                if (manager().engine().phase() != MatchEngine.Phase.WAITING) {
                    if (manager().stop(null, "切换玩法") != null) return false;
                }
                return manager().canSwitch();
            });
        });
    }

    private void spawnButtons(Player player, NetworkGame.Page page) {
        var engine = manager().engine();
        var member = engine.player(player.getUniqueId().toString());
        if (engine.phase() != MatchEngine.Phase.WAITING || member == null || member.side() == null) return;
        var side = member.side();
        for (int number = 1; number <= engine.teamSize(); number++) {
            String name = manager().spawnOwner(side, number);
            String label = side.label() + "出生点 " + number;
            if (name == null) {
                page.button(26 + number, Material.WHITE_BED, label + " · 可选", "spawn " + number);
            } else if (engine.spawnIndex(member.id()) == number) {
                page.button(26 + number, Material.LIME_BED, label + " · 已选，点击取消", "spawn clear");
            } else {
                page.button(26 + number, Material.GRAY_BED, label + " · " + name, null);
            }
        }
    }

    private String checkpoint() {
        if (!manager().canSwitch()) return null;
        return switch (manager().engine().phase()) {
            case WAITING -> "waiting:" + manager().matchId();
            case PREPARE -> "prepare:" + manager().preparationDeadline();
            case RUNNING -> "running:" + manager().matchId();
            case ENDED, ABORTED -> null;
        };
    }
}
