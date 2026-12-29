package cn.caotaicup.legacy;

import java.util.function.Consumer;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Material;
import org.bukkit.NamespacedKey;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.entity.PlayerDeathEvent;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.event.player.PlayerDropItemEvent;
import org.bukkit.event.player.PlayerInteractEntityEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.player.PlayerSwapHandItemsEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.inventory.ItemStack;
import org.bukkit.persistence.PersistentDataType;
import org.bukkit.plugin.java.JavaPlugin;

/** Reserved while waiting only. Upstream trackers and kits are not menu items. */
final class WaitingCompass implements Listener {
    private final NamespacedKey marker;
    private final ItemStack compass;
    private final Consumer<Player> open;

    WaitingCompass(JavaPlugin plugin, Consumer<Player> open) {
        this.open = open;
        marker = new NamespacedKey(plugin, "waiting_menu");
        compass = new ItemStack(Material.COMPASS);
        compass.editMeta(meta -> {
            meta.itemName(Component.text("右键打开游戏菜单", NamedTextColor.AQUA));
            meta.getPersistentDataContainer().set(marker, PersistentDataType.BYTE, (byte) 1);
        });
        plugin.getServer().getPluginManager().registerEvents(this, plugin);
    }

    private boolean ours(ItemStack item) {
        return item != null && item.getType() == Material.COMPASS
                && item.getPersistentDataContainer().has(marker, PersistentDataType.BYTE);
    }

    void give(Player player, boolean focus) {
        var bag = player.getInventory();
        if (!ours(bag.getItem(0))) {
            // Some waiting areas supply materials before the player starts building.
            var previous = bag.getItem(0);
            if (previous != null && !previous.isEmpty()) {
                int spare = bag.firstEmpty();
                if (spare < 0) return;
                bag.setItem(spare, previous.clone());
            }
            bag.setItem(0, compass.clone());
        }
        if (focus) bag.setHeldItemSlot(0);
    }

    void remove(Player player) {
        var bag = player.getInventory();
        if (ours(bag.getItem(0))) bag.clear(0);
    }

    @EventHandler public void use(PlayerInteractEvent event) {
        if (event.getHand() != EquipmentSlot.HAND || !ours(event.getItem())) return;
        event.setCancelled(true);
        if (event.getAction().isRightClick()) open.accept(event.getPlayer());
    }

    @EventHandler public void useOnEntity(PlayerInteractEntityEvent event) {
        Player player = event.getPlayer();
        if (event.getHand() == EquipmentSlot.HAND && ours(player.getInventory().getItemInMainHand())) {
            event.setCancelled(true);
            open.accept(player);
        }
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (ours(event.getCurrentItem()) || ours(event.getCursor())
                || event.getHotbarButton() == 0 && ours(event.getWhoClicked().getInventory().getItem(0))) {
            event.setCancelled(true);
        }
    }

    @EventHandler public void drag(InventoryDragEvent event) {
        if (ours(event.getOldCursor())) event.setCancelled(true);
    }

    @EventHandler public void drop(PlayerDropItemEvent event) {
        if (ours(event.getItemDrop().getItemStack())) event.setCancelled(true);
    }

    @EventHandler public void swap(PlayerSwapHandItemsEvent event) {
        if (ours(event.getOffHandItem()) || ours(event.getMainHandItem())) event.setCancelled(true);
    }

    @EventHandler public void death(PlayerDeathEvent event) {
        event.getDrops().removeIf(this::ours);
    }
}
