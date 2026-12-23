package cn.caotaicup.bedwars;

import java.io.IOException;
import java.util.Collection;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import org.bukkit.GameMode;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.attribute.Attribute;
import org.bukkit.block.Block;
import org.bukkit.block.data.type.Bed;
import org.bukkit.entity.Player;
import org.bukkit.entity.Projectile;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.block.BlockBreakEvent;
import org.bukkit.event.block.BlockPlaceEvent;
import org.bukkit.event.entity.EntityDamageByEntityEvent;
import org.bukkit.event.entity.EntityDamageEvent;
import org.bukkit.event.entity.FoodLevelChangeEvent;
import org.bukkit.event.player.PlayerDropItemEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.player.PlayerSwapHandItemsEvent;
import org.bukkit.inventory.ItemStack;
import org.bukkit.util.Vector;

import static cn.caotaicup.bedwars.BedWarsMatch.Phase.PLAYING;
import static cn.caotaicup.bedwars.BedWarsMatch.State.*;

final class RoundEvents implements Listener {
    private final BedWarsPlugin plugin;
    private final BaseSupplies supplies;
    private final TeamUpgrades upgrades;
    private final UtilityItems utilities;
    private final TeamVisibility visibility;
    private final Erosion erosion;
    private UUID specialOwner;
    private final Set<Block> placed = new HashSet<>();
    private final Set<String> removedBeds = new HashSet<>();
    private final Map<UUID, Integer> countdowns = new HashMap<>();
    private final Map<UUID, Integer> compassSlots = new HashMap<>();
    private final Map<UUID, ItemStack[]> enderStorage = new HashMap<>();

    RoundEvents(BedWarsPlugin plugin) {
        this.plugin = plugin;
        visibility = new TeamVisibility(plugin);
        erosion = new Erosion(plugin, this);
        upgrades = new TeamUpgrades(plugin, this);
        supplies = new BaseSupplies(plugin, this, upgrades);
        utilities = new UtilityItems(plugin, this, supplies, upgrades);
        plugin.getServer().getPluginManager().registerEvents(new InventoryRules(plugin, this), plugin);
        plugin.getServer().getPluginManager().registerEvents(supplies, plugin);
    }

    void forget(Player player) {
        visibility.detach(player);
        UUID id = player.getUniqueId();
        utilities.leave(id);
        upgrades.forget(id);
        if (player.getWorld() == plugin.world()) {
            enderStorage.put(id, player.getEnderChest().getContents());
            if (player.getGameMode() == GameMode.SURVIVAL) {
                rememberSlots(player);
                distribute(player, null);
            }
        }
        countdowns.remove(id);
    }

    void stopCombat() {
        utilities.clear();
        plugin.cosmetics().clear();
        for (var shot : plugin.world().getEntitiesByClass(Projectile.class)) shot.remove();
    }

    void announceElimination(UUID id) {
        String team = plugin.match().participant(id).team();
        if (team != null && !plugin.match().contending(team)) {
            plugin.announce(plugin.menu().label(team) + " 已被淘汰");
        }
    }

    void retirePlayer(Player player) {
        UUID id = player.getUniqueId();
        utilities.leave(id);
        upgrades.forget(id);
        plugin.compass().forget(id);
        countdowns.remove(id);
    }

    private void rememberSlots(Player player) {
        supplies.equipment(player).remember(player.getInventory());
        int slot = player.getInventory().first(Material.COMPASS);
        if (slot >= 0 && (slot < 36 || slot == 40)) compassSlots.put(player.getUniqueId(), slot);
    }

    void clear() {
        upgrades.clear();
        supplies.clear();
        plugin.cosmetics().clear();
        utilities.clear();
        visibility.clear();
        placed.clear();
        removedBeds.clear();
        countdowns.clear();
        compassSlots.clear();
        enderStorage.clear();
    }

