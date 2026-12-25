package cn.caotaicup.bedwars;

import cn.caotaicup.menu.CaotaiCupMenu;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.inventory.ItemStack;
import org.bukkit.plugin.java.JavaPlugin;

import static cn.caotaicup.bedwars.BedWarsMatch.Phase.*;
import static cn.caotaicup.bedwars.BedWarsMatch.State.WAITING;

final class GameMenu implements Listener {
    private static final String ADMIN = "caotaicup.manage.match";
    private static final List<Integer> TEAM_SLOTS = List.of(10, 12, 14, 16, 19, 21, 23, 25);
    private static final Map<Integer, Integer> PRESETS = Map.of(1, 2, 4, 4, 7, 8);
    private static final int TEAMS_SLOT = 0;
    private static final int READY_SLOT = 7;
    private static final int COMPASS_SLOT = 8;
    // One right click can arrive as block use followed by air use after
    // the held dye has changed. This is input time, independent of /tick.
    private static final long DYE_REPEAT_NANOS = 300_000_000L;
    private final Map<UUID, Long> lastDyeUse = new HashMap<>();
    private static final int START = 46;
    private static final int STOP = 52;
    private static final int CONFIRM = 49;
    private static final int LEAVE = 45;
    private static final int CONFIRM_LEAVE = 50;
    private enum View { GAME, TEAMS, STOP_MATCH, LEAVE_MATCH, MAPS, VOTE, TIME, RATES }
    private final BedWarsPlugin plugin;
    private final CaotaiCupMenu route = JavaPlugin.getPlugin(CaotaiCupMenu.class);

    private static final class Page implements InventoryHolder {
        final UUID match;
        final BedWarsMatch.Phase phase;
        final View view;
        final Inventory inventory;

        Page(BedWarsMatch game, View view) {
            this.match = game.id();
            this.phase = game.phase();
            this.view = view;
            String title = switch (view) {
                case GAME -> "起床战争";
                case TEAMS -> "选择队伍";
                case MAPS -> "选择地图与队数";
                case VOTE -> "地图投票 · 可改票";
                case RATES -> "资源间隔 · 每个资源所需秒数";
                case TIME -> "阶段时间与跳转";
                case STOP_MATCH -> "确认中止本局？";
                case LEAVE_MATCH -> "返回大厅将失去本局资格";
            };
            inventory = Bukkit.createInventory(this, 54, Component.text(title));
        }

        @Override public Inventory getInventory() { return inventory; }
    }

    GameMenu(BedWarsPlugin plugin) { this.plugin = plugin; }

    private static ItemStack icon(Material type, String title) {
        return icon(type, title, NamedTextColor.WHITE);
    }

    private static ItemStack icon(Material type, String title, NamedTextColor color) {
        ItemStack item = new ItemStack(type);
        item.editMeta(meta -> meta.itemName(Component.text(title, color)));
        return item;
    }

    String label(String team) {
        return switch (team.toLowerCase(java.util.Locale.ROOT)) {
            case "red" -> "红队";
            case "blue" -> "蓝队";
            case "yellow" -> "黄队";
            case "green", "lime" -> "绿队";
            case "white" -> "白队";
            case "cyan", "aqua" -> "青队";
            case "pink" -> "粉队";
            case "gray" -> "灰队";
            default -> team;
        };
    }

    private ItemStack dye(boolean ready) {
        Material type = ready ? Material.LIME_DYE : Material.LIGHT_GRAY_DYE;
        return icon(type, ready ? "已准备" : "未准备", ready ? NamedTextColor.GREEN : NamedTextColor.GRAY);
    }

    private ItemStack teamSelector(String team) {
        if (team == null) return icon(Material.WHITE_WOOL, "选择队伍");
        Material wool = plugin.map().base(team).wool(plugin.world());
        return icon(wool, "选队 · " + label(team), TeamVisibility.color(team));
    }

    void forget(UUID id) {
        lastDyeUse.remove(id);
    }

