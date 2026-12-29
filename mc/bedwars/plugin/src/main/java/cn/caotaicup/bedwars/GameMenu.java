package cn.caotaicup.bedwars;

import cn.caotaicup.menu.MenuIcon;
import cn.caotaicup.core.CaotaiCupCore;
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
import org.bukkit.event.inventory.ClickType;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.player.PlayerInteractEntityEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.inventory.ItemStack;
import org.bukkit.inventory.meta.BookMeta;
import org.bukkit.plugin.java.JavaPlugin;

import static cn.caotaicup.bedwars.BedWarsMatch.Phase.*;
import static cn.caotaicup.bedwars.BedWarsMatch.State.WAITING;

final class GameMenu implements Listener {
    private static final String ADMIN = "caotaicup.manage.match";
    private static final List<Integer> TEAM_SLOTS = List.of(10, 12, 14, 16, 19, 21, 23, 25);
    private static final Map<Integer, MapRotation.Format> FORMATS = Map.of(
            11, new MapRotation.Format(false, 2), 13, new MapRotation.Format(false, 4), 15, new MapRotation.Format(false, 8),
            29, new MapRotation.Format(true, 2), 31, new MapRotation.Format(true, 4), 33, new MapRotation.Format(true, 8));
    private static final int FIRST_MAP = 9;
    private static final int PREVIOUS = 45;
    private static final int NEXT = 53;
    private static final int CHOOSE_TEAM = 13;
    private static final int AUTO_TEAM = 31;
    private static final int CONFIRM = 21;
    private static final int CANCEL = 23;
    private static final int START = 31;
    private static final int TEAMS_SLOT = 0;
    private static final int ADMIN_SLOT = 6;
    private static final int READY_SLOT = 7;
    private static final int COMPASS_SLOT = 8;
    // One right click can arrive as block use followed by air use after
    // the held dye has changed. This is input time, independent of /tick.
    private static final long DYE_REPEAT_NANOS = 300_000_000L;
    private final Map<UUID, Long> lastDyeUse = new HashMap<>();
    private static final int PRIMARY = 22;
    private static final int BACK = 49;
    private enum View {
        GAME, TEAMS, LEAVE_MATCH, MANAGEMENT, STOP_MATCH, FORMAT, MAPS, CONFIRM_MAP, TIME, CONFIRM_TIME, RATES;

        boolean adminOnly() {
            return this != GAME && this != TEAMS && this != LEAVE_MATCH;
        }
    }
    private final BedWarsPlugin plugin;
    private final CaotaiCupMenu route = JavaPlugin.getPlugin(CaotaiCupMenu.class);

    private static final class Page implements InventoryHolder {
        final UUID match;
        final BedWarsMatch.Phase phase;
        final View view;
        final Inventory inventory;
        final MapRotation.Page maps;
        final String selected;
        int jumpTarget;