    static void reset(Player player, GameMode mode) {
        if (player.getGameMode() == GameMode.SPECTATOR && player.getSpectatorTarget() != null) player.setSpectatorTarget(null);
        player.closeInventory();
        player.setItemOnCursor(null);
        player.getInventory().clear();
        player.getEnderChest().clear();
        player.getActivePotionEffects().forEach(effect -> player.removePotionEffect(effect.getType()));
        player.setGameMode(mode);
        player.setAllowFlight(mode == GameMode.SPECTATOR);
        player.setInvulnerable(false);
        player.setCollidable(true);
        player.setGravity(true);
        player.setVelocity(new Vector());
        player.setFallDistance(0);
        player.setFireTicks(0);
        player.setFreezeTicks(0);
        player.setRemainingAir(player.getMaximumAir());
        player.setNoDamageTicks(0);
        player.setAbsorptionAmount(0);
        player.getAttribute(Attribute.MAX_HEALTH).setBaseValue(20);
        player.setHealth(20);
        player.setFoodLevel(20);
        player.setSaturation(0);
        player.setExhaustion(0);
        player.setExp(0);
        player.setLevel(0);
        player.setTotalExperience(0);
    }

    private void spawn(Player player) throws IOException {
        String team = plugin.match().participant(player.getUniqueId()).team();
        var base = plugin.map().base(team);
        ItemStack[] ender = player.getEnderChest().getContents();
        reset(player, GameMode.SURVIVAL);
        player.getEnderChest().setContents(ender);
        if (!player.teleport(base.spawn(plugin.world()))) throw new IOException("进场传送失败");
        var inv = player.getInventory();
        int slot = compassSlots.getOrDefault(player.getUniqueId(), 8);
        inv.setItem(slot, new ItemStack(Material.COMPASS));
        player.setCompassTarget(base.spawn(plugin.world()));
        var gear = supplies.equipment(player);
        gear.applyDeaths(plugin.match().deaths(player.getUniqueId()));
        gear.equip(inv, supplies.wool(player));
        upgrades.applyEquipment(player);
        visibility.attach(player);
        inv.setHeldItemSlot(slot == 0 ? 1 : 0);
        countdowns.remove(player.getUniqueId());
    }

    void previewShop(Player player) { supplies.preview(player); }

    void changed(Player player, boolean moving) throws IOException {
        var member = plugin.match().participant(player.getUniqueId());
        player.closeInventory();
        plugin.compass().forget(player.getUniqueId());
        upgrades.forget(player.getUniqueId());
        if (member.state() == ELIMINATED) {
            plugin.resetChat(player.getUniqueId());
            rememberSlots(player);
            retirePlayer(player);
            announceElimination(player.getUniqueId());
            watch(player);
        } else if (!moving) {
            spawn(player);
        } else {
            visibility.attach(player);
            if (member.state() == ALIVE) {
                if (!player.teleport(plugin.map().base(member.team()).spawn(plugin.world()))) {
                    throw new IOException("换队传送失败");
                }
                supplies.equipment(player).recolor(player.getInventory(), supplies.wool(player));
                upgrades.applyEquipment(player);
            }
        }
    }

    void watch(Player player) throws IOException {
        ItemStack[] ender = enderStorage.remove(player.getUniqueId());
        if (ender == null) ender = player.getEnderChest().getContents();
        reset(player, GameMode.SPECTATOR);
        player.getEnderChest().setContents(ender);
        var member = plugin.match().participant(player.getUniqueId());
        if (player.getWorld() != plugin.world() || player.getY() < plugin.map().buildMin()) {
            var base = member.team() == null ? plugin.map().bases().getFirst() : plugin.map().base(member.team());
            if (!player.teleport(base.spawn(plugin.world()).add(0, 6, 0))) throw new IOException("无法进入旁观区");
        }
        if (member.state() == RESPAWNING) {
            // A long tick can span the entire respawn countdown.
            countdowns.put(player.getUniqueId(), -1);
        }
        visibility.attach(player);
        plugin.menu().equip(player);
        if (member.state() == ELIMINATED) plugin.compass().update(player);
    }

