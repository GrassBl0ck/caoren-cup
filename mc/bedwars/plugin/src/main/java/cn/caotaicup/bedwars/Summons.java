package cn.caotaicup.bedwars;

import java.util.HashMap;
import java.util.Iterator;
import java.util.Map;
import java.util.UUID;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.attribute.Attribute;
import org.bukkit.entity.IronGolem;
import org.bukkit.entity.Mob;
import org.bukkit.entity.Player;
import org.bukkit.entity.Projectile;
import org.bukkit.entity.Silverfish;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.entity.EntityChangeBlockEvent;
import org.bukkit.event.entity.EntityDamageByEntityEvent;
import org.bukkit.event.entity.EntityDamageEvent;
import org.bukkit.event.entity.EntityDeathEvent;
import org.bukkit.event.entity.EntityTargetLivingEntityEvent;
import org.bukkit.event.player.PlayerInteractEntityEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.potion.PotionEffectType;

final class Summons implements Listener {
    private static final class Minion {
        final Mob mob;
        final UUID owner;
        final String team;
        final int range;
        int remaining;
        int durability = 20;
        int displayedHealth;
        UUID provokedBy;

        Minion(Mob mob, UUID owner, String team, boolean golem) {
            this.mob = mob;
            this.owner = owner;
            this.team = team;
            range = golem ? 16 : 12;
            remaining = golem ? 2400 : 300;
        }
    }

    private final Map<UUID, Minion> active = new HashMap<>();
    private final BedWarsPlugin plugin;
    private final RoundEvents events;

    Summons(BedWarsPlugin plugin, RoundEvents events) {
        this.plugin = plugin;
        this.events = events;
        plugin.getServer().getPluginManager().registerEvents(this, plugin);
    }

    void spawn(Player player, Location location, boolean golem) {
        var owner = plugin.match().participant(player.getUniqueId());
        if (owner.team() == null || plugin.match().phase() != BedWarsMatch.Phase.PLAYING) return;
        Mob mob = golem ? location.getWorld().spawn(location, IronGolem.class)
                : location.getWorld().spawn(location, Silverfish.class);
        mob.setPersistent(false);
        mob.setRemoveWhenFarAway(false);
        mob.getAttribute(Attribute.MAX_HEALTH).setBaseValue(golem ? 100 : 8);
        mob.setHealth(golem ? 100 : 8);
        mob.getAttribute(Attribute.FOLLOW_RANGE).setBaseValue(golem ? 16 : 12);
        mob.setCustomNameVisible(true);
        var minion = new Minion(mob, player.getUniqueId(), owner.team(), golem);
        active.put(mob.getUniqueId(), minion);
        display(minion);
    }

    private void display(Minion minion) {
        boolean golem = minion.mob instanceof IronGolem;
        int max = golem ? 20 : 8;
        int hp = golem ? minion.durability : (int) Math.ceil(minion.mob.getHealth());
        minion.displayedHealth = hp;
        int bars = Math.clamp((hp * 10 + max - 1) / max, 0, 10);
        int seconds = (minion.remaining + 19) / 20;
        var color = bars <= 3 ? NamedTextColor.RED : bars <= 6 ? NamedTextColor.YELLOW : NamedTextColor.GREEN;
        minion.mob.customName(Component.text(golem ? "铁傀儡 " : "蠹虫 ", TeamVisibility.color(minion.team))
                .append(Component.text("▌".repeat(bars), color))
                .append(Component.text("▌".repeat(10 - bars), NamedTextColor.DARK_GRAY))
                .append(Component.text(" " + hp + "/" + max, color))
                .append(Component.text(" · " + seconds + " 秒", seconds <= 5 ? NamedTextColor.RED : NamedTextColor.GOLD)));
    }

    void clear() {
        active.values().forEach(minion -> minion.mob.remove());
        active.clear();
    }

    private boolean enemy(Minion minion, Player player) {
        return events.alive(player) && !minion.team.equals(plugin.match().participant(player.getUniqueId()).team());
    }

    private boolean targetable(Minion minion, Player player) {
        return enemy(minion, player) && (!player.hasPotionEffect(PotionEffectType.INVISIBILITY)
                || player.getUniqueId().equals(minion.provokedBy));
    }

