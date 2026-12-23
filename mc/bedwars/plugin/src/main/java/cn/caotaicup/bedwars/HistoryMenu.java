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
        final Inventory inventory = Bukkit.createInventory(this, 54, Component.text("起床战争 · 战绩"));
        final int offset;
        final int rank;

        Page(int offset, int rank) {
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

    void show(Player player) { load(player, 0, -1); }

    private void load(Player player, int offset, int rank) {
        Page page = new Page(offset, rank);
        page.icon(22, Material.CLOCK, "正在读取战绩");
        player.openInventory(page.inventory);
        UUID id = player.getUniqueId();
        CompletableFuture.supplyAsync(() -> {
            try {
                return new Data(history.totals(id), history.recent(id),
                        rank < 0 ? List.of() : history.best(MatchHistory.Ranking.values()[rank]));
            } catch (SQLException error) {
                throw new CompletionException(error);
            }
        }, io).whenComplete((data, error) -> {
            if (!plugin.isEnabled()) return;
            Bukkit.getScheduler().runTask(plugin, () -> {
                if (!player.isOnline() || player.getOpenInventory().getTopInventory() != page.inventory) return;
                if (error != null) {
                    plugin.getLogger().log(Level.SEVERE, "[草台杯] 读取战绩失败", error);
                    player.closeInventory();
                    Messages.tell(player, "战绩暂时无法读取");
                } else render(page, data);
            });
        });
    }

    private void render(Page page, Data data) {
        page.inventory.clear();
        var stats = data.totals;
        page.icon(4, Material.BOOK, "累计战绩 · 最近 50 局",
                stats.wins() + " 胜 · " + stats.losses() + " 负 · " + stats.draws() + " 平",
                "击杀 " + stats.kills() + " · 最终击杀 " + stats.finals() + " · 拆床 " + stats.beds(),
                "死亡 " + stats.deaths() + " · 最终死亡 " + stats.finalDeaths() + " · 虚空 " + stats.voids(),
                "资源 " + stats.loot() + " · 放置 " + stats.placed() + " · 挖掘 " + stats.mined(),
                "火球 " + stats.fireballs() + " · TNT " + stats.tnt() + " · 无床 " + stats.bedless() + " 秒");
        if (page.rank < 0) {
            if (data.recent.isEmpty()) page.icon(22, Material.PAPER, "还没有完成的比赛");
            for (int i = page.offset; i < Math.min(page.offset + 36, data.recent.size()); i++) {
                var game = data.recent.get(i);
                String outcome = switch (game.outcome()) {
                    case WIN -> "胜";
                    case LOSS -> "负";
                    case DRAW -> "平";
                    case REMOVED -> "移出 · 不计胜负";
                };
                page.icon(9 + i - page.offset, Material.FILLED_MAP, game.map() + " · " + outcome,
                        TIME.format(Instant.ofEpochMilli(game.ended())),
                        "击杀 " + game.kills() + " · 最终击杀 " + game.finals() + " · 拆床 " + game.beds());
            }
            if (page.offset > 0) page.icon(45, Material.ARROW, "上一页");
            if (page.offset + 36 < data.recent.size()) page.icon(53, Material.ARROW, "下一页");
            page.icon(49, Material.GOLD_INGOT, "排行榜");
        } else {
            var ranking = MatchHistory.Ranking.values()[page.rank];
            for (int i = 0; i < data.leaders.size(); i++) {
                var row = data.leaders.get(i);
                page.icon(10 + i / 5 * 9 + i % 5, Material.NAME_TAG,
                        (i + 1) + " · " + row.name(), ranking.label + "： " + row.value());
            }
            page.icon(45, Material.ARROW, "上一榜");
            page.icon(49, Material.GOLD_INGOT, ranking.label + "榜 · 返回战绩");
            page.icon(53, Material.ARROW, "下一榜");
        }
    }

    @EventHandler public void clicked(InventoryClickEvent event) {
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player) || event.getCurrentItem() == null) return;
        int slot = event.getRawSlot();
        if (slot != 45 && slot != 49 && slot != 53) return;
        Bukkit.getScheduler().runTask(plugin, () -> {
            if (!player.isOnline() || player.getOpenInventory().getTopInventory() != page.inventory) return;
            int direction = slot == 45 ? -1 : 1;
            if (slot == 49) load(player, 0, page.rank < 0 ? 0 : -1);
            else if (page.rank < 0) load(player, Math.max(0, page.offset + 36 * direction), -1);
            else load(player, 0, Math.floorMod(page.rank + direction, MatchHistory.Ranking.values().length));
        });
    }
}