    void start(Collection<Player> players) throws IOException {
        erosion.reset();
        visibility.start();
        upgrades.start();
        supplies.start();
        syncBeds();
        for (Player player : players) {
            if (plugin.match().participant(player.getUniqueId()).state() == ALIVE) spawn(player);
            else watch(player);
        }
    }

    void update(Collection<Player> players) throws IOException {
        Timeline timeline = plugin.match().timeline();
        for (int event : timeline.drain()) {
            String text = switch (event) {
                case 240 -> "钻石生成器升至 II 级";
                case 480 -> "绿宝石生成器升至 II 级";
                case 720 -> "钻石生成器升至 III 级";
                case 960 -> "绿宝石生成器升至 III 级";
                case 1140, 1170, 1190 -> (1200 - timeline.progress()) + " 秒后所有床将被摧毁";
                case 1200 -> "所有床已摧毁";
                case 1440, 1470, 1490 -> (1500 - timeline.progress()) + " 秒后虚空侵蚀，请撤往中岛";
                case 1500 -> "虚空开始侵蚀，请尽快前往中岛";
                default -> null;
            };
            if (text != null) {
                plugin.announce(text);
                plugin.getLogger().info("[草台杯] 时间线 " + event + " " + text);
            }
        }
        erosion.tick(timeline.progress());
        supplies.tick();
        upgrades.tick();
        utilities.tick();
        visibility.update();
        plugin.cosmetics().update();
        syncBeds();
        for (Player player : players) {
            UUID id = player.getUniqueId();
            var member = plugin.match().participant(id);
            if (member.state() == ALIVE && countdowns.containsKey(id)) spawn(player);
            if (member.state() == ALIVE && player.getItemOnCursor().isEmpty()) {
                Loadout.ensureSword(player.getInventory());
            }
            if (member.state() == RESPAWNING) {
                int seconds = plugin.match().secondsRemaining(id);
                if (!Integer.valueOf(seconds).equals(countdowns.put(id, seconds))) {
                    player.sendActionBar(Messages.personal(seconds + " 秒后复活"));
                }
            }
        }
    }

    private void syncBeds() {
        Set<String> beds = plugin.match().beds();
        for (var base : plugin.map().bases()) {
            if (beds.contains(base.team()) || !removedBeds.add(base.team())) continue;
            upgrades.loseBed(base.team());
            Block block = base.bed(plugin.world());
            if (block.getBlockData() instanceof Bed bed) {
                var direction = bed.getPart() == Bed.Part.HEAD ? bed.getFacing().getOppositeFace() : bed.getFacing();
                block.getRelative(direction).setType(Material.AIR, false);
                block.setType(Material.AIR, false);
            }
        }
    }

    boolean alive(Player player) {
        return plugin.active(player) && plugin.ready() && plugin.match().phase() == PLAYING
                && player.getWorld() == plugin.world() && plugin.match().participant(player.getUniqueId()).state() == ALIVE;
    }

    boolean inside(Location point) {
        return erosion.inside(point);
    }

    boolean placed(Block block) { return placed.contains(block); }
    void removePlaced(Block block) { placed.remove(block); }

    boolean canBuild(Block block) {
        if (block.getWorld() != plugin.world() || !inside(block.getLocation()) || block.getY() < plugin.map().buildMin()
                || block.getY() > plugin.map().buildMax()) return false;
        for (var base : plugin.map().bases()) {
            if (base.shop().covers(block) || base.upgrade().covers(block) || base.forge().covers(block)) return false;
            Location spawn = base.spawn(plugin.world());
            if (block.getX() == spawn.getBlockX() && block.getZ() == spawn.getBlockZ()
                    && block.getY() >= spawn.getBlockY() && block.getY() <= spawn.getBlockY() + 1) return false;
        }
        return plugin.map().diamonds().stream().noneMatch(p -> p.covers(block))
                && plugin.map().emeralds().stream().noneMatch(p -> p.covers(block));
    }

