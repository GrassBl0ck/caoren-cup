package cn.caoren.spiritsky;

import cn.caotaicup.network.NetworkGame;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.entity.Player;
import java.util.UUID;

public final class SkyNetwork extends SpiritSkyPlugin implements NetworkGame.Mode {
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
        network.skyMenu(() -> game.testMode, player -> {
            Member m = game.member(player);
            return m != null && m.ready;
        });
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

    @Override public boolean waitingForPlayers() {
        return game.state == Rules.State.LOBBY || game.state == Rules.State.COUNTDOWN;
    }

    @Override public String team(Player player) {
        Member m = game.member(player);
        if (m == null || m.observer || m.away || m.side == null || game.state == Rules.State.ENDING) return null;
        return m.side.name();
    }

    @Override public String startMatch() {
        if (!waitingForPlayers() || switching()) return "当前不能开局。";
        if (!game.validRoster(false)) return "请检查参赛人数、队伍和职业配置。";
        game.start(false);
        return null;
    }

    @Override public void revokeReady(Player player) {
        Member member = game.member(player);
        if (member == null || !member.ready || !waitingForPlayers()) return;
        member.ready = false;
        game.cancelCountdown();
    }

    @Override public void withdraw(Player player) {
        Member m = game.member(player);
        if (!game.running() || m == null || m.observer) return;
        game.disconnect(m);
        game.fleet.retire(m);
        m.observer = true;
        m.side = null;
        m.role = null;
        game.ghost(m);
    }

    @Override void leave(Player player) {
        if (game.running()) network.back(player);
        else game.leave(player);
    }

    @Override void rosterChanged(Player player) { network.changed(player); }
    @Override void matchStarted() { network.started(!game.testMode); }
    @Override void matchEnded(String winner) { network.ended(winner); }
    @Override void stationDeployed(UUID id) { network.action(id); }
    @Override boolean networked() { return true; }
    @Override boolean switching() { return network != null && network.busy(); }

    @Override public void onDisable() {
        if (network != null) network.close();
        super.onDisable();
    }
}
