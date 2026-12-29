package cn.caotaicup.bedwars;

import cn.caotaicup.menu.MenuIcon;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.enchantments.Enchantment;
import org.bukkit.entity.Mannequin;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.player.PlayerInteractEntityEvent;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.ItemStack;
import org.bukkit.potion.PotionEffect;
import org.bukkit.potion.PotionEffectType;
import org.bukkit.util.Vector;

import static cn.caotaicup.bedwars.TeamState.Upgrade.*;

final class TeamUpgrades implements Listener {
    private static final List<Material> UPGRADES = List.of(Material.IRON_SWORD, Material.IRON_CHESTPLATE,
            Material.GOLDEN_PICKAXE, Material.FURNACE, Material.BEACON, Material.FEATHER);
    private static final List<Material> TRAPS = List.of(Material.BLAZE_POWDER, Material.WOODEN_PICKAXE,
            Material.LIGHTNING_ROD, Material.WIND_CHARGE, Material.ENDER_PEARL, Material.BELL);
    private static final List<Integer> QUEUE = List.of(39, 40, 41);
    private final BedWarsPlugin plugin;
    private final RoundEvents events;
    private final Set<UUID> vendors = new HashSet<>();
    private final Map<String, TeamState> teams = new HashMap<>();
    private final Map<UUID, Recall> recalls = new HashMap<>();
    private final Map<UUID, Long> immuneUntil = new HashMap<>();
    private int ticks;

    private static final class Recall {
        final long deadline;
        long sneakingSince;

        Recall(long now) { deadline = now + 8_000; }
    }

    private static final class Page implements ShopWindow {
        private final Inventory inventory = Bukkit.createInventory(this, 54, Component.text("团队强化与陷阱"));
        private final TeamState state;
        private final UUID owner;
        private TeamState.Ticket confirming;

        Page(TeamState state, UUID owner) {
            this.owner = owner;
            this.state = state;
        }
        @Override public Inventory getInventory() { return inventory; }

        void button(int slot, Material type, String title) {
            inventory.setItem(slot, MenuIcon.of(type, Component.text(title, NamedTextColor.YELLOW)));
        }

        void offer(int slot, Material icon, String title, int cost, String detail) {
            button(slot, icon, title);
            var effect = Component.text(detail, NamedTextColor.AQUA);
            inventory.getItem(slot).editMeta(meta -> meta.lore(cost > 0
                    ? Messages.lore(Messages.amount(Material.DIAMOND, cost), effect)
                    : Messages.lore(effect)));
        }
    }

    TeamUpgrades(BedWarsPlugin plugin, RoundEvents events) {
        this.plugin = plugin;
        this.events = events;
        Bukkit.getPluginManager().registerEvents(this, plugin);
    }

    void start() {
        for (var base : plugin.map().bases()) {
            teams.put(base.team(), new TeamState());
            var merchant = plugin.world().spawn(base.upgrade().at(plugin.world()), Mannequin.class, npc -> {
                npc.setImmovable(true);
                npc.setGravity(false);
                npc.setInvulnerable(true);
                npc.setCollidable(false);
                npc.setPersistent(false);
                npc.customName(Component.text("团队强化", NamedTextColor.AQUA));
                npc.setCustomNameVisible(true);
            });
            vendors.add(merchant.getUniqueId());
        }
    }

    void clear() {
        teams.clear();
        vendors.clear();
        recalls.clear();
        immuneUntil.clear();
        ticks = 0;
    }

    void forget(UUID player) {
        recalls.remove(player);
        immuneUntil.remove(player);
        teams.values().forEach(team -> team.leave(player));
    }

    int forgeLevel(String team) { return teams.get(team).level(FORGE); }

    private String side(Player player) {
        return plugin.match().participant(player.getUniqueId()).team();
    }

    private void notifyTeam(String team, String text) {
        notifyTeam(team, Component.text(text));
    }