    boolean build(Block block, Material type) {
        if (!block.getType().isAir() || !canBuild(block)) return false;
        var bounds = org.bukkit.util.BoundingBox.of(block);
        for (var entity : block.getWorld().getNearbyEntities(bounds)) {
            if (entity instanceof Player player && alive(player) && bounds.overlaps(player.getBoundingBox())) return false;
        }
        block.setType(type, false);
        placed.add(block);
        return true;
    }

    void enemyHit(Player victim, UUID owner) {
        if (victim.getUniqueId().equals(owner)) return;
        plugin.match().recordHit(victim.getUniqueId(), owner);
        victim.removePotionEffect(org.bukkit.potion.PotionEffectType.INVISIBILITY);
    }

    void damageFrom(Player target, UUID owner, double damage) {
        UUID previous = specialOwner;
        specialOwner = owner;
        try {
            target.damage(damage);
        } finally {
            specialOwner = previous;
        }
    }

    private void distribute(Player victim, Player killer) {
        var stacks = new java.util.ArrayList<>(java.util.Arrays.asList(victim.getInventory().getContents()));
        stacks.add(victim.getItemOnCursor());
        victim.setItemOnCursor(null);
        for (var stack : stacks) {
            if (stack == null || stack.isEmpty()) continue;
            switch (stack.getType()) {
                case IRON_INGOT, GOLD_INGOT, DIAMOND, EMERALD -> {
                    if (killer == null || !plugin.active(killer) || killer.getWorld() != victim.getWorld()
                            || plugin.match().participant(killer.getUniqueId()).state() != ALIVE) {
                        victim.getWorld().dropItemNaturally(victim.getLocation(), stack.clone());
                    } else {
                        for (var excess : killer.getInventory().addItem(stack.clone()).values()) {
                            killer.getWorld().dropItemNaturally(killer.getLocation(), excess);
                        }
                    }
                }
                case ARROW, SPECTRAL_ARROW, TIPPED_ARROW ->
                        victim.getWorld().dropItemNaturally(victim.getLocation(), stack.clone());
                default -> { }
            }
        }
        victim.getInventory().clear();
    }

    @EventHandler(priority = EventPriority.HIGHEST, ignoreCancelled = true)
    public void damage(EntityDamageEvent event) {
        if (!(event.getEntity() instanceof Player victim) || !plugin.active(victim)) return;
        if (!alive(victim) || event.getDamageSource().getDamageType() == org.bukkit.damage.DamageType.ENDER_PEARL) {
            event.setCancelled(true);
            return;
        }
        BedWarsMatch match = plugin.match();
        UUID id = victim.getUniqueId();
        UUID attackerId = specialOwner;
        if (event instanceof EntityDamageByEntityEvent hit) {
            attackerId = utilities.tntOwner(hit.getDamager());
            Object source = hit.getDamager() instanceof Projectile shot ? shot.getShooter() : hit.getDamager();
            if (source instanceof Player attacker && attacker != victim) {
                attackerId = attacker.getUniqueId();
                if ((!alive(attacker) && !(hit.getDamager() instanceof Projectile))
                        || java.util.Objects.equals(match.participant(attackerId).team(), match.participant(id).team())) {
                    event.setCancelled(true);
                    return;
                }
                if (hit.getDamager() == attacker && attacker.getInventory().getItemInMainHand().getType() == Material.MACE) {
                    event.setDamage(BlastRules.maceDamage(attacker.getFallDistance(), hit.isCritical()));
                }
                // Firing cancels protection at launch. A late projectile from the
                // previous life must not strip the next life's protection.
                if (!(hit.getDamager() instanceof Projectile)) match.attack(attackerId);
            }
        }
        if (match.protectedFromDamage(id)) {
            event.setCancelled(true);
            return;
        }
        if (event.getFinalDamage() > 0) upgrades.hit(id);
        if (id.equals(attackerId)) attackerId = null;
        if (attackerId != null && !attackerId.equals(id)) {
            enemyHit(victim, attackerId);
        }
        if (event.getFinalDamage() >= victim.getHealth() || event.getCause() == EntityDamageEvent.DamageCause.VOID) {
            event.setCancelled(true);
            UUID credited = event.getCause() == EntityDamageEvent.DamageCause.VOID ? match.voidAttacker(id)
                    : attackerId;
            if (!match.die(id, credited)) return;
            if (event.getCause() == EntityDamageEvent.DamageCause.VOID) match.add(id, BedWarsMatch.Metric.VOID, 1);
            retirePlayer(victim);
            rememberSlots(victim);
            distribute(victim, credited == null ? null : org.bukkit.Bukkit.getPlayer(credited));
            if (match.participant(id).state() == ELIMINATED) plugin.resetChat(id);
            try {
                plugin.cosmetics().death(victim, credited, event.getCause() == EntityDamageEvent.DamageCause.VOID);
                watch(victim);
            } catch (IOException error) {
                plugin.fail(error);
            }
        }
    }

