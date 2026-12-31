package cn.caotaicup.bedwars;

import java.sql.SQLException;
import java.time.Instant;
import java.time.ZoneId;
import java.time.format.DateTimeFormatter;
import java.util.List;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CompletionException;
import java.util.concurrent.Executors;
import java.util.logging.Level;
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

final class HistoryMenu implements Listener, AutoCloseable {
    private record Data(MatchHistory.Summary totals, List<MatchHistory.Recent> recent, List<MatchHistory.Leader> leaders) {}
    private static final DateTimeFormatter TIME = DateTimeFormatter.ofPattern("MM-dd HH:mm").withZone(ZoneId.systemDefault());
    private final BedWarsPlugin plugin;
    private final MatchHistory history;
    private final java.util.concurrent.ExecutorService io = Executors.newSingleThreadExecutor();
    private CompletableFuture<Void> lastSave = CompletableFuture.completedFuture(null);

    HistoryMenu(BedWarsPlugin plugin) throws SQLException {
        this.plugin = plugin;
        history = new MatchHistory(plugin.getDataFolder().toPath().resolve("history.db"));
        Bukkit.getPluginManager().registerEvents(this, plugin);
    }

    void settle(MatchHistory.Game game) {
        if (game == null) return;
        lastSave = CompletableFuture.runAsync(() -> {
            try {
                history.record(game);
            } catch (SQLException error) {
                throw new CompletionException(error);
            }
        }, io);
    }

    boolean saved() {
        if (!lastSave.isDone()) return false;
        lastSave.join();
        return true;
    }

    @Override public void close() {
        io.close();
        if (lastSave.isCompletedExceptionally()) {
            lastSave.exceptionally(error -> {
                plugin.getLogger().log(Level.SEVERE, "[草台杯] 战绩未能写入", error);
                return null;
            });
        }
    }

    private static final class Page implements InventoryHolder {
        final Inventory inventory;
        final MatchHistory.Scope scope;
        final int offset;
        final int rank;
        boolean retry;

        Page(MatchHistory.Scope scope, int offset, int rank) {
            this.scope = scope;
            this.inventory = Bukkit.createInventory(this, 54, Component.text("战绩与排行：" + scope.label));
            this.offset = offset;
            this.rank = rank;
        }
        @Override public Inventory getInventory() { return inventory; }

        void icon(int slot, Material material, String title, String... details) {
            var item = new ItemStack(material);
            item.editMeta(meta -> {
                meta.itemName(Component.text(title, NamedTextColor.AQUA));
                meta.lore(Messages.lore(java.util.Arrays.stream(details)
                        .map(s -> Component.text(s, NamedTextColor.GRAY)).toArray(Component[]::new)));
            });
            inventory.setItem(slot, item);
        }
    }

    void show(Player player) { load(player, MatchHistory.Scope.ALL, 0, -1); }

    private void load(Player player, MatchHistory.Scope scope, int offset, int rank) {
        Page page = new Page(scope, offset, rank);
        page.icon(22, Material.CLOCK, "正在读取战绩");
        page.icon(49, Material.ARROW, "返回玩家菜单");
        player.openInventory(page.inventory);
        UUID id = player.getUniqueId();
        CompletableFuture.supplyAsync(() -> {
            try {
                return new Data(history.totals(id, scope), history.recent(id, scope),
                        rank < 0 ? List.of() : history.best(MatchHistory.Ranking.values()[rank], scope));
            } catch (SQLException error) {
                throw new CompletionException(error);
            }
        }, io).whenComplete((data, error) -> {
            if (!plugin.isEnabled()) return;
            Bukkit.getScheduler().runTask(plugin, () -> {
                if (!player.isOnline() || player.getOpenInventory().getTopInventory() != page.inventory) return;
                if (error != null) {
                    plugin.getLogger().log(Level.SEVERE, "[草台杯] 读取战绩失败", error);
                    page.retry = true;
                    page.icon(22, Material.CLOCK, "战绩读取失败，点击重试");
                } else render(page, data);
            });
        });
    }

