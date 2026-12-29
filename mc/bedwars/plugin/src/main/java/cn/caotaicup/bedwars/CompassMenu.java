package cn.caotaicup.bedwars;

import cn.caotaicup.menu.MenuIcon;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.inventory.ClickType;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.event.inventory.InventoryType;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;

import static cn.caotaicup.bedwars.BedWarsMatch.State.*;

final class CompassMenu implements Listener {
    private final BedWarsPlugin plugin;
    private final Map<UUID, Set<String>> purchased = new HashMap<>();
    private final Map<UUID, String> following = new HashMap<>();
    private final Map<UUID, UUID> focus = new HashMap<>();
    private final Set<UUID> parked = new HashSet<>();
    private final Set<UUID> paused = new HashSet<>();
    private final boolean teamOnly;
    private int ticks;

    private static final int PAGE_SIZE = 45;
    private static final int PREVIOUS = 45, NEXT = 53, BACK = 49, STOP_TRACKING = 51;

    private static final class Page implements InventoryHolder {
        final UUID match;
        final boolean spectator;
        final int index;
        final Map<Integer, UUID> targets = new HashMap<>();
        final Map<Integer, String> sides = new HashMap<>();
        final Inventory inventory;

        Page(UUID match, boolean spectator, int index) {
            this.index = index;
            this.match = match;
            this.spectator = spectator;
            inventory = Bukkit.createInventory(this, 54, Component.text(spectator ? "选择旁观目标" : "阵营追踪"));
        }
        @Override public Inventory getInventory() { return inventory; }

        void icon(int slot, Material type, String title) {
            icon(slot, type, Component.text(title, NamedTextColor.AQUA));
        }

        void icon(int slot, Material type, Component label) {
            inventory.setItem(slot, MenuIcon.of(type, label));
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
        focus.remove(id);
        parked.remove(id);
        paused.remove(id);
    }

