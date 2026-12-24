package cn.caoren.spiritsky;

import cn.caotaicup.network.NetworkGame;
import org.bukkit.inventory.InventoryHolder;

public final class SkyNetwork extends SpiritSkyPlugin {
    private NetworkGame network;

    @Override public void onEnable() {
        super.onEnable();
        if (game == null || events == null) return;
        game.map.world.setGameRule(org.bukkit.GameRules.RESPAWN_RADIUS, 0);
        game.map.world.setSpawnLocation(game.map.lobby);
        network = new NetworkGame(this, "spiritsky", "sss", "caoren.spiritsky.admin");
        network.compass(8, player -> (game.state == Rules.State.LOBBY || game.state == Rules.State.COUNTDOWN)
                && player.getWorld() == game.map.world && !game.recoveryLocks.containsKey(player.getUniqueId()),
                item -> item);
        network.skyMenu(() -> game.testMode);
        network.ready(this::checkpoint, () -> {
            if (checkpoint() == null) return false;
            game.end("切换玩法，本局中止，无胜方。");
            return !game.running();
        });
    }

    private String checkpoint() {
        return switch (game.state) {
            case LOBBY -> "waiting:" + game.matchId;
            case COUNTDOWN -> "countdown:" + game.countdownAt;
            case RUNNING -> "running:" + game.matchId;
            case ENDING, FAULT -> null;
        };
    }

    @Override boolean platformMenu(InventoryHolder holder) {
        return network != null && network.owns(holder);
    }

    @Override boolean switching() { return network != null && network.switching(); }
}
