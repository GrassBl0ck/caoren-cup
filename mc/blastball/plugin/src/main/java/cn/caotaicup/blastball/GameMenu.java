package cn.caotaicup.blastball;

import cn.caotaicup.menu.MenuIcon;
import cn.caotaicup.core.CaotaiCupCore;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import net.kyori.adventure.text.Component;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.command.Command;
import org.bukkit.command.CommandSender;
import org.bukkit.command.ConsoleCommandSender;
import org.bukkit.command.TabExecutor;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.inventory.ClickType;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.inventory.ItemStack;
import org.bukkit.inventory.meta.BookMeta;

import static cn.caotaicup.blastball.BlastBallPlugin.*;
import static net.kyori.adventure.text.format.NamedTextColor.*;

final class GameMenu implements Listener, TabExecutor {
    private static final List<String> COMMANDS = List.of("ready", "practice", "join", "leave", "menu",
            "help", "status", "lobby", "chat", "admin", "start", "stop");
    private static final List<String> MANAGEMENT = List.of("admin", "start", "stop", "confirm-stop");
    private final BlastBallPlugin plugin;

    GameMenu(BlastBallPlugin plugin) {
        this.plugin = plugin;
    }

    private static final class Page implements InventoryHolder {
        final Inventory inventory;
        final String state;
        final Map<Integer, String> actions = new HashMap<>();

        Page(String title, String state) {
            this.state = state;
            inventory = Bukkit.createInventory(this, 54, Component.text(title));
        }

        void button(int slot, Material material, String label, String action) {
            inventory.setItem(slot, item(material, label));
            actions.put(slot, action);
        }

        @Override public Inventory getInventory() {
            return inventory;
        }
    }

    static ItemStack item(Material material, String text) {
        return MenuIcon.of(material, Component.text(text, YELLOW));
    }

    private static Component page(String title, String body) {
        return Component.text(title, DARK_RED).append(Component.text("\n\n" + body, BLACK));
    }

    private ItemStack guide() {
        var book = item(Material.WRITTEN_BOOK, "玩法说明");
        book.editMeta(BookMeta.class, meta -> {
            meta.author(Component.text("草台杯"));
            meta.title(Component.text("爆破球"));
            meta.pages(List.of(
                    page("怎么得分？", "看 TNT 上的倒计时。\n归零时，球在蓝色地面上方，红队得一分；在红色上方，蓝队得一分。\n\n正好在白线上，就按球刚离开的颜色算。"),
                    page("左键打球", "拿球拍靠近球，朝想打去的方向按左键。距离别超过四格。\n\n抬头能挑高球，低头能打平球。还可以借墙把球弹到对面。"),
                    page("蹲下蓄力", "按住潜行，看准星下方的蓄力条。\n\n约 0.9 秒蓄满，保持蹲下按左键，球飞得更快。\n\n超过 1.8 秒就没力了。松开再蹲。"),
                    page("右键挡球", "面对来球按右键。\n接下来 0.3 秒内，球靠近到约三格，就会自动往你面前弹回去。\n\n右键只能挡飞向你的球。用过要等 1.3 秒。"),
                    page("开球和练习", (plugin.route.arcadeEnabled() ? "比赛需要两到十二人，由管理员开局。" : "两人准备就能开局，最多十二人。")
                            + "六秒内把球打出白线，否则重新发球。\n\n只有你在时，可从玩家菜单开练习。你是红队，球会自动发向你。"),
                    page("怎么赢？", "先得五分就赢。十分钟到，分高的队赢。\n\n打平就加赛，下一分决胜。加赛连续三次没打出白线就算平局。\n\n球在同一边待久了，会自动往回弹。"),
                    page("离场", "按 Esc 打开游戏菜单，可以结束练习或回到大厅。\n\n想留下观战，可用 /blastball leave 退赛，本局不能再上场。")));
        });
        return book;
    }

    private boolean network(Player player) {
        return !Bukkit.getOnlineMode() || plugin.route.connected(player);
    }

