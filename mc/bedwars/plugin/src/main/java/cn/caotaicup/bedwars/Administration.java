package cn.caotaicup.bedwars;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.menu.CaotaiCupMenu;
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
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.inventory.ItemStack;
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
            var item = new ItemStack(type);
            item.editMeta(meta -> meta.itemName(Component.text(label, NamedTextColor.YELLOW)));
            inventory.setItem(slot, item);
            actions.put(slot, action);
        }
    }

    Administration(BedWarsPlugin plugin, RoundEvents events) {
        this.plugin = plugin;
        this.events = events;
        Bukkit.getPluginManager().registerEvents(this, plugin);
    }

    void open(Player actor) {
        if (!actor.hasPermission("caotaicup.manage.match") || !plugin.ready()) return;
        var match = plugin.match();
        var page = new Page(match, "对局管理");
        int index = 0;
        for (var player : Bukkit.getOnlinePlayers()) {
            if (!plugin.active(player) || index >= 36) continue;
            String team = match.participant(player.getUniqueId()).team();
            String label = player.getName() + (team == null ? "" : " · " + plugin.menu().label(team));
            page.add(index++, Material.PLAYER_HEAD, label, admin -> playerPage(admin, player));
        }
        if (route.hasAlternatives() && match.phase() != BedWarsMatch.Phase.ENDED) {
            page.add(47, Material.NETHER_STAR, "切换玩法 · 游戏服全员跟随", route::switchMenu);
        }
        if (match.phase() == PLAYING) {
            page.add(45, Material.REDSTONE, "重开 · 不计战绩",
                    admin -> confirm(admin, "重开本局", a -> {
                        if (match.abort(BedWarsMatch.Reason.RESTART)) plugin.announce("本局已重开，不计战绩");
                    }));
            page.add(49, Material.GOLD_INGOT, "指定胜方", this::winnerPage);
            page.add(53, Material.WHITE_BANNER, "判平 · 不计战绩",
                    admin -> confirm(admin, "判平", a -> forceResult(a, null)));
        }
        actor.openInventory(page.inventory);
    }

    private void confirm(Player actor, String title, Consumer<Player> action) {
        var page = new Page(plugin.match(), "确认操作");
        page.add(22, Material.REDSTONE_BLOCK, "确认" + title, action);
        actor.openInventory(page.inventory);
    }

    private void forceResult(Player actor, String team) {
        if (!plugin.match().forceResult(team)) {
            Messages.tell(actor, "对局状态已变化");
        }
    }

    private void winnerPage(Player actor) {
        var page = new Page(plugin.match(), "指定胜方 · 本局不计战绩");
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

    private void playerPage(Player actor, Player target) {
        if (!plugin.active(target)) return;
        var match = plugin.match();
        var member = match.participant(target.getUniqueId());
        var page = new Page(match, target.getName() + " · 管理");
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
            page.add(39, Material.OAK_DOOR, "移回大厅", admin -> confirm(admin, "移回大厅： " + target.getName(),
                    a -> remove(a, target, false)));
            page.add(41, Material.BARRIER, "断开连接", admin -> confirm(admin, "断开连接： " + target.getName(),
                    a -> remove(a, target, true)));
        }
        actor.openInventory(page.inventory);
    }

    private void remove(Player actor, Player target, boolean kick) {
        if (!plugin.active(target) || !core.role(actor).mayRemove(core.role(target)) || !route.connected(target)) {
            Messages.tell(actor, "无法移出该玩家");
            return;
        }
        // withdraw() advances the match clock; cancel readiness before it can start a round.
        plugin.menu().cancelReadyForDeparture(target);
        plugin.withdraw(target, true);
        if (kick) route.eject(target);
        else route.travel(target, true);
        plugin.announce(kick ? "已发起断开 " + target.getName() + " 连接的请求"
                : "已发起将 " + target.getName() + " 移回大厅的请求");
    }

    private void intervene(Player actor, Player target, Change action, String team) {
        if (!plugin.active(target)) {
            Messages.tell(actor, "玩家已离线");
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
            Messages.tell(actor, "玩家状态已变化，操作未执行");
            return;
        }
        try {
            events.changed(target, action == Change.MOVE);
            plugin.announce(target.getName() + " 已" + action.label + (team == null ? "" : "至" + plugin.menu().label(team))
                    + "，本局不计战绩");
        } catch (IOException error) {
            plugin.fail(error);
        }
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player) || !event.isLeftClick()) return;
        var action = page.actions.get(event.getRawSlot());
        if (action == null) return;
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (!plugin.active(player) || player.getOpenInventory().getTopInventory() != page.inventory) return;
            player.closeInventory();
            if (!player.hasPermission("caotaicup.manage.match") || !plugin.ready() || plugin.match() != page.match
                    || page.phase != page.match.phase()) {
                Messages.tell(player, "状态已变化，请重开菜单");
                return;
            }
            action.accept(player);
        });
    }
}
