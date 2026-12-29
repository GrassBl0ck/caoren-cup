package cn.caotaicup.bedwars;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.menu.CaotaiCupMenu;
import cn.caotaicup.menu.MenuIcon;
import java.io.IOException;
import java.util.HashMap;
import java.util.Map;
import java.util.UUID;
import java.util.function.Consumer;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.inventory.ClickType;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.plugin.java.JavaPlugin;

import static cn.caotaicup.bedwars.BedWarsMatch.Phase.PLAYING;
import static cn.caotaicup.bedwars.BedWarsMatch.State.*;

final class Administration implements Listener {
    private enum Change {
        REVIVE("复活"), ELIMINATE("淘汰"), MOVE("换队"), ADD("补位");
        final String label;
        Change(String label) { this.label = label; }
    }

    private final BedWarsPlugin plugin;
    private final RoundEvents events;
    private final CaotaiCupCore core = JavaPlugin.getPlugin(CaotaiCupCore.class);
    private final CaotaiCupMenu route = JavaPlugin.getPlugin(CaotaiCupMenu.class);

    private static final class Page implements InventoryHolder {
        final BedWarsMatch match;
        final BedWarsMatch.Phase phase;
        final Inventory inventory;
        final Map<Integer, Consumer<Player>> actions = new HashMap<>();

        Page(BedWarsMatch match, String title) {
            this.match = match;
            phase = match.phase();
            inventory = Bukkit.createInventory(this, 54, Component.text(title));
        }

        @Override public Inventory getInventory() { return inventory; }

        void add(int slot, Material type, String label, Consumer<Player> action) {
            inventory.setItem(slot, MenuIcon.of(type, Component.text(label, NamedTextColor.YELLOW)));
            if (action != null) actions.put(slot, action);
        }
    }

    Administration(BedWarsPlugin plugin, RoundEvents events) {
        this.plugin = plugin;
        this.events = events;
        Bukkit.getPluginManager().registerEvents(this, plugin);
    }

    void open(Player actor) { open(actor, 0); }

    private void open(Player actor, int requested) {
        if (!actor.hasPermission("caotaicup.manage.match") || !plugin.ready() || route.switching()) return;
        var match = plugin.match();
        var players = Bukkit.getOnlinePlayers().stream().filter(plugin::active)
                .sorted(java.util.Comparator.comparing(Player::getName)).toList();
        int pages = Math.max(1, Math.ceilDiv(players.size(), 36));
        int number = Math.clamp(requested, 0, pages - 1);
        String title = pages == 1 ? "对局管理" : "对局管理  " + (number + 1) + "/" + pages;
        var page = new Page(match, title);
        int first = number * 36;
        for (int i = first; i < players.size() && i < first + 36; i++) {
            var target = players.get(i);
            var member = match.participant(target.getUniqueId());
            String name = target.getName();
            if (member.team() != null) name += "（" + plugin.menu().label(member.team()) + "）";
            else if (member.state() == SPECTATOR) name += "（旁观）";
            boolean change = match.phase() == PLAYING && (member.competing()
                    || member.state() == ELIMINATED || member.state() == SPECTATOR);
            boolean remove = actor != target && core.role(actor).mayRemove(core.role(target));
            page.add(i - first, Material.PLAYER_HEAD, name, change || remove
                    ? admin -> playerPage(admin, target, number) : null);
        }
        if (number > 0) page.add(36, Material.ARROW, "上一页", admin -> open(admin, number - 1));
        if (number + 1 < pages) page.add(44, Material.ARROW, "下一页", admin -> open(admin, number + 1));
        page.add(49, Material.ARROW, "返回", plugin.menu()::manage);
        if (match.phase() == PLAYING) {
            page.add(45, Material.REDSTONE, "重开（不计战绩）",
                    admin -> confirm(admin, "重开本局", a -> {
                        if (match.abort(BedWarsMatch.Reason.RESTART)) plugin.announceCommon("本局已重开，不计战绩");
                    }));
            page.add(47, Material.GOLD_INGOT, "指定胜方", this::winnerPage);
            page.add(53, Material.WHITE_BANNER, "判平（不计战绩）",
                    admin -> confirm(admin, "判平", a -> forceResult(a, null)));
        }
        actor.openInventory(page.inventory);
    }

    private void confirm(Player actor, String title, Consumer<Player> action) {
        var page = new Page(plugin.match(), "确认操作");
        page.add(21, Material.REDSTONE_BLOCK, "确认" + title, action);
        page.add(23, Material.ARROW, "取消，返回对局管理", this::open);
        actor.openInventory(page.inventory);
    }

    private void forceResult(Player actor, String team) {
        if (!plugin.match().forceResult(team)) {
            CaotaiCupCore.commonReply(actor, "对局状态已变化");
        }
    }

