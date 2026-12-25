package cn.caotaicup.bedwars;

import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.Particle;
import org.bukkit.Sound;
import org.bukkit.block.Block;
import org.bukkit.entity.Entity;
import org.bukkit.entity.LargeFireball;
import org.bukkit.entity.Player;
import org.bukkit.entity.Projectile;
import org.bukkit.entity.TNTPrimed;
import org.bukkit.entity.WindCharge;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.entity.EntityDamageByEntityEvent;
import org.bukkit.event.entity.EntityExplodeEvent;
import org.bukkit.event.entity.EntityKnockbackByEntityEvent;
import org.bukkit.event.entity.ExplosionPrimeEvent;
import org.bukkit.event.entity.ProjectileHitEvent;
import org.bukkit.inventory.ItemStack;
import org.bukkit.util.Vector;
import net.kyori.adventure.text.Component;

import static cn.caotaicup.bedwars.BlastRules.Kind;

final class Blasts implements Listener {
    private record Shot(Entity entity, Kind kind, UUID owner, String team, Location start) {}

    private final BedWarsPlugin plugin;
    private final RoundEvents events;
    private final Map<UUID, Shot> shots = new HashMap<>();
    private final FlightChunks chunks;

    Blasts(BedWarsPlugin plugin, RoundEvents events, FlightChunks chunks) {
        this.chunks = chunks;
        this.plugin = plugin;
        this.events = events;
        plugin.getServer().getPluginManager().registerEvents(this, plugin);
    }

    private Shot shot(Entity entity, Kind kind, Player player) {
        return new Shot(entity, kind, player.getUniqueId(),
                plugin.match().participant(player.getUniqueId()).team(), entity.getLocation());
    }

    void launch(Player player, Kind kind, Location target) {
        plugin.match().attack(player.getUniqueId());
        Entity entity = switch (kind) {
            case FIREBALL -> player.launchProjectile(LargeFireball.class,
                    player.getEyeLocation().getDirection().multiply(1.4), fireball -> {
                        fireball.setIsIncendiary(false);
                        fireball.setYield(0);
                        fireball.setAcceleration(new Vector());
                    });
            case WIND -> player.launchProjectile(WindCharge.class, player.getEyeLocation().getDirection().multiply(1.5));
            case TNT -> player.getWorld().spawn(target, TNTPrimed.class, tnt -> {
                // Track ownership in Shot: a player source makes the scoreboard
                // suppress self damage together with friendly fire before Bukkit sees it.
                tnt.setFuseTicks(60);
                tnt.setIsIncendiary(false);
                tnt.setCustomNameVisible(true);
                tnt.setVelocity(new Vector());
            });
        };
        if (entity instanceof LargeFireball) {
            // Purpur 26.4.1 resets the motion vector when clearing fireball acceleration.
            entity.setVelocity(player.getEyeLocation().getDirection().multiply(1.4));
        }
        if (kind != Kind.WIND) {
            plugin.match().add(player.getUniqueId(), kind == Kind.TNT ? BedWarsMatch.Metric.TNT : BedWarsMatch.Metric.FIREBALL, 1);
        }
        shots.put(entity.getUniqueId(), shot(entity, kind, player));
        if (kind == Kind.TNT) chunks.keepTicking(entity.getLocation().getChunk());
    }

    void clear() {
        for (Shot shot : shots.values()) shot.entity.remove();
        shots.clear();
    }

    void tick() {
        for (Shot shot : List.copyOf(shots.values())) {
            Entity entity = shot.entity;
            if (!entity.isValid()) {
                shots.remove(entity.getUniqueId());
                continue;
            }
            Location loc = entity.getLocation();
            if (entity instanceof TNTPrimed tnt) {
                chunks.keepTicking(loc.getChunk());
                tnt.customName(Component.text("TNT · " + (tnt.getFuseTicks() + 19) / 20 + " 秒"));
            } else if (entity instanceof WindCharge wind && loc.distanceSquared(shot.start) > 100) {
                wind.explode();
            } else if (!events.inside(loc) || entity.getTicksLived() > 400 || loc.getY() < plugin.map().buildMin() - 20
                    || loc.getY() > plugin.map().buildMax() + 50) {
                shots.remove(entity.getUniqueId());
                entity.remove();
            }
        }
    }

