package cn.caotaicup.lobby;

import cn.caotaicup.menu.CaotaiCupMenu;
import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.players.CaotaiCupPlayers;
import cn.caotaicup.players.SnapshotStore;
import io.papermc.paper.event.player.AsyncPlayerSpawnLocationEvent;
import java.io.IOException;
import java.util.HashSet;
import java.util.Set;
import java.util.UUID;
import java.util.logging.Level;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.GameMode;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.World;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.Listener;
import org.bukkit.event.block.BlockBreakEvent;
import org.bukkit.event.block.BlockPlaceEvent;
import org.bukkit.event.entity.EntityDamageEvent;
import org.bukkit.event.entity.EntityExplodeEvent;
import org.bukkit.event.entity.FoodLevelChangeEvent;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.event.player.PlayerDropItemEvent;
import org.bukkit.event.player.PlayerInteractEntityEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.player.PlayerJoinEvent;
import org.bukkit.event.player.PlayerQuitEvent;
import org.bukkit.event.player.PlayerSwapHandItemsEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.inventory.Inventory;
import org.bukkit.inventory.InventoryHolder;
import org.bukkit.inventory.ItemStack;
import org.bukkit.plugin.java.JavaPlugin;

/** Installed only on the persistent lobby backend. */
public final class CaotaiCupLobby extends JavaPlugin implements Listener {
    private Location spawn;
    private SnapshotStore store;
    private CaotaiCupCore core;
    private CaotaiCupMenu menu;
    private LobbyActivities activities;
    private final Set<UUID> members = new HashSet<>();

    private static final java.util.Map<Integer, String> LEGACY = java.util.Map.of(
            29, "灵空战锋", 30, "坐垫战争", 32, "跨时代", 33, "小游戏合集");

    private boolean adapted(int slot) {
        return switch (slot) {
            case 29 -> menu.supports("spiritsky");
            case 30 -> menu.supports("cushion_a") || menu.supports("cushion_b");
            default -> false;
        };
    }

    private static final class Games implements InventoryHolder {
        private final java.util.Map<Integer, String> modes = new java.util.HashMap<>();
        private final java.util.Map<Integer, LobbyActivities.Destination> activities = new java.util.HashMap<>();
        private final String label;
        Games(String label) { this.label = label; }
        private final Inventory inventory = Bukkit.createInventory(this, 54, Component.text("\ue001").font(net.kyori.adventure.key.Key.key("caotaicup:cup")).append(
                Component.text(" 草台杯 · 游戏大厅").font(net.kyori.adventure.key.Key.key("minecraft:default"))));
        @Override public Inventory getInventory() { return inventory; }
    }

    private static final class Moderation implements InventoryHolder {
        final Inventory inventory = Bukkit.createInventory(this, 54, Component.text("大厅管理"));
        final java.util.Map<Integer, UUID> targets = new java.util.HashMap<>();
        UUID confirmation;

        @Override public Inventory getInventory() { return inventory; }
    }

    @Override public void onEnable() {
        try {
            World world = Bukkit.getWorlds().getFirst();
            var config = getConfig();
            if (!world.getName().equals(config.getString("world"))) throw new IOException("大厅世界未配置");
            for (String key : new String[]{"x","y","z"}) {
                if (!config.isInt(key)) throw new IOException("缺少大厅坐标 " + key);
            }
            int x = config.getInt("x");
            int y = config.getInt("y");
            int z = config.getInt("z");
            // Legacy region data must pass through the server converter before the chunk is FULL.
            world.getChunkAt(x >> 4, z >> 4);
            Material expectedFloor = Material.matchMaterial(config.getString("floor", ""));
            if (expectedFloor == null || world.getBlockAt(x, y - 1, z).getType() != expectedFloor) {
                throw new IOException("大厅地面与模板不符：" + world.getBlockAt(x, y - 1, z).getType());
            }
            world.addPluginChunkTicket(x >> 4, z >> 4, this);
            var floor = world.getBlockAt(x, y - 1, z);
            if (!floor.getType().isSolid() || !floor.getRelative(0, 1, 0).isPassable()
                    || !floor.getRelative(0, 2, 0).isPassable()) throw new IOException("大厅出生点不安全");
            spawn = new Location(world, x + .5, y, z + .5, config.getInt("yaw"), 0);
            CaotaiCupCore.configureMinigame(world);
            world.setSpawnLocation(spawn);
            core = getPlugin(CaotaiCupCore.class);
            store = getPlugin(CaotaiCupPlayers.class).open("lobby");
            menu = getPlugin(CaotaiCupMenu.class);
            menu.bind(this, this::show, player -> player.teleport(spawn));
            Bukkit.getPluginManager().registerEvents(this, this);
            if (config.getBoolean("entertainment", true) && x == 563 && y == 136 && z == -294) {
                try {
                    activities = new LobbyActivities(this, core, world);
                } catch (RuntimeException error) {
                    getLogger().log(Level.WARNING, "[草台杯] 未启用大厅娱乐，保留原大厅入口", error);
                }
            }
            getLogger().info("[草台杯] 大厅就绪 " + spawn + " 地面 " + floor.getType());
            menu.available(true);
        } catch (Exception error) {
            getLogger().log(Level.SEVERE, "[草台杯] 大厅初始化失败", error);
            Bukkit.shutdown();
        }
    }

