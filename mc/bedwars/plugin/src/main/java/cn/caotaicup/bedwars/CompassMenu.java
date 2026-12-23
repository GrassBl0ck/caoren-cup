package cn.caotaicup.bedwars;

import com.destroystokyo.paper.event.player.PlayerStartSpectatingEntityEvent;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.GameMode;
import org.bukkit.Material;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryType;
import org.bukkit.event.player.PlayerTeleportEvent;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.inventory.ItemStack;

import static cn.caotaicup.bedwars.BedWarsMatch.State.*;

final class CompassMenu implements Listener {
    private final BedWarsPlugin plugin;
    private final Map<UUID, Set<String>> purchased = new HashMap<>();
    private final Map<UUID, String> following = new HashMap<>();
    private final Set<UUID> parked = new HashSet<>();
    private final Set<UUID> paused = new HashSet<>();
    private final boolean teamOnly;
    private int ticks;

    private static final class Page implements InventoryHolder {
        final UUID match;
        final boolean spectator;
        final Map<Integer, UUID> targets = new HashMap<>();
        final Map<Integer, String> sides = new HashMap<>();
        final Inventory inventory;

        Page(UUID match, boolean spectator) {
            this.match = match;
            this.spectator = spectator;
            inventory = Bukkit.createInventory(this, 54, Component.text(spectator ? "旁观 · 选择队员" : "阵营追踪"));
        }
        @Override public Inventory getInventory() { return inventory; }

        void icon(int slot, Material type, String title) {
            icon(slot, type, Component.text(title, NamedTextColor.AQUA));
        }

        void icon(int slot, Material type, Component label) {
            var icon = new ItemStack(type);
            icon.editMeta(meta -> meta.itemName(label));
            inventory.setItem(slot, icon);
        }
    }

    CompassMenu(BedWarsPlugin plugin, boolean teamOnly) {
        this.plugin = plugin;
        this.teamOnly = teamOnly;
        Bukkit.getPluginManager().registerEvents(this, plugin);
    }

    void forget(UUID id) {
        purchased.remove(id);
        following.remove(id);
        parked.remove(id);
        paused.remove(id);
    }

    void clear() {
        purchased.clear();
        following.clear();
        parked.clear();
        paused.clear();
    }

    boolean restricted(Player viewer) {
        if (!teamOnly || !plugin.active(viewer) || !plugin.ready() || plugin.match().phase() != BedWarsMatch.Phase.PLAYING) return false;
        var member = plugin.match().participant(viewer.getUniqueId());
        return member.state() == ELIMINATED && plugin.match().contending(member.team());
    }

    private boolean canSee(Player viewer, Player target) {
        if (!plugin.active(target) || target == viewer || target.getWorld() != plugin.world()) return false;
        var game = plugin.match();
        var other = game.participant(target.getUniqueId());
        return other.state() == ALIVE && (!restricted(viewer)
                || other.team().equals(game.participant(viewer.getUniqueId()).team()));
    }

    private boolean canTrack(Player player) {
        var game = plugin.match();
        var member = game.participant(player.getUniqueId());
        var beds = game.beds();
        return game.phase() == BedWarsMatch.Phase.PLAYING && member.state() == ALIVE
                && (beds.isEmpty() || beds.size() == 1 && beds.contains(member.team()));
    }

