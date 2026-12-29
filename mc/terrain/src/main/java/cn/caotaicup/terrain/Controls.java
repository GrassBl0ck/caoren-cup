package cn.caotaicup.terrain;

import cn.caotaicup.menu.MenuIcon;
import io.papermc.paper.event.player.PrePlayerAttackEntityEvent;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import net.kyori.adventure.inventory.Book;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.Color;
import org.bukkit.Material;
import org.bukkit.block.Block;
import org.bukkit.block.BlockFace;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.block.BlockBreakEvent;
import org.bukkit.event.block.BlockPlaceEvent;
import org.bukkit.event.entity.EntityDamageEvent;
import org.bukkit.event.entity.EntityPickupItemEvent;
import org.bukkit.event.entity.FoodLevelChangeEvent;
import org.bukkit.event.entity.PlayerDeathEvent;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.event.player.PlayerDropItemEvent;
import org.bukkit.event.player.PlayerInteractEntityEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.player.PlayerMoveEvent;
import org.bukkit.event.player.PlayerRespawnEvent;
import org.bukkit.event.player.PlayerSwapHandItemsEvent;
import org.bukkit.event.player.PlayerTeleportEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.inventory.ItemStack;
import org.bukkit.inventory.meta.LeatherArmorMeta;

import static cn.caotaicup.terrain.TerrainPlugin.PERMISSION;
import static org.bukkit.Material.*;

final class Controls implements Listener {
    private final TerrainPlugin game;
    private final Map<Player, Integer> lastReady = new HashMap<>();

    void forget(Player player) { lastReady.remove(player); }
    Controls(TerrainPlugin game) { this.game = game; }

    private static ItemStack icon(Material material, String label, String... lines) {
        var stack = MenuIcon.of(material, Component.text(label, NamedTextColor.GOLD));
        if (lines.length > 0) {
            stack.lore(List.of(lines).stream().map(line -> Component.text(line, NamedTextColor.WHITE)).toList());
        }
        return stack;
    }

    private static final class Page implements InventoryHolder {
        final Map<Integer, String> buttons = new HashMap<>();
        final Inventory inventory;
        final String state;
        final boolean admin;
        Page(String state, boolean admin) {
            this.state = state;
            this.admin = admin;
            inventory = Bukkit.createInventory(this, 54, Component.text(admin ? "地形武器管理" : "地形武器"));
        }
        @Override public Inventory getInventory() { return inventory; }
        void button(int slot, String action, ItemStack stack) {
            inventory.setItem(slot, stack);
            buttons.put(slot, action);
        }
    }

    void equipWaiting(Player player) {
        var inventory = player.getInventory();
        inventory.setItem(6, player.hasPermission(PERMISSION) ? icon(COMPARATOR, "右键管理对局") : null);
        readyItem(player);
        inventory.setItem(8, icon(COMPASS, "右键打开玩家菜单"));
        inventory.setHeldItemSlot(8);
    }

    void readyItem(Player player) {
        boolean prepared = game.ready.contains(player.getUniqueId());
        player.getInventory().setItem(7, icon(prepared ? LIME_DYE : LIGHT_GRAY_DYE,
                prepared ? "已准备，右键取消" : "未准备，右键准备"));
    }

    void equipGun(Player player, boolean red) {
        var inv = player.getInventory();
        inv.setItem(0, icon(BLAZE_ROD, "地形枪", "左键拆地，右键搭桥", "蹲下开重炮或立墙",
                "右键自救，对准下坠队友右键接人"));
        materials(player, game.tools.kit(player), red);
        var chest = new ItemStack(LEATHER_CHESTPLATE);
        chest.editMeta(LeatherArmorMeta.class, meta -> meta.setColor(red ? Color.RED : Color.BLUE));
        inv.setChestplate(chest);
        inv.setHeldItemSlot(0);
    }