        Page(BedWarsMatch game, View view, MapRotation.Page maps, String selected) {
            this.maps = maps;
            this.selected = selected;
            this.match = game.id();
            this.phase = game.phase();
            this.view = view;
            String title = switch (view) {
                case GAME -> "玩家菜单";
                case MANAGEMENT -> "管理菜单";
                case TEAMS -> "选择队伍";
                case FORMAT -> "选择模式和队数";
                case MAPS -> maps.format().label() + "  选择地图  " + (maps.index() + 1) + "/" + maps.total();
                case CONFIRM_MAP -> "确认地图";
                case RATES -> "资源生成间隔";
                case TIME -> "阶段时间与跳转";
                case CONFIRM_TIME -> "确认跳转时间";
                case STOP_MATCH -> "中止后本局不计战绩";
                case LEAVE_MATCH -> "退赛将失去本局资格";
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
        return MenuIcon.of(type, Component.text(title, color));
    }

    private static ItemStack mapButton(Material type, String title, boolean changesMap) {
        var item = icon(type, title);
        String hint = changesMap ? "换图后需重新选队和准备" : "确认后固定当前地图";
        item.editMeta(meta -> meta.lore(Messages.lore(Component.text(hint, NamedTextColor.GRAY))));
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
        return icon(type, ready ? "已准备，右键取消" : "未准备，右键准备",
                ready ? NamedTextColor.GREEN : NamedTextColor.GRAY);
    }

    private ItemStack teamSelector(BedWarsMatch.Participant member, boolean inHand) {
        String click = inHand ? "右键" : "";
        if (member.state() == BedWarsMatch.State.SPECTATOR) {
            return icon(Material.WHITE_WOOL, click + "选队参赛");
        }
        String team = member.team();
        if (team == null) return icon(Material.WHITE_WOOL, click + "选择队伍（自动分队）");
        Material wool = plugin.map().base(team).wool(plugin.world());
        return icon(wool, click + "选择队伍（" + label(team) + "）", TeamVisibility.color(team));
    }

    void forget(UUID id) {
        lastDyeUse.remove(id);
    }

    void equip(Player player) {
        forget(player.getUniqueId());
        var inventory = player.getInventory();
        inventory.setItem(COMPASS_SLOT, icon(Material.COMPASS, "右键打开玩家菜单"));
        if (player.getGameMode() != org.bukkit.GameMode.ADVENTURE || !plugin.ready()) return;
        var game = plugin.match();
        if (game.phase() != BedWarsMatch.Phase.WAITING) return;
        var member = game.participant(player.getUniqueId());
        // During transfer the player may not have joined this match yet.
        if (!member.online()) return;
        inventory.setItem(ADMIN_SLOT, player.hasPermission(ADMIN) ? icon(Material.COMPARATOR, "右键管理对局") : null);
        inventory.setItem(TEAMS_SLOT, teamSelector(member, true));
        inventory.setItem(READY_SLOT, member.state() == WAITING ? dye(member.ready()) : null);
    }

    void refreshWaiting() {
        if (!plugin.ready() || plugin.match().phase() != BedWarsMatch.Phase.WAITING) return;
        var game = plugin.match();
        var status = game.lobbyStatus();
        for (Player player : Bukkit.getOnlinePlayers()) {
            if (!plugin.active(player) || !game.participant(player.getUniqueId()).online()) continue;
            plugin.events().waiting(player, status);
            var holder = player.getOpenInventory().getTopInventory().getHolder(false);
            if (!(holder instanceof Page page) || !game.id().equals(page.match)) continue;
            if (page.view == View.TEAMS) drawTeams(player, page);
            if (page.view == View.GAME || page.view == View.MANAGEMENT) {
                int slot = page.view == View.GAME ? START : PRIMARY;
                page.inventory.setItem(slot, player.hasPermission(ADMIN) ? startButton(status) : null);
            }
        }
    }

    void manage(Player player) {
        open(player, View.MANAGEMENT);
    }

    void show(Player player) { open(player, View.GAME); }

    void leave(Player player) {
        if (!plugin.active(player)) return;
        if (plugin.match() != null && plugin.match().phase() == PLAYING
                && plugin.match().participant(player.getUniqueId()).competing()) {
            // Even while an automatically selected arena is loading, Esc must not turn a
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
        if (phase == BedWarsMatch.Phase.WAITING) applyReady(player, false);
    }

    private ItemStack guide() {
        var book = icon(Material.WRITTEN_BOOK, "玩法说明");
        book.editMeta(BookMeta.class, meta -> {
            meta.author(Component.text("草台杯"));
            meta.title(Component.text("起床战争"));
            meta.pages(List.of(
                    Component.text("怎么赢？\n\n保护自家的床，拆掉别队的床。\n\n有床就能复活。床没了，再死就会被淘汰。\n\n最后还有人存活的队伍获胜。"),
                    Component.text("怎么开始？\n\n右键羊毛或在玩家菜单选队。没选队就由系统分队。\n右键染料表示准备好了。\n至少两人分属两队，由管理员开局。\n\n在玩家菜单选旁观，开局前仍可选队参赛。"),
                    Component.text(plugin.retro()
                            ? "复古模式\n\n捡基地里的铜锭，找村民买方块和装备。\n\n搭桥去银岛找铁锭，去中岛找金锭。\n\n死亡会掉落随身的铜、铁和金。"
                            : "经典模式\n\n捡基地里的铁和金，找商人买方块、武器和护甲。\n\n搭桥去抢钻石和绿宝石。钻石可以给全队升级。"),
                    Component.text("比赛后期\n\n二十分钟时，所有床都会消失。此时能用指南针追踪敌队。\n\n二十五分钟起，地图从外向内崩塌。快往中岛走！三十分钟仍有多队就算平局。")));
        });
        return book;
    }

    private void open(Player player, View view) {
        open(player, view, null, null);
    }

    private void open(Player player, View view, MapRotation.Page maps, String selected) {
        if (!plugin.active(player) || route.switching() || (view.adminOnly() && !player.hasPermission(ADMIN))) return;
        if (!plugin.ready()) {
            CaotaiCupCore.commonReply(player, "地图准备中，请稍后再试");
            return;
        }
        var game = plugin.match();
        var page = new Page(game, view, maps, selected);
        var member = game.participant(player.getUniqueId());
        boolean waiting = game.phase() == BedWarsMatch.Phase.WAITING;
        if (view == View.GAME) {
            if (waiting) {
                page.inventory.setItem(CHOOSE_TEAM, teamSelector(member, false));
                page.inventory.setItem(PRIMARY, icon(Material.ENDER_EYE,
                        member.state() == WAITING ? "旁观本局" : "加入本局（自动分队）"));
                if (player.hasPermission(ADMIN)) page.inventory.setItem(START, startButton(game.lobbyStatus()));
            } else if (game.phase() == PLAYING) {
                if (member.state() != BedWarsMatch.State.ALIVE) {
                    page.inventory.setItem(PRIMARY, icon(Material.COMPASS, "选择旁观目标"));
                } else if (plugin.compass().canTrack(player)) {
                    page.inventory.setItem(PRIMARY, icon(Material.COMPASS, "阵营追踪"));
                }
            }
            page.inventory.setItem(24, guide());
            if (player.hasPermission(ADMIN)) page.inventory.setItem(40, icon(Material.COMPARATOR, "管理菜单"));
            if (plugin.chatTeam(player) != null) {
                page.inventory.setItem(20, icon(Material.PAPER, plugin.teamChannel(player) ? "切换到全局聊天" : "切换到团队聊天"));
            }
            page.inventory.setItem(30, icon(Material.BOOK, "战绩与排行"));
            page.inventory.setItem(32, icon(Material.FIREWORK_STAR, "特效与装扮"));
            if (plugin.cosmetics().canSpray(player)) {
                page.inventory.setItem(34, icon(Material.GLOW_INK_SAC, "向面前喷绘"));
            }
            boolean forfeit = game.phase() == PLAYING && member.competing();
            page.inventory.setItem(BACK, icon(Material.OAK_DOOR, forfeit ? "退赛并返回大厅" : "返回大厅"));
        } else if (view == View.MANAGEMENT) {
            if (waiting) {
                page.inventory.setItem(20, icon(Material.MAP, "模式、队数与地图"));
                page.inventory.setItem(PRIMARY, startButton(game.lobbyStatus()));
            } else if (game.phase() == PLAYING) {
                page.inventory.setItem(20, icon(Material.CLOCK, "阶段时间与跳转"));
                page.inventory.setItem(PRIMARY, icon(Material.BARRIER, "中止本局"));
            } else {
                page.inventory.setItem(PRIMARY, icon(Material.CLOCK, "提前结束结算"));
            }
            page.inventory.setItem(24, icon(Material.COMMAND_BLOCK, "玩家与比赛管理"));
            if (plugin.retro() && game.phase() != ENDED) {
                page.inventory.setItem(31, icon(Material.COPPER_INGOT, "资源生成间隔"));
            }
        } else if (view == View.RATES && plugin.retro()) {
            for (var resource : RetroEconomy.Resource.values()) {
                int start = 9 + resource.ordinal() * 9;
                double seconds = plugin.economy.interval(resource) / 20.0;
                page.inventory.setItem(start, icon(switch (resource) {
                    case COPPER -> Material.COPPER_INGOT;
                    case SILVER -> Material.IRON_INGOT;
                    case GOLD -> Material.GOLD_INGOT;
                }, resource.label + "，每 " + seconds + " 秒一个"));
                for (int i = 0; i < RATE_STEPS.length; i++) {
                    int delta = RATE_STEPS[i];
                    page.inventory.setItem(start + 2 + i, icon(delta == 0 ? Material.CLOCK :
                            delta < 0 ? Material.LIME_DYE : Material.RED_DYE,
                            delta == 0 ? "恢复默认" : "间隔 " + (delta > 0 ? "+" : "") + delta / 20.0 + " 秒"));
                }
            }
        } else if (view == View.TIME && game.phase() == PLAYING) {
            var clock = game.timeline();
            for (int i = clock.stage(); i < Timeline.ENDS.size(); i++) {
                int end = Timeline.ENDS.get(i);
                page.inventory.setItem(10 + i, icon(Material.CLOCK, "跳到 " + (end / 60) + ":00"));
            }
            page.inventory.setItem(29, icon(Material.RED_DYE, "剩余时间 −10 秒"));
            page.inventory.setItem(31, icon(Material.SUNFLOWER, "重置当前阶段（剩余 " + clock.remaining() + " 秒）"));
            page.inventory.setItem(33, icon(Material.LIME_DYE, "剩余时间 +10 秒"));
        } else if (view == View.FORMAT && waiting) {
            var current = BedWarsPlugin.format(plugin.map());
            FORMATS.forEach((slot, format) -> {
                int count = plugin.rotation().compatible(format).size();
                if (count == 0) return;
                Material material = format.retro() ? Material.COPPER_BLOCK : Material.DIAMOND_BLOCK;
                var button = icon(material, format.label() + (format.equals(current) ? "（当前）" : ""));
                button.setAmount(format.teams());
                button.editMeta(meta -> meta.lore(Messages.lore(Component.text(
                        "选择地图，共 " + count + " 张", NamedTextColor.GRAY))));
                page.inventory.setItem(slot, button);
            });
            for (var mode : MapRotation.Mode.values()) {
                if (mode != MapRotation.Mode.FIXED && plugin.rotation().compatible(current).size() < 2) continue;
                boolean active = mode == plugin.rotation().mode();
                var button = icon(active ? Material.LIME_DYE : Material.GRAY_DYE,
                        mode.label + "选图" + (active ? "（当前）" : ""));
                button.editMeta(meta -> meta.lore(Messages.lore(Component.text(
                        mode == MapRotation.Mode.FIXED ? "使用预览中的地图" : "开局时从" + current.label() + "的地图中选择",
                        NamedTextColor.GRAY))));
                page.inventory.setItem(46 + mode.ordinal(), button);
            }
        } else if (view == View.MAPS && waiting) {
            for (int i = 0; i < maps.entries().size(); i++) {
                String id = maps.entries().get(i);
                boolean current = id.equals(plugin.map().id());
                page.inventory.setItem(FIRST_MAP + i, mapButton(current ? Material.FILLED_MAP : Material.MAP,
                        (current ? "当前：" : "") + id, !current));
            }
            if (maps.index() > 0) page.inventory.setItem(PREVIOUS, icon(Material.ARROW, "上一页"));
            if (maps.index() + 1 < maps.total()) page.inventory.setItem(NEXT, icon(Material.ARROW, "下一页"));
        } else if (view == View.CONFIRM_MAP && waiting) {
            page.inventory.setItem(PRIMARY, mapButton(Material.LIME_CONCRETE,
                    "确认使用" + maps.format().label() + "「" + selected + "」", !selected.equals(plugin.map().id())));
        } else if (view == View.LEAVE_MATCH) {
            var leave = icon(Material.OAK_DOOR, "确认退赛并返回大厅", NamedTextColor.RED);
            leave.lore(Messages.lore(Component.text("本局若计战绩，退赛记负", NamedTextColor.YELLOW)));
            page.inventory.setItem(CONFIRM, leave);
            page.inventory.setItem(CANCEL, icon(Material.ARROW, "取消，留在本局", NamedTextColor.GREEN));
        } else if (view == View.STOP_MATCH) {
            page.inventory.setItem(CONFIRM, icon(Material.REDSTONE_BLOCK, "中止本局，不计战绩", NamedTextColor.RED));
            page.inventory.setItem(CANCEL, icon(Material.ARROW, "取消，返回管理菜单", NamedTextColor.GREEN));
        } else if (view == View.TEAMS) {
            if (!waiting || !member.online()) return;
            drawTeams(player, page);
        }
        if (view != View.GAME && view != View.LEAVE_MATCH && view != View.STOP_MATCH) {
            page.inventory.setItem(BACK, icon(Material.ARROW, "返回"));
        }
        player.openInventory(page.inventory);
    }

    private void drawTeams(Player player, Page page) {
        var game = plugin.match();
        var member = game.participant(player.getUniqueId());
        var bases = plugin.map().bases();
        for (int i = 0; i < bases.size(); i++) {
            var base = bases.get(i);
            var names = game.waitingNames(base.team());
            boolean chosen = base.team().equals(member.team());
            String title = label(base.team()) + "  " + names.size() + " 人" + (chosen ? "（已选择）" : "");
            var button = icon(base.bed(plugin.world()).getType(), title, TeamVisibility.color(base.team()));
            var lines = new java.util.ArrayList<Component>();
            for (String name : names.stream().limit(8).toList()) lines.add(Component.text(name, NamedTextColor.WHITE));
            if (names.size() > 8) lines.add(Component.text("另有 " + (names.size() - 8) + " 人", NamedTextColor.GRAY));
            if (member.state() == BedWarsMatch.State.SPECTATOR) {
                lines.add(Component.text("选中后加入本局", NamedTextColor.YELLOW));
            } else if (!chosen && member.ready()) {
                lines.add(Component.text("换队后需要重新准备", NamedTextColor.YELLOW));
            }
            button.lore(Messages.lore(lines.toArray(Component[]::new)));
            page.inventory.setItem(TEAM_SLOTS.get(i), button);
        }
        boolean automatic = member.state() == WAITING && member.team() == null;
        var auto = icon(Material.HOPPER, automatic ? "自动分队（已选择）" : "自动分队");
        auto.lore(Messages.lore(Component.text("开局时加入人数较少的一队", NamedTextColor.GRAY)));
        page.inventory.setItem(AUTO_TEAM, auto);
    }

    private ItemStack startButton(BedWarsMatch.LobbyStatus status) {
        if (!status.canStart()) return icon(Material.CLOCK, status.startHint(), NamedTextColor.YELLOW);
        var item = icon(Material.GOLDEN_SWORD, "开始本局", NamedTextColor.GREEN);
        item.lore(Messages.lore(Component.text(status.entrants() + " 人参赛，" + status.prepared() + " 人已准备"),
                Component.text("未准备的玩家也会参赛，旁观者除外", NamedTextColor.GRAY)));
        return item;
    }

    private void start(Player player) {
        boolean admin = player.hasPermission(ADMIN);
        if (!plugin.match().startNow(admin)) {
            CaotaiCupCore.commonReply(player, admin ? "至少需要两名玩家，分属两支队伍" : "只有管理员能开局");
        }
    }

    private void applyReady(Player player, boolean wanted) {
        if (!plugin.ready()) {
            CaotaiCupCore.commonReply(player, "地图准备中");
            return;
        }
        var game = plugin.match();
        UUID id = player.getUniqueId();
        if (game.participant(id).ready() == wanted || !game.setReady(id, wanted)) return;
        player.getInventory().setItem(READY_SLOT, dye(wanted));
        refreshWaiting();
        CaotaiCupCore.commonReply(player, wanted ? "已准备" : "已取消准备");
    }

    @EventHandler public void interact(PlayerInteractEvent event) {
        if (event.getHand() == EquipmentSlot.HAND && event.getAction().isRightClick()
                && useControl(event.getPlayer(), event.getMaterial())) event.setCancelled(true);
    }

    @EventHandler public void target(PlayerInteractEntityEvent event) {
        if (event.getHand() != EquipmentSlot.HAND || !(event.getRightClicked() instanceof Player)) return;
        Player player = event.getPlayer();
        if (useControl(player, player.getInventory().getItemInMainHand().getType())) event.setCancelled(true);
    }

    private boolean useControl(Player player, Material material) {
        if (!plugin.active(player) || ShopWindow.isOpen(player)) return false;
        if (material == Material.COMPASS) {
            show(player);
            return true;
        }
        if (!plugin.ready() || plugin.match().phase() != BedWarsMatch.Phase.WAITING) return false;
        int slot = player.getInventory().getHeldItemSlot();
        if (slot == ADMIN_SLOT && material == Material.COMPARATOR) {
            manage(player);
        } else if (slot == TEAMS_SLOT && material.name().endsWith("_WOOL")) {
            open(player, View.TEAMS);
        } else if (slot == READY_SLOT && plugin.match().participant(player.getUniqueId()).state() == WAITING
                && (material == Material.LIGHT_GRAY_DYE || material == Material.LIME_DYE)) {
            long now = System.nanoTime();
            Long previous = lastDyeUse.put(player.getUniqueId(), now);
            if (previous == null || now - previous >= DYE_REPEAT_NANOS) {
                applyReady(player, material == Material.LIGHT_GRAY_DYE);
            }
        } else return false;
        return true;
    }

    @EventHandler public void drag(InventoryDragEvent event) {
        if (event.getView().getTopInventory().getHolder() instanceof Page) event.setCancelled(true);
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player) || !plugin.active(player)
                || event.getCurrentItem() == null || !plugin.ready()) return;
        int slot = event.getRawSlot();
        if (slot < 0 || slot >= page.inventory.getSize() || page.inventory.getItem(slot) == null) return;
        boolean allowRightClick = page.view == View.GAME && (slot == 24 || slot == CHOOSE_TEAM)
                || page.view == View.TEAMS && TEAM_SLOTS.contains(slot);
        if (event.getClick() != ClickType.LEFT && !(allowRightClick && event.getClick() == ClickType.RIGHT)) return;
        boolean starting = page.phase == BedWarsMatch.Phase.WAITING
                && (page.view == View.GAME && slot == START || page.view == View.MANAGEMENT && slot == PRIMARY);
        if (starting && event.getCurrentItem().getType() != Material.GOLDEN_SWORD) return;
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (!plugin.active(player) || !plugin.ready() || player.getOpenInventory().getTopInventory() != page.inventory
                    || !page.match.equals(plugin.match().id()) || page.phase != plugin.match().phase()
                    || route.switching() || (page.view.adminOnly() && !player.hasPermission(ADMIN))) return;
            handle(player, slot, page);
        });
    }

    private static final int[] RATE_STEPS = {-200, -20, -1, 0, 1, 20, 200};

    private void confirmJump(Player player, int target) {
        var game = plugin.match();
        var page = new Page(game, View.CONFIRM_TIME, null, null);
        page.jumpTarget = target;
        String consequence = switch (target) {
            case 1200 -> "立即摧毁所有床";
            case 1500 -> game.beds().isEmpty() ? "立即开始虚空侵蚀" : "立即毁床并开始虚空侵蚀";
            case 1800 -> "立即结束并按本局规则结算";
            default -> throw new IllegalArgumentException("未定义的阶段：" + target);
        };
        var jump = icon(Material.REDSTONE_BLOCK, "跳到 " + target / 60 + ":00", NamedTextColor.RED);
        jump.lore(Messages.lore(Component.text(consequence, NamedTextColor.YELLOW)));
        page.inventory.setItem(CONFIRM, jump);
        page.inventory.setItem(CANCEL, icon(Material.ARROW, "取消，返回时间设置", NamedTextColor.GREEN));
        player.openInventory(page.inventory);
    }

    private void handle(Player player, int slot, Page page) {
        var game = plugin.match();
        player.closeInventory();
        if (slot == CANCEL && page.view == View.LEAVE_MATCH) return;
        if (slot == CANCEL && page.view == View.STOP_MATCH) {
            manage(player);
            return;
        }
        if (slot == CANCEL && page.view == View.CONFIRM_TIME) {
            open(player, View.TIME);
            return;
        }
        if (slot == BACK) {
            if (page.view == View.GAME) leave(player);
            else if (page.view == View.CONFIRM_MAP) open(player, View.MAPS, page.maps, null);
            else if (page.view == View.MAPS) open(player, View.FORMAT);
            else if (page.view.adminOnly() && page.view != View.MANAGEMENT) manage(player);
            else open(player, View.GAME);
            return;
        }
        if (page.view == View.GAME) {
            switch (slot) {
                case CHOOSE_TEAM -> open(player, View.TEAMS);
                case 20 -> plugin.toggleChat(player);
                case PRIMARY -> {
                    if (game.phase() == PLAYING) plugin.compass().open(player);
                    else plugin.standby(player, game.participant(player.getUniqueId()).state() == WAITING);
                }
                case 24 -> player.openBook(page.inventory.getItem(24));
                case 30 -> plugin.history().show(player);
                case START -> start(player);
                case 32 -> plugin.cosmetics().open(player);
                case 34 -> plugin.cosmetics().spray(player);
                case 40 -> manage(player);
            }
            return;
        }
        if (page.view == View.MANAGEMENT) {
            switch (slot) {
                case 20 -> open(player, game.phase() == PLAYING ? View.TIME : View.FORMAT);
                case PRIMARY -> {
                    if (game.phase() == PLAYING) {
                        open(player, View.STOP_MATCH);
                    } else if (game.phase() == ENDED) {
                        plugin.skipCelebration();
                        plugin.announceCommon("已结束结算");
                    } else start(player);
                }
                case 24 -> plugin.administration().open(player);
                case 31 -> open(player, View.RATES);
            }
            return;
        }
        if (page.view == View.RATES && plugin.retro() && game.phase() != ENDED) {
            if (slot >= 9 && slot < 36 && slot % 9 >= 2) {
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
        if (page.view == View.TIME || page.view == View.CONFIRM_TIME) {
            if (game.phase() != PLAYING) return;
            Timeline timeline = game.timeline();
            boolean changed;
            if (page.view == View.CONFIRM_TIME) {
                if (slot != CONFIRM) return;
                changed = timeline.jump(page.jumpTarget);
            } else if (slot >= 10 && slot < 10 + Timeline.ENDS.size()) {
                int target = Timeline.ENDS.get(slot - 10);
                if (target >= 1200) {
                    confirmJump(player, target);
                    return;
                }
                changed = timeline.jump(target);
            } else if (slot == 31) {
                timeline.resetStage();
                changed = true;
            } else if (slot == 29 || slot == 33) {
                changed = timeline.setRemaining(Math.max(0, timeline.remaining() + (slot == 29 ? -10 : 10)));
            } else return;
            if (changed) {
                game.tick();
                int seconds = timeline.seconds();
                plugin.announce("本局时间已调整为 %d:%02d".formatted(seconds / 60, seconds % 60));
            } else Messages.tell(player, "不能退回上一阶段");
            return;
        }
        if (page.view == View.FORMAT) {
            var format = FORMATS.get(slot);
            if (format != null) {
                open(player, View.MAPS, plugin.rotation().page(format, 0), null);
            } else if (slot >= 46 && slot < 46 + MapRotation.Mode.values().length) {
                var mode = MapRotation.Mode.values()[slot - 46];
                if (mode != plugin.rotation().mode()) {
                    plugin.rotation().setMode(mode);
                    refreshWaiting();
                    plugin.announceCommon("本局选图：" + mode.label);
                }
                open(player, View.FORMAT);
            }
            return;
        }
        if (page.view == View.MAPS) {
            var maps = page.maps;
            if (slot == PREVIOUS || slot == NEXT) {
                int index = maps.index() + (slot == NEXT ? 1 : -1);
                open(player, View.MAPS, plugin.rotation().page(maps.format(), index), null);
            } else if (slot >= FIRST_MAP && slot < FIRST_MAP + maps.entries().size()) {
                open(player, View.CONFIRM_MAP, maps, maps.entries().get(slot - FIRST_MAP));
            }
            return;
        }
        if (page.view == View.CONFIRM_MAP && slot == PRIMARY) {
            plugin.select(player, page.maps.format(), page.selected);
            return;
        }
        if (page.view == View.TEAMS) {
            if (slot == AUTO_TEAM) {
                var member = game.participant(player.getUniqueId());
                if (member.state() != WAITING || member.team() != null) plugin.standby(player, false);
                return;
            }
            int teamIndex = TEAM_SLOTS.indexOf(slot);
            if (teamIndex < 0 || teamIndex >= plugin.map().bases().size()) return;
            var team = plugin.map().bases().get(teamIndex).team();
            String previous = game.participant(player.getUniqueId()).team();
            if (!team.equals(previous) && game.choose(player.getUniqueId(), team)) {
                plugin.renewChat(player.getUniqueId());
                equip(player);
                refreshWaiting();
                CaotaiCupCore.commonReply(player, "已选择" + label(team));
            }
        } else if (slot == CONFIRM && page.view == View.LEAVE_MATCH) {
            if (!route.canTravel(player)) return;
            plugin.withdraw(player, false);
            route.travel(player, true);
        } else if (slot == CONFIRM && page.view == View.STOP_MATCH && game.abort(BedWarsMatch.Reason.STOP)) {
            plugin.announceCommon("本局已中止，不计战绩");
        }
    }
}
