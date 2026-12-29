package cn.caotaicup.blastball;

import cn.caotaicup.players.SnapshotStore;
import io.papermc.paper.event.player.PlayerArmSwingEvent;
import java.io.IOException;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.Color;
import org.bukkit.GameMode;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.attribute.Attribute;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.block.BlockBreakEvent;
import org.bukkit.event.block.BlockPlaceEvent;
import org.bukkit.event.entity.EntityDamageByEntityEvent;
import org.bukkit.event.entity.EntityDamageEvent;
import org.bukkit.event.entity.EntityPickupItemEvent;
import org.bukkit.event.entity.FoodLevelChangeEvent;
import org.bukkit.event.entity.PlayerDeathEvent;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.event.player.PlayerDropItemEvent;
import org.bukkit.event.player.PlayerInteractEntityEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.player.PlayerJoinEvent;
import org.bukkit.event.player.PlayerMoveEvent;
import org.bukkit.event.player.PlayerQuitEvent;
import org.bukkit.event.player.PlayerRespawnEvent;
import org.bukkit.event.player.PlayerSwapHandItemsEvent;
import org.bukkit.event.player.PlayerTeleportEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.inventory.ItemStack;
import org.bukkit.inventory.meta.LeatherArmorMeta;
import org.bukkit.util.Vector;

/** A snapshot spans one visit, including the waiting deck and any number of matches. */
final class Participants implements Listener {
    private final BlastBallPlugin plugin;
    private final SnapshotStore snapshots;
    private final Arena arena;
    private final Set<UUID> travelling = new HashSet<>();
    private final Map<UUID, Integer> pitTicks = new HashMap<>();
    private final Map<UUID, Long> lastUse = new HashMap<>();

    Participants(BlastBallPlugin plugin, SnapshotStore snapshots, Arena arena) {
        this.plugin = plugin;
        this.snapshots = snapshots;
        this.arena = arena;
    }

    boolean member(Player player) {
        return plugin.players.get(player.getUniqueId()) == player;
    }

    void enter(Player player) {
        if (member(player)) return;
        var id = player.getUniqueId();
        try {
            if (!snapshots.pending(id) && (player.isDead() || !player.getItemOnCursor().isEmpty())) {
                BlastBallPlugin.tell(player, "请先复活并放回鼠标上的物品，再用 /blastball join 进入球场");
                return;
            }
            snapshots.restore(player);
            snapshots.capture(player);
            plugin.players.put(id, player);
            plugin.admit(player);
        } catch (IOException | RuntimeException error) {
            player.kick(BlastBallPlugin.personal("未能安全进入球场，已保留原状态或恢复记录"));
            plugin.fail(error);
        }
    }

    void restore(Player player) {
        UUID id = player.getUniqueId();
        if (!plugin.players.remove(id, player)) return;
        pitTicks.remove(id);
        lastUse.remove(id);
        plugin.display.hide(player);
        plugin.forget(id);
        if (plugin.isEnabled()) plugin.menu.refreshWaiting();
        try {
            snapshots.restore(player);
        } catch (IOException | RuntimeException error) {
            plugin.fail(error);
        }
    }

    private void move(Player player, Location destination) {
        UUID id = player.getUniqueId();
        if (!travelling.add(id)) throw new IllegalStateException("球场传送重复");
        try {
            if (!player.teleport(destination)) throw new IllegalStateException("球场传送被拒绝");
            player.setVelocity(new Vector());
            player.setFallDistance(0);
        } finally {
            travelling.remove(id);
        }
    }

    void lineUp(Player player) {
        if (player.isDead()) return;
        pitTicks.remove(player.getUniqueId());
        move(player, arena.spawn(plugin.seat(player)));
    }

