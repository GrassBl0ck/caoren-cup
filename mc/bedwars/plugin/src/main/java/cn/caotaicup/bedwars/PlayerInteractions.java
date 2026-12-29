package cn.caotaicup.bedwars;

import com.destroystokyo.paper.event.entity.ProjectileCollideEvent;
import com.destroystokyo.paper.event.player.PlayerPickupExperienceEvent;
import io.papermc.paper.event.player.PrePlayerAttackEntityEvent;
import java.io.IOException;
import java.util.HashMap;
import java.util.Map;
import java.util.UUID;
import org.bukkit.Material;
import org.bukkit.Sound;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.entity.EntityDamageByEntityEvent;
import org.bukkit.event.player.PlayerAttemptPickupItemEvent;
import org.bukkit.event.player.PlayerInteractEntityEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.player.PlayerMoveEvent;
import org.bukkit.event.player.PlayerPickupArrowEvent;
import org.bukkit.event.player.PlayerQuitEvent;
import org.bukkit.event.player.PlayerToggleFlightEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.util.Vector;

/** Interactions that must be intercepted before vanilla damage or item handling. */
final class PlayerInteractions implements Listener {
    private final BedWarsPlugin plugin;
    private final RoundEvents events;
    private final Map<UUID, Long> nextBump = new HashMap<>();

    PlayerInteractions(BedWarsPlugin plugin, RoundEvents events) {
        this.plugin = plugin;
        this.events = events;
    }

    private boolean waiting(Player player) {
        if (!plugin.ready() || !plugin.active(player) || player.getWorld() != plugin.waiting().getWorld()) return false;
        return plugin.match().phase() == BedWarsMatch.Phase.WAITING;
    }

    private boolean watching(Player player) {
        return plugin.active(player) && plugin.ready() && plugin.match().phase() != BedWarsMatch.Phase.WAITING
                && player.getWorld() == plugin.world() && !events.alive(player);
    }

    @EventHandler(priority = EventPriority.LOWEST, ignoreCancelled = true)
    public void attack(PrePlayerAttackEntityEvent event) {
        Player attacker = event.getPlayer();
        if (!plugin.active(attacker)) return;
        if (!events.alive(attacker)) {
            event.setCancelled(true);
            if (event.willAttack() && event.getAttacked() instanceof Player target
                    && waiting(attacker) && waiting(target)) bump(attacker, target);
        } else if (attacker.isBlocking() || event.getAttacked() instanceof Player target && watching(target)) {
            event.setCancelled(true);
        }
    }

    private void bump(Player attacker, Player target) {
        long now = plugin.gameMillis();
        if (nextBump.getOrDefault(target.getUniqueId(), 0L) > now) return;
        nextBump.put(target.getUniqueId(), now + 350);
        Vector push = target.getLocation().subtract(attacker.getLocation()).toVector().setY(0);
        if (push.lengthSquared() < .001) push = attacker.getLocation().getDirection().setY(0);
        if (push.lengthSquared() > .001) push.normalize().multiply(.32);
        target.setVelocity(push.setY(.19));
        target.playHurtAnimation(attacker.getYaw() - target.getYaw());
        for (Player listener : new Player[]{attacker, target}) {
            listener.playSound(target.getLocation(), Sound.ENTITY_PLAYER_ATTACK_WEAK,
                    plugin.core().volume(listener) * .45f, 1.15f);
        }
    }

    @EventHandler public void quit(PlayerQuitEvent event) {
        nextBump.remove(event.getPlayer().getUniqueId());
    }

    @EventHandler(priority = EventPriority.LOWEST, ignoreCancelled = true)
    public void damage(EntityDamageByEntityEvent event) {
        if (event.getDamager() instanceof Player attacker && plugin.active(attacker)
                && (!events.alive(attacker) || attacker.isBlocking())) event.setCancelled(true);
    }

    @EventHandler(ignoreCancelled = true)
    public void flight(PlayerToggleFlightEvent event) {
        if (!event.isFlying() && watching(event.getPlayer())) event.setCancelled(true);
    }

    @EventHandler(ignoreCancelled = true)
    public void move(PlayerMoveEvent event) {
        Player player = event.getPlayer();
        if (!event.hasChangedPosition() || !plugin.active(player) || !plugin.ready()) return;
        if (waiting(player) && event.getTo().getY() < plugin.waiting().getY() - 2) {
            event.setTo(plugin.waiting());
            player.setFallDistance(0);
            player.setVelocity(new Vector());
        } else if (watching(player) && event.getTo().getY() < plugin.map().buildMin()) {
            try {
                events.returnToFlight(player);
            } catch (IOException error) {
                plugin.fail(error);
            }
        }
    }

    @EventHandler public void pickup(PlayerAttemptPickupItemEvent event) {
        if (plugin.active(event.getPlayer()) && !events.alive(event.getPlayer())) event.setCancelled(true);
    }

    @EventHandler public void arrow(PlayerPickupArrowEvent event) {
        if (plugin.active(event.getPlayer()) && !events.alive(event.getPlayer())) event.setCancelled(true);
    }

    @EventHandler public void experience(PlayerPickupExperienceEvent event) {
        if (plugin.active(event.getPlayer()) && !events.alive(event.getPlayer())) event.setCancelled(true);
    }

    @EventHandler public void collide(ProjectileCollideEvent event) {
        if (event.getCollidedWith() instanceof Player player && watching(player)) event.setCancelled(true);
    }

    @EventHandler public void interact(PlayerInteractEntityEvent event) {
        if (plugin.active(event.getPlayer()) && !events.alive(event.getPlayer())) event.setCancelled(true);
    }

    @EventHandler public void offhand(PlayerInteractEvent event) {
        if (event.getHand() == EquipmentSlot.OFF_HAND && event.getMaterial() == Material.WOODEN_SWORD
                && plugin.active(event.getPlayer())) event.setUseItemInHand(org.bukkit.event.Event.Result.DENY);
    }
}
