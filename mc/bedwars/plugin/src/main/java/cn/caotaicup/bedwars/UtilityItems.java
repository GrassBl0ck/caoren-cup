package cn.caotaicup.bedwars;

import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import org.bukkit.Bukkit;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.Particle;
import org.bukkit.block.Block;
import org.bukkit.block.BlockFace;
import org.bukkit.block.data.Directional;
import org.bukkit.entity.Egg;
import org.bukkit.entity.EnderPearl;
import org.bukkit.entity.Player;
import org.bukkit.entity.Snowball;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.block.BlockFromToEvent;
import org.bukkit.event.block.FluidLevelChangeEvent;
import org.bukkit.event.entity.CreatureSpawnEvent;
import org.bukkit.event.entity.EntityDamageByEntityEvent;
import org.bukkit.event.entity.EntityPotionEffectEvent;
import org.bukkit.event.entity.EntityRegainHealthEvent;
import org.bukkit.event.entity.ProjectileHitEvent;
import org.bukkit.event.entity.ProjectileLaunchEvent;
import org.bukkit.event.player.PlayerBucketEmptyEvent;
import org.bukkit.event.player.PlayerEggThrowEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.player.PlayerItemConsumeEvent;
import org.bukkit.event.player.PlayerTeleportEvent;
import org.bukkit.inventory.ItemStack;
import org.bukkit.potion.PotionEffect;
import org.bukkit.potion.PotionEffectType;
import org.bukkit.util.Vector;

final class UtilityItems implements Listener {
    private record Bridge(Egg egg, Location start, Material wool, int dx, int dz) {}

    private final BedWarsPlugin plugin;
    private final RoundEvents events;
    private final BaseSupplies supplies;
    private final TeamUpgrades upgrades;
    private final Blasts blasts;
    private final Summons summons;
    private final Map<UUID, Bridge> bridges = new HashMap<>();
    private final Map<UUID, EnderPearl> pearls = new HashMap<>();
    private final Map<UUID, Long> healing = new HashMap<>();

    UtilityItems(BedWarsPlugin plugin, RoundEvents events, BaseSupplies supplies, TeamUpgrades upgrades) {
        this.plugin = plugin;
        this.events = events;
        this.supplies = supplies;
        this.upgrades = upgrades;
        blasts = new Blasts(plugin, events);
        summons = new Summons(plugin, events);
        Bukkit.getPluginManager().registerEvents(this, plugin);
    }

    void leave(UUID id) {
        healing.remove(id);
        pearls.values().removeIf(pearl -> {
            if (!(pearl.getShooter() instanceof Player player) || !id.equals(player.getUniqueId())) return false;
            pearl.remove();
            return true;
        });
    }

    void clear() {
        blasts.clear();
        summons.clear();
        bridges.clear();
        pearls.clear();
        healing.clear();
    }

    void tick() {
        blasts.tick();
        summons.tick();
        pearls.values().removeIf(pearl -> !pearl.isValid());
        for (var bridge : List.copyOf(bridges.values())) follow(bridge);
        long now = System.nanoTime();
        for (var player : plugin.world().getPlayers()) {
            if (!events.alive(player)) continue;
            UUID id = player.getUniqueId();
            long next = healing.computeIfAbsent(id, key -> now + 4_000_000_000L);
            if (now >= next) {
                healing.put(id, now + 4_000_000_000L);
                if (player.getHealth() < 20) player.setHealth(Math.min(20, player.getHealth() + 1));
            }
        }
    }

    @EventHandler public void natural(EntityRegainHealthEvent event) {
        if (!(event.getEntity() instanceof Player player) || !events.alive(player)) return;
        if (event.getRegainReason() == EntityRegainHealthEvent.RegainReason.SATIATED
                || event.getRegainReason() == EntityRegainHealthEvent.RegainReason.REGEN) event.setCancelled(true);
    }

    @EventHandler(ignoreCancelled = true)
    public void effect(EntityPotionEffectEvent event) {
        var effect = event.getNewEffect();
        if (effect != null && event.getEntity() instanceof Player player && upgrades.immune(player)
                && negative(effect)) event.setCancelled(true);
    }

