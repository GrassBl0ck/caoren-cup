package cn.caoren.spiritsky;

import cn.caotaicup.core.ChatIcon;
import cn.caotaicup.network.NetworkGame;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.entity.Player;
import java.util.UUID;

public final class SkyNetwork extends SpiritSkyPlugin implements NetworkGame.Mode {
    private NetworkGame network;

    @Override Component commonNotice(String text, NamedTextColor color) {
        return ChatIcon.CUP.line(color, text);
    }

    @Override Component notice(String text, NamedTextColor color) {
        return ChatIcon.SPIRITSKY.line(color, text);
    }

    @Override public void onEnable() {
        super.onEnable();
        if (game == null || events == null) return;
        game.map.world.setGameRule(org.bukkit.GameRules.RESPAWN_RADIUS, 0);
        game.map.world.setSpawnLocation(game.map.lobby);
        network = new NetworkGame(this, "spiritsky", "sss", "caoren.spiritsky.admin");
        network.compass(8, player -> (game.state == Rules.State.LOBBY || game.state == Rules.State.COUNTDOWN)
                && player.getWorld() == game.map.world && !game.recoveryLocks.containsKey(player.getUniqueId()),
                item -> item);
        game.menus.returnToMenu = network::open;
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

    @Override public boolean canReady(Player player) {
        Member m = game.member(player);
        return m != null && !m.observer && !m.away && m.role != null;
    }

    @Override public String selection(Player player) {
        Member m = game.member(player);
        if (m == null || m.away) return "选队和职业，或自由观战";
        if (m.observer) return "观战中，点击返回参赛";
        if (m.side == null) return "选择队伍和职业";
        String side = m.side == Rules.Side.RED ? "红队" : "蓝队";
        return side + "，" + (m.role == null ? "请选择职业" : Menus.roleName(m.role) + "，点击更换");
    }

    @Override public String startProblem() {
        if (game.validRoster(false)) return null;
        var entrants = game.members.values().stream().filter(m -> !m.away && !m.observer).toList();
        long missing = entrants.stream().filter(m -> m.side == null || m.role == null).count();
        if (missing > 0) return "还有 " + missing + " 人需要选好队伍和职业，或改为观战";
        if (game.testMode) return "至少要有一人选好队伍和职业";
        long red = entrants.stream().filter(m -> m.side == Rules.Side.RED).count();
        long blue = entrants.size() - red;
        if (red < 4 || blue < 4) return "正式局需要 4 对 4，当前红队 " + red + " 人，蓝队 " + blue + " 人";
        return "每队需有一名驾驶员，最多两名防守员";
    }

    @Override public String startMatch() {
        if (!waitingForPlayers() || switching()) return "当前不能开局。";
        String reason = startProblem();
        if (reason != null) return reason;
        game.start(false);
        return null;
    }

    @Override public void rosterLeft() {
        getServer().getScheduler().runTask(this, () -> game.menus.refreshWaiting(null));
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
        // Disconnecting a contestant schedules a respawn; a confirmed exit does not.
        m.observer = true;
        m.dead = false;
        m.respawnAt = 0;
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
    @Override boolean autoStart() { return network != null && !network.manualStart(); }
    @Override boolean switching() { return network != null && network.busy(); }

    @Override public void onDisable() {
        if (network != null) network.close();
        super.onDisable();
    }
}