    void equip(Player player) {
        if (player.isDead()) return;
        var seat = plugin.seat(player);
        player.closeInventory();
        player.leaveVehicle();
        player.setItemOnCursor(null);
        var inv = player.getInventory();
        inv.clear();
        player.getEnderChest().clear();
        if (player.getGameMode() == GameMode.SPECTATOR) player.setSpectatorTarget(null);
        player.setGameMode(GameMode.ADVENTURE);
        player.setFlying(false);
        player.setAllowFlight(false);
        player.setInvulnerable(true);
        player.setGravity(true);
        player.setCollidable(false);
        player.getActivePotionEffects().forEach(effect -> player.removePotionEffect(effect.getType()));
        player.getAttribute(Attribute.MAX_HEALTH).setBaseValue(20);
        player.setHealth(20);
        player.setAbsorptionAmount(0);
        player.setFoodLevel(20);
        player.setSaturation(20);
        player.setExhaustion(0);
        player.setFireTicks(0);
        player.setFreezeTicks(0);
        player.setRemainingAir(player.getMaximumAir());
        player.setLevel(0);
        player.setExp(0);
        player.setTotalExperience(0);
        if (plugin.game == null) {
            if (player.hasPermission(BlastBallPlugin.ADMIN)) {
                inv.setItem(6, GameMenu.item(Material.COMPARATOR, "右键管理对局"));
            }
            readyItem(player);
            inv.setItem(8, GameMenu.item(Material.COMPASS, "右键打开玩家菜单"));
            inv.setHeldItemSlot(8);
        } else if (seat != null) {
            inv.setItem(0, GameMenu.item(Material.BLAZE_ROD, "球拍"));
            inv.setHeldItemSlot(0);
            var jersey = new ItemStack(Material.LEATHER_CHESTPLATE);
            jersey.editMeta(LeatherArmorMeta.class, meta -> {
                meta.setColor(seat.side == Side.RED ? Color.RED : Color.AQUA);
                meta.itemName(Component.text(seat.side.label + "队", NamedTextColor.WHITE));
            });
            inv.setChestplate(jersey);
        } else {
            inv.setItem(8, GameMenu.item(Material.COMPASS, "右键打开玩家菜单"));
            inv.setHeldItemSlot(8);
        }
        lineUp(player);
    }

    void readyItem(Player player) {
        boolean ready = plugin.ready.contains(player.getUniqueId());
        player.getInventory().setItem(7, ready ? GameMenu.item(Material.LIME_DYE, "已准备，右键取消")
                : GameMenu.item(Material.LIGHT_GRAY_DYE, "未准备，右键准备"));
    }

    void sample(Player player, Match game) {
        var seat = plugin.seat(player);
        if (seat == null || player.isDead()) return;
        UUID id = player.getUniqueId();
        var point = player.getLocation();
        if (!arena.allowed(point, seat)) {
            lineUp(player);
            point = player.getLocation();
        }
        double y = point.getY() - Arena.FLOOR;
        if (y < -.6) {
            if (pitTicks.merge(id, 1, Integer::sum) >= 16) {
                player.setVelocity(player.getVelocity().setY(.49));
                pitTicks.remove(id);
            }
        } else {
            pitTicks.remove(id);
        }
        game.pose(id, new Match.Pose(point.getX() - .5, y, point.getZ() - .5,
                point.getYaw(), point.getPitch(), player.isSneaking() && player.getInventory().getHeldItemSlot() == 0));
    }

    @EventHandler public void join(PlayerJoinEvent event) {
        enter(event.getPlayer());
    }

    @EventHandler public void quit(PlayerQuitEvent event) {
        var player = event.getPlayer();
        if (!member(player)) return;
        plugin.depart(player, false);
        restore(player);
    }

    @EventHandler public void teleport(PlayerTeleportEvent event) {
        Player player = event.getPlayer();
        if (member(player) && !travelling.contains(player.getUniqueId())) event.setCancelled(true);
    }

    @EventHandler public void walk(PlayerMoveEvent event) {
        var player = event.getPlayer();
        if (!member(player) || !event.hasChangedPosition() || travelling.contains(player.getUniqueId())) return;
        var seat = plugin.seat(player);
        var to = event.getTo();
        if (!arena.allowed(to, seat)) {
            event.setCancelled(true);
        } else if (seat != null && (plugin.game.serving > 0 || plugin.game.absence > 0)) {
            // Keep looking and jumping possible, without walking into a free first hit.
            event.setTo(to.clone().set(event.getFrom().getX(), to.getY(), event.getFrom().getZ()));
        }
    }