    @EventHandler public void impact(ProjectileHitEvent event) {
        Shot shot = shots.get(event.getEntity().getUniqueId());
        if (shot == null) return;
        if (shot.kind == Kind.WIND && event.getHitBlock() != null) {
            // Paper suppresses the block's onProjectileHit hook but still runs the native wind burst.
            event.setCancelled(true);
            return;
        }
        if (shot.kind != Kind.FIREBALL) return;
        event.setCancelled(true);
        fireball(shot);
    }

    @EventHandler public void interact(org.bukkit.event.entity.EntityInteractEvent event) {
        if (event.getEntity() instanceof WindCharge && shots.containsKey(event.getEntity().getUniqueId())) {
            event.setCancelled(true);
        }
    }

    @EventHandler(ignoreCancelled = true) public void prime(ExplosionPrimeEvent event) {
        Shot shot = shots.get(event.getEntity().getUniqueId());
        if (shot == null) return;
        if (shot.kind == Kind.FIREBALL) {
            event.setCancelled(true);
            fireball(shot);
        } else if (shot.kind == Kind.TNT) {
            Location center = shot.entity.getLocation();
            for (Shot other : shots.values()) {
                if (other != shot && other.entity instanceof TNTPrimed tnt && tnt.getLocation().distance(center) < 4.5
                        && !screened(center, tnt.getLocation())) tnt.setFuseTicks(Math.min(tnt.getFuseTicks(), 10));
            }
        }
    }

    @EventHandler(ignoreCancelled = true) public void explode(EntityExplodeEvent event) {
        Shot shot = shots.get(event.getEntity().getUniqueId());
        if (shot == null) return;
        // Keep vanilla ray tracing, resistance and random spread. Own the drops
        // so even blocks that normally require Silk Touch drop exactly once.
        if (shot.kind == Kind.TNT) {
            for (Block block : event.blockList()) breakPlaced(block, Kind.TNT, event.getLocation());
        }
        event.blockList().clear();
    }

    private boolean affected(Shot shot, Player player) {
        UUID id = player.getUniqueId();
        return events.alive(player) && !plugin.match().protectedFromDamage(id)
                && (shot.owner.equals(id) || !shot.team.equals(plugin.match().participant(id).team()));
    }

    UUID tntOwner(Entity source) {
        if (!(source instanceof TNTPrimed)) return null;
        Shot shot = shots.get(source.getUniqueId());
        return shot == null ? null : shot.owner;
    }

    @EventHandler(ignoreCancelled = true) public void damage(EntityDamageByEntityEvent event) {
        Shot shot = shots.get(event.getDamager().getUniqueId());
        if (shot == null || shot.kind == Kind.FIREBALL) return;
        if (shot.kind == Kind.WIND || !(event.getEntity() instanceof Player player) || !affected(shot, player)) {
            event.setCancelled(true);
            return;
        }
        event.setDamage(BlastRules.tntDamage(shot.owner.equals(player.getUniqueId()), event.getDamage()));
    }

    @EventHandler(ignoreCancelled = true) public void push(EntityKnockbackByEntityEvent event) {
        Shot shot = shots.get(event.getSourceEntity().getUniqueId());
        if (shot == null || shot.kind == Kind.FIREBALL || !(event.getEntity() instanceof Player player)) return;
        if (!affected(shot, player)) {
            event.setCancelled(true);
            return;
        }
        boolean self = shot.owner.equals(player.getUniqueId());
        if (shot.kind == Kind.WIND) {
            if (!self && event.getKnockback().lengthSquared() > 0) events.enemyHit(player, shot.owner, BedWarsMatch.Hit.WIND);
        } else if (self && event.getKnockback().lengthSquared() > 0) {
            // Replace, rather than stack onto, the vanilla impulse for close TNT jumps.
            Location center = shot.entity.getLocation();
            Vector offset = offset(player, center);
            double strength = 1 - offset.length() / BlastRules.TNT_JUMP_RADIUS;
            if (strength > 0 && !screened(center, player.getLocation().add(0, 0.8, 0))) {
                event.setFinalKnockback(player.getVelocity().add(impulse(offset, strength, 1.62, 1.10)));
            }
        }
    }