    void tick() {
        Iterator<Minion> iterator = active.values().iterator();
        while (iterator.hasNext()) {
            var minion = iterator.next();
            if (!minion.mob.isValid() || --minion.remaining <= 0 || minion.durability <= 0) {
                minion.mob.remove();
                iterator.remove();
                continue;
            }
            if (minion.remaining % 20 == 0 || minion.mob instanceof Silverfish
                    && minion.displayedHealth != (int) Math.ceil(minion.mob.getHealth())) display(minion);
            if (minion.remaining % 10 != 0) continue;
            Player nearest = null;
            double distance = minion.range * minion.range;
            Location from = minion.mob.getLocation();
            for (Player candidate : plugin.world().getPlayers()) {
                if (!targetable(minion, candidate)) continue;
                double next = from.distanceSquared(candidate.getLocation());
                if (next <= distance) {
                    nearest = candidate;
                    distance = next;
                }
            }
            if (minion.mob.getTarget() != nearest) minion.mob.setTarget(nearest);
        }
    }

    @EventHandler public void target(EntityTargetLivingEntityEvent event) {
        var minion = active.get(event.getEntity().getUniqueId());
        if (minion == null || event.getTarget() == null) return;
        if (!(event.getTarget() instanceof Player player) || !targetable(minion, player)) event.setCancelled(true);
    }

    @EventHandler public void protect(EntityChangeBlockEvent event) {
        if (active.containsKey(event.getEntity().getUniqueId())) event.setCancelled(true);
    }

    @EventHandler public void death(EntityDeathEvent event) {
        if (active.remove(event.getEntity().getUniqueId()) == null) return;
        event.getDrops().clear();
        event.setDroppedExp(0);
    }

    @EventHandler(priority = EventPriority.HIGH, ignoreCancelled = true)
    public void hit(EntityDamageByEntityEvent event) {
        Minion attacker = active.get(event.getDamager().getUniqueId());
        if (attacker != null) {
            event.setCancelled(true);
            if (event.getEntity() instanceof Player victim && enemy(attacker, victim)) {
                boolean golem = attacker.mob instanceof IronGolem;
                // The replacement hit has no position. Preserve the direction check
                // already made by the server for the original mob attack.
                double damage = golem ? 6 : 2;
                if (event.getDamage(EntityDamageEvent.DamageModifier.BLOCKING) < 0) damage *= .5;
                events.damageFrom(victim, attacker.owner,
                        golem ? BedWarsMatch.Hit.GOLEM : BedWarsMatch.Hit.SILVERFISH, damage);
            }
            return;
        }
        Minion target = active.get(event.getEntity().getUniqueId());
        if (target == null) return;
        Object source = event.getDamager() instanceof Projectile shot ? shot.getShooter() : event.getDamager();
        if (source instanceof Player player) {
            if (!enemy(target, player)) event.setCancelled(true);
            else target.provokedBy = player.getUniqueId();
        }
    }

    @EventHandler(priority = EventPriority.HIGHEST, ignoreCancelled = true)
    public void durability(EntityDamageEvent event) {
        Minion target = active.get(event.getEntity().getUniqueId());
        if (target == null || !(target.mob instanceof IronGolem) || event.getFinalDamage() <= 0) return;
        event.setDamage(1);
        target.durability--;
        display(target);
    }

    @EventHandler public void repair(PlayerInteractEntityEvent event) {
        var minion = active.get(event.getRightClicked().getUniqueId());
        if (minion == null || !(minion.mob instanceof IronGolem)) return;
        event.setCancelled(true);
        Player player = event.getPlayer();
        if (!events.alive(player) || event.getHand() != EquipmentSlot.HAND
                || !minion.team.equals(plugin.match().participant(player.getUniqueId()).team())) return;
        var held = player.getInventory().getItemInMainHand();
        if (held.getType() != Material.IRON_INGOT) return;
        if (minion.durability <= 0 || minion.durability >= 20 || minion.remaining <= 200) {
            Messages.tell(player, "耐久已满或剩余时间不足，无法修理");
            return;
        }
        held.setAmount(held.getAmount() - 1);
        minion.mob.setHealth(Math.min(minion.mob.getHealth() + 1, 100));
        minion.durability++;
        minion.remaining -= 200;
        display(minion);
    }
}