    void clear() {
        purchased.clear();
        following.clear();
        focus.clear();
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

    private static final int TRACKING_COST = 2;

    private Material trackingCurrency() {
        return plugin.retro() ? Material.GOLD_INGOT : Material.EMERALD;
    }

    boolean canTrack(Player player) {
        var game = plugin.match();
        var member = game.participant(player.getUniqueId());
        var beds = game.beds();
        return game.phase() == BedWarsMatch.Phase.PLAYING && member.state() == ALIVE
                && (beds.isEmpty() || beds.size() == 1 && beds.contains(member.team()));
    }

    void open(Player viewer) { open(viewer, 0); }

    private void open(Player viewer, int index) {
        var game = plugin.match();
        if (game.phase() != BedWarsMatch.Phase.PLAYING) return;
        var member = game.participant(viewer.getUniqueId());
        boolean spectator = member.state() != ALIVE;
        if (!spectator && !canTrack(viewer)) {
            plugin.menu().show(viewer);
            return;
        }
        Page page = new Page(game.id(), spectator, index);
        if (spectator) spectators(viewer, page);
        else tracking(viewer, page);
        page.icon(BACK, Material.ARROW, "返回玩家菜单");
        viewer.openInventory(page.inventory);
    }

    private void spectators(Player viewer, Page page) {
        var choices = plugin.world().getPlayers().stream().filter(player -> canSee(viewer, player))
                .sorted(Comparator.comparing(Player::getName)).toList();
        int first = page.index * PAGE_SIZE;
        for (int i = first; i < choices.size() && i < first + PAGE_SIZE; i++) {
            var player = choices.get(i);
            String team = plugin.match().participant(player.getUniqueId()).team();
            String status = plugin.menu().label(team) + "  " + player.getName();
            if (!player.isSneaking() && !player.isInvisible()) {
                status += "  " + (int) Math.ceil(player.getHealth() + player.getAbsorptionAmount()) + " 生命";
            }
            page.icon(i - first, Material.PLAYER_HEAD, Component.text(status, TeamVisibility.color(team)));
            page.targets.put(i - first, player.getUniqueId());
        }
        if (page.targets.isEmpty()) page.icon(22, Material.CLOCK, "暂无旁观目标");
        if (first > 0) page.icon(PREVIOUS, Material.ARROW, "上一页");
        if (choices.size() > first + PAGE_SIZE) page.icon(NEXT, Material.ARROW, "下一页");
    }

    private void tracking(Player viewer, Page page) {
        UUID id = viewer.getUniqueId();
        var game = plugin.match();
        var member = game.participant(id);
        int slot = 0;
        for (var base : plugin.map().bases()) {
            String team = base.team();
            if (team.equals(member.team()) || !game.contending(team)) continue;
            boolean paid = purchased.getOrDefault(id, Set.of()).contains(team);
            boolean active = team.equals(following.get(id));
            Component label = Component.text(plugin.menu().label(team), TeamVisibility.color(team));
            Component cost = paid ? Component.text(active ? "（正在追踪）" : "（已购买）", NamedTextColor.WHITE)
                    : Component.text("  ", NamedTextColor.GRAY).append(Messages.amount(trackingCurrency(), TRACKING_COST));
            if (!active) page.sides.put(slot, team);
            page.icon(slot, Material.COMPASS, label.append(cost));
            if (!paid) page.inventory.getItem(slot).lore(Messages.lore(
                    Component.text("点击购买并追踪，死亡后失效", NamedTextColor.YELLOW)));
            slot++;
        }
        if (slot == 0) page.icon(22, Material.CLOCK, "暂无可追踪的敌队");
        if (following.containsKey(id)) page.icon(STOP_TRACKING, Material.BARRIER, "停止追踪，保留已购买的队伍");
    }

    @EventHandler public void drag(InventoryDragEvent event) {
        if (event.getView().getTopInventory().getHolder(false) instanceof Page) event.setCancelled(true);
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player) || event.getClick() != ClickType.LEFT) return;
        int slot = event.getRawSlot();
        if (slot < 0 || slot >= page.inventory.getSize() || page.inventory.getItem(slot) == null) return;
        if (!page.targets.containsKey(slot) && !page.sides.containsKey(slot)
                && slot != NEXT && slot != PREVIOUS && slot != BACK && slot != STOP_TRACKING) return;
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (!plugin.active(player) || !plugin.ready() || player.getOpenInventory().getTopInventory() != page.inventory
                    || !plugin.match().id().equals(page.match) || plugin.match().phase() != BedWarsMatch.Phase.PLAYING) return;
            player.closeInventory();
            if (slot == BACK) {
                plugin.menu().show(player);
            } else if (slot == PREVIOUS || slot == NEXT) {
                open(player, page.index + (slot == NEXT ? 1 : -1));
            } else if (page.spectator) {
                var target = Bukkit.getPlayer(page.targets.get(slot));
                if (target != null && plugin.match().participant(player.getUniqueId()).state() != ALIVE && canSee(player, target)) {
                    visit(player, target);
                } else {
                    Messages.tell(player, "旁观目标已变化，请重新选择");
                    open(player);
                }
            } else if (canTrack(player)) {
                UUID id = player.getUniqueId();
                String own = plugin.match().participant(id).team();
                if (slot == STOP_TRACKING) {
                    following.remove(id);
                    player.setCompassTarget(plugin.map().base(own).spawn(plugin.world()));
                    Messages.tell(player, "已停止追踪");
                    return;
                }
                String team = page.sides.get(slot);
                if (!plugin.match().contending(team) || team.equals(own)) {
                    open(player);
                    return;
                }
                Set<String> bought = purchased.computeIfAbsent(id, key -> new HashSet<>());
                if (!bought.contains(team) && !Purchase.charge(player.getInventory(), trackingCurrency(), TRACKING_COST)) {
                    Messages.insufficient(plugin, player);
                    return;
                }
                if (bought.add(team)) Messages.purchased(plugin, player);
                following.put(id, team);
                Messages.tell(player, "正在追踪" + plugin.menu().label(team));
            }
        });
    }

    private boolean visit(Player viewer, Player target) {
        Location eye = target.getEyeLocation();
        var behind = eye.getDirection().setY(0);
        if (behind.lengthSquared() < .001) behind.setZ(1);
        behind.normalize().multiply(-2);
        for (int i = 0; i < 8; i++) {
            Location spot = eye.clone().add(behind);
            var ray = spot.toVector().subtract(eye.toVector());
            if (!viewer.collidesAt(spot) && eye.getWorld().rayTraceBlocks(eye, ray, ray.length()) == null) {
                spot.setDirection(eye.toVector().subtract(spot.toVector().add(new org.bukkit.util.Vector(0, 1.6, 0))));
                if (!viewer.teleport(spot)) break;
                viewer.setFlying(true);
                UUID id = viewer.getUniqueId();
                parked.remove(id);
                paused.remove(id);
                if (restricted(viewer)) focus.put(id, target.getUniqueId());
                return true;
            }
            behind.rotateAroundY(Math.PI / 4);
        }
        Messages.tell(viewer, "目标附近没有空位");
        return false;
    }

    @EventHandler(ignoreCancelled = true)
    public void sneak(org.bukkit.event.player.PlayerToggleSneakEvent event) {
        Player player = event.getPlayer();
        if (event.isSneaking() && restricted(player) && focus.remove(player.getUniqueId()) != null) {
            paused.add(player.getUniqueId());
            Messages.tell(player, "已退出跟随");
        }
    }

    @EventHandler(ignoreCancelled = true)
    public void move(org.bukkit.event.player.PlayerMoveEvent event) {
        Player player = event.getPlayer();
        if (!restricted(player) || !event.hasChangedPosition()) return;
        UUID targetId = focus.get(player.getUniqueId());
        Player target = targetId == null ? null : Bukkit.getPlayer(targetId);
        if (target == null || !canSee(player, target) || target.getWorld() != event.getTo().getWorld()
                || target.getLocation().distanceSquared(event.getTo()) > 16) event.setCancelled(true);
    }

    void update(Player viewer) {
        UUID id = viewer.getUniqueId();
        if (restricted(viewer)) {
            if (!paused.contains(id)) {
                UUID targetId = focus.get(id);
                Player ally = targetId == null ? null : Bukkit.getPlayer(targetId);
                if (ally == null || !canSee(viewer, ally)) {
                    ally = plugin.world().getPlayers().stream().filter(target -> canSee(viewer, target))
                            .findFirst().orElse(null);
                }
                if (ally != null) {
                    if (ally.getUniqueId().equals(targetId) && viewer.getWorld() == ally.getWorld()
                            && viewer.getLocation().distanceSquared(ally.getLocation()) <= 16) return;
                    if (visit(viewer, ally)) return;
                    paused.add(id);
                }
            }
            focus.remove(id);
            if (parked.add(id) && !viewer.teleport(plugin.waiting())) {
                plugin.fail(new java.io.IOException("无法安全退出旁观"));
            }
            return;
        }
        focus.remove(id);
        paused.remove(id);
        if (parked.remove(id)) {
            try {
                plugin.events().returnToFlight(viewer);
            } catch (java.io.IOException error) {
                plugin.fail(error);
            }
        }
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