    void equip(Player player) {
        forget(player.getUniqueId());
        var inventory = player.getInventory();
        inventory.setItem(COMPASS_SLOT, icon(Material.COMPASS, "起床战争"));
        if (player.getGameMode() != org.bukkit.GameMode.ADVENTURE || !plugin.ready()) return;
        var game = plugin.match();
        if (game.phase() != BedWarsMatch.Phase.WAITING && game.phase() != COUNTDOWN) return;
        var member = game.participant(player.getUniqueId());
        boolean choosing = member.state() == WAITING;
        inventory.setItem(TEAMS_SLOT, choosing ? teamSelector(member.team()) : null);
        inventory.setItem(READY_SLOT, choosing ? dye(member.ready()) : null);
        plugin.events().waiting(player);
    }

    void show(Player player) {
        open(player, View.GAME);
    }

    void leave(Player player) {
        if (!plugin.active(player)) return;
        if (plugin.match() != null && plugin.match().phase() == PLAYING) {
            // Even while a voted arena is loading, Esc must not turn a
            // deliberate withdrawal into a reconnectable network dropout.
            open(player, View.LEAVE_MATCH);
        } else if (route.canTravel(player)) {
            cancelReadyForDeparture(player);
            route.travel(player, true);
        }
    }

    void cancelReadyForDeparture(Player player) {
        if (!plugin.ready()) return;
        var phase = plugin.match().phase();
        if (phase == BedWarsMatch.Phase.WAITING || phase == COUNTDOWN) applyReady(player, false);
    }