    @EventHandler public void reflect(EntityDamageByEntityEvent event) {
        Shot shot = shots.get(event.getEntity().getUniqueId());
        if (shot == null || !(shot.entity instanceof LargeFireball fireball)) return;
        event.setCancelled(true);
        Object hitter = event.getDamager() instanceof Projectile projectile ? projectile.getShooter() : event.getDamager();
        if (hitter instanceof Player player && events.alive(player)) {
            plugin.match().attack(player.getUniqueId());
            fireball.setShooter(player);
            fireball.setVelocity(player.getEyeLocation().getDirection().multiply(1.4));
            shots.put(fireball.getUniqueId(), shot(fireball, Kind.FIREBALL, player));
        }
    }

    private static Vector offset(Player player, Location center) {
        return player.getLocation().add(0, 0.45, 0).toVector().subtract(center.toVector());
    }

    private static Vector impulse(Vector offset, double strength, double horizontal, double vertical) {
        Vector push = offset.clone().setY(0);
        if (push.lengthSquared() > 0.001) push.normalize().multiply(horizontal * strength);
        return push.setY(vertical * strength);
    }

    private void fireball(Shot shot) {
        if (shots.remove(shot.entity.getUniqueId()) == null) return;
        Location center = shot.entity.getLocation();
        shot.entity.remove();
        if (plugin.match().phase() != BedWarsMatch.Phase.PLAYING) return;
        double radius = BlastRules.FIREBALL_RADIUS;
        var world = center.getWorld();
        for (var viewer : world.getPlayers()) {
            if (plugin.core().visuals(viewer) > 0) viewer.spawnParticle(Particle.EXPLOSION, center, 1);
            float volume = plugin.core().volume(viewer);
            if (volume > 0) viewer.playSound(center, Sound.ENTITY_GENERIC_EXPLODE, .8f * volume, 1f);
        }
        for (Player player : world.getPlayers()) {
            if (!affected(shot, player)) continue;
            Vector offset = offset(player, center);
            double distance = offset.length();
            if (distance >= radius || screened(center, player.getLocation().add(0, 0.8, 0))) continue;
            boolean self = player.getUniqueId().equals(shot.owner);
            Vector velocity = player.getVelocity().add(impulse(offset, 1 - distance / radius,
                    self ? 1.144 : 1.30, self ? 1.29 : 0.86));
            events.damageFrom(player, shot.owner, BedWarsMatch.Hit.FIREBALL, self ? 2 : 6);
            if (events.alive(player)) player.setVelocity(velocity);
        }
        int range = (int) Math.ceil(radius);
        Block origin = center.getBlock();
        for (int x = -range; x <= range; x++) {
            for (int y = -range; y <= range; y++) {
                for (int z = -range; z <= range; z++) {
                    Block block = origin.getRelative(x, y, z);
                    if (center.distance(block.getLocation().toCenterLocation()) <= radius) {
                        breakPlaced(block, Kind.FIREBALL, center);
                    }
                }
            }
        }
    }

    private void breakPlaced(Block block, Kind kind, Location center) {
        if (!events.placed(block)) return;
        String type = block.getType().name();
        if (plugin.retro() ? kind != Kind.TNT || !BlastRules.retroTnt(type) : !BlastRules.breaks(kind, type)) return;
        Location point = block.getLocation().toCenterLocation();
        if (screened(center, point)) return;
        Material material = block.getType();
        events.removePlaced(block);
        if (material == Material.CHEST && block.getState() instanceof org.bukkit.block.Chest chest) {
            // Only drain the broken half of a double chest, before vanilla physics.
            var inventory = chest.getBlockInventory();
            var contents = inventory.getContents();
            inventory.clear();
            for (var stack : contents) {
                if (stack != null) block.getWorld().dropItemNaturally(point, stack);
            }
        }
        // Physics, not a second manual drop, handles detached ladders and scaffolding.
        block.setType(Material.AIR, true);
        block.getWorld().dropItemNaturally(point, new ItemStack(material));
    }

    private boolean screened(Location start, Location end) {
        Vector ray = end.toVector().subtract(start.toVector());
        int samples = Math.max(1, (int) Math.ceil(ray.length() * 8));
        Vector step = ray.multiply(1.0 / samples);
        Location point = start.clone();
        for (int i = 0; i < samples; i++) {
            if (point.getBlock().getType().name().endsWith("_STAINED_GLASS")) return true;
            point.add(step);
        }
        return false;
    }
}
