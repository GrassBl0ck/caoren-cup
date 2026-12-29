package cn.caotaicup.core;

import com.destroystokyo.paper.event.player.PlayerJumpEvent;
import java.util.HashMap;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import org.bukkit.Bukkit;
import org.bukkit.GameMode;
import org.bukkit.entity.Player;
import org.bukkit.entity.Projectile;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.entity.EntityDamageEvent;
import org.bukkit.event.entity.PlayerDeathEvent;
import org.bukkit.event.entity.ProjectileLaunchEvent;
import org.bukkit.potion.PotionEffectType;

/** Only real, accepted server events. Never infer hits from swings or a score from a teleport. */
final class SharedEffects implements Listener {
    private static final Set<String> MODES = Set.of("bedwars", "terrain", "blastball", "chain", "gravity",
            "disaster", "ricochet", "grapple", "devour", "vector", "crossage", "spiritsky", "cushion_a", "cushion_b");

    private record Trace(Player shooter, Projectile projectile, int style, int start) {}
    private final Map<UUID, Trace> traces = new HashMap<>();
    private final GameEffects effects;
    private final String mode;
    private int tick;

    SharedEffects(GameEffects effects, String mode) {
        this.effects = effects;
        this.mode = mode;
    }

    boolean enabled() { return MODES.contains(mode); }

    private boolean eligible(Player player) {
        return player.isOnline() && Bukkit.getPlayer(player.getUniqueId()) == player
                && !player.isFlying() && !player.isInvisible() && !player.hasPotionEffect(PotionEffectType.INVISIBILITY)
                && player.getGameMode() != GameMode.SPECTATOR;
    }

    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void jump(PlayerJumpEvent event) {
        Player player = event.getPlayer();
        if (eligible(player)) effects.play(player, event.getFrom().clone().add(0, .12, 0),
                Effect.JUMP, effects.style(player, Effect.JUMP));
    }

    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void hurt(EntityDamageEvent event) {
        if (mode.equals("bedwars") || event.getFinalDamage() <= 0) return;
        if (event.getEntity() instanceof Player player && eligible(player) && event.getFinalDamage() < player.getHealth()) {
            effects.personal(player, Effect.HIT);
        }
    }

    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void died(PlayerDeathEvent event) {
        if (mode.equals("bedwars")) return;
        Player player = event.getEntity();
        if (!eligible(player)) return;
        effects.personal(player, Effect.DEATH);
        Player killer = player.getKiller();
        if (killer != null && killer != player && eligible(killer) && killer.getWorld() == player.getWorld()
                && killer.canSee(player) && killer.hasLineOfSight(player)) {
            effects.personal(killer, Effect.KILL);
            effects.chime(killer, effects.style(killer, Effect.SOUND));
        }
    }

    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void launch(ProjectileLaunchEvent event) {
        if (mode.equals("bedwars") || traces.size() >= 96) return;
        Projectile shot = event.getEntity();
        if (!(shot.getShooter() instanceof Player player) || !eligible(player)) return;
        int style = effects.style(player, Effect.TRAIL);
        if (style != 0) traces.put(shot.getUniqueId(), new Trace(player, shot, style, tick));
    }

    void tick(int now) {
        tick = now;
        if (traces.isEmpty() || now % 2 != 0) return;
        traces.values().removeIf(trace -> {
            Projectile shot = trace.projectile;
            if (now - trace.start > 100 || !shot.isValid() || shot.isOnGround() || !eligible(trace.shooter)
                    || shot.getWorld() != trace.shooter.getWorld() || !trace.shooter.canSee(shot)) return true;
            effects.trail(trace.shooter, shot.getLocation(), trace.style);
            return false;
        });
    }

    void forget(Player player) { traces.values().removeIf(trace -> trace.shooter == player); }
    void clear() { traces.clear(); }
}
