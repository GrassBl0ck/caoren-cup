package com.caoren.cushionwars.realtime;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.core.ChatIcon;
import cn.caotaicup.network.NetworkGame;
import com.caoren.cushionwars.realtime.rules.MatchEngine;
import org.bukkit.Material;
import org.bukkit.entity.Player;

public final class RealtimeNetwork extends CushionWarsRealtimePlugin implements NetworkGame.Mode, MatchManager.NetworkHooks {
    private NetworkGame network;
    @Override protected String mapId() { return MAP_ID; }

    @Override public void onEnable() {
        Messages.networkNotice = ChatIcon.CUSHION_B::line;
        Messages.commonNotice = ChatIcon.CUP::line;
        super.onEnable();
        if (!active()) return;
        network = new NetworkGame(this, "cushion_b", "cwb", "cushionwarsb.match");
        getServer().getScheduler().runTask(this, () -> {
            if (!active()) return;
            CaotaiCupCore.configureMinigame(arena().world());
            arena().world().setGameRule(org.bukkit.GameRules.RESPAWN_RADIUS, 0);
            arena().world().setSpawnLocation(arena().lobby());
            manager().switching(network::busy);
            manager().network(this);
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
        // Keep the entire spawn row together and leave slot 31 free for the start button.
        int firstSlot = network.manualStart() ? 36 : 27;
        for (int number = 1; number <= engine.teamSize(); number++) {
            int slot = firstSlot + number - 1;
            String name = manager().spawnOwner(side, number);
            String label = side.label() + "出生点 " + number;
            if (name == null) {
                page.button(slot, Material.WHITE_BED, label + "（空位）", "spawn " + number);
            } else if (engine.spawnIndex(member.id()) == number) {
                page.button(slot, Material.LIME_BED, label + "（已选，点击取消）", "spawn clear");
            } else {
                page.button(slot, Material.GRAY_BED, label + "：" + name, null);
            }
        }
    }

    @Override public boolean waitingForPlayers() {
        return manager().engine().phase() == MatchEngine.Phase.WAITING && !manager().editing();
    }
    @Override public String team(Player player) {
        var state = manager().engine().player(player.getUniqueId().toString());
        if (state == null || state.side() == null || state.spectator()) return null;
        return state.side().name();
    }
    @Override public String startMatch() { return manager().start(null); }
    @Override public void withdraw(Player player) { manager().onQuit(player); }
    @Override public void changed(Player player) { network.changed(player); }
    @Override public void resized() { network.resetLobby(); }
    @Override public void started() { network.started(true); }
    @Override public void ended(String winner) { network.ended(winner); }
    @Override public void placed(java.util.UUID player) { network.action(player); }

    @Override public void onDisable() {
        if (network != null) network.close();
        super.onDisable();
        Messages.networkNotice = null;
        Messages.commonNotice = null;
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