    private static ItemStack icon(Material type, String title) {
        ItemStack stack = new ItemStack(type);
        stack.editMeta(meta -> meta.itemName(Component.text(title, NamedTextColor.AQUA)));
        return stack;
    }

    @EventHandler public void spawn(AsyncPlayerSpawnLocationEvent event) {
        event.setSpawnLocation(spawn.clone());
    }

    @EventHandler public void join(PlayerJoinEvent event) {
        Player player = event.getPlayer();
        if (members.contains(player.getUniqueId())) return;
        try {
            store.restore(player);
            store.capture(player);
            members.add(player.getUniqueId());
            if (!player.teleport(spawn)) throw new IOException("无法到达出生点");
            player.setGameMode(GameMode.ADVENTURE);
            player.getInventory().clear();
            player.getEnderChest().clear();
            player.getInventory().setItem(0, icon(Material.COMPASS, "选择游戏"));
            player.getInventory().setHeldItemSlot(0);
            player.setFoodLevel(20);
            core.music(player, CaotaiCupCore.MusicScene.LOBBY);
            if (activities != null) activities.join(player);
        } catch (Exception error) {
            getLogger().log(Level.SEVERE, "[草台杯] 玩家进入大厅失败", error);
            player.kick(CaotaiCupCore.notice(NamedTextColor.GREEN, "无法安全进入大厅"));
        }
    }

    private void show(Player player) {
        if (!members.contains(player.getUniqueId())) return;
        var games = new Games(menu.currentGame());
        boolean ready = java.nio.file.Files.isRegularFile(java.nio.file.Path.of(
                System.getProperty("caotaicup.control", getDataFolder().getPath()), "game.ready"));
        var modes = menu.games();
        int count = modes.size();
        int index = 0;
        boolean manager = player.hasPermission("caotaicup.manage.match");
        for (var entry : modes.entrySet()) {
            int slot = count <= 5 ? 22 - (count - 1) + 2 * index : 9 + index;
            index++;
            String id = entry.getKey();
            boolean active = games.label.equals(entry.getValue());
            Material material = switch (id) {
                case "bedwars" -> Material.RED_BED;
                case "spiritsky" -> Material.ELYTRA;
                case "cushion_a" -> Material.RED_CUSHION;
                case "cushion_b" -> Material.BLUE_CUSHION;
                default -> Material.ENDER_PEARL;
            };
            var item = icon(material, entry.getValue() + (active ? " · 当前" : ""));
            String hint = active ? (ready ? "点击进入" : "点击启动并进入")
                    : manager ? "点击切换玩法，确认后生效" : "请管理员切换到此玩法";
            item.editMeta(meta -> {
                meta.lore(java.util.List.of(Component.text(hint, active ? NamedTextColor.GREEN : NamedTextColor.GRAY)));
                if (active) meta.setEnchantmentGlintOverride(true);
            });
            games.modes.put(slot, id);
            games.inventory.setItem(slot, item);
        }
        if (player.hasPermission("caotaicup.manage.kick")) {
            games.inventory.setItem(53, icon(Material.COMMAND_BLOCK, "大厅管理"));
        }
        LEGACY.forEach((slot, name) -> {
            if (!games.modes.containsKey(slot) && !adapted(slot)) {
                games.inventory.setItem(slot, icon(Material.GRAY_DYE, name + " · 未适配"));
            }
        });
        var settings = icon(Material.COMPARATOR, "个人设置");
        settings.editMeta(meta -> meta.lore(java.util.List.of(Component.text("可选增强： Noxesium", NamedTextColor.GRAY))));
        games.inventory.setItem(49, settings);
        if (activities != null) {
            activity(games, 45, LobbyActivities.Destination.RUN, Material.GOLD_BLOCK,
                    "计时跑酷", "依次踩过 17 座浮岛的金块，掉落不停表", activities.best(player, true));
            activity(games, 46, LobbyActivities.Destination.PAD_ENTRY, Material.SLIME_BLOCK,
                    "弹射板", "踩绿色方块飞往跑酷入口", "冷却 3 秒");
            activity(games, 47, LobbyActivities.Destination.RANGE, Material.TARGET,
                    "30 秒打靶", "站在蓝色标记处，空手左键射击亮靶", activities.best(player, false));
        }
        player.openInventory(games.inventory);
    }