    void open(Player player) {
        if (!plugin.visits.member(player) || plugin.route.switching()) return;
        var page = new Page("爆破球", plugin.menuState());
        page.button(49, Material.OAK_DOOR, "返回大厅", "lobby");
        if (plugin.game != null) {
            if (plugin.seat(player) != null) {
                if (plugin.game.practice) page.button(22, Material.TARGET, "结束练习，返回候场", "leave");
                else page.button(47, Material.OAK_SIGN, plugin.teamChat.contains(player.getUniqueId())
                        ? "团队聊天，点击切到全局聊天" : "全局聊天，点击切到团队聊天", "chat");
            }
            page.inventory.setItem(24, guide());
            page.actions.put(24, "help");
            if (manager(player)) page.button(51, Material.COMPARATOR, "管理菜单", "admin");
            player.openInventory(page.inventory);
            return;
        }
        waiting(page, player);
        page.inventory.setItem(24, guide());
        page.actions.put(24, "help");
        player.openInventory(page.inventory);
    }

    private void startButton(Page page, int slot) {
        int playing = plugin.ready.isEmpty() ? plugin.players.size() : plugin.ready.size();
        if (playing >= 2 && playing <= Match.MAX) {
            page.button(slot, Material.GOLDEN_SWORD, "开始对局（" + playing + " 人）", "start");
            return;
        }
        page.actions.remove(slot);
        String status = playing > Match.MAX ? "请先确定参赛名单" : plugin.ready.isEmpty()
                ? "再来 1 人就能对战" : "还差 1 人准备";
        var hint = item(Material.CLOCK, status);
        hint.editMeta(meta -> meta.lore(List.of(Component.text(playing > Match.MAX
                ? "请 2～12 名玩家准备，其余人观战" : "无人准备时，全员参赛", GRAY))));
        page.inventory.setItem(slot, hint);
    }

    private void waiting(Page page, Player player) {
        if (plugin.route.arcadeEnabled() && manager(player)) startButton(page, 31);
        var next = plugin.maps.option(plugin.maps.cursor());
        var map = item(Material.FILLED_MAP, "下一场：" + next.title());
        map.editMeta(meta -> meta.lore(List.of(Component.text(next.tip(), GRAY))));
        page.inventory.setItem(13, map);
        boolean ready = plugin.ready.contains(player.getUniqueId());
        var readyButton = item(ready ? Material.LIME_DYE : Material.LIGHT_GRAY_DYE,
                (ready ? "取消准备" : "准备") + "（" + plugin.ready.size() + "/" + plugin.players.size() + "）");
        readyButton.editMeta(meta -> meta.lore(List.of(
                Component.text(plugin.route.arcadeEnabled()
                        ? "有人准备时，只有已准备的玩家参赛。"
                        : "两人准备后倒计时，未准备的玩家观战。", GRAY),
                Component.text(plugin.route.arcadeEnabled()
                        ? "无人准备时，管理员开局会让全员参赛。"
                        : "参赛玩家随机分成红蓝两队。", GRAY))));
        page.inventory.setItem(22, readyButton);
        page.actions.put(22, "ready");
        if (plugin.players.size() == 1) {
            page.button(20, Material.TARGET, "单人练习", "practice");
        } else {
            page.actions.remove(20);
            page.inventory.clear(20);
        }
    }

    void refreshWaiting() {
        if (plugin.game != null) return;
        for (Player player : plugin.players.values()) {
            var holder = player.getOpenInventory().getTopInventory().getHolder();
            if (holder instanceof Page page && page.state.equals(plugin.menuState())) {
                if (page.actions.containsKey(24)) waiting(page, player);
                else if (page.actions.containsValue("map1")) startButton(page, 22);
            }
        }
    }

    void admin(Player player) {
        if (!manager(player) || !plugin.visits.member(player) || plugin.route.switching()) return;
        var page = new Page("管理菜单", plugin.menuState());
        if (plugin.game == null) {
            plugin.maps.display(page.inventory, page.actions, player.getUniqueId());
            startButton(page, 22);
        } else {
            page.button(22, Material.REDSTONE_BLOCK, "中止本局", "confirm-stop");
        }
        page.button(49, Material.ARROW, "返回", "menu");
        player.openInventory(page.inventory);
    }

    void back(Player player) {
        if (!plugin.visits.member(player) || plugin.route.switching()) return;
        if (plugin.seat(player) == null) exit(player);
        else confirm(player, false);
    }

    private void confirm(Player player, boolean stop) {
        String title = stop ? "中止后本局无效" : plugin.game.practice ? "结束练习并返回大厅？" : "离场后本局只能观战";
        var page = new Page(title, plugin.menuState());
        page.button(21, stop ? Material.REDSTONE_BLOCK : Material.OAK_DOOR,
                stop ? "确认中止" : "确认离场并返回大厅", stop ? "stop" : "exit");
        page.button(23, Material.ARROW, stop ? "返回" : "取消，留在本局", stop ? "admin" : "cancel");
        player.openInventory(page.inventory);
    }

