package cn.caotaicup.bedwars;

import java.util.ArrayList;
import java.util.List;
import org.bukkit.DyeColor;
import org.bukkit.Material;
import org.bukkit.NamespacedKey;
import org.bukkit.enchantments.Enchantment;
import org.bukkit.inventory.ItemStack;
import org.bukkit.inventory.PlayerInventory;
import org.bukkit.inventory.meta.LeatherArmorMeta;
import org.bukkit.persistence.PersistentDataType;

import static cn.caotaicup.bedwars.Catalog.Section.*;
import static org.bukkit.Material.*;

/** Permanent purchases belong to a player in one match, not to a Bukkit inventory. */
final class Loadout {
    private static final NamespacedKey TOOL = new NamespacedKey("caotaicup", "tool");
    private static final NamespacedKey LEVEL = new NamespacedKey("caotaicup", "level");
    private static final String[] ARMOR_TYPES = {"LEATHER", "COPPER", "IRON", "DIAMOND", "NETHERITE"};
    private static final String[] ARMOR_NAMES = {"皮革", "铜", "铁", "钻石", "下界合金"};
    private static final Material[] PICKS = {WOODEN_PICKAXE, COPPER_PICKAXE, GOLDEN_PICKAXE, DIAMOND_PICKAXE};
    private static final Material[] AXES = {WOODEN_AXE, WOODEN_AXE, GOLDEN_AXE, COPPER_AXE};
    private static final int[] PICK_SPEED = {1, 2, 3, 4};
    private static final int[] AXE_SPEED = {0, 3, 2, 5};
    private static final int[] TOOL_COSTS = {10, 10, 3, 6};
    private static final String[] PICK_NAMES = {"木镐 · 效率 I", "铜镐 · 效率 II", "金镐 · 效率 III", "钻石镐 · 效率 IV"};
    private static final String[] AXE_NAMES = {"木斧", "木斧 · 效率 III", "金斧 · 效率 II", "铜斧 · 效率 V"};

    private int deaths;
    private int armor;
    private boolean boughtNetherite;
    private int pick;
    private int axe;
    private boolean shears;
    private int pickSlot = -1;
    private int axeSlot = -1;
    private int shearsSlot = -1;

    void applyDeaths(int total) {
        int lost = total - deaths;
        if (lost <= 0) return;
        deaths = total;
        armor = Math.min(3, armor);
        if (pick > 0) pick = Math.max(1, pick - lost);
        if (axe > 0) axe = Math.max(1, axe - lost);
    }

    private static ItemStack tool(String kind, int tier) {
        Material type;
        int speed;
        if (kind.equals("shears")) {
            type = SHEARS;
            speed = 0;
        } else if (kind.equals("pick")) {
            type = PICKS[tier - 1];
            speed = PICK_SPEED[tier - 1];
        } else {
            type = AXES[tier - 1];
            speed = AXE_SPEED[tier - 1];
        }
        var item = Catalog.durable(type);
        if (speed > 0) item.addUnsafeEnchantment(Enchantment.EFFICIENCY, speed);
        item.editPersistentDataContainer(tags -> {
            tags.set(TOOL, PersistentDataType.STRING, kind);
            tags.set(LEVEL, PersistentDataType.INTEGER, tier);
        });
        return item;
    }

    static int baseEfficiency(ItemStack item) {
        var tags = item.getPersistentDataContainer();
        int level = tags.getOrDefault(LEVEL, PersistentDataType.INTEGER, 0);
        if (level < 1 || level > 4) return -1;
        return switch (tags.getOrDefault(TOOL, PersistentDataType.STRING, "")) {
            case "pick" -> PICK_SPEED[level - 1];
            case "axe" -> AXE_SPEED[level - 1];
            case "shears" -> 0;
            default -> -1;
        };
    }

    static boolean locked(ItemStack item) {
        return item != null && (item.getType() == COMPASS || item.getType() == GOLDEN_SWORD
                || item.getPersistentDataContainer().has(TOOL));
    }

    private static int find(PlayerInventory inventory, String kind, int tier) {
        if (tier == 0) return -1;
        for (int i = 0; i < inventory.getSize(); i++) {
            ItemStack item = inventory.getItem(i);
            if (item == null) continue;
            var tags = item.getPersistentDataContainer();
            if (kind.equals(tags.get(TOOL, PersistentDataType.STRING))
                    && tags.getOrDefault(LEVEL, PersistentDataType.INTEGER, -1) == tier) return i;
        }
        return -1;
    }

    void remember(PlayerInventory inventory) {
        pickSlot = find(inventory, "pick", pick);
        axeSlot = find(inventory, "axe", axe);
        shearsSlot = find(inventory, "shears", shears ? 1 : 0);
    }

