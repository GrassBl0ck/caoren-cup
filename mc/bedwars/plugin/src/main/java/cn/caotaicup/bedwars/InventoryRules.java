package cn.caotaicup.bedwars;

import io.papermc.paper.event.entity.EntityLoadCrossbowEvent;
import org.bukkit.Material;
import org.bukkit.block.Chest;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.entity.EntityPickupItemEvent;
import org.bukkit.event.inventory.ClickType;
import org.bukkit.event.inventory.InventoryAction;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.event.inventory.InventoryType;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.player.PlayerItemConsumeEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryView;
import org.bukkit.inventory.ItemStack;
import org.bukkit.inventory.meta.CrossbowMeta;

final class InventoryRules implements Listener {
    private final BedWarsPlugin plugin;
    private final RoundEvents events;

    InventoryRules(BedWarsPlugin plugin, RoundEvents events) {
        this.plugin = plugin;
        this.events = events;
    }

    private static boolean charged(ItemStack item) {
        return item != null && item.getType() == Material.CROSSBOW
                && item.getItemMeta() instanceof CrossbowMeta meta && meta.hasChargedProjectiles();
    }

    private static boolean hand(int slot) {
        return slot == 40 || slot >= 0 && slot < 9;
    }

    private static boolean anotherLoaded(Player player, int except) {
        var inventory = player.getInventory();
        for (int i = 0; i < 9; i++) {
            if (i != except && charged(inventory.getItem(i))) return true;
        }
        return except != 40 && charged(inventory.getItemInOffHand());
    }

    @EventHandler(ignoreCancelled = true)
    public void load(EntityLoadCrossbowEvent event) {
        if (!(event.getEntity() instanceof Player player) || !events.alive(player)) return;
        int source = event.getHand() == EquipmentSlot.OFF_HAND ? 40 : player.getInventory().getHeldItemSlot();
        if (anotherLoaded(player, source)) {
            event.setCancelled(true);
            event.setConsumeItem(false);
            Messages.tell(player, "快捷栏和副手只能有一把已装填的弩");
        }
    }

    @EventHandler(ignoreCancelled = true)
    public void pickup(EntityPickupItemEvent event) {
        if (!(event.getEntity() instanceof Player player) || !events.alive(player)) return;
        ItemStack item = event.getItem().getItemStack();
        if (charged(item) && anotherLoaded(player, -1) && hand(player.getInventory().firstEmpty())) {
            event.setCancelled(true);
            for (int i = 9; i < 36; i++) {
                if (player.getInventory().getItem(i) == null) {
                    player.getInventory().setItem(i, item.clone());
                    event.getItem().remove();
                    break;
                }
            }
        }
    }

    @EventHandler(priority = EventPriority.LOWEST)
    public void shopUse(PlayerInteractEvent event) {
        Player player = event.getPlayer();
        if (!event.getAction().isRightClick() || !plugin.active(player) || !ShopWindow.isOpen(player)) return;
        event.setCancelled(true);
        player.clearActiveItem();
    }

    @EventHandler(priority = EventPriority.LOWEST)
    public void shopConsume(PlayerItemConsumeEvent event) {
        if (ShopWindow.isOpen(event.getPlayer())) event.setCancelled(true);
    }

    @EventHandler(ignoreCancelled = true)
    public void drink(PlayerItemConsumeEvent event) {
        if (events.alive(event.getPlayer()) && event.getItem().getType() == Material.POTION) {
            event.setReplacement(new ItemStack(Material.AIR));
        }
    }

    @EventHandler public void chest(PlayerInteractEvent event) {
        if (plugin.retro() || !events.alive(event.getPlayer()) || event.getClickedBlock() == null || ShopWindow.isOpen(event.getPlayer())) return;
        var block = event.getClickedBlock();
        if (block.getType() != Material.CHEST && block.getType() != Material.ENDER_CHEST) return;
        event.setCancelled(true);
        if (event.getHand() != EquipmentSlot.HAND || event.getMaterial() == Material.COMPASS) return;
        Player player = event.getPlayer();
        for (var base : plugin.map().bases()) {
            Inventory destination;
            if (block.equals(base.chest().at(plugin.world()).getBlock()) && block.getState() instanceof Chest chest) {
                if (!base.team().equals(plugin.match().participant(player.getUniqueId()).team())
                        && plugin.match().contending(base.team())) {
                    Messages.tell(player, "对方淘汰后才能开箱");
                    return;
                }
                destination = chest.getBlockInventory();
            } else if (block.equals(base.ender().at(plugin.world()).getBlock())) {
                destination = player.getEnderChest();
            } else continue;
            if (event.getAction().isRightClick()) player.openInventory(destination);
            else if (event.getAction().isLeftClick()) deposit(player, destination);
            return;
        }
    }