    @EventHandler public void hunger(FoodLevelChangeEvent event) {
        if (event.getEntity() instanceof Player player && plugin.active(player)) event.setCancelled(true);
    }

    @EventHandler(priority = EventPriority.HIGHEST, ignoreCancelled = true)
    public void destroy(BlockBreakEvent event) {
        Player player = event.getPlayer();
        if (!plugin.active(player)) return;
        Block block = event.getBlock();
        if (alive(player) && placed.remove(block)) {
            plugin.match().add(player.getUniqueId(), BedWarsMatch.Metric.MINE, 1);
            return;
        }
        event.setCancelled(true);
        if (!alive(player) || !(block.getBlockData() instanceof Bed)) return;
        for (var base : plugin.map().bases()) {
            if (base.owns(block) && plugin.match().breakBed(player.getUniqueId(), base.team())) {
                syncBeds();
                plugin.cosmetics().broken(player, base);
                plugin.announce(player.getName() + " 摧毁了" + plugin.menu().label(base.team()) + "的床");
                return;
            }
        }
    }

    @EventHandler(priority = EventPriority.HIGHEST, ignoreCancelled = true)
    public void place(BlockPlaceEvent event) {
        if (!plugin.active(event.getPlayer())) return;
        if (!alive(event.getPlayer())) {
            event.setCancelled(true);
            return;
        }
        if (!canBuild(event.getBlock())) {
            event.setCancelled(true);
            return;
        }
        placed.add(event.getBlock());
        plugin.match().add(event.getPlayer().getUniqueId(), BedWarsMatch.Metric.BUILD, 1);
    }

    @EventHandler public void interact(PlayerInteractEvent event) {
        if (!plugin.active(event.getPlayer()) || event.getClickedBlock() == null) return;
        if (!alive(event.getPlayer())) {
            event.setCancelled(true);
            return;
        }
        if (!event.getAction().isRightClick()) return;
        Block block = event.getClickedBlock();
        // Deny vanilla container, bed and workstation actions without blocking
        // right-click item use (including placing wool against protected terrain).
        if (block.getType().isInteractable() || block.getBlockData() instanceof Bed) {
            event.setUseInteractedBlock(org.bukkit.event.Event.Result.DENY);
        }
        if (event.getMaterial().name().endsWith("_AXE") && !placed(block)) {
            event.setUseItemInHand(org.bukkit.event.Event.Result.DENY);
        }
    }

    @EventHandler public void drop(PlayerDropItemEvent event) {
        Player player = event.getPlayer();
        if (!plugin.active(player)) return;
        Material type = event.getItemDrop().getItemStack().getType();
        if (!alive(player)) event.setCancelled(true);
        else if (type == Material.GOLDEN_SWORD) event.getItemDrop().remove();
        else if (Loadout.locked(event.getItemDrop().getItemStack())) event.setCancelled(true);
    }

    @EventHandler public void swap(PlayerSwapHandItemsEvent event) {
        if (plugin.active(event.getPlayer()) && !alive(event.getPlayer())) event.setCancelled(true);
    }

}