    private void open(Player player, View view) {
        if (!plugin.active(player)) return;
        if (!plugin.ready()) {
            Messages.tell(player, "地图准备中");
            return;
        }
        var game = plugin.match();
        var page = new Page(game, view);
        var member = game.participant(player.getUniqueId());
        if (view == View.RATES && plugin.retro() && player.hasPermission(ADMIN)) {
            for (var resource : RetroEconomy.Resource.values()) {
                int start = 9 + resource.ordinal() * 9;
                double seconds = plugin.economy.interval(resource) / 20.0;
                page.inventory.setItem(start, icon(switch (resource) {
                    case COPPER -> Material.COPPER_INGOT;
                    case SILVER -> Material.IRON_INGOT;
                    case GOLD -> Material.GOLD_INGOT;
                }, resource.label + " · " + seconds + " 秒 / 个"));
                for (int i = 0; i < RATE_STEPS.length; i++) {
                    int delta = RATE_STEPS[i];
                    page.inventory.setItem(start + 2 + i, icon(delta == 0 ? Material.CLOCK :
                            delta < 0 ? Material.LIME_DYE : Material.RED_DYE,
                            delta == 0 ? "恢复默认" : "间隔 " + (delta > 0 ? "+" : "") + delta / 20.0 + " 秒"));
                }
            }
        } else if (view == View.TIME && player.hasPermission(ADMIN)) {
            var clock = game.timeline();
            for (int i = clock.stage(); i < Timeline.ENDS.size(); i++) {
                int end = Timeline.ENDS.get(i);
                page.inventory.setItem(10 + i, icon(Material.CLOCK, "跳到 " + (end / 60) + ":00"));
            }
            page.inventory.setItem(29, icon(Material.RED_DYE, "剩余时间 −10 秒"));
            page.inventory.setItem(31, icon(Material.SUNFLOWER, "重置当前阶段 · 剩余 " + clock.remaining() + " 秒"));
            page.inventory.setItem(33, icon(Material.LIME_DYE, "剩余时间 +10 秒"));
        } else if (view == View.MAPS && player.hasPermission(ADMIN)) {
            plugin.alternative().ifPresent(other -> page.inventory.setItem(51,
                    icon(other.retro() ? Material.COPPER_BLOCK : Material.DIAMOND_BLOCK,
                            "切换到" + (other.retro() ? "复古" : "经典") + " · " + other.id() + " · 重置选队和准备")));
            var maps = plugin.maps();
            PRESETS.forEach((slot, count) -> {
                var options = plugin.rotation().compatible(count);
                if (options.isEmpty()) return;
                boolean current = plugin.map().bases().size() == count;
                var button = icon(current ? Material.LIME_DYE : Material.WHITE_BANNER,
                        count + " 队预设 · " + (current ? "当前" : options.getFirst() + " · 重置选队和准备"));
                page.inventory.setItem(slot, button);
            });
            for (int i = 0; i < Math.min(maps.size(), 36); i++) {
                var entry = maps.get(i);
                String name = entry.id() + " · " + entry.bases().size() + " 队";
                boolean current = entry == plugin.map();
                page.inventory.setItem(9 + i, icon(current ? Material.FILLED_MAP : Material.MAP,
                        name + (current ? " · 当前" : " · 重置选队和准备")));
            }
            for (var mode : MapRotation.Mode.values()) {
                boolean selected = mode == plugin.rotation().mode();
                page.inventory.setItem(46 + mode.ordinal(), icon(selected ? Material.LIME_DYE : Material.GRAY_DYE,
                        mode.label + (selected ? " · 当前" : "")));
            }
        } else if (view == View.VOTE && plugin.rotation().mode() == MapRotation.Mode.VOTE) {
            var choices = plugin.rotation().compatible(plugin.map().bases().size());
            for (int i = 0; i < Math.min(choices.size(), 36); i++) {
                var id = choices.get(i);
                page.inventory.setItem(9 + i, icon(Material.PAPER, id + " · " + plugin.rotation().count(id) + " 票"));
            }
        } else if (view == View.LEAVE_MATCH) {
            page.inventory.setItem(CONFIRM_LEAVE, icon(Material.OAK_DOOR, "确认退出并返回大厅"));
        } else if (view == View.STOP_MATCH) {
            page.inventory.setItem(CONFIRM, icon(Material.BARRIER, "确认中止 · 不计战绩"));
        } else if (view == View.TEAMS) {
            if (member.state() != WAITING) return;
            var bases = plugin.map().bases();
            for (int i = 0; i < bases.size(); i++) {
                var base = bases.get(i);
                String text = label(base.team()) + (base.team().equals(member.team()) ? " · 已选择" : "");
                page.inventory.setItem(TEAM_SLOTS.get(i), icon(base.bed(plugin.world()).getType(),
                        text, TeamVisibility.color(base.team())));
            }
        } else if (game.phase() == BedWarsMatch.Phase.WAITING || game.phase() == COUNTDOWN) {
            page.inventory.setItem(38, icon(Material.ENDER_EYE, member.state() == WAITING ? "旁观" : "加入本局"));
            if (plugin.rotation().mode() == MapRotation.Mode.VOTE) {
                page.inventory.setItem(40, icon(Material.PAPER, "地图投票"));
            }
            if (player.hasPermission(ADMIN)) {
                page.inventory.setItem(START, icon(Material.CLOCK, "直接开始"));
                page.inventory.setItem(52, icon(Material.MAP, "模式、地图与队数预设 · " + plugin.map().id()));
            }
        } else if (game.phase() == PLAYING) {
            page.inventory.setItem(22, icon(Material.COMPASS,
                    member.state() == BedWarsMatch.State.ALIVE ? "阵营追踪" : "选择旁观目标"));
            if (player.hasPermission(ADMIN)) {
                page.inventory.setItem(STOP, icon(Material.BARRIER, "中止本局"));
                page.inventory.setItem(48, icon(Material.CLOCK, "阶段时间与跳转"));
            }
        } else if (player.hasPermission(ADMIN)) {
            page.inventory.setItem(STOP, icon(Material.CLOCK, "提前结束结算"));
        }
        if (view == View.GAME) {
            if (plugin.retro() && player.hasPermission(ADMIN) && game.phase() != ENDED)
                page.inventory.setItem(42, icon(Material.COPPER_INGOT, "调整铜银金基础产速"));
            page.inventory.setItem(LEAVE, icon(Material.OAK_DOOR, "返回大厅"));
            if (!plugin.retro()) page.inventory.setItem(51, icon(Material.FIREWORK_STAR, "装扮"));
            page.inventory.setItem(50, icon(Material.BOOK, "战绩与排行"));
            page.inventory.setItem(47, icon(Material.PAPER, plugin.teamChannel(player) ? "聊天 · 团队" : "聊天 · 全局"));
            if (player.hasPermission(ADMIN)) page.inventory.setItem(53, icon(Material.COMMAND_BLOCK, "对局管理"));
            page.inventory.setItem(49, icon(Material.COMPARATOR, "个人设置"));
        }
        player.openInventory(page.inventory);
    }