    private void deposit(Player player, Inventory destination) {
        var inventory = player.getInventory();
        var held = inventory.getItemInMainHand();
        if (held.isEmpty() || Loadout.locked(held)) return;
        int selected = inventory.getHeldItemSlot();
        for (int i = 0; i < 36; i++) {
            if (i != selected && !player.isSneaking()) continue;
            var item = inventory.getItem(i);
            if (item == null || !item.isSimilar(held) || Loadout.locked(item)) continue;
            var excess = destination.addItem(item.clone());
            inventory.setItem(i, excess.get(0));
            if (!excess.isEmpty()) {
                Messages.tell(player, "箱子已满");
                break;
            }
        }
    }

    private boolean storage(Inventory inventory) {
        return inventory.getType() == InventoryType.ENDER_CHEST || inventory.getHolder() instanceof Chest
                || (plugin.retro() && inventory.getHolder() instanceof org.bukkit.block.DoubleChest);
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getWhoClicked() instanceof Player player) || !plugin.active(player)) return;
        var top = event.getView().getTopInventory();
        boolean personal = top.getType() == InventoryType.CRAFTING;
        boolean storage = storage(top);
        if (!events.alive(player) || !personal && !storage || event.getSlotType() == InventoryType.SlotType.ARMOR && !(plugin.retro() && event.getSlot() == 38)
                || event.getSlotType() == InventoryType.SlotType.CRAFTING
                || event.getSlotType() == InventoryType.SlotType.RESULT) {
            event.setCancelled(true);
            return;
        }
        if (event.getRawSlot() == InventoryView.OUTSIDE) {
            // Let vanilla split the cursor stack and issue PlayerDropItemEvent exactly once.
            var action = event.getAction();
            var cursor = event.getCursor();
            if (action != InventoryAction.DROP_ALL_CURSOR && action != InventoryAction.DROP_ONE_CURSOR
                    || Loadout.locked(cursor) && cursor.getType() != Material.GOLDEN_SWORD) {
                event.setCancelled(true);
            }
            return;
        }
        if (event.getRawSlot() < 0) {
            event.setCancelled(true);
            return;
        }
        boolean own = event.getClickedInventory() instanceof org.bukkit.inventory.PlayerInventory;
        int slot = own ? event.getSlot() : -1;
        int button = event.getClick() == ClickType.SWAP_OFFHAND ? 40 : event.getHotbarButton();
        var action = event.getAction();
        var current = event.getCurrentItem();
        var carried = event.getCursor();
        if (storage && (!own && (Loadout.locked(carried)
                || button >= 0 && Loadout.locked(player.getInventory().getItem(button)))
                || own && event.isShiftClick() && Loadout.locked(current))) {
            event.setCancelled(true);
            return;
        }
        if (button >= 0) {
            // Swapping two hand slots cannot increase their combined loaded count.
            if (!hand(slot) && charged(current) && anotherLoaded(player, button)) event.setCancelled(true);
            return;
        }
        if (action == InventoryAction.MOVE_TO_OTHER_INVENTORY && charged(current)
                && !hand(slot) && anotherLoaded(player, -1)) {
            event.setCancelled(true);
            return;
        }
        if (hand(slot) && charged(carried) && anotherLoaded(player, slot)) event.setCancelled(true);
    }

    @EventHandler public void drag(InventoryDragEvent event) {
        if (!(event.getWhoClicked() instanceof Player player) || !plugin.active(player)) return;
        var top = event.getView().getTopInventory();
        if (!events.alive(player) || charged(event.getOldCursor())) {
            event.setCancelled(true);
            return;
        }
        for (int raw : event.getRawSlots()) {
            if (raw < top.getSize() && (!storage(top)
                    || Loadout.locked(event.getOldCursor()))) {
                event.setCancelled(true);
                return;
            }
        }
    }
}