    static void materials(Player player, Kit kit, boolean red) {
        var inventory = player.getInventory();
        if (kit.stock == 0) {
            inventory.setItem(1, null);
            if (inventory.getHeldItemSlot() == 1) inventory.setHeldItemSlot(0);
            return;
        }
        var stack = icon(red ? RED_STAINED_GLASS : BLUE_STAINED_GLASS, "建材",
                "右键放一格，跳起来往脚下搭", "用地形枪拆地可以补充建材");
        stack.setAmount(kit.stock);
        inventory.setItem(1, stack);
    }

    void open(Player player) {
        if (!game.member(player) || game.route.switching()) return;
        var page = new Page(game.checkpoint(), false);
        page.button(49, "back", icon(OAK_DOOR, "返回大厅"));
        if (game.match != null) {
            page.button(24, "help", icon(WRITTEN_BOOK, "玩法说明"));
            if (game.match.training && game.match.eligible(player.getUniqueId())) {
                page.button(22, "leave", icon(TARGET, "结束练习，返回候场"));
            }
            if (player.hasPermission(PERMISSION)) page.button(51, "admin", icon(COMPARATOR, "管理菜单"));
            player.openInventory(page.inventory);
            return;
        }
        waiting(player, page);
        player.openInventory(page.inventory);
    }

    private void waiting(Player player, Page page) {
        boolean ready = game.ready.contains(player.getUniqueId());
        var next = game.maps.option(game.maps.cursor());
        page.inventory.setItem(13, icon(FILLED_MAP, "下一场：" + next.title(), next.tip()));
        page.button(22, "ready", icon(ready ? LIME_DYE : LIGHT_GRAY_DYE,
                (ready ? "取消准备" : "准备") + "（" + game.ready.size() + "/" + game.members.size() + "）",
                game.route.arcadeEnabled() ? "管理员开局时，全员随机分为两队。" : "全员准备后随机分成两队。"));
        page.buttons.remove(20);
        page.inventory.clear(20);
        if (game.members.size() == 1) {
            page.button(20, "practice", icon(TARGET, "单人练习", "100 秒内试着打碎 12 个标靶"));
        }
        if (game.route.arcadeEnabled() && player.hasPermission(PERMISSION)) {
            startButton(page, 31);
        }
        page.button(24, "help", icon(WRITTEN_BOOK, "玩法说明"));
    }

    private void startButton(Page page, int slot) {
        int count = game.members.size();
        if (count < 2 || count > 12) {
            page.buttons.remove(slot);
            page.inventory.setItem(slot, icon(CLOCK, count < 2 ? "再来 1 人就能对战" : "最多 12 人参赛"));
        } else {
            page.button(slot, "start", icon(GOLDEN_SWORD, "开始对局", "2～12 人，无需全员准备"));
        }
    }

    void refreshPlayers() {
        for (Player player : game.members.values()) {
            if (game.match == null && player.getOpenInventory().getTopInventory().getHolder() instanceof Page page) {
                if (page.admin && page.buttons.containsValue("map1")) startButton(page, 22);
                else if (page.buttons.containsKey(24)) waiting(player, page);
            }
        }
    }

    void confirmExit(Player player) {
        var page = new Page(game.checkpoint(), false);
        page.button(21, "exit", icon(OAK_DOOR, "确认退赛并返回大厅", "本局不能再参赛。"));
        page.button(23, "cancel", icon(ARROW, "取消，留在本局"));
        player.openInventory(page.inventory);
    }

    void admin(Player player) {
        if (!game.member(player) || game.route.switching() || !player.hasPermission(PERMISSION)) return;
        var page = new Page(game.checkpoint(), true);
        if (game.match == null) {
            game.maps.display(page.inventory, page.buttons, player.getUniqueId());
            startButton(page, 22);
        } else {
            page.button(22, "confirm-stop", icon(REDSTONE_BLOCK, "中止本局"));
        }
        page.button(49, "menu", icon(ARROW, "返回"));
        player.openInventory(page.inventory);
    }

