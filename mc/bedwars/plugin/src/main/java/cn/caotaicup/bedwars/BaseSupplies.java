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
import org.bukkit.entity.Item;
import org.bukkit.entity.Mannequin;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.entity.EntityPickupItemEvent;
import org.bukkit.event.entity.ItemMergeEvent;
import org.bukkit.event.player.PlayerInteractEntityEvent;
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
    private final RetroShop retroShop;
    private final Map<UUID, Item> resources = new HashMap<>();
    private final Map<UUID, Map<Material, Pending>> pending = new HashMap<>();
    private final List<Forge> forges = new ArrayList<>();
    private final Map<String, Material> wool = new HashMap<>();
    private long nextSecond;
    private int seconds;
    private long firstTick;

    // Normal drops are inserted by the server after EntityPickupItemEvent.
    // Verify the actual increase next tick, excluding generators and kill loot.
    private static final class Pending {
        int baseline;
        int offered;

        Pending(int baseline) { this.baseline = baseline; }
    }

    private static final class Forge {
        final Location location;
        final List<Item> items = new ArrayList<>();
        final Material rare;
        final String team;
        final RetroEconomy.Generator generator = new RetroEconomy.Generator();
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
        retroShop = new RetroShop(plugin, events, this);
        plugin.getServer().getPluginManager().registerEvents(retroShop, plugin);
        shopMenu = new ItemShop(plugin, events, this);
        plugin.getServer().getPluginManager().registerEvents(shopMenu, plugin);
    }

    void start() {
        seconds = 0;
        firstTick = plugin.gameMillis();
        nextSecond = plugin.gameMillis() + 1_000;
        for (var base : plugin.map().bases()) {
            wool.put(base.team(), base.wool(plugin.world()));
            if (plugin.retro()) {
                var villager = plugin.world().spawn(base.shop().at(plugin.world()), org.bukkit.entity.Villager.class, npc -> {
                    npc.setAI(false);
                    npc.setInvulnerable(true);
                    npc.setSilent(true);
                    npc.setCollidable(false);
                    npc.setPersistent(false);
                    npc.customName(Component.text("商店", NamedTextColor.YELLOW));
                    npc.setCustomNameVisible(true);
                });
                merchants.add(villager.getUniqueId());
                var copper = new Forge(base.forge().at(plugin.world()), Material.COPPER_INGOT, base.team());
                forges.add(copper);
                drop(copper, Material.COPPER_INGOT, 10, RetroEconomy.capacity(0));
                continue;
            }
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
        for (var point : plugin.map().diamonds()) forges.add(new Forge(point.at(plugin.world()), plugin.retro() ? Material.IRON_INGOT : Material.DIAMOND, null));
        for (var point : plugin.map().emeralds()) forges.add(new Forge(point.at(plugin.world()), plugin.retro() ? Material.GOLD_INGOT : Material.EMERALD, null));
        for (var forge : forges) {
            plugin.world().addPluginChunkTicket(forge.location.getBlockX() >> 4, forge.location.getBlockZ() >> 4, plugin);
        }
    }

    void clear() {
        plugin.economy.clearRound();
        merchants.clear();
        equipment.clear();
        resources.clear();
        pending.clear();
        forges.clear();
        wool.clear();
    }

    void tick() {
        flushPickups();
        if (plugin.gameMillis() == firstTick) return;
        if (!plugin.retro()) {
            if (plugin.gameMillis() < nextSecond) return;
            nextSecond += 1_000;
            seconds++;
        }
        for (var forge : forges) {
            if (!events.inside(forge.location)) continue;
            forge.items.removeIf(item -> {
                if (item.isValid()) return false;
                resources.remove(item.getUniqueId());
                return true;
            });
            if (plugin.retro()) {
                var resource = switch (forge.rare) {
                    case COPPER_INGOT -> RetroEconomy.Resource.COPPER;
                    case IRON_INGOT -> RetroEconomy.Resource.SILVER;
                    default -> RetroEconomy.Resource.GOLD;
                };
                int level = forge.team == null ? 0 : plugin.economy.level(forge.team);
                int amount = forge.generator.advance(plugin.economy.interval(resource), level);
                int cap = switch (resource) {
                    case COPPER -> RetroEconomy.capacity(level);
                    case SILVER -> 32;
                    case GOLD -> 16;
                };
                if (amount > 0) drop(forge, forge.rare, amount, cap);
                continue;
            }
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
        collected(collector, offered.getType(), received);
        int remaining = event.getRemaining() + rejected;
        if (remaining == 0) {
            resources.remove(item.getUniqueId());
            item.remove();
        } else {
            item.setItemStack(new ItemStack(offered.getType(), remaining));
        }

        if (plugin.retro() ? offered.getType() != Material.COPPER_INGOT : offered.getType() != Material.IRON_INGOT && offered.getType() != Material.GOLD_INGOT) return;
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
                collected(player, offered.getType(), received - missed);
            }
        }
    }

    private void collected(Player player, Material type, int count) {
        if (count <= 0) return;
        plugin.match().add(player.getUniqueId(), BedWarsMatch.Metric.LOOT, count);
        received(player, type, count);
    }

    void received(Player player, Material type, int count) {
        if (count <= 0) return;
        var earlier = pending.get(player.getUniqueId());
        if (earlier != null && earlier.containsKey(type)) earlier.get(type).baseline += count;
        plugin.core().effects().receive(player, type, count, plugin.retro(), true);
    }

    private static int count(Player player, Material type) {
        int total = 0;
        for (ItemStack stack : player.getInventory().getContents()) {
            if (stack != null && stack.getType() == type) total += stack.getAmount();
        }
        return total;
    }

    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void droppedResource(EntityPickupItemEvent event) {
        if (!(event.getEntity() instanceof Player player) || !events.alive(player)) return;
        Item item = event.getItem();
        if (resources.containsKey(item.getUniqueId())) return;
        if (item.getOwner() != null && !item.getOwner().equals(player.getUniqueId())) return;
        ItemStack stack = item.getItemStack();
        Material type = stack.getType();
        if (type != Material.GOLD_INGOT && type != Material.IRON_INGOT
                && !(plugin.retro() ? type == Material.COPPER_INGOT : type == Material.DIAMOND || type == Material.EMERALD)) return;
        var amounts = pending.computeIfAbsent(player.getUniqueId(), key -> new java.util.EnumMap<>(Material.class));
        var receipt = amounts.computeIfAbsent(type, key -> new Pending(count(player, type)));
        receipt.offered += stack.getAmount();
    }

    private void flushPickups() {
        if (pending.isEmpty()) return;
        pending.forEach((id, amounts) -> {
            Player player = plugin.getServer().getPlayer(id);
            if (player == null || !events.alive(player)) return;
            amounts.forEach((type, row) -> {
                int gained = Math.min(row.offered, count(player, type) - row.baseline);
                if (gained > 0) plugin.core().effects().receive(player, type, gained, plugin.retro(), false);
            });
        });
        pending.clear();
    }

    void forget(UUID id) { pending.remove(id); }

    void preview(Player player) {
        if (plugin.retro()) retroShop.open(player, true);
        else shopMenu.preview(player);
    }

    void refreshEquipment(Player player) { upgrades.applyEquipment(player); }

    Loadout equipment(Player player) {
        return equipment.computeIfAbsent(player.getUniqueId(), id -> new Loadout());
    }

    Material wool(Player player) {
        return wool.get(plugin.match().participant(player.getUniqueId()).team());
    }

    @EventHandler public void open(PlayerInteractEntityEvent event) {
        if (!merchants.contains(event.getRightClicked().getUniqueId())) return;
        if (!ShopWindow.begin(event, events, plugin)) return;
        if (plugin.retro()) retroShop.open(event.getPlayer(), false);
        else shopMenu.open(event.getPlayer());
    }
}
