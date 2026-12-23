package cn.caotaicup.bedwars;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.Sound;
import org.bukkit.SoundCategory;
import org.bukkit.entity.Item;
import org.bukkit.entity.Mannequin;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.entity.EntityPickupItemEvent;
import org.bukkit.event.entity.ItemMergeEvent;
import org.bukkit.event.player.PlayerInteractEntityEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.inventory.ItemStack;
import org.bukkit.util.Vector;

/** Tracks generator-owned entities separately from drops and ordinary shop items. */
final class BaseSupplies implements Listener {
    private final BedWarsPlugin plugin;
    private final RoundEvents events;
    private final TeamUpgrades upgrades;
    private static final int[] IRON_CAP = {48, 64, 96, 96, 144};
    private static final int[] GOLD_CAP = {8, 12, 16, 16, 24};
    private static final int[] RATE_HALVES = {2, 3, 4, 4, 6};
    private final java.util.Set<UUID> merchants = new java.util.HashSet<>();
    private final Map<UUID, Loadout> equipment = new HashMap<>();
    private final ItemShop shopMenu;
    private final Map<UUID, Item> resources = new HashMap<>();
    private final List<Forge> forges = new ArrayList<>();
    private final Map<String, Material> wool = new HashMap<>();
    private long nextSecond;
    private int seconds;

    private static final class Forge {
        final Location location;
        final List<Item> items = new ArrayList<>();
        final Material rare;
        final String team;
        int ironCredit;
        int goldCredit;
        int emeraldCredit;

        Forge(Location location, Material rare, String team) {
            this.team = team;
            this.location = location;
            this.rare = rare;
        }
    }

    BaseSupplies(BedWarsPlugin plugin, RoundEvents events, TeamUpgrades upgrades) {
        this.upgrades = upgrades;
        this.plugin = plugin;
        this.events = events;
        shopMenu = new ItemShop(plugin, events, this);
        plugin.getServer().getPluginManager().registerEvents(shopMenu, plugin);
    }

    void start() {
        seconds = 0;
        nextSecond = plugin.gameMillis() + 1_000;
        for (var base : plugin.map().bases()) {
            String bed = base.bed(plugin.world()).getType().name();
            wool.put(base.team(), Material.valueOf(bed.replace("_BED", "_WOOL")));
            var shop = plugin.world().spawn(base.shop().at(plugin.world()), Mannequin.class, npc -> {
                npc.setImmovable(true);
                npc.setInvulnerable(true);
                npc.setGravity(false);
                npc.setCollidable(false);
                npc.setPersistent(false);
                npc.customName(Component.text("物品商店", NamedTextColor.YELLOW));
                npc.setCustomNameVisible(true);
            });
            merchants.add(shop.getUniqueId());
            var forge = new Forge(base.forge().at(plugin.world()), null, base.team());
            forges.add(forge);
            drop(forge, Material.IRON_INGOT, 4, 48);
            drop(forge, Material.GOLD_INGOT, 1, 8);
        }
        for (var point : plugin.map().diamonds()) forges.add(new Forge(point.at(plugin.world()), Material.DIAMOND, null));
        for (var point : plugin.map().emeralds()) forges.add(new Forge(point.at(plugin.world()), Material.EMERALD, null));
        for (var forge : forges) {
            plugin.world().addPluginChunkTicket(forge.location.getBlockX() >> 4, forge.location.getBlockZ() >> 4, plugin);
        }
    }

    void clear() {
        merchants.clear();
        equipment.clear();
        resources.clear();
        forges.clear();
        wool.clear();
    }

    void tick() {
        if (plugin.gameMillis() < nextSecond) return;
        nextSecond += 1_000;
        seconds++;
        for (var forge : forges) {
            if (!events.inside(forge.location)) continue;
            forge.items.removeIf(item -> {
                if (item.isValid()) return false;
                resources.remove(item.getUniqueId());
                return true;
            });
            if (forge.rare != null) {
                boolean diamond = forge.rare == Material.DIAMOND;
                int progress = plugin.match().timeline().progress();
                int level = progress < (diamond ? 240 : 480) ? 1 : progress < (diamond ? 720 : 960) ? 2 : 3;
                int interval = (diamond ? 1 : 2) * (40 - 10 * level);
                if (seconds % interval == 0) drop(forge, forge.rare, 1, 2 + 2 * level);
                continue;
            }
            int level = upgrades.forgeLevel(forge.team);
            forge.ironCredit += RATE_HALVES[level];
            forge.goldCredit += RATE_HALVES[level];
            drop(forge, Material.IRON_INGOT, forge.ironCredit / 2, IRON_CAP[level]);
            forge.ironCredit %= 2;
            if (forge.goldCredit >= 12) {
                drop(forge, Material.GOLD_INGOT, forge.goldCredit / 12, GOLD_CAP[level]);
                forge.goldCredit %= 12;
            }
            if (level >= 3) {
                forge.emeraldCredit += level == 3 ? 1 : 2;
                if (forge.emeraldCredit >= 60) {
                    drop(forge, Material.EMERALD, 1, level == 3 ? 2 : 4);
                    forge.emeraldCredit -= 60;
                }
            }
        }
    }