    void open(Player viewer) {
        UUID id = viewer.getUniqueId();
        var game = plugin.match();
        var member = game.participant(id);
        boolean spectator = member.state() != ALIVE;
        Page page = new Page(game.id(), spectator);
        int slot = 0;
        if (spectator) {
            for (Player player : plugin.world().getPlayers()) {
                if (!canSee(viewer, player) || slot >= 54) continue;
                String status = plugin.menu().label(game.participant(player.getUniqueId()).team()) + " · "
                        + player.getName() + " · " + (int) Math.ceil(player.getHealth()) + " 生命";
                page.icon(slot, Material.PLAYER_HEAD, status);
                page.targets.put(slot++, player.getUniqueId());
            }
            if (slot == 0) page.icon(22, Material.CLOCK, "暂时没有可跟随的玩家");
        } else {
            if (!canTrack(viewer)) {
                Messages.tell(viewer, "仅己方有床或全场无床时可追踪");
                return;
            }
            for (var base : plugin.map().bases()) {
                String team = base.team();
                if (team.equals(member.team()) || !game.contending(team)) continue;
                boolean paid = purchased.getOrDefault(id, Set.of()).contains(team);
                page.sides.put(slot, team);
                Component label = Component.text(plugin.menu().label(team), TeamVisibility.color(team));
                page.icon(slot++, Material.COMPASS, label.append(paid
                        ? Component.text(" · 开始追踪", NamedTextColor.WHITE)
                        : Component.text(" · ", NamedTextColor.GRAY).append(Messages.amount(Material.EMERALD, 2))
                                .append(Component.text(" · 死亡失效", NamedTextColor.GRAY))));
            }
        }
        viewer.openInventory(page.inventory);
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player) || !event.isLeftClick()) return;
        int slot = event.getRawSlot();
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (!plugin.active(player) || !plugin.ready() || player.getOpenInventory().getTopInventory() != page.inventory
                    || !plugin.match().id().equals(page.match)) return;
            player.closeInventory();
            if (page.spectator && page.targets.containsKey(slot)) {
                var target = Bukkit.getPlayer(page.targets.get(slot));
                if (target != null && player.getGameMode() == GameMode.SPECTATOR && canSee(player, target)) {
                    follow(player, target);
                }
            } else if (canTrack(player) && page.sides.containsKey(slot)) {
                String team = page.sides.get(slot);
                UUID id = player.getUniqueId();
                if (!plugin.match().contending(team) || team.equals(plugin.match().participant(id).team())) return;
                Set<String> bought = purchased.computeIfAbsent(id, key -> new HashSet<>());
                if (!bought.contains(team) && !Purchase.charge(player.getInventory(), Material.EMERALD, 2)) {
                    Messages.rejected(plugin, player, Messages.shortage(Material.EMERALD,
                            2 - ItemShop.balance(player, Material.EMERALD)));
                    return;
                }
                if (bought.add(team)) Messages.purchased(plugin, player);
                following.put(id, team);
                Messages.tell(player, "正在追踪" + plugin.menu().label(team));
            }
        });
    }

    private void follow(Player viewer, Player target) {
        UUID id = viewer.getUniqueId();
        paused.remove(id);
        parked.remove(id);
        if (viewer.getWorld() != target.getWorld() && !viewer.teleport(target)) {
            plugin.fail(new java.io.IOException("无法进入旁观目标所在世界"));
            return;
        }
        viewer.setSpectatorTarget(target);
    }

    @EventHandler(ignoreCancelled = true)
    public void sneak(org.bukkit.event.player.PlayerToggleSneakEvent event) {
        Player player = event.getPlayer();
        if (event.isSneaking() && restricted(player) && player.getSpectatorTarget() != null) {
            paused.add(player.getUniqueId());
            Messages.tell(player, "已退出跟随，用指南针重新选择队友");
        }
    }

    @EventHandler(ignoreCancelled = true)
    public void move(org.bukkit.event.player.PlayerMoveEvent event) {
        Player player = event.getPlayer();
        if (restricted(player) && player.getSpectatorTarget() == null && event.hasChangedPosition()) {
            event.setCancelled(true);
        }
    }

    @EventHandler public void spectate(PlayerStartSpectatingEntityEvent event) {
        if (restricted(event.getPlayer()) && (!(event.getNewSpectatorTarget() instanceof Player target)
                || !canSee(event.getPlayer(), target))) event.setCancelled(true);
    }

    @EventHandler public void teleport(PlayerTeleportEvent event) {
        if (event.getCause() == PlayerTeleportEvent.TeleportCause.SPECTATE && restricted(event.getPlayer())) {
            event.setCancelled(true);
        }
    }

    void update(Player viewer) {
        UUID id = viewer.getUniqueId();
        if (restricted(viewer)) {
            if (!paused.contains(id)) {
                if (viewer.getSpectatorTarget() instanceof Player current && canSee(viewer, current)) return;
                Player ally = plugin.world().getPlayers().stream().filter(target -> canSee(viewer, target))
                        .findFirst().orElse(null);
                if (ally != null) {
                    follow(viewer, ally);
                    return;
                }
            }
            if (parked.add(id)) {
                viewer.setSpectatorTarget(null);
                if (!viewer.teleport(plugin.waiting())) plugin.fail(new java.io.IOException("无法安全退出旁观"));
            }
            return;
        }
        paused.remove(id);
        if (parked.remove(id)) viewer.teleport(plugin.map().bases().getFirst().spawn(plugin.world()));
        String target = following.get(id);
        if (target == null || !canTrack(viewer) || ticks % 20 != 0
                || viewer.getOpenInventory().getType() != InventoryType.CRAFTING) return;
        var origin = viewer.getLocation();
        var nearest = plugin.world().getPlayers().stream().filter(other -> canSee(viewer, other)
                && target.equals(plugin.match().participant(other.getUniqueId()).team()))
                .min(Comparator.comparingDouble(other -> other.getLocation().distanceSquared(origin))).orElse(null);
        if (nearest == null) {
            viewer.setCompassTarget(plugin.map().base(plugin.match().participant(id).team()).spawn(plugin.world()));
            if (!plugin.match().contending(target)) following.remove(id);
            return;
        }
        viewer.setCompassTarget(nearest.getLocation());
        var delta = nearest.getLocation().subtract(origin);
        double yaw = Math.toDegrees(Math.atan2(-delta.getX(), delta.getZ())) - origin.getYaw();
        String[] arrows = {"↑", "↗", "→", "↘", "↓", "↙", "←", "↖"};
        String direction = arrows[Math.floorMod((int) Math.round(yaw / 45), 8)];
        viewer.sendActionBar(Messages.personal(plugin.menu().label(target) + " " + direction
                + " " + Math.round(delta.toVector().length()) + " 格"));
    }

    void tick(Iterable<Player> players) {
        ticks++;
        for (var player : players) update(player);
    }
}