    private void applyReady(Player player, boolean wanted) {
        if (!plugin.ready()) {
            Messages.tell(player, "地图准备中");
            return;
        }
        var game = plugin.match();
        UUID id = player.getUniqueId();
        if (game.participant(id).ready() == wanted || !game.setReady(id, wanted)) return;
        player.getInventory().setItem(READY_SLOT, dye(wanted));
        plugin.events().waiting(player);
        Messages.tell(player, wanted ? "已准备" : "已取消准备");
    }

    @EventHandler public void interact(PlayerInteractEvent event) {
        Player player = event.getPlayer();
        if (!plugin.active(player) || event.getHand() != EquipmentSlot.HAND || !event.getAction().isRightClick()) return;
        if (ShopWindow.isOpen(player)) return;
        if (event.getMaterial() == Material.COMPASS) {
            event.setCancelled(true);
            show(player);
            return;
        }
        if (!plugin.ready() || plugin.match().participant(player.getUniqueId()).state() != WAITING) return;
        int slot = player.getInventory().getHeldItemSlot();
        if (slot == TEAMS_SLOT && event.getMaterial().name().endsWith("_WOOL")) {
            event.setCancelled(true);
            open(player, View.TEAMS);
        } else if (slot == READY_SLOT && (event.getMaterial() == Material.LIGHT_GRAY_DYE
                || event.getMaterial() == Material.LIME_DYE)) {
            event.setCancelled(true);
            long now = System.nanoTime();
            Long previous = lastDyeUse.put(player.getUniqueId(), now);
            if (previous == null || now - previous >= DYE_REPEAT_NANOS) {
                applyReady(player, event.getMaterial() == Material.LIGHT_GRAY_DYE);
            }
        }
    }