    private void use(Player player) {
        int slot = player.getInventory().getHeldItemSlot();
        if (slot == 0 && plugin.seat(player) != null) {
            plugin.game.input(player.getUniqueId(), Match.Action.PARRY);
            return;
        }
        if (plugin.game != null) {
            if (slot == 8 && plugin.seat(player) == null) plugin.menu.open(player);
            return;
        }
        if (slot == 7) {
            // A single right-click on a block can produce a second air-use event.
            long now = System.nanoTime();
            Long previous = lastUse.get(player.getUniqueId());
            if (previous != null && now - previous < 250_000_000) return;
            lastUse.put(player.getUniqueId(), now);
            plugin.toggle(player);
        } else if (slot == 8) plugin.menu.open(player);
        else if (slot == 6) plugin.menu.admin(player);
    }

    @EventHandler public void interact(PlayerInteractEvent event) {
        var player = event.getPlayer();
        if (!member(player)) return;
        event.setCancelled(true);
        if (event.getHand() == EquipmentSlot.HAND && event.getAction().isRightClick()) use(player);
    }

    @EventHandler public void useEntity(PlayerInteractEntityEvent event) {
        if (!member(event.getPlayer())) return;
        event.setCancelled(true);
        if (event.getHand() == EquipmentSlot.HAND) use(event.getPlayer());
    }

    @EventHandler public void swing(PlayerArmSwingEvent event) {
        var player = event.getPlayer();
        if (member(player) && event.getHand() == EquipmentSlot.HAND && plugin.seat(player) != null
                && player.getInventory().getHeldItemSlot() == 0) {
            plugin.game.input(player.getUniqueId(), Match.Action.SWING);
        }
    }

    @EventHandler public void blockBreak(BlockBreakEvent event) {
        if (member(event.getPlayer())) event.setCancelled(true);
    }

    @EventHandler public void blockPlace(BlockPlaceEvent event) {
        if (member(event.getPlayer())) event.setCancelled(true);
    }

    @EventHandler public void harm(EntityDamageEvent event) {
        if (event.getEntity() instanceof Player victim && member(victim)) event.setCancelled(true);
        if (event instanceof EntityDamageByEntityEvent attack
                && attack.getDamager() instanceof Player player && member(player)) event.setCancelled(true);
    }

    @EventHandler public void death(PlayerDeathEvent event) {
        if (!member(event.getEntity())) return;
        event.setKeepInventory(true);
        event.setKeepLevel(true);
        event.getDrops().clear();
        event.setDroppedExp(0);
    }

    @EventHandler public void respawn(PlayerRespawnEvent event) {
        Player player = event.getPlayer();
        if (!member(player)) return;
        event.setRespawnLocation(arena.spawn(plugin.seat(player)));
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (member(player) && player.isOnline()) plugin.safely(() -> equip(player));
        });
    }

    @EventHandler public void food(FoodLevelChangeEvent event) {
        if (event.getEntity() instanceof Player player && member(player)) event.setCancelled(true);
    }

    @EventHandler public void drop(PlayerDropItemEvent event) {
        if (member(event.getPlayer())) event.setCancelled(true);
    }

    @EventHandler public void pickup(EntityPickupItemEvent event) {
        if (event.getEntity() instanceof Player player && member(player)) event.setCancelled(true);
    }

    @EventHandler public void swap(PlayerSwapHandItemsEvent event) {
        if (member(event.getPlayer())) event.setCancelled(true);
    }

    @EventHandler public void drag(InventoryDragEvent event) {
        if (event.getWhoClicked() instanceof Player player && member(player)) event.setCancelled(true);
    }

    @EventHandler public void inventory(InventoryClickEvent event) {
        if (event.getWhoClicked() instanceof Player player && member(player)) event.setCancelled(true);
    }
}