    private void render(Page page, Data data) {
        page.inventory.clear();
        for (var scope : MatchHistory.Scope.values()) {
            var material = switch (scope) {
                case ALL -> Material.NETHER_STAR;
                case CLASSIC -> Material.RED_BED;
                case RETRO -> Material.CLOCK;
            };
            page.icon(scope.ordinal(), material, scope.label + (scope == page.scope ? "（当前）" : ""),
                    scope == MatchHistory.Scope.ALL ? "包括未记录模式的历史对局" : "仅统计已记录该模式的对局");
        }
        page.icon(49, Material.ARROW, "返回玩家菜单");
        var stats = data.totals;
        page.icon(4, Material.BOOK, "累计战绩",
                stats.wins() + " 胜  " + stats.losses() + " 负  " + stats.draws() + " 平",
                "击杀 " + stats.kills() + "  最终击杀 " + stats.finals() + "  拆床 " + stats.beds(),
                "死亡 " + stats.deaths() + "  最终死亡 " + stats.finalDeaths() + "  虚空 " + stats.voids(),
                "资源 " + stats.loot() + "  放置 " + stats.placed() + "  挖掘 " + stats.mined(),
                "火球 " + stats.fireballs() + "  TNT " + stats.tnt() + "  无床 " + stats.bedless() + " 秒");
        if (page.rank < 0) {
            if (data.recent.isEmpty()) page.icon(22, Material.PAPER, "还没有完成的比赛");
            for (int i = page.offset; i < Math.min(page.offset + 36, data.recent.size()); i++) {
                var game = data.recent.get(i);
                String outcome = switch (game.outcome()) {
                    case WIN -> "胜";
                    case LOSS -> "负";
                    case DRAW -> "平";
                    case REMOVED -> "移出，不计胜负";
                };
                page.icon(9 + i - page.offset, Material.FILLED_MAP, game.mapLabel() + "（" + outcome + "）",
                        TIME.format(Instant.ofEpochMilli(game.ended())),
                        "击杀 " + game.kills() + "  最终击杀 " + game.finals() + "  拆床 " + game.beds());
            }
            if (page.offset > 0) page.icon(45, Material.ARROW, "上一页");
            if (page.offset + 36 < data.recent.size()) page.icon(53, Material.ARROW, "下一页");
            page.icon(47, Material.GOLD_INGOT, "查看排行榜");
        } else {
            var ranking = MatchHistory.Ranking.values()[page.rank];
            if (data.leaders.isEmpty()) page.icon(22, Material.PAPER, "暂无上榜玩家");
            for (int i = 0; i < data.leaders.size(); i++) {
                var row = data.leaders.get(i);
                page.icon(10 + i / 5 * 9 + i % 5, Material.NAME_TAG,
                        (i + 1) + ". " + row.name(), ranking.label + "： " + row.value());
            }
            page.icon(45, Material.ARROW, "上一榜");
            page.icon(47, Material.BOOK, ranking.label + "榜（返回最近战绩）");
            page.icon(53, Material.ARROW, "下一榜");
        }
    }

    @EventHandler public void clicked(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player) || event.getCurrentItem() == null) return;
        int slot = event.getRawSlot();
        boolean filter = slot >= 0 && slot < MatchHistory.Scope.values().length;
        boolean retry = page.retry && slot == 22;
        if (!filter && !retry && slot != 45 && slot != 47 && slot != 49 && slot != 53) return;
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (!player.isOnline() || player.getOpenInventory().getTopInventory() != page.inventory) return;
            int direction = slot == 45 ? -1 : 1;
            if (slot == 49) plugin.menu().show(player);
            else if (retry) load(player, page.scope, page.offset, page.rank);
            else if (filter) load(player, MatchHistory.Scope.values()[slot], 0, page.rank);
            else if (slot == 47) load(player, page.scope, page.offset, page.rank < 0 ? 0 : -1);
            else if (page.rank < 0) load(player, page.scope, Math.max(0, page.offset + 36 * direction), -1);
            else load(player, page.scope, page.offset, Math.floorMod(page.rank + direction, MatchHistory.Ranking.values().length));
        });
    }
}