    private static boolean negative(PotionEffect effect) {
        return effect.getType().getEffectCategory() == PotionEffectType.Category.HARMFUL
                || effect.getType().equals(PotionEffectType.GLOWING);
    }

    @EventHandler(ignoreCancelled = true)
    public void consume(PlayerItemConsumeEvent event) {
        Player player = event.getPlayer();
        if (!events.alive(player)) return;
        switch (event.getItem().getType()) {
            case MILK_BUCKET -> {
                upgrades.milk(player);
                event.setReplacement(new ItemStack(Material.AIR));
            }
            case HONEY_BOTTLE -> {
                for (var effect : player.getActivePotionEffects()) {
                    if (negative(effect)) player.removePotionEffect(effect.getType());
                }
                event.setReplacement(new ItemStack(Material.AIR));
            }
            case GOLDEN_APPLE -> {
                UUID match = plugin.match().id();
                int deaths = plugin.match().deaths(player.getUniqueId());
                Bukkit.getScheduler().runTask(plugin, () -> {
                    if (events.alive(player) && plugin.match().id().equals(match)
                            && plugin.match().deaths(player.getUniqueId()) == deaths) {
                        player.addPotionEffect(new PotionEffect(PotionEffectType.REGENERATION, 200, 1));
                        player.addPotionEffect(new PotionEffect(PotionEffectType.ABSORPTION, 2400, 0));
                    }
                });
            }
            default -> { }
        }
    }

    @EventHandler(priority = EventPriority.HIGH)
    public void use(PlayerInteractEvent event) {
        Player player = event.getPlayer();
        if (!events.alive(player) || !event.getAction().isRightClick() || event.getHand() == null) return;
        Material type = event.getMaterial();
        if (type != Material.FIRE_CHARGE && type != Material.TNT && type != Material.WIND_CHARGE
                && type != Material.CHEST && type != Material.IRON_GOLEM_SPAWN_EGG && type != Material.SPONGE) return;
        event.setCancelled(true);
        if (player.hasCooldown(type)) return;
        Block clicked = event.getClickedBlock();
        Block target = clicked == null ? null : clicked.getRelative(event.getBlockFace());
        if (type == Material.FIRE_CHARGE || type == Material.WIND_CHARGE) {
            boolean fire = type == Material.FIRE_CHARGE;
            blasts.launch(player, fire ? BlastRules.Kind.FIREBALL : BlastRules.Kind.WIND, null);
            if (fire) player.setCooldown(type, 10);
        } else {
            if (target == null || !events.canBuild(target)) return;
            if (type == Material.SPONGE) {
                if (!absorb(target)) return;
            } else {
                if (!target.getType().isAir()) return;
                Location center = target.getLocation().add(.5, 0, .5);
                if (type == Material.TNT) blasts.launch(player, BlastRules.Kind.TNT, center);
                else if (type == Material.IRON_GOLEM_SPAWN_EGG) {
                    if (!target.getRelative(0, 1, 0).isPassable() || !target.getRelative(0, 2, 0).isPassable()) return;
                    summons.spawn(player, center, true);
                } else {
                    if (!tower(target, supplies.wool(player))) return;
                    player.setCooldown(type, 60);
                }
            }
        }
        var held = player.getInventory().getItem(event.getHand());
        held.setAmount(held.getAmount() - 1);
    }

    private boolean absorb(Block center) {
        boolean removed = false;
        for (int x = -3; x <= 3; x++) {
            for (int y = -3; y <= 3; y++) {
                for (int z = -3; z <= 3; z++) {
                    Block block = center.getRelative(x, y, z);
                    if (block.getType() == Material.WATER && events.canBuild(block)) {
                        block.setType(Material.AIR, false);
                        removed = true;
                    }
                }
            }
        }
        if (removed) plugin.world().spawnParticle(Particle.CLOUD, center.getLocation(), 25, 1, 1, 1, .03);
        return removed;
    }