    private static void activity(Games games, int slot, LobbyActivities.Destination destination,
                                 Material material, String title, String hint, String detail) {
        // A large custom catalogue keeps priority over the optional lobby shortcuts.
        if (games.inventory.getItem(slot) != null) return;
        var item = icon(material, title);
        item.editMeta(meta -> meta.lore(java.util.List.of(Component.text(hint, NamedTextColor.WHITE),
                Component.text(detail, NamedTextColor.GREEN),
                Component.text("点击前往 · Esc 返回大厅可退出挑战", NamedTextColor.GRAY))));
        games.activities.put(slot, destination);
        games.inventory.setItem(slot, item);
    }

    private void manage(Player actor) {
        if (!actor.hasPermission("caotaicup.manage.kick")) return;
        var page = new Moderation();
        int slot = 0;
        boolean switching = menu.hasAlternatives() && actor.hasPermission("caotaicup.manage.match");
        if (switching) page.inventory.setItem(53, icon(Material.NETHER_STAR, "切换玩法 · 大厅玩家不跟随"));
        for (var target : Bukkit.getOnlinePlayers()) {
            if (actor == target || slot >= (switching ? 53 : 54) || !core.role(actor).mayRemove(core.role(target))) continue;
            page.targets.put(slot, target.getUniqueId());
            page.inventory.setItem(slot++, icon(Material.PLAYER_HEAD, target.getName() + " · 断开连接"));
        }
        if (slot == 0) page.inventory.setItem(22, icon(Material.PAPER, "暂无可管理玩家"));
        actor.openInventory(page.inventory);
    }

    private void moderate(Player actor, Moderation page, int slot) {
        if (!actor.hasPermission("caotaicup.manage.kick") || !actor.isOnline()
                || actor.getOpenInventory().getTopInventory() != page.inventory) return;
        if (page.confirmation == null && slot == 53 && menu.hasAlternatives()
                && actor.hasPermission("caotaicup.manage.match")) {
            menu.switchMenu(actor);
            return;
        }
        UUID id = page.confirmation == null ? page.targets.get(slot) : page.confirmation;
        if (id == null) return;
        var target = Bukkit.getPlayer(id);
        if (target == null || actor == target || !core.role(actor).mayRemove(core.role(target))) {
            actor.sendMessage(CaotaiCupCore.notice(NamedTextColor.GREEN, "玩家已离线或不再允许此操作"));
            return;
        }
        if (page.confirmation == null) {
            var confirm = new Moderation();
            confirm.confirmation = id;
            confirm.inventory.setItem(22, icon(Material.REDSTONE_BLOCK, "确认断开 " + target.getName() + " 的连接"));
            actor.openInventory(confirm.inventory);
        } else if (slot == 22) {
            actor.closeInventory();
            if (!menu.connected(target)) {
                actor.sendMessage(CaotaiCupCore.notice(NamedTextColor.GREEN, "入口未就绪，未移出玩家"));
                return;
            }
            menu.eject(target);
            Bukkit.broadcast(CaotaiCupCore.notice(NamedTextColor.RED, "已发起断开连接请求，目标玩家：" + target.getName()));
        }
    }