    void confirmStop(Player player) {
        var page = new Page(game.checkpoint(), true);
        page.button(21, "stop", icon(REDSTONE_BLOCK, "确认中止，全员返回候场"));
        page.button(23, "admin", icon(ARROW, "取消，返回管理菜单"));
        player.openInventory(page.inventory);
    }

    void confirmWithdraw(Player player) {
        var page = new Page(game.checkpoint(), false);
        page.button(21, "withdraw", icon(BARRIER, "确认退赛，本局只能观战"));
        page.button(23, "cancel", icon(ARROW, "取消，留在本局"));
        player.openInventory(page.inventory);
    }

    private static void guide(Player player) {
        player.openBook(Book.book(Component.text("地形武器"), Component.text("草台杯"), List.of(
                Component.text("怎么赢\n\n打掉对手脚下的地板，让他们掉出最底层。\n\n一队全掉下去，另一队就赢这一轮。100 秒到时，留下的人多的一队赢。\n\n先赢三轮就获胜。"),
                Component.text("拆地和搭桥\n\n拿地形枪，左键拆地收集建材，右键往前搭桥。抬头搭楼梯。\n\n蹲下左键打重炮，右键立墙。重炮用三发子弹，子弹会自动补充。"),
                Component.text("怎么爬上去\n\n拿着建材右键放一格。跳起来往脚下搭，就能一格一格往上爬。\n\n掉下去时右键自救。拿地形枪瞄准下坠的队友，右键接住他。每次救援用三份建材。"),
                Component.text("练习打靶\n\n100 秒内打碎 12 个红白标靶。先找上层的靶，地板塌了，靶也会掉下去。\n\n按 Esc 打开游戏菜单，点靶子可以提前结束练习。"),
                Component.text("避开橙色地板\n\n地板变橙色后，五秒就会塌。往中间走，最后只有最底层中间一小块能站。\n\n同时全员掉落或超时人数相同，这轮打平。累计三次平局，整场就算平手。"))));
    }

    @EventHandler public void click(InventoryClickEvent event) {
        if (!(event.getWhoClicked() instanceof Player player) || !game.member(player)) return;
        event.setCancelled(true);
        if (!(event.getView().getTopInventory().getHolder() instanceof Page page)) return;
        var action = page.buttons.get(event.getRawSlot());
        if (action == null) return;
        if (event.getClick() != org.bukkit.event.inventory.ClickType.LEFT
                && !(action.equals("help") && event.getClick() == org.bukkit.event.inventory.ClickType.RIGHT)) return;
        Bukkit.getScheduler().runTask(game, () -> {
            if (!game.member(player) || game.route.switching()
                    || player.getOpenInventory().getTopInventory() != page.inventory) return;
            player.closeInventory();
            if (page.admin && !player.hasPermission(PERMISSION)) return;
            // Navigation should still work if the next round began while the menu was open.
            boolean navigation = switch (action) {
                case "admin", "menu", "back", "help", "cancel" -> true;
                default -> false;
            };
            if (!navigation && !Objects.equals(game.checkpoint(), page.state)) {
                if (page.admin) admin(player);
                else open(player);
                return;
            }
            switch (action) {
                case "map1", "map2", "map3" -> {
                    if (!page.admin) return;
                    game.maps.vote(player, action, game.match == null);
                    refreshPlayers();
                    admin(player);
                }
                case "help" -> guide(player);
                case "exit" -> game.exit(player);
                case "confirm-stop" -> confirmStop(player);
                case "withdraw" -> game.withdraw(player);
                case "cancel" -> { }
                case "ready" -> {
                    game.run(player, action);
                    if (game.match == null) open(player);
                }
                default -> game.run(player, action);
            }
        });
    }