    @EventHandler public void drag(InventoryDragEvent event) {
        if (event.getView().getTopInventory().getHolder() instanceof Page) event.setCancelled(true);
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player) || !plugin.active(player)
                || !event.isLeftClick() || event.getCurrentItem() == null || !plugin.ready()) return;
        int slot = event.getRawSlot();
        if (slot < 0 || slot >= page.inventory.getSize()) return;
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (!plugin.active(player) || !plugin.ready() || player.getOpenInventory().getTopInventory() != page.inventory
                    || !page.match.equals(plugin.match().id()) || page.phase != plugin.match().phase()) return;
            handle(player, slot, page);
        });
    }

    private static final int[] RATE_STEPS = {-200, -20, -1, 0, 1, 20, 200};

    private void handle(Player player, int slot, Page page) {
        var game = plugin.match();
        player.closeInventory();
        if (plugin.retro() && player.hasPermission(ADMIN) && game.phase() != ENDED
                && (page.view == View.RATES || page.view == View.GAME && slot == 42)) {
            if (page.view == View.RATES && slot >= 9 && slot < 36 && slot % 9 >= 2) {
                var resource = RetroEconomy.Resource.values()[slot / 9 - 1];
                int before = plugin.economy.interval(resource);
                int after = plugin.economy.adjust(resource, RATE_STEPS[slot % 9 - 2]);
                if (after != before) plugin.announce(resource.label + "基础间隔 " + before / 20.0
                        + " → " + after / 20.0 + " 秒 / 个，立即生效");
                else Messages.tell(player, "间隔未变化");
            }
            open(player, View.RATES);
            return;
        }
        if (page.view == View.TIME) {
            if (!player.hasPermission(ADMIN) || game.phase() != PLAYING) return;
            Timeline timeline = game.timeline();
            boolean changed;
            if (slot >= 10 && slot < 10 + Timeline.ENDS.size()) {
                changed = timeline.jump(Timeline.ENDS.get(slot - 10));
            } else if (slot == 31) {
                timeline.resetStage();
                changed = true;
            } else if (slot == 29 || slot == 33) {
                changed = timeline.setRemaining(Math.max(0, timeline.remaining() + (slot == 29 ? -10 : 10)));
            } else return;
            if (changed) {
                game.tick();
                plugin.announce("本局时间已调整为 " + timeline.seconds() + " 秒，立即生效");
            } else Messages.tell(player, "不能退回上一阶段");
            return;
        }
        if (page.view == View.MAPS) {
            if (!player.hasPermission(ADMIN)) return;
            if (slot == 51) {
                plugin.alternative().ifPresent(next -> plugin.select(player, next));
                return;
            }
            Integer count = PRESETS.get(slot);
            if (count != null) {
                if (plugin.map().bases().size() == count) {
                    Messages.tell(player, "当前已是 " + count + " 队");
                    return;
                }
                plugin.maps().stream().filter(map -> map.bases().size() == count).findFirst()
                        .ifPresent(map -> plugin.select(player, map));
            } else if (slot >= 46 && slot <= 49) {
                var mode = MapRotation.Mode.values()[slot - 46];
                if (mode != plugin.rotation().mode()) {
                    plugin.rotation().setMode(mode);
                    plugin.announce("本局选图：" + mode.label);
                }
            } else if (slot >= 9 && slot - 9 < plugin.maps().size()) {
                plugin.select(player, plugin.maps().get(slot - 9));
            }
            return;
        }
        if (page.view == View.VOTE && game.participant(player.getUniqueId()).state() == WAITING) {
            int teams = plugin.map().bases().size();
            var choices = plugin.rotation().compatible(teams);
            if (slot >= 9 && slot - 9 < choices.size()
                    && plugin.rotation().vote(player.getUniqueId(), choices.get(slot - 9), teams)) {
                Messages.tell(player, "已投给 " + choices.get(slot - 9));
            }
            return;
        }
        if (page.view == View.GAME && slot == 53 && player.hasPermission(ADMIN)) {
            plugin.administration().open(player);
            return;
        }
        if (page.view == View.GAME && slot == 38) {
            plugin.standby(player, game.participant(player.getUniqueId()).state() == WAITING);
            return;
        }
        if (slot == 22 && game.phase() == PLAYING) {
            plugin.compass().open(player);
            return;
        }
        if (slot == 40 && plugin.rotation().mode() == MapRotation.Mode.VOTE) {
            open(player, View.VOTE);
            return;
        }
        if (page.view == View.TEAMS) {
            int teamIndex = TEAM_SLOTS.indexOf(slot);
            if (teamIndex < 0 || teamIndex >= plugin.map().bases().size()) return;
            var team = plugin.map().bases().get(teamIndex).team();
            String previous = game.participant(player.getUniqueId()).team();
            if (game.choose(player.getUniqueId(), team)) {
                if (!team.equals(previous)) plugin.renewChat(player.getUniqueId());
                equip(player);
                Messages.tell(player, "已选择" + label(team));
            }
        } else if (slot == 47 && page.view == View.GAME) {
            plugin.toggleChat(player);
        } else if (slot == 51 && page.view == View.GAME) {
            plugin.cosmetics().open(player);
        } else if (slot == 50 && page.view == View.GAME) {
            plugin.history().show(player);
        } else if (slot == 49 && page.view == View.GAME) {
            org.bukkit.plugin.java.JavaPlugin.getPlugin(cn.caotaicup.core.CaotaiCupCore.class).settings(player);
        } else if (slot == LEAVE) {
            leave(player);
        } else if (slot == CONFIRM_LEAVE && page.view == View.LEAVE_MATCH) {
            if (!route.canTravel(player)) return;
            plugin.withdraw(player, false);
            route.travel(player, true);
        } else if (player.hasPermission(ADMIN)) {
            if (slot == 48 && game.phase() == PLAYING) {
                open(player, View.TIME);
            } else if (slot == START) {
                if (game.startNow()) plugin.announce("已跳过准备");
                else Messages.tell(player, "至少 2 人，分属 2 队");
            } else if (slot == STOP && game.phase() != PLAYING && game.phase() != ENDED) {
                open(player, View.MAPS);
            } else if (slot == STOP && game.phase() == PLAYING) {
                open(player, View.STOP_MATCH);
            } else if (slot == CONFIRM && page.view == View.STOP_MATCH && game.abort(BedWarsMatch.Reason.STOP)) {
                plugin.announce("本局已中止，不计战绩");
            } else if (slot == STOP && game.phase() == ENDED) {
                plugin.skipCelebration();
                plugin.announce("已结束结算");
            }
        }
    }
}
