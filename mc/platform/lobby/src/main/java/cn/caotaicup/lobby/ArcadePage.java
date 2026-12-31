package cn.caotaicup.lobby;

import cn.caotaicup.menu.MenuIcon;
import static net.kyori.adventure.text.format.NamedTextColor.*;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.menu.ArcadeCatalog.Game;
import cn.caotaicup.menu.ArcadeActivity;
import cn.caotaicup.menu.CaotaiCupMenu;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.function.Consumer;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import net.kyori.adventure.text.format.TextDecoration;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.entity.Player;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;

/** A page belongs to one visitor. Never trust the item or a name sent back by the client. */
final class ArcadePage implements InventoryHolder {
    private final Inventory inventory;
    private final Map<Integer, Runnable> left = new HashMap<>();
    private final Map<Integer, Runnable> right = new HashMap<>();

    ArcadePage(String title) {
        inventory = Bukkit.createInventory(this, 54, Component.text(title));
    }

    @Override public Inventory getInventory() { return inventory; }

    Runnable action(int slot, boolean rightClick) {
        return (rightClick ? right : left).get(slot);
    }

    private static Component line(String text, NamedTextColor color) {
        return Component.text(text, color).decoration(TextDecoration.ITALIC, false);
    }

    void button(int slot, Material type, String title, Runnable click, Component... lines) {
        var item = MenuIcon.of(type, line(title, AQUA));
        item.lore(List.of(lines));
        inventory.setItem(slot, item);
        left.put(slot, click);
    }

    void categories(Player player, ArcadeHalls halls, Consumer<ArcadeCategory> open, List<Game> available,
                    Map<String, ArcadeActivity> activity) {
        for (var category : ArcadeCategory.values()) {
            Material icon = switch (category) {
                case ORIGINAL -> Material.NETHER_STAR;
                case TEAM -> Material.SHIELD;
                case ARENA -> Material.IRON_SWORD;
                case RACE -> Material.FEATHER;
                case PARTY -> Material.FIREWORK_ROCKET;
                case MYSTERY -> Material.SPYGLASS;
                case SURVIVAL -> Material.CAMPFIRE;
                case MIND -> Material.WRITABLE_BOOK;
            };
            var options = available.stream()
                    .filter(game -> category.includes(game.category(), game.original())).toList();
            var lines = new ArrayList<Component>();
            lines.add(line(category.hint, WHITE));
            var occupied = options.stream().filter(g -> activity.containsKey(g.key())).toList();
            if (!occupied.isEmpty()) {
                for (Game game : occupied.stream().limit(3).toList()) {
                    var room = activity.get(game.key());
                    lines.add(line(game.name() + "  " + room.people() + (room.playing() ? " 人在场" : " 人候场"), GREEN));
                }
                if (occupied.size() > 3) lines.add(line("另有 " + (occupied.size() - 3) + " 款游戏有人", GRAY));
            } else if (!options.isEmpty()) {
                String what = options.size() == 1 ? options.getFirst().name() : options.size() + " 款游戏";
                lines.add(line("可直接进入：" + what, GREEN));
            }
            lines.add(line("左键选游戏", GREEN));
            if (halls.configured(category)) {
                lines.add(line("右键前往主题厅", YELLOW));
                right.put(category.slot, () -> halls.visit(player, category));
            }
            button(category.slot, icon, category.title, () -> open.accept(category), lines.toArray(Component[]::new));
            if (!occupied.isEmpty() || activity.isEmpty() && !options.isEmpty()) {
                var item = inventory.getItem(category.slot);
                item.editMeta(meta -> meta.setEnchantmentGlintOverride(true));
                inventory.setItem(category.slot, item);
            }
        }
    }

    void challenge(int slot, Material icon, String title, Runnable visit, String hint, String best) {
        button(slot, icon, title, visit, line(hint, WHITE), line(best, GREEN));
    }

    void games(Player player, ArcadeCategory category, List<Game> games, CaotaiCupMenu menu, boolean ready, Runnable refresh) {
        // Capture the round now, before the player has a chance to act on a stale warning.
        var select = menu.arcadeSelection();
        var activity = menu.activity();
        String label = menu.currentGame();
        boolean manager = player.hasPermission("caotaicup.manage.match");
        int index = 0;
        for (Game game : games) {
            if (!category.includes(game.category(), game.original()) || !menu.supports(game.backend())) continue;
            boolean current = label.equals(menu.games().get(game.backend()));
            int slot = ArcadeCategory.gameSlot(index++);
            var room = current ? activity.get(game.key()) : null;
            var countColor = ArcadePlayers.soloAvailable(game.key()) ? AQUA : RED;
            var title = line(game.name(), current ? GREEN : manager ? AQUA : GRAY)
                    .append(line(ArcadePlayers.title(game.key(), ""), countColor));
            var item = MenuIcon.of(Material.valueOf(game.icon()), title);
            item.editMeta(meta -> {
                var lore = new ArrayList<Component>();
                if (current && (room != null || activity.isEmpty())) {
                    meta.setEnchantmentGlintOverride(true);
                }
                lore.add(line(game.goal(), WHITE));
                if (category == ArcadeCategory.ORIGINAL) {
                    lore.add(line("所属分类：" + ArcadeCategory.primary(game.category()).title, GRAY));
                } else if (game.original()) {
                    lore.add(line(ArcadeCategory.ORIGINAL.title, GOLD));
                }
                String detail = ArcadePlayers.detail(game.key());
                if (!detail.isEmpty()) lore.add(line(detail, GRAY));
                if (current) {
                    String enter = game.quickplay() == 0 ? "当前玩法，点击进入" : "点击进入候场";
                    if (room != null) {
                        enter = room.people() + (room.playing() ? " 人在场，点击前往" : " 人候场，点击加入");
                    }
                    if (game.quickplay() != 0 && !manager && (room == null || !room.playing())) {
                        lore.add(line("开局需要管理员在场", GRAY));
                    }
                    lore.add(line(ready ? enter : "点击启动并进入", GREEN));
                } else if (manager) {
                    if (ready) {
                        lore.add(line("切换会中止正在进行的对局，不计战绩", YELLOW));
                        lore.add(line("原玩法的玩家会一起切换", YELLOW));
                    }
                    lore.add(line(ready ? "点击切换并进入" : "点击启动并进入", GREEN));
                } else {
                    lore.add(line("请管理员切换到此玩法", GRAY));
                }
                meta.lore(lore);
            });
            inventory.setItem(slot, item);
            // A locked game is a preview, not a button that kicks the visitor out of the menu.
            if (!current && !manager) continue;
            left.put(slot, () -> {
                if (!label.equals(menu.currentGame())) {
                    refresh.run();
                } else if (!current && !player.hasPermission("caotaicup.manage.match")) {
                    CaotaiCupCore.commonReply(player, "请管理员切换到" + game.name() + "。");
                } else {
                    select.accept(player, game);
                }
            });
        }
        if (index == 0) inventory.setItem(22, MenuIcon.of(Material.CLOCK, line("这个分类暂时没有开放的游戏", GRAY)));
    }
}
