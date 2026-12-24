package com.caoren.cushionwars.probe;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.network.NetworkGame;
import com.caoren.cushionwars.game.GamePhase;
import org.bukkit.GameRules;

public final class TurnNetwork extends CushionWarsProbePlugin {
    private NetworkGame network;

    @Override public void onEnable() {
        super.onEnable();
        network = new NetworkGame(this, "cushion_a", "cw", "cushionwars.match");
        // Run after the original first-tick arena restoration.
        getServer().getScheduler().runTask(this, () -> {
            if (lobby() == null || !arena().verify().isEmpty()) {
                throw new IllegalStateException("回合制棋盘未就绪");
            }
            var world = arena().world();
            CaotaiCupCore.configureMinigame(world);
            // The standalone cw-entry pack also contains legacy travel hooks. Apply only its arena rules.
            world.setGameRule(GameRules.ADVANCE_TIME, false);
            world.setGameRule(GameRules.SPAWN_MONSTERS, false);
            world.setGameRule(GameRules.KEEP_INVENTORY, true);
            world.setGameRule(GameRules.NATURAL_HEALTH_REGENERATION, false);
            world.setGameRule(GameRules.FALL_DAMAGE, true);
            world.setGameRule(GameRules.SHOW_DEATH_MESSAGES, true);
            world.setGameRule(GameRules.IMMEDIATE_RESPAWN, false);
            world.setGameRule(GameRules.RESPAWN_RADIUS, 0);
            world.setTime(6000);
            world.setSpawnLocation(arena().lobby());
            network.compass(4, player -> !game().running() && !game().editing(player)
                    && arena().inWorld(player.getLocation()), lobby()::markMenu);
            network.cushionMenu(() -> state().teamSize(), (player, page) -> {
                if (game().phase() == GamePhase.INTRO && page.admin()) {
                    page.button(13, org.bukkit.Material.CLOCK, "跳过开场介绍", "skip");
                }
            });
            network.ready(this::checkpoint, () -> {
                if (checkpoint() == null) return false;
                if (game().running()) game().stop("切换玩法");
                return !game().running();
            });
        });
    }

    private String checkpoint() {
        if (game().editing() || game().phase() == GamePhase.RESOLVE) return null;
        String phase = game().running() ? game().phase().name() : "waiting";
        return phase + ":" + game().matchId() + ":" + game().round() + ":" + game().activeSide();
    }

    @Override public boolean switching() { return network != null && network.switching(); }
}