    private void winnerPage(Player actor) {
        var page = new Page(plugin.match(), "指定胜方（不计战绩）");
        page.add(49, Material.ARROW, "返回", this::open);
        int slot = 10;
        for (var base : plugin.map().bases()) {
            String team = base.team();
            if (!page.match.contending(team)) continue;
            String label = plugin.menu().label(team) + "获胜";
            page.add(slot++, Material.GOLD_BLOCK, label,
                    admin -> confirm(admin, label, a -> forceResult(a, team)));
        }
        actor.openInventory(page.inventory);
    }

    private void playerPage(Player actor, Player target, int number) {
        if (!plugin.active(target)) {
            CaotaiCupCore.commonReply(actor, "玩家已离线");
            open(actor, number);
            return;
        }
        var match = plugin.match();
        var member = match.participant(target.getUniqueId());
        var page = new Page(match, "管理 " + target.getName());
        page.add(49, Material.ARROW, "返回", admin -> open(admin, number));
        if (match.phase() == PLAYING) {
            if (member.state() == RESPAWNING || member.state() == ELIMINATED) {
                page.add(11, Material.TOTEM_OF_UNDYING, "强制复活", admin -> confirm(admin,
                        "复活 " + target.getName(), a -> intervene(a, target, Change.REVIVE, null)));
            }
            if (member.state() == ALIVE || member.state() == RESPAWNING) {
                page.add(15, Material.WITHER_SKELETON_SKULL, "强制淘汰", admin -> confirm(admin,
                        "淘汰 " + target.getName(), a -> intervene(a, target, Change.ELIMINATE, null)));
            }
            if (member.state() == ALIVE || member.state() == RESPAWNING || member.state() == SPECTATOR) {
                int slot = 19;
                for (var base : plugin.map().bases()) {
                    if (base.team().equals(member.team())) continue;
                    Change action = member.state() == SPECTATOR ? Change.ADD : Change.MOVE;
                    String label = action.label + "至" + plugin.menu().label(base.team());
                    page.add(slot++, Material.SHIELD, label,
                            admin -> confirm(admin, target.getName() + " " + label,
                                    a -> intervene(a, target, action, base.team())));
                }
            }
        }
        if (actor != target && core.role(actor).mayRemove(core.role(target))) {
            if (actor.hasPermission("caotaicup.manage.move")) {
                page.add(39, Material.OAK_DOOR, "移回大厅", admin -> confirm(admin, "将 " + target.getName() + " 移回大厅",
                        a -> remove(a, target, false)));
            }
            if (actor.hasPermission("caotaicup.manage.kick")) {
                page.add(41, Material.BARRIER, "断开连接", admin -> confirm(admin, "断开 " + target.getName() + " 的连接",
                        a -> remove(a, target, true)));
            }
        }
        actor.openInventory(page.inventory);
    }

    private void remove(Player actor, Player target, boolean kick) {
        String permission = kick ? "caotaicup.manage.kick" : "caotaicup.manage.move";
        if (!actor.hasPermission(permission) || !plugin.active(target)
                || !core.role(actor).mayRemove(core.role(target)) || !route.connected(target)) {
            CaotaiCupCore.commonReply(actor, "无法移出该玩家");
            return;
        }
        plugin.menu().cancelReadyForDeparture(target);
        plugin.withdraw(target, true);
        if (kick) route.eject(target);
        else route.travel(target, true);
        plugin.announceCommon(kick ? "已发起断开 " + target.getName() + " 连接的请求"
                : "已发起将 " + target.getName() + " 移回大厅的请求");
    }

    private void intervene(Player actor, Player target, Change action, String team) {
        if (!plugin.active(target)) {
            CaotaiCupCore.commonReply(actor, "玩家已离线");
            return;
        }
        var match = plugin.match();
        UUID id = target.getUniqueId();
        boolean changed = switch (action) {
            case REVIVE -> match.forceRespawn(id);
            case ELIMINATE -> match.forceEliminate(id);
            case MOVE -> match.changeTeam(id, team);
            case ADD -> match.addSubstitute(id, team);
        };
        if (!changed) {
            CaotaiCupCore.commonReply(actor, "玩家状态已变化，操作未执行");
            return;
        }
        try {
            events.changed(target, action == Change.MOVE);
            plugin.announceCommon(target.getName() + " 已" + action.label + (team == null ? "" : "至" + plugin.menu().label(team))
                    + "，本局不计战绩");
        } catch (IOException error) {
            plugin.fail(error);
        }
    }

    @EventHandler public void drag(InventoryDragEvent event) {
        if (event.getView().getTopInventory().getHolder(false) instanceof Page) event.setCancelled(true);
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player) || event.getClick() != ClickType.LEFT) return;
        var action = page.actions.get(event.getRawSlot());
        if (action == null) return;
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (!plugin.active(player) || player.getOpenInventory().getTopInventory() != page.inventory) return;
            player.closeInventory();
            if (!player.hasPermission("caotaicup.manage.match") || !plugin.ready() || plugin.match() != page.match
                    || page.phase != page.match.phase() || route.switching()) {
                CaotaiCupCore.commonReply(player, "状态已变化，请重开菜单");
                return;
            }
            action.accept(player);
        });
    }
}