    private boolean tower(Block center, Material wool) {
        boolean placed = false;
        for (int y = 0; y < 5; y++) {
            for (int x = -1; x <= 1; x++) {
                for (int z = -1; z <= 1; z++) {
                    if (x == 0 && (z == 0 || z == 1 && y < 2)) continue;
                    if (events.build(center.getRelative(x, y, z), wool)) placed = true;
                }
            }
            Block ladder = center.getRelative(0, y, 0);
            if (ladder.getRelative(BlockFace.NORTH).getType() == wool && events.build(ladder, Material.LADDER)) {
                Directional data = (Directional) ladder.getBlockData();
                data.setFacing(BlockFace.SOUTH);
                ladder.setBlockData(data, false);
            }
        }
        return placed;
    }

    @EventHandler(ignoreCancelled = true)
    public void launched(ProjectileLaunchEvent event) {
        var entity = event.getEntity();
        if (!(entity.getShooter() instanceof Player player) || !events.alive(player)) return;
        UUID id = entity.getUniqueId();
        if (entity instanceof EnderPearl pearl) pearls.put(id, pearl);
        if (entity instanceof Egg egg) {
            boolean x = Math.abs(egg.getVelocity().getX()) > Math.abs(egg.getVelocity().getZ());
            bridges.put(id, new Bridge(egg, egg.getLocation(), supplies.wool(player), x ? 0 : 1, x ? 1 : 0));
            player.setCooldown(Material.EGG, 20);
        }
    }

    private void follow(Bridge bridge) {
        var egg = bridge.egg;
        Location point = egg.getLocation();
        if (!egg.isValid() || point.distanceSquared(bridge.start) >= 64 * 64) {
            bridges.remove(egg.getUniqueId());
            egg.remove();
            return;
        }
        Vector offset = egg.getVelocity().multiply(-.5);
        for (int step = 0; step < 2; step++) {
            Block below = point.getBlock().getRelative(0, -2, 0);
            events.build(below, bridge.wool);
            events.build(below.getRelative(bridge.dx, 0, bridge.dz), bridge.wool);
            point.add(offset);
        }
    }

    @EventHandler public void egg(PlayerEggThrowEvent event) {
        if (event.getEgg().getWorld() == plugin.world()) event.setHatching(false);
    }

    @EventHandler public void impact(ProjectileHitEvent event) {
        var projectile = event.getEntity();
        if (projectile.getWorld() != plugin.world() || !(projectile.getShooter() instanceof Player owner)) return;
        if (projectile instanceof Snowball) summons.spawn(owner, projectile.getLocation(), false);
        if (projectile instanceof Egg) bridges.remove(projectile.getUniqueId());
    }

    @EventHandler public void harmless(EntityDamageByEntityEvent event) {
        if (event.getEntity().getWorld() != plugin.world()) return;
        if (event.getDamager() instanceof Egg || event.getDamager() instanceof Snowball) event.setDamage(0);
    }

    @EventHandler public void mite(CreatureSpawnEvent event) {
        if (event.getLocation().getWorld() == plugin.world() && event.getEntityType() == org.bukkit.entity.EntityType.ENDERMITE) {
            event.setCancelled(true);
        }
    }

    @EventHandler public void teleport(PlayerTeleportEvent event) {
        if (!events.alive(event.getPlayer())) return;
        if (event.getCause() != PlayerTeleportEvent.TeleportCause.CONSUMABLE_EFFECT
                && event.getCause() != PlayerTeleportEvent.TeleportCause.ENDER_PEARL) return;
        Location target = event.getTo();
        if (target == null || target.getWorld() != plugin.world() || !events.canBuild(target.getBlock())
                || !target.getBlock().isPassable() || !target.getBlock().getRelative(0, 1, 0).isPassable()) {
            event.setCancelled(true);
        }
    }

    @EventHandler public void empty(PlayerBucketEmptyEvent event) {
        if (!events.alive(event.getPlayer())) return;
        if (!events.canBuild(event.getBlock())) event.setCancelled(true);
        else event.setItemStack(new ItemStack(Material.AIR));
    }

    @EventHandler public void flow(BlockFromToEvent event) {
        if (event.getBlock().getWorld() == plugin.world() && !events.canBuild(event.getToBlock())) event.setCancelled(true);
    }

    @EventHandler public void water(FluidLevelChangeEvent event) {
        if (event.getBlock().getWorld() == plugin.world() && event.getNewData() instanceof org.bukkit.block.data.Levelled water
                && water.getLevel() == 0) event.setCancelled(true);
    }
}