    private void notifyTeam(String team, Component body) {
        Component message = Messages.system(NamedTextColor.YELLOW, body);
        for (var member : plugin.world().getPlayers()) {
            if (!team.equals(side(member))) continue;
            member.sendMessage(message);
            if (member.getOpenInventory().getTopInventory().getHolder() instanceof Page page) render(page, team);
        }
    }

    private void render(Page page, String team) {
        page.inventory.clear();
        if (page.confirming != null && page.state.queue().stream().noneMatch(t -> t == page.confirming)) {
            page.confirming = null;
        }
        if (page.confirming != null) {
            page.button(23, Material.ARROW, "取消，保留陷阱");
            page.button(21, Material.BARRIER, "确认移除" + page.confirming.trap().title + "（不退钻石）");
            return;
        }
        for (var upgrade : TeamState.Upgrade.values()) {
            int price = page.state.price(upgrade);
            String label = upgrade.title + "：" + (price == 0 ? "已满级"
                    : "升至 " + (page.state.level(upgrade) + 1) + " 级");
            int next = Math.min(page.state.level(upgrade) + 1, upgrade.prices.length);
            String detail = switch (upgrade) {
                case SHARP -> "剑、斧锋利 I";
                case ARMOR -> "护甲保护 " + next;
                case MINER -> "镐、斧与剪刀效率 +" + next;
                case FORGE -> switch (next) {
                    case 1 -> "铁金产量 ×1.5";
                    case 2 -> "铁金产量 ×2";
                    case 3 -> "铁金产量 ×2，每 60 秒产 1 绿宝石";
                    default -> "铁金产量 ×3，每 30 秒产 1 绿宝石";
                };
                case HOME -> "基地内生命恢复 I" + (next == 1 ? "" : next == 2 ? "、速度 I" : "、速度 II");
                case FEATHER -> "靴子摔落保护 " + (next + 1);
            };
            page.offer(10 + upgrade.ordinal(), UPGRADES.get(upgrade.ordinal()), label, price, detail);
        }
        boolean bed = plugin.match().beds().contains(team);
        int price = page.state.nextPrice();
        for (var trap : TeamState.Trap.values()) {
            String state = !bed ? "（床已毁）" : price == 0 ? "（队列已满）" : "";
            String detail = switch (trap) {
                case COUNTER -> "基地内速度 +1、急迫 II，持续 15 秒";
                case FATIGUE -> "挖掘疲劳 I 持续 3 秒";
                case LIGHTNING -> "雷击入侵者并解除隐身";
                case WIND -> "将入侵者推离床";
                case RECALL -> "在基地外可于 8 秒内潜行 2 秒回家";
                case ALARM -> "入侵者发光 15 秒";
            };
            page.offer(28 + trap.ordinal(), TRAPS.get(trap.ordinal()), trap.title + state,
                    bed ? price : 0, detail);
        }
        var queue = page.state.queue();
        for (int i = 0; i < queue.size(); i++) {
            var ticket = queue.get(i);
            var trap = ticket.trap();
            String action = ticket.buyer().equals(page.owner) ? "（点击移除）" : "（队友布置）";
            page.button(QUEUE.get(i), TRAPS.get(trap.ordinal()), (i + 1) + ". " + trap.title + action);
        }
    }

