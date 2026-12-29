package com.caoren.cushionwars.probe;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.core.ChatIcon;
import cn.caotaicup.network.NetworkGame;
import com.caoren.cushionwars.game.GamePhase;
import org.bukkit.GameRules;
import org.bukkit.Material;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.entity.EntityShootBowEvent;
import org.bukkit.event.player.PlayerQuitEvent;

public final class TurnNetwork extends CushionWarsProbePlugin implements NetworkGame.Mode, Listener {
    private final TurnPause pause = new TurnPause();
    private NetworkGame network;

    @Override public void onEnable() {
        ProbeText.networkNotice = ChatIcon.CUSHION_A::line;
        ProbeText.commonNotice = ChatIcon.CUP::line;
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
            getServer().getPluginManager().registerEvents(this, this);
            getServer().getScheduler().runTaskTimer(this, this::followTeammates, 1, 5);
            network.compass(8, player -> !game().running() && !game().editing(player)
                    && arena().inWorld(player.getLocation()), lobby()::markMenu);
            network.cushionMenu(() -> state().teamSize(), (player, page) -> {
                if (game().running()) pauseButtons(player, page);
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

    private boolean eliminated(Player viewer) {
        return game().running() && !game().bypassDismount() && game().eliminated(viewer.getUniqueId());
    }

    private boolean teammate(Player viewer, Player target) {
        return viewer != target && target.isOnline() && !target.isDead() && game().participant(target)
                && !game().eliminated(target.getUniqueId())
                && state().sideOf(target.getUniqueId()) == state().sideOf(viewer.getUniqueId());
    }

    private void followTeammates() {
        if (!game().running() || game().phase() == GamePhase.INTRO) return;
        var online = arena().world().getPlayers();
        for (Player viewer : online) {
            if (!eliminated(viewer) || viewer.getGameMode() != org.bukkit.GameMode.SPECTATOR || viewer.isDead()) continue;
            if (viewer.getSpectatorTarget() instanceof Player target && teammate(viewer, target)) continue;
            online.stream().filter(target -> teammate(viewer, target)).findFirst().ifPresent(target ->
                    game().allowDismount(() -> viewer.setSpectatorTarget(target)));
        }
    }

    @EventHandler public void startWatching(com.destroystokyo.paper.event.player.PlayerStartSpectatingEntityEvent event) {
        Player viewer = event.getPlayer();
        if (eliminated(viewer) && (!(event.getNewSpectatorTarget() instanceof Player target) || !teammate(viewer, target))) {
            event.setCancelled(true);
        }
    }

    @EventHandler public void stopWatching(com.destroystokyo.paper.event.player.PlayerStopSpectatingEntityEvent event) {
        if (eliminated(event.getPlayer())) event.setCancelled(true);
    }

    private void pauseButtons(Player player, NetworkGame.Page page) {
        var id = player.getUniqueId();
        if (!page.admin() && game().participant(player)) {
            if (pause.requested(id)) {
                page.action(28, Material.RED_DYE, "撤回暂停申请（次数不返还）", () -> {
                    if (pause.cancel(id)) network.announce(player.getName() + " 已取消暂停。");
                });
            } else if (pause.available(id)) {
                page.action(28, Material.CLOCK, "申请回合间暂停（每局一次，最多60秒）", () -> {
                    if (game().running() && game().participant(player) && pause.request(id)) {
                        network.announce(player.getName() + (game().phase() == GamePhase.PAUSED
                                ? " 已加入本次暂停，结束时间不变。" : " 已申请本轮结束后暂停。"));
                    }
                });
            } else page.button(28, Material.GRAY_DYE, "本局暂停次数已用完", null);
        }
        if (page.admin() && pause.pending()) {
            page.action(32, Material.MILK_BUCKET, "立即清除全部暂停", () -> {
                if (!pause.pending()) return;
                pause.clear();
                network.announce("已清除全员暂停，立即生效。");
            });
        }
    }

    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void shot(EntityShootBowEvent event) {
        if (event.getEntity() instanceof Player player && game().canAct(player)) {
            network.action(player.getUniqueId());
        }
    }

    @EventHandler public void quit(PlayerQuitEvent event) { pause.cancel(event.getPlayer().getUniqueId()); }

    @Override public boolean waitingForPlayers() { return !game().running() && !game().editing(); }
    @Override public String team(Player player) {
        var side = state().sideOf(player.getUniqueId());
        return side == null || game().eliminated(player.getUniqueId()) ? null : side.name();
    }

    @Override public String startMatch() { return game().start(); }
    @Override public void withdraw(Player player) {
        pause.cancel(player.getUniqueId());
        game().eliminate(player);
    }
    @Override public void rosterChanged(Player player) { network.changed(player); }
    @Override public void resized() {
        network.resetLobby();
        network.announceCommon("人数已改为 " + state().teamSize() + "v" + state().teamSize() + "，立即生效，请重新准备。");
    }
    @Override public boolean pauseRequested() { return pause.pending(); }
    @Override public void clearPause() { pause.clear(); }
    @Override public void matchStarted() { pause.reset(); network.started(true); }
    @Override public void matchEnded(String winner) { pause.reset(); network.ended(winner); }
    @Override public boolean networked() { return true; }
    @Override public boolean switching() { return network != null && network.busy(); }
    @Override public void onDisable() {
        if (network != null) network.close();
        super.onDisable();
        ProbeText.networkNotice = null;
        ProbeText.commonNotice = null;
    }
}