    static void ensureSword(PlayerInventory inventory) {
        int empty = -1;
        ItemStack[] contents = inventory.getStorageContents();
        for (int i = 0; i < contents.length; i++) {
            var item = contents[i];
            if (item == null || item.isEmpty()) {
                if (empty < 0) empty = i;
            } else if (item.getType().name().endsWith("_SWORD")) {
                return;
            }
        }
        if (empty >= 0) inventory.setItem(empty, Catalog.durable(GOLDEN_SWORD));
    }

    void equip(PlayerInventory inventory, Material wool) {
        equipArmor(inventory, wool);
        if (pick > 0) restoreTool(inventory, pickSlot, tool("pick", pick));
        if (axe > 0) restoreTool(inventory, axeSlot, tool("axe", axe));
        if (shears) restoreTool(inventory, shearsSlot, tool("shears", 1));
        ensureSword(inventory);
    }

    private void restoreTool(PlayerInventory inventory, int slot, ItemStack tool) {
        if (slot < 0 || inventory.getItem(slot) != null) slot = inventory.firstEmpty();
        if (slot < 0) throw new IllegalStateException("复活工具无可用位置");
        inventory.setItem(slot, tool);
    }

    void recolor(PlayerInventory inventory, Material wool) {
        var color = DyeColor.valueOf(wool.name().replace("_WOOL", "")).getColor();
        var armor = inventory.getArmorContents();
        for (ItemStack item : armor) {
            if (item != null && item.getItemMeta() instanceof LeatherArmorMeta) {
                item.editMeta(LeatherArmorMeta.class, meta -> meta.setColor(color));
            }
        }
        inventory.setArmorContents(armor);
    }

    private void equipArmor(PlayerInventory inventory, Material wool) {
        var color = DyeColor.valueOf(wool.name().replace("_WOOL", "")).getColor();
        String tier = ARMOR_TYPES[armor];
        ItemStack[] pieces = {Catalog.durable(Material.valueOf(tier + "_BOOTS")),
                Catalog.durable(Material.valueOf(tier + "_LEGGINGS")), Catalog.durable(LEATHER_CHESTPLATE),
                Catalog.durable(LEATHER_HELMET)};
        for (ItemStack item : pieces) {
            if (item.getType().name().startsWith("LEATHER_")) {
                item.editMeta(LeatherArmorMeta.class, meta -> meta.setColor(color));
            }
        }
        inventory.setArmorContents(pieces);
    }

    List<Catalog.Offer> upgrades() {
        var offers = new ArrayList<Catalog.Offer>();
        int next = Math.min(4, armor + 1);
        int armorCost = switch (armor) {
            case 0 -> 18;
            case 1 -> 8;
            case 2 -> 4;
            case 3 -> boughtNetherite ? 3 : 6;
            default -> 0;
        };
        Material payment = armor == 0 ? IRON_INGOT : armor == 1 ? GOLD_INGOT : EMERALD;
        offers.add(new Catalog.Offer("armor", ARMOR, ARMOR_NAMES[next] + "护腿和靴子",
                Catalog.durable(Material.valueOf(ARMOR_TYPES[next] + "_LEGGINGS")), payment, armorCost));
        offers.add(new Catalog.Offer("shears", TOOLS, "永久剪刀", tool("shears", 1), IRON_INGOT, shears ? 0 : 20));
        offers.add(nextTool("pick", pick, PICK_NAMES));
        offers.add(nextTool("axe", axe, AXE_NAMES));
        return offers;
    }

    private Catalog.Offer nextTool(String kind, int current, String[] names) {
        int index = Math.min(3, current);
        return new Catalog.Offer(kind, TOOLS, names[index], tool(kind, index + 1),
                index < 2 ? IRON_INGOT : GOLD_INGOT, current == 4 ? 0 : TOOL_COSTS[index]);
    }

    Purchase.Outcome buy(PlayerInventory inventory, Material wool, Catalog.Offer offer, int target) {
        if (offer.price() == 0) return Purchase.Outcome.MAXED;
        int replace = switch (offer.id()) {
            case "pick" -> find(inventory, "pick", pick);
            case "axe" -> find(inventory, "axe", axe);
            default -> -1;
        };
        if ((offer.id().equals("pick") && pick > 0 || offer.id().equals("axe") && axe > 0) && replace < 0) {
            return Purchase.Outcome.MISSING;
        }
        var outcome = Purchase.exchange(inventory, offer, replace, target);
        if (outcome != Purchase.Outcome.BOUGHT) return outcome;
        switch (offer.id()) {
            case "armor" -> {
                armor++;
                if (armor == 4) boughtNetherite = true;
                equipArmor(inventory, wool);
            }
            case "pick" -> pick++;
            case "axe" -> axe++;
            case "shears" -> shears = true;
        }
        return outcome;
    }
}