    @EventHandler public void use(PlayerInteractEvent event) {
        event.setCancelled(true);
        if (event.getHand() == EquipmentSlot.HAND && event.getAction().isRightClick()
                && event.getMaterial() == Material.COMPASS) show(event.getPlayer());
    }

    @EventHandler public void click(InventoryClickEvent event) {
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player) || !event.isLeftClick()) return;
        int slot = event.getRawSlot();
        var holder = event.getView().getTopInventory().getHolder();
        if (holder instanceof Moderation admin) {
            Bukkit.getScheduler().runTask(this, () -> moderate(player, admin, slot));
            return;
        }
        if (!(holder instanceof Games page)) return;
        String target = page.modes.get(slot);
        var destination = page.activities.get(slot);
        String legacy = target == null ? LEGACY.get(slot) : null;
        if (legacy != null && !adapted(slot)) {
            player.sendMessage(CaotaiCupCore.notice(NamedTextColor.GREEN, legacy + "未适配"));
            return;
        }
        if (target == null && destination == null && slot != 49 && slot != 53) return;
        Bukkit.getScheduler().runTask(this, () -> {
            if (player.isOnline() && members.contains(player.getUniqueId())
                    && player.getOpenInventory().getTopInventory() == page.inventory) {
                player.closeInventory();
                if (destination != null) activities.visit(player, destination);
                else if (slot == 49) core.settings(player);
                else if (slot == 53) manage(player);
                else if (!page.label.equals(menu.currentGame())) {
                    player.sendMessage(CaotaiCupCore.notice(NamedTextColor.GREEN, "当前玩法已切换，请重新选择"));
                    show(player);
                } else if (page.label.equals(menu.games().get(target))) {
                    menu.travel(player, false);
                } else if (player.hasPermission("caotaicup.manage.match")) {
                    menu.confirmSwitch(player, target);
                } else {
                    player.sendMessage(CaotaiCupCore.notice(NamedTextColor.GREEN,
                            "请管理员切换到" + menu.games().get(target)));
                }
            }
        });
    }

    @EventHandler public void damage(EntityDamageEvent event) {
        event.setCancelled(true);
        if (event.getEntity() instanceof Player player && event.getCause() == EntityDamageEvent.DamageCause.VOID) {
            player.teleport(spawn);
        }
    }

    @EventHandler public void drag(InventoryDragEvent event) { event.setCancelled(true); }
    @EventHandler public void swap(PlayerSwapHandItemsEvent event) { event.setCancelled(true); }
    @EventHandler public void interact(PlayerInteractEntityEvent event) { event.setCancelled(true); }
    @EventHandler public void destroy(BlockBreakEvent event) { event.setCancelled(true); }
    @EventHandler public void build(BlockPlaceEvent event) { event.setCancelled(true); }
    @EventHandler public void drop(PlayerDropItemEvent event) { event.setCancelled(true); }
    @EventHandler public void hunger(FoodLevelChangeEvent event) { event.setCancelled(true); }
    @EventHandler public void explode(EntityExplodeEvent event) { event.setCancelled(true); }

    @EventHandler public void quit(PlayerQuitEvent event) { restore(event.getPlayer()); }

    private void restore(Player player) {
        if (!members.remove(player.getUniqueId())) return;
        try {
            core.music(player, CaotaiCupCore.MusicScene.SILENT);
        } catch (RuntimeException error) {
            getLogger().log(Level.WARNING, "[草台杯] 停止大厅音乐失败", error);
        }
        try {
            if (activities != null) activities.leave(player);
        } catch (RuntimeException error) {
            getLogger().log(Level.WARNING, "[草台杯] 大厅离场清理异常，继续恢复玩家", error);
        }
        try {
            store.restore(player);
        } catch (Exception error) {
            getLogger().log(Level.SEVERE, "[草台杯] 大厅快照保留，等待恢复", error);
        }
    }

    @Override public void onDisable() {
        Bukkit.getOnlinePlayers().forEach(this::restore);
        if (spawn != null) spawn.getWorld().removePluginChunkTickets(this);
    }
}