    private void exit(Player player) {
        boolean proxy = network(player);
        if (proxy && !plugin.route.canTravel(player)) return;
        plugin.depart(player, true);
        if (proxy) plugin.route.travel(player, true);
        else {
            plugin.visits.restore(player);
            tell(player, "已离开球场，使用 /blastball join 重新进入");
        }
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player)) return;
        String action = page.actions.get(event.getRawSlot());
        if (action == null || (event.getClick() != ClickType.LEFT
                && !(action.equals("help") && event.getClick() == ClickType.RIGHT))) return;
        Bukkit.getScheduler().runTask(plugin, () -> plugin.safely(() -> {
            if (!player.isOnline() || !plugin.visits.member(player) || plugin.route.switching()
                    || player.getOpenInventory().getTopInventory() != page.inventory) return;
            player.closeInventory();
            if (!page.state.equals(plugin.menuState())) open(player);
            else if (action.startsWith("map")) {
                if (!manager(player) || plugin.game != null) return;
                plugin.maps.vote(player, action, true);
                refreshWaiting();
                admin(player);
            } else if (action.equals("ready")) {
                plugin.toggle(player);
                open(player);
            } else if (!action.equals("cancel")) dispatch(player, action);
        }));
    }

    private static boolean manager(CommandSender sender) {
        return sender instanceof ConsoleCommandSender || sender instanceof Player && sender.hasPermission(ADMIN);
    }

    private void dispatch(CommandSender sender, String action) {
        if (plugin.route.switching()) {
            CaotaiCupCore.commonReply(sender, "玩法正在切换，请稍候");
            return;
        }
        if (MANAGEMENT.contains(action) && !manager(sender)) {
            CaotaiCupCore.commonReply(sender, "没有比赛管理权限");
            return;
        }
        if (action.equals("start")) plugin.start(sender, false);
        else if (action.equals("stop")) plugin.stop(sender);
        else if (action.equals("status")) {
            Match match = plugin.game;
            if (match == null) CaotaiCupCore.commonReply(sender, "等待开局，已准备 " + plugin.ready.size() + " / 12");
            else tell(sender, "第 " + match.serves + " 球\n红队 " + match.red + " : " + match.blue + " 蓝队");
        } else if (sender instanceof Player player) {
            if (!plugin.visits.member(player)) {
                if (action.equals("join") || action.equals("menu")) plugin.visits.enter(player);
                else tell(player, "先使用 /blastball join 进入球场");
                return;
            }
            switch (action) {
                case "ready" -> plugin.toggle(player);
                case "practice" -> plugin.start(player, true);
                case "menu", "join" -> open(player);
                case "admin" -> admin(player);
                case "chat" -> plugin.toggleChat(player);
                case "confirm-stop" -> confirm(player, true);
                case "lobby" -> back(player);
                case "exit" -> exit(player);
                case "leave" -> {
                    if (plugin.seat(player) == null) exit(player);
                    else if (plugin.game.practice) plugin.depart(player, true);
                    else {
                        var page = new Page("退赛后本局只能观战", plugin.menuState());
                        page.button(21, Material.BARRIER, "确认退赛，前往看台", "withdraw");
                        page.button(23, Material.ARROW, "取消，留在本局", "cancel");
                        player.openInventory(page.inventory);
                    }
                }
                case "withdraw" -> plugin.depart(player, true);
                default -> player.openBook(guide());
            }
        } else tell(sender, "用法：blastball start | stop | status");
    }

    @Override public boolean onCommand(CommandSender sender, Command command, String label, String[] args) {
        String action = args.length == 0 ? "menu" : args[0].toLowerCase(Locale.ROOT);
        if (args.length > 1 || !COMMANDS.contains(action)) {
            CaotaiCupCore.commonReply(sender, "请用 /blastball help 查看玩法说明");
            return true;
        }
        plugin.safely(() -> dispatch(sender, action));
        return true;
    }

    @Override public List<String> onTabComplete(CommandSender sender, Command command, String label, String[] args) {
        if (args.length != 1) return List.of();
        String prefix = args[0].toLowerCase(Locale.ROOT);
        return COMMANDS.stream().filter(s -> s.startsWith(prefix))
                .filter(s -> manager(sender) || !MANAGEMENT.contains(s)).toList();
    }
}