    @EventHandler public void interact(PlayerInteractEvent event) {
        var player = event.getPlayer();
        if (!game.member(player)) return;
        event.setCancelled(true);
        if (event.getHand() != EquipmentSlot.HAND) return;
        if (event.getAction().isRightClick()) {
            rightClick(player, event.getClickedBlock(), event.getBlockFace());
        } else if (event.getAction().isLeftClick() && player.getInventory().getHeldItemSlot() == 0 && game.combat(player)) {
            game.tools.fire(player);
        }
    }

    @EventHandler public void onTarget(PlayerInteractEntityEvent event) {
        var player = event.getPlayer();
        if (!game.member(player)) return;
        event.setCancelled(true);
        if (event.getHand() == EquipmentSlot.HAND) rightClick(player, null, null);
    }

    private void rightClick(Player player, Block block, BlockFace face) {
        int slot = player.getInventory().getHeldItemSlot();
        if (game.match != null) {
            if ((slot == 0 || slot == 1) && game.combat(player)) game.tools.use(player, slot == 1, block, face);
            return;
        }
        if (slot == 8) open(player);
        else if (slot == 6) admin(player);
        else if (slot == 7) {
            int now = Bukkit.getCurrentTick();
            Integer previous = lastReady.get(player);
            if (previous != null && now - previous < 10) return;
            lastReady.put(player, now);
            game.run(player, "ready");
        }
    }

    @EventHandler public void damage(EntityDamageEvent event) {
        if (event.getEntity() instanceof Player victim && game.member(victim)) event.setCancelled(true);
    }

    @EventHandler public void attack(PrePlayerAttackEntityEvent event) {
        Player player = event.getPlayer();
        if (!game.member(player)) return;
        event.setCancelled(true);
        if (game.combat(player) && player.getInventory().getHeldItemSlot() == 0) game.tools.fire(player);
    }

    @EventHandler public void move(PlayerMoveEvent event) {
        if (game.match == null || !game.match.alive.contains(event.getPlayer().getUniqueId())) return;
        if (game.match.state != Match.State.LIVE || game.match.missing > 0) {
            if (event.hasChangedPosition()) event.setCancelled(true);
        }
    }

    @EventHandler public void teleport(PlayerTeleportEvent event) {
        if (game.member(event.getPlayer()) && event.getTo().getWorld() != game.arena.world) event.setCancelled(true);
    }

    @EventHandler public void death(PlayerDeathEvent event) {
        if (!game.member(event.getPlayer())) return;
        event.getDrops().clear();
        event.setKeepInventory(true);
        event.setDroppedExp(0);
        game.eliminate(event.getPlayer());
    }

    @EventHandler public void respawn(PlayerRespawnEvent event) {
        Player player = event.getPlayer();
        if (!game.member(player)) return;
        event.setRespawnLocation(game.arena.waiting());
        Bukkit.getScheduler().runTask(game, () -> {
            if (!game.member(player)) return;
            if (game.match == null) game.waiting(player);
            else if (!game.match.alive.contains(player.getUniqueId())) game.watch(player);
        });
    }

    @EventHandler public void drop(PlayerDropItemEvent event) {
        if (game.member(event.getPlayer())) event.setCancelled(true);
    }
    @EventHandler public void swap(PlayerSwapHandItemsEvent event) {
        if (game.member(event.getPlayer())) event.setCancelled(true);
    }
    @EventHandler public void breakBlock(BlockBreakEvent event) {
        if (game.member(event.getPlayer())) event.setCancelled(true);
    }
    @EventHandler public void place(BlockPlaceEvent event) {
        if (game.member(event.getPlayer())) event.setCancelled(true);
    }
    @EventHandler public void drag(InventoryDragEvent event) {
        if (event.getWhoClicked() instanceof Player p && game.member(p)) event.setCancelled(true);
    }
    @EventHandler public void food(FoodLevelChangeEvent event) {
        if (event.getEntity() instanceof Player p && game.member(p)) event.setCancelled(true);
    }
    @EventHandler public void pickup(EntityPickupItemEvent event) {
        if (event.getEntity() instanceof Player p && game.member(p)) event.setCancelled(true);
    }
}
