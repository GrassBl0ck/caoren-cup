package cn.caotaicup.bedwars;

import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import org.bukkit.Chunk;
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
    private final Map<Long, Chunk> pinned = new HashMap<>();
    private final Set<Long> occupied = new HashSet<>();

    Blasts(BedWarsPlugin plugin, RoundEvents events) {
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
                tnt.setSource(player);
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
        if (kind == Kind.TNT) keepTicking(entity.getLocation().getChunk());
    }

    // A loaded chunk can stop ticking entities when the last player moves away.
    // Keep the fuse running, but never release a force-load we did not acquire.
    private void keepTicking(Chunk chunk) {
        long key = chunk.getChunkKey();
        occupied.add(key);
        if (!chunk.isForceLoaded()) {
            chunk.setForceLoaded(true);
            pinned.put(key, chunk);
        }
    }

    private void releaseUnusedChunks() {
        pinned.entrySet().removeIf(entry -> {
            if (occupied.contains(entry.getKey())) return false;
            entry.getValue().setForceLoaded(false);
            return true;
        });
    }

    void clear() {
        for (Shot shot : shots.values()) shot.entity.remove();
        shots.clear();
        occupied.clear();
        releaseUnusedChunks();
    }

    void tick() {
        occupied.clear();
        for (Shot shot : List.copyOf(shots.values())) {
            Entity entity = shot.entity;
            if (!entity.isValid()) {
                shots.remove(entity.getUniqueId());
                continue;
            }
            Location loc = entity.getLocation();
            if (entity instanceof TNTPrimed tnt) {
                keepTicking(loc.getChunk());
                tnt.customName(Component.text("TNT · " + (tnt.getFuseTicks() + 19) / 20 + " 秒"));
            } else if (shot.kind == Kind.WIND && loc.distanceSquared(shot.start) > 100) {
                detonate(shot);
            } else if (!events.inside(loc) || entity.getTicksLived() > 400 || loc.getY() < plugin.map().buildMin() - 20
                    || loc.getY() > plugin.map().buildMax() + 50) {
                shots.remove(entity.getUniqueId());
                entity.remove();
            }
        }
        releaseUnusedChunks();
    }

    @EventHandler public void impact(ProjectileHitEvent event) {
        Shot shot = shots.get(event.getEntity().getUniqueId());
        if (shot == null) return;
        event.setCancelled(true);
        detonate(shot);
    }

    @EventHandler public void prime(ExplosionPrimeEvent event) {
        Shot shot = shots.get(event.getEntity().getUniqueId());
        if (shot == null) return;
        event.setCancelled(true);
        detonate(shot);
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

    private void detonate(Shot shot) {
        if (shots.remove(shot.entity.getUniqueId()) == null) return;
        Location center = shot.entity.getLocation();
        shot.entity.remove();
        if (plugin.match().phase() != BedWarsMatch.Phase.PLAYING) return;
        var kind = shot.kind;
        var world = center.getWorld();
        for (var viewer : world.getPlayers()) {
            if (plugin.core().visuals(viewer) > 0) viewer.spawnParticle(Particle.EXPLOSION, center, 1);
            float volume = plugin.core().volume(viewer);
            if (volume > 0) viewer.playSound(center, Sound.ENTITY_GENERIC_EXPLODE, .8f * volume, kind == Kind.WIND ? 1.7f : 1f);
        }
        for (Player player : world.getPlayers()) {
            if (!events.alive(player)) continue;
            UUID id = player.getUniqueId();
            if (plugin.match().protectedFromDamage(id)) continue;
            boolean self = id.equals(shot.owner);
            if (!self && shot.team.equals(plugin.match().participant(id).team())) continue;
            Vector offset = player.getLocation().add(0, 0.45, 0).toVector().subtract(center.toVector());
            double distance = offset.length();
            if (distance >= kind.radius || screened(center, player.getLocation().add(0, 0.8, 0))) continue;
            double strength = 1 - distance / kind.radius;
            Vector impulse = offset.clone().setY(0);
            if (impulse.lengthSquared() > 0.001) impulse.normalize().multiply(kind.horizontal * strength);
            impulse.setY(kind.vertical * strength);
            Vector velocity = player.getVelocity().add(impulse);
            double damage = kind.damage(self, distance);
            if (damage > 0) events.damageFrom(player, shot.owner, damage);
            else if (!self) events.enemyHit(player, shot.owner);
            if (events.alive(player)) player.setVelocity(velocity);
        }
        if (kind == Kind.WIND) return;
        if (kind == Kind.TNT) {
            for (Shot other : shots.values()) {
                if (other.entity instanceof TNTPrimed tnt && tnt.getLocation().distance(center) < kind.radius
                        && !screened(center, tnt.getLocation())) tnt.setFuseTicks(Math.min(tnt.getFuseTicks(), 10));
            }
        }
        int range = (int) Math.ceil(kind.radius);
        Block origin = center.getBlock();
        for (int x = -range; x <= range; x++) {
            for (int y = -range; y <= range; y++) {
                for (int z = -range; z <= range; z++) {
                    Block block = origin.getRelative(x, y, z);
                    if (!events.placed(block) || !BlastRules.breaks(kind, block.getType().name())) continue;
                    var point = block.getLocation().toCenterLocation();
                    if (center.distance(point) > kind.radius || screened(center, point)) continue;
                    Material material = block.getType();
                    events.removePlaced(block);
                    // Vanilla physics detaches adjacent ladders/scaffolding, including
                    // those outside the blast radius. Only drop the direct hit here.
                    block.setType(Material.AIR, true);
                    world.dropItemNaturally(point, new ItemStack(material));
                }
            }
        }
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
