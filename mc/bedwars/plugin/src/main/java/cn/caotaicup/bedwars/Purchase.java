package cn.caotaicup.bedwars;

import java.util.Arrays;
import org.bukkit.Material;
import org.bukkit.inventory.ItemStack;
import org.bukkit.inventory.PlayerInventory;

/** Plan a complete exchange on copies. The payment slot may become a delivery slot. */
final class Purchase {
    enum Outcome { BOUGHT, POOR, FULL, MAXED, MISSING }

    private Purchase() {}

    static Outcome exchange(PlayerInventory inventory, Catalog.Offer offer, int replace, int preferred) {
        ItemStack product = offer.item();
        ItemStack[] items = debit(inventory, offer.currency(), offer.price());
        if (items == null) return Outcome.POOR;
        // Only the free sword is replaceable. Use the transaction's storage
        // snapshot, never armour or offhand slots, even with a preferred slot.
        if (product.getType().name().endsWith("_SWORD")) {
            for (int i = 0; i < items.length; i++) {
                if (items[i] != null && items[i].getType() == Material.GOLDEN_SWORD) {
                    replace = i;
                    break;
                }
            }
        }
        return deliver(inventory, offer, replace, preferred, product, items);
    }

    static boolean charge(PlayerInventory inventory, Material currency, int price) {
        ItemStack[] items = debit(inventory, currency, price);
        if (items == null) return false;
        inventory.setStorageContents(items);
        return true;
    }

    private static ItemStack[] debit(PlayerInventory inventory, Material currency, int price) {
        ItemStack[] items = Arrays.stream(inventory.getStorageContents())
                .map(item -> item == null ? null : item.clone()).toArray(ItemStack[]::new);
        int due = price;
        for (int i = 0; i < items.length && due > 0; i++) {
            ItemStack stack = items[i];
            if (stack == null || stack.getType() != currency) continue;
            int spent = Math.min(stack.getAmount(), due);
            due -= spent;
            if (spent == stack.getAmount()) items[i] = null;
            else stack.setAmount(stack.getAmount() - spent);
        }
        return due == 0 ? items : null;
    }

    private static Outcome deliver(PlayerInventory inventory, Catalog.Offer offer, int replace,
                                   int preferred, ItemStack product, ItemStack[] items) {

        if (offer.section() == Catalog.Section.ARMOR || replace >= 0) {
            if (replace >= 0 && replace < items.length) items[replace] = product.clone();
            inventory.setStorageContents(items);
            if (replace >= items.length) inventory.setItem(replace, product.clone());
            return Outcome.BOUGHT;
        }

        int remaining = product.getAmount();
        for (ItemStack stack : items) {
            if (stack == null || !stack.isSimilar(product)) continue;
            int added = Math.min(remaining, Math.max(0, stack.getMaxStackSize() - stack.getAmount()));
            stack.setAmount(stack.getAmount() + added);
            remaining -= added;
        }
        if (remaining > 0 && preferred >= 0 && preferred < 9) {
            var current = items[preferred];
            if (current != null && current.getType() != Material.COMPASS) {
                for (int i = 0; i < items.length; i++) {
                    if (items[i] == null || items[i].isEmpty()) {
                        items[i] = current;
                        items[preferred] = null;
                        break;
                    }
                }
            }
            if (items[preferred] == null) {
                items[preferred] = product.clone();
                items[preferred].setAmount(remaining);
                remaining = 0;
            }
        }
        for (int i = 0; i < items.length && remaining > 0; i++) {
            if (items[i] != null && !items[i].isEmpty()) continue;
            items[i] = product.clone();
            int added = Math.min(remaining, product.getMaxStackSize());
            items[i].setAmount(added);
            remaining -= added;
        }
        if (remaining > 0) return Outcome.FULL;
        inventory.setStorageContents(items);
        return Outcome.BOUGHT;
    }
}
