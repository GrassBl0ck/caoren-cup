package cn.caotaicup.bedwars;

import org.bukkit.Bukkit;
import org.bukkit.entity.Player;
import org.bukkit.event.player.PlayerInteractEntityEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.inventory.InventoryHolder;

/** Both vendors must win over the use-item packet from the same right click. */
interface ShopWindow extends InventoryHolder {
    static boolean isOpen(Player player) {
        return player.getOpenInventory().getTopInventory().getHolder(false) instanceof ShopWindow;
    }

    static boolean begin(PlayerInteractEntityEvent event, RoundEvents events, BedWarsPlugin plugin) {
        event.setCancelled(true);
        Player player = event.getPlayer();
        if (!events.alive(player)) return false;
        player.clearActiveItem();
        if (event.getHand() != EquipmentSlot.HAND || isOpen(player)) return false;
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (plugin.active(player) && isOpen(player)) player.clearActiveItem();
        });
        return true;
    }
}
