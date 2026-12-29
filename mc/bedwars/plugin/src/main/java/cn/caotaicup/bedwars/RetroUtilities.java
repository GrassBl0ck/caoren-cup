package cn.caotaicup.bedwars;

import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import org.bukkit.Material;
import org.bukkit.Sound;
import org.bukkit.block.Block;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.block.BlockBurnEvent;
import org.bukkit.event.block.BlockFadeEvent;
import org.bukkit.event.block.BlockSpreadEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.inventory.meta.Damageable;

final class RetroUtilities implements Listener {
    private final BedWarsPlugin plugin;
    private final RoundEvents events;
    private final Map<Block, Long> platforms = new HashMap<>();
    private final Map<Block, Long> flames = new HashMap<>();
    private final Set<Block> sources = new HashSet<>();

    RetroUtilities(BedWarsPlugin plugin, RoundEvents events) {
        this.plugin = plugin;
        this.events = events;
    }

    boolean temporary(Block block) { return platforms.containsKey(block) || flames.containsKey(block); }
    void water(Block block) { sources.add(block); }
    boolean canCollect(Block block) { return sources.contains(block) && events.canBuild(block); }

    void clear() {
        platforms.clear();
        flames.clear();
        sources.clear();
    }

    @EventHandler(priority = EventPriority.HIGH)
    public void use(PlayerInteractEvent event) {
        Player player = event.getPlayer();
        if (!plugin.retro() || !event.getAction().isRightClick() || !events.alive(player)
                || event.getHand() == null || ShopWindow.isOpen(player)) return;
        Material type = event.getMaterial();
        if (type != Material.SLIME_BALL && type != Material.FLINT_AND_STEEL) return;
        Block clicked = event.getClickedBlock();
        if (clicked != null && !player.isSneaking()
                && (clicked.getType() == Material.CHEST || clicked.getType() == Material.ENDER_CHEST)) return;
        event.setCancelled(true);
        var held = player.getInventory().getItem(event.getHand());
        if (held.getType() != type) return;
        if (type == Material.SLIME_BALL) {
            if (player.hasCooldown(type)) return;
            if (player.isOnGround()) {
                player.sendActionBar(Messages.personal("跳起或下落时才能展开救援平台"));
                return;
            }
            if (!rescue(player)) {
                player.sendActionBar(Messages.personal("脚下没有可放置平台的空间"));
                return;
            }
            held.setAmount(held.getAmount() - 1);
            player.setCooldown(type, 100);
        } else if (clicked != null) {
            Block target = clicked.getRelative(event.getBlockFace());
            if (!target.getType().isAir() || !events.canBuild(target)
                    || !target.getRelative(0, -1, 0).getType().isSolid()) return;
            target.setType(Material.FIRE, false);
            flames.put(target, plugin.gameMillis() + 10_000);
            var meta = (Damageable) held.getItemMeta();
            if (meta.getDamage() >= 9) held.setAmount(0);
            else {
                meta.setDamage(meta.getDamage() + 1);
                held.setItemMeta(meta);
            }
        }
    }

    private boolean rescue(Player player) {
        if (player.getY() < plugin.map().buildMin()) return false;
        Block center = player.getLocation().getBlock().getRelative(0, -1, 0);
        if (!events.canRescue(center) || !center.getType().isAir()) return false;
        // Visit each ring clockwise. Deadlines are tied to the original cell,
        // including when part of a later platform overlaps an earlier one.
        for (int radius = 2; radius >= 1; radius--) {
            int index = 0;
            for (int side = 0; side < 4; side++) {
                for (int offset = -radius; offset < radius; offset++) {
                    int x = switch (side) { case 0 -> offset; case 1 -> radius; case 2 -> -offset; default -> -radius; };
                    int z = switch (side) { case 0 -> -radius; case 1 -> offset; case 2 -> radius; default -> -offset; };
                    long deadline = (radius == 2 ? 7000 : 9000) + ++index * 125L;
                    add(center.getRelative(x, 0, z), deadline);
                }
            }
        }
        add(center, 10_000);
        return true;
    }

    private void add(Block block, long duration) {
        if (!block.getType().isAir() || !events.canRescue(block)) return;
        block.setType(Material.SLIME_BLOCK, false);
        platforms.put(block, plugin.gameMillis() + duration);
    }

    void tick() {
        expire(flames, Material.FIRE);
        expire(platforms, Material.SLIME_BLOCK);
    }

    private void expire(Map<Block, Long> blocks, Material expected) {
        blocks.entrySet().removeIf(entry -> {
            Block block = entry.getKey();
            if (block.getType() != expected) return true;
            if (plugin.gameMillis() < entry.getValue()) return false;
            block.setType(Material.AIR, true);
            if (expected == Material.SLIME_BLOCK) {
                for (Player viewer : block.getWorld().getPlayers()) {
                    if (viewer.getLocation().distanceSquared(block.getLocation()) <= 256) {
                        viewer.playSound(block.getLocation(), Sound.BLOCK_SLIME_BLOCK_BREAK,
                                plugin.core().volume(viewer) * .18f, 1.15f);
                    }
                }
            }
            return true;
        });
    }

    @EventHandler public void fade(BlockFadeEvent event) {
        if (flames.containsKey(event.getBlock())) event.setCancelled(true);
    }

    @EventHandler public void burn(BlockBurnEvent event) {
        if (plugin.retro() && event.getBlock().getWorld() == plugin.world()) event.setCancelled(true);
    }

    @EventHandler public void spread(BlockSpreadEvent event) {
        if (plugin.retro() && event.getBlock().getWorld() == plugin.world()
                && event.getSource().getType() == Material.FIRE) event.setCancelled(true);
    }
}