    private void drop(Forge forge, Material type, int count, int cap) {
        int present = 0;
        Item partial = null;
        for (Item item : forge.items) {
            ItemStack stack = item.getItemStack();
            if (stack.getType() != type) continue;
            present += stack.getAmount();
            if (stack.getAmount() < stack.getMaxStackSize()) partial = item;
        }
        count = Math.min(count, cap - present);
        if (count <= 0) return;
        if (partial != null) {
            ItemStack stack = partial.getItemStack();
            int merged = Math.min(count, stack.getMaxStackSize() - stack.getAmount());
            stack.setAmount(stack.getAmount() + merged);
            partial.setItemStack(stack);
            count -= merged;
            if (count == 0) return;
        }
        Item item = plugin.world().dropItem(forge.location, new ItemStack(type, count), entity -> {
            entity.setVelocity(new Vector());
            entity.setUnlimitedLifetime(true);
        });
        forge.items.add(item);
        resources.put(item.getUniqueId(), item);
    }

    @EventHandler public void merge(ItemMergeEvent event) {
        if (resources.containsKey(event.getEntity().getUniqueId()) || resources.containsKey(event.getTarget().getUniqueId())) {
            event.setCancelled(true);
        }
    }

    @EventHandler(priority = EventPriority.HIGHEST, ignoreCancelled = true)
    public void pickup(EntityPickupItemEvent event) {
        Item item = event.getItem();
        if (!resources.containsKey(item.getUniqueId())) return;
        event.setCancelled(true);
        if (!(event.getEntity() instanceof Player collector) || !events.alive(collector) || !item.isValid()) return;

        // Purpur exposes the portion that fits as the entity stack during this event.
        ItemStack offered = item.getItemStack().clone();
        int before = offered.getAmount();
        var excess = collector.getInventory().addItem(offered);
        int rejected = excess.values().stream().mapToInt(ItemStack::getAmount).sum();
        int received = before - rejected;
        if (received <= 0) return;
        collected(collector, received);
        int remaining = event.getRemaining() + rejected;
        if (remaining == 0) {
            resources.remove(item.getUniqueId());
            item.remove();
        } else {
            item.setItemStack(new ItemStack(offered.getType(), remaining));
        }

        if (offered.getType() != Material.IRON_INGOT && offered.getType() != Material.GOLD_INGOT) return;
        var match = plugin.match();
        String team = match.participant(collector.getUniqueId()).team();
        Location point = collector.getLocation();
        for (Player player : plugin.world().getPlayers()) {
            if (player == collector || !events.alive(player) || !team.equals(match.participant(player.getUniqueId()).team())) continue;
            Location other = player.getLocation();
            if (Math.abs(point.getX() - other.getX()) <= 3 && Math.abs(point.getY() - other.getY()) <= 3
                    && Math.abs(point.getZ() - other.getZ()) <= 3) {
                // Only the amount accepted by this recipient counts. Never drop an extra copy.
                var leftover = player.getInventory().addItem(new ItemStack(offered.getType(), received));
                int missed = leftover.values().stream().mapToInt(ItemStack::getAmount).sum();
                collected(player, received - missed);
            }
        }
    }

    private void collected(Player player, int count) {
        if (count <= 0) return;
        plugin.match().add(player.getUniqueId(), BedWarsMatch.Metric.LOOT, count);
        // Generator pickups are cancelled for splitting, so there is no vanilla
        // pickup cue. Normal dropped items still use the client sound.
        float volume = plugin.core().volume(player);
        if (volume > 0) {
            player.playSound(player.getLocation(), Sound.ENTITY_ITEM_PICKUP,
                    SoundCategory.PLAYERS, volume * .14f, 1.8f);
        }
    }

    void preview(Player player) { shopMenu.preview(player); }

    void refreshEquipment(Player player) { upgrades.applyEquipment(player); }

    Loadout equipment(Player player) {
        return equipment.computeIfAbsent(player.getUniqueId(), id -> new Loadout());
    }

    Material wool(Player player) {
        return wool.get(plugin.match().participant(player.getUniqueId()).team());
    }

    @EventHandler public void open(PlayerInteractEntityEvent event) {
        if (!merchants.contains(event.getRightClicked().getUniqueId())) return;
        event.setCancelled(true);
        Player player = event.getPlayer();
        if (event.getHand() == EquipmentSlot.HAND && events.alive(player)) shopMenu.open(player);
    }
}