    @EventHandler public void open(PlayerInteractEntityEvent event) {
        if (!vendors.contains(event.getRightClicked().getUniqueId())) return;
        if (!ShopWindow.begin(event, events, plugin)) return;
        Player player = event.getPlayer();
        var team = side(player);
        var page = new Page(teams.get(team), player.getUniqueId());
        render(page, team);
        player.openInventory(page.inventory);
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!event.isLeftClick() || event.isShiftClick() || !(event.getWhoClicked() instanceof Player player)
                || !events.alive(player)) return;
        int slot = event.getRawSlot();
        String team = side(player);
        var offer = slot >= 10 && slot < 16 ? TeamState.Upgrade.values()[slot - 10] : null;
        int quote = offer == null ? page.state.nextPrice() : page.state.level(offer);
        var currentQueue = page.state.queue();
        var confirmation = page.confirming;
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (!events.alive(player) || !team.equals(side(player)) || teams.get(team) != page.state
                    || player.getOpenInventory().getTopInventory() != page.inventory || page.confirming != confirmation) return;
            UUID buyer = player.getUniqueId();
            java.util.function.IntPredicate pay = price -> Purchase.charge(player.getInventory(), Material.DIAMOND, price);
            if (confirmation != null) {
                if (slot == 23) {
                    page.confirming = null;
                    render(page, team);
                    return;
                }
                if (slot != 21) return;
                if (page.state.remove(buyer, confirmation)) notifyTeam(team, "已移除" + confirmation.trap().title);
                else Messages.tell(player, "该陷阱已失效或触发");
                page.confirming = null;
            } else if (offer != null) {
                if (page.state.upgrade(offer, quote, pay)) {
                    for (Player member : plugin.world().getPlayers()) {
                        if (team.equals(side(member)) && events.alive(member)) applyEquipment(member);
                    }
                    Messages.purchased(plugin, player);
                    notifyTeam(team, Component.text(offer.title + "已升至 ")
                            .append(Messages.level(page.state.level(offer))).append(Component.text(" 级")));
                } else if (page.state.price(offer) == 0) {
                    Messages.rejected(plugin, player, Component.text("已满级"));
                } else if (quote != page.state.level(offer)) {
                    Messages.rejected(plugin, player, Component.text("队友已升级"));
                } else {
                    Messages.insufficient(plugin, player);
                }
            } else if (slot >= 28 && slot < 34) {
                var trap = TeamState.Trap.values()[slot - 28];
                if (plugin.match().beds().contains(team) && page.state.buy(buyer, trap, quote, pay)) {
                    Messages.purchased(plugin, player);
                    notifyTeam(team, "已布置" + trap.title);
                } else if (!plugin.match().beds().contains(team)) {
                    Messages.rejected(plugin, player, Component.text("床已毁"));
                } else if (page.state.nextPrice() == 0) {
                    Messages.rejected(plugin, player, Component.text("陷阱已满"));
                } else if (page.state.nextPrice() != quote) {
                    Messages.rejected(plugin, player, Component.text("价格已变化"));
                } else {
                    Messages.insufficient(plugin, player);
                }
            } else if (QUEUE.contains(slot) && QUEUE.indexOf(slot) < currentQueue.size()) {
                var ticket = currentQueue.get(QUEUE.indexOf(slot));
                if (ticket.buyer().equals(buyer)) page.confirming = ticket;
                else Messages.tell(player, "只能移除自己购买的陷阱");
            }
            render(page, team);
        });
    }

    static void enchant(ItemStack item, Enchantment type, int level) {
        if (level == item.getEnchantmentLevel(type)) return;
        if (level > 0) item.addUnsafeEnchantment(type, level);
        else item.removeEnchantment(type);
    }

    void applyEquipment(Player player) {
        var state = teams.get(side(player));
        if (state == null) return;
        var inventory = player.getInventory();
        for (var item : inventory.getContents()) {
            if (item == null || item.isEmpty()) continue;
            String type = item.getType().name();
            if (state.level(SHARP) > 0 && (type.endsWith("_SWORD") || type.endsWith("_AXE"))) {
                enchant(item, Enchantment.SHARPNESS, 1);
            }
            int base = Loadout.baseEfficiency(item);
            if (base >= 0) enchant(item, Enchantment.EFFICIENCY, base + state.level(MINER));
        }
        for (var piece : inventory.getArmorContents()) {
            if (piece == null) continue;
            enchant(piece, Enchantment.PROTECTION, state.level(ARMOR));
            if (piece.getType().name().endsWith("_BOOTS")) {
                int level = state.level(FEATHER);
                enchant(piece, Enchantment.FEATHER_FALLING, level == 0 ? 0 : level + 1);
            }
        }
    }

    void loseBed(String team) {
        var state = teams.get(team);
        if (state == null) return;
        state.loseBed();
        for (Player viewer : plugin.world().getPlayers()) {
            if (viewer.getOpenInventory().getTopInventory().getHolder() instanceof Page page && page.state == state) {
                page.confirming = null;
                render(page, team);
            }
        }
    }

    void hit(UUID id) {
        var recall = recalls.get(id);
        if (recall != null) recall.sneakingSince = 0;
    }

    void milk(Player player) {
        immuneUntil.put(player.getUniqueId(), plugin.gameMillis() + 30_000);
    }

    boolean immune(Player player) {
        return immuneUntil.getOrDefault(player.getUniqueId(), 0L) > plugin.gameMillis();
    }

    private void buff(Player player, PotionEffectType type, int level, int ticks) {
        var previous = player.getPotionEffect(type);
        if (previous != null && previous.getAmplifier() >= level - 1 && previous.getDuration() > ticks / 2) return;
        player.addPotionEffect(new PotionEffect(type, ticks, level - 1, true, false));
    }

    void tick() {
        ticks++;
        for (Player player : plugin.world().getPlayers()) {
            if (!events.alive(player)) continue;
            var team = side(player);
            UUID id = player.getUniqueId();
            var home = plugin.map().base(team);
            if (ticks % 10 == 0) {
                applyEquipment(player);
                int level = teams.get(team).level(HOME);
                if (level > 0 && home.contains(player.getLocation())) {
                    buff(player, PotionEffectType.REGENERATION, 1, 60);
                    if (level > 1) buff(player, PotionEffectType.SPEED, level - 1, 30);
                }
            }
            recall(player, home);
            for (var base : plugin.map().bases()) {
                if (team.equals(base.team()) || !plugin.match().beds().contains(base.team())) continue;
                var ticket = teams.get(base.team()).enter(id, base.contains(player.getLocation()), immune(player));
                if (ticket != null) trigger(base, player, ticket.trap());
            }
        }
    }

    private void recall(Player player, ArenaMap.Base home) {
        UUID id = player.getUniqueId();
        var window = recalls.get(id);
        if (window == null) return;
        long now = plugin.gameMillis();
        if (now >= window.deadline) recalls.remove(id);
        else if (!player.isSneaking()) window.sneakingSince = 0;
        else if (window.sneakingSince == 0) window.sneakingSince = now;
        else if (now - window.sneakingSince >= 2_000 && player.teleport(home.spawn(plugin.world()))) {
            player.setFallDistance(0);
            recalls.remove(id);
        }
    }

    private void trigger(ArenaMap.Base base, Player intruder, TeamState.Trap trap) {
        notifyTeam(base.team(), trap.title + "已触发");
        switch (trap) {
            case FATIGUE -> buff(intruder, PotionEffectType.MINING_FATIGUE, 1, 60);
            case LIGHTNING -> {
                intruder.removePotionEffect(PotionEffectType.INVISIBILITY);
                intruder.getWorld().strikeLightningEffect(intruder.getLocation());
                intruder.damage(6);
            }
            case WIND -> {
                Vector away = intruder.getLocation().toVector().subtract(base.bed(plugin.world()).getLocation().toVector());
                if (away.lengthSquared() < 0.01) away = new Vector(1, 0, 0);
                intruder.setVelocity(away.normalize().multiply(1.4).setY(0.65));
            }
            case ALARM -> buff(intruder, PotionEffectType.GLOWING, 1, 300);
            case RECALL, COUNTER -> {
                for (var defender : plugin.world().getPlayers()) {
                    if (!events.alive(defender) || !base.team().equals(side(defender))) continue;
                    boolean inside = base.contains(defender.getLocation());
                    if (trap == TeamState.Trap.RECALL && !inside) {
                        recalls.put(defender.getUniqueId(), new Recall(plugin.gameMillis()));
                        Messages.tell(defender, "8 秒内潜行 2 秒回家");
                    } else if (trap == TeamState.Trap.COUNTER && inside) {
                        var speed = defender.getPotionEffect(PotionEffectType.SPEED);
                        int next = speed == null ? 1 : speed.getAmplifier() + 2;
                        buff(defender, PotionEffectType.SPEED, next, 300);
                        buff(defender, PotionEffectType.HASTE, 2, 300);
                    }
                }
            }
        }
    }
}
