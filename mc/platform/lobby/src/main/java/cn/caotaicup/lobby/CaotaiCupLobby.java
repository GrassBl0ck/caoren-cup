package cn.caotaicup.lobby;

import cn.caotaicup.menu.ArcadeCatalog;
import cn.caotaicup.menu.CaotaiCupMenu;
import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.core.ChatIcon;
import cn.caotaicup.players.CaotaiCupPlayers;
import cn.caotaicup.players.SnapshotStore;
import io.papermc.paper.event.player.AsyncPlayerSpawnLocationEvent;
import java.io.IOException;
import java.util.Comparator;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.UUID;
import java.util.logging.Level;
import net.kyori.adventure.inventory.Book;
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
import org.bukkit.event.inventory.ClickType;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.event.player.PlayerDropItemEvent;
import org.bukkit.event.player.PlayerInteractEntityEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.player.PlayerJoinEvent;
import org.bukkit.event.player.PlayerQuitEvent;
import org.bukkit.event.player.PlayerSwapHandItemsEvent;
import org.bukkit.event.player.PlayerTeleportEvent;
import org.bukkit.event.world.ChunkLoadEvent;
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
    private LobbyToys toys;
    private final Set<UUID> members = new HashSet<>();

    private List<ArcadeCatalog.Game> catalog;
    private ArcadeHalls halls;
    private Book credits;
    private Location gamesSpawn;
    private org.bukkit.entity.Villager guide;
    private org.bukkit.entity.Villager sourceGuide;
    private Book sourceBook;
    private final Set<UUID> travelling = new HashSet<>();

    private boolean inGamesHall(Player player) {
        return gamesSpawn != null && player.getWorld() == gamesSpawn.getWorld()
                && player.getLocation().distanceSquared(gamesSpawn) < 256 * 256;
    }

    private static final class Games implements InventoryHolder {
        private final java.util.Map<Integer, String> modes = new java.util.HashMap<>();
        private final java.util.Map<Integer, LobbyActivities.Destination> activities = new java.util.HashMap<>();
        private final boolean home;
        private final String label;
        private final java.util.function.BiConsumer<Player, String> switchGame;

        Games(CaotaiCupMenu menu, boolean home) {
            this.home = home;
            label = menu.currentGame();
            switchGame = menu.switchAction();
        }
        private final Inventory inventory = Bukkit.createInventory(this, 54, Component.text("\ue001").font(net.kyori.adventure.key.Key.key("caotaicup:cup")).append(
                Component.text(" 草台杯大厅").font(net.kyori.adventure.key.Key.key("minecraft:default"))));
        @Override public Inventory getInventory() { return inventory; }
    }

    private static final class Moderation implements InventoryHolder {
        final Inventory inventory;
        final int page;
        final int pages;

        Moderation(int page, int pages) {
            this.page = page;
            this.pages = pages;
            String suffix = pages == 1 ? "" : " " + (page + 1) + "/" + pages;
            inventory = Bukkit.createInventory(this, 54, Component.text("大厅管理" + suffix));
        }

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
            spawn = new Location(world, x + .5, y, z + .5, config.getInt("yaw"), (float) config.getDouble("pitch"));
            CaotaiCupCore.configureMinigame(world);
            world.setSpawnLocation(spawn);
            catalog = ArcadeCatalog.load();
            if (!catalog.isEmpty()) {
                halls = new ArcadeHalls(this, world);
                credits = ArcadeCredits.load(java.nio.file.Path.of(System.getProperty("caotaicup.control"), "credits.txt"));
            } else if (config.isInt("games-hall.x") && config.isInt("games-hall.y") && config.isInt("games-hall.z")) {
                gamesSpawn = new Location(world, config.getInt("games-hall.x") + .5, config.getInt("games-hall.y"),
                        config.getInt("games-hall.z") + .5, config.getInt("games-hall.yaw", -90), 0);
            }
            core = getPlugin(CaotaiCupCore.class);
            store = getPlugin(CaotaiCupPlayers.class).open("lobby");
            menu = getPlugin(CaotaiCupMenu.class);
            menu.bind(this, this::show, this::returnHome);
            Bukkit.getPluginManager().registerEvents(this, this);
            // The original challenge islands remain in the same world even after the spawn moves.
            if (config.getBoolean("entertainment", true) && (halls != null || x == 563 && y == 136 && z == -294)) {
                try {
                    activities = new LobbyActivities(this, core, world);
                } catch (RuntimeException error) {
                    getLogger().log(Level.WARNING, "[草台杯] 未启用大厅娱乐，保留原大厅入口", error);
                }
            }
            if (gamesSpawn == null && config.isConfigurationSection("main-guide")) {
                var spot = new Location(world, config.getDouble("main-guide.x"), config.getDouble("main-guide.y"),
                        config.getDouble("main-guide.z"), (float) config.getDouble("main-guide.yaw"), 0);
                var feet = spot.getBlock();
                if (!feet.isPassable() || !feet.getRelative(0, 1, 0).isPassable()
                        || !feet.getRelative(0, -1, 0).getType().isSolid()) {
                    throw new IOException("大厅向导落点不安全");
                }
                spot.getChunk().addPluginChunkTicket(this);
                spawnGuide(spot);
            }
            sourceBook = SourceGuide.book(catalog);
            spawnSourceGuide();
            toys = new LobbyToys(this, core, player -> members.contains(player.getUniqueId())
                    && !travelling.contains(player.getUniqueId()) && (halls == null || !halls.travelling(player))
                    && (activities == null || !activities.playing(player)));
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
        event.joinMessage(ChatIcon.CUP.line(NamedTextColor.AQUA,
                Component.text(player.getName() + " 进入了大厅", NamedTextColor.AQUA)));
        if (members.contains(player.getUniqueId())) return;
        try {
            store.restore(player);
            store.capture(player);
            members.add(player.getUniqueId());
            if (!player.teleport(spawn)) throw new IOException("无法到达出生点");
            player.setGameMode(GameMode.ADVENTURE);
            player.getInventory().clear();
            player.getEnderChest().clear();
            player.getInventory().setItem(0, icon(Material.COMPASS, "右键选择玩法"));
            player.getInventory().setItem(1, icon(Material.EMERALD, "右键打开个人设置和玩具"));
            player.getInventory().setHeldItemSlot(0);
            player.setFoodLevel(20);
            core.music(player, CaotaiCupCore.MusicScene.LOBBY);
            if (activities != null) activities.join(player);
        } catch (Exception error) {
            getLogger().log(Level.SEVERE, "[草台杯] 玩家进入大厅失败", error);
            player.kick(CaotaiCupCore.notice(NamedTextColor.GREEN, "无法安全进入大厅"));
        }
    }

    private void returnHome(Player player) {
        if (menu.connected(player)) menu.travel(player, true);
        home(player);
    }

    private void home(Player player) {
        travelling.remove(player.getUniqueId());
        if (halls != null) {
            halls.cancel(player);
            if (!ArcadeHalls.safe(spawn)) {
                CaotaiCupCore.commonReply(player, "暂时无法安全回到主大厅。");
                return;
            }
        }
        if (!player.teleport(spawn)) {
            CaotaiCupCore.commonReply(player, "暂时无法返回主大厅，请稍后再试。");
            return;
        }
        player.setVelocity(new org.bukkit.util.Vector());
        player.setFallDistance(0);
        player.getInventory().setHeldItemSlot(0);
    }

    private void enterHall(Player player) {
        UUID id = player.getUniqueId();
        if (gamesSpawn == null || !travelling.add(id)) return;
        // Only visitors cause this distant part of the lobby to load. No permanent chunk ticket.
        World world = gamesSpawn.getWorld();
        world.getChunkAtAsync(gamesSpawn, false).whenComplete((chunk, failure) ->
            Bukkit.getScheduler().runTask(this, () -> {
                if (!player.isOnline() || !travelling.remove(id) || !members.contains(id)) return;
                if (failure != null || chunk == null || !gamesSpawn.clone().subtract(0, 1, 0).getBlock().getType().isSolid()
                        || !gamesSpawn.getBlock().isPassable() || !gamesSpawn.clone().add(0, 1, 0).getBlock().isPassable()
                        || !player.teleport(gamesSpawn)) {
                    CaotaiCupCore.commonReply(player, "游戏大厅暂时无法进入，请稍后再试。");
                    return;
                }
                player.getInventory().setHeldItemSlot(0);
                player.setVelocity(new org.bukkit.util.Vector());
                player.setFallDistance(0);
                var spot = gamesSpawn.clone().add(2, 0, 0);
                spot.setYaw(90);
                spawnGuide(spot);
            }));
    }

    private void spawnSourceGuide() {
        // Choose a walkable square beside the arrival route without moving the existing guide.
        for (int radius : new int[]{3, 4, 2, 5}) {
            for (int angle : new int[]{-45, 45, -65, 65, -90, 90, 0, 135, -135, 180}) {
                var facing = spawn.clone();
                facing.setPitch(0);
                facing.setYaw(spawn.getYaw() + angle);
                var offset = facing.getDirection().multiply(radius);
                for (int dy : new int[]{0, 1, -1}) {
                    var spot = spawn.clone().add(Math.round(offset.getX()), dy, Math.round(offset.getZ()));
                    if (!ArcadeHalls.safe(spot) || (guide != null && guide.getLocation().distanceSquared(spot) < 4)) continue;
                    spot.setDirection(spawn.toVector().subtract(spot.toVector()).setY(0));
                    spot.getChunk().addPluginChunkTicket(this);
                    sourceGuide = createGuide(spot, "右键查看源码与许可");
                    return;
                }
            }
        }
        getLogger().warning("[草台杯] 出生点附近没有安全的许可向导位置，请使用 /ccsource");
    }

    private void spawnGuide(Location spot) {
        if (guide != null && guide.isValid()) return;
        guide = createGuide(spot, "右键选择玩法");
    }

    static org.bukkit.entity.Villager createGuide(Location spot, String title) {
        return spot.getWorld().spawn(spot, org.bukkit.entity.Villager.class, npc -> {
            npc.setAI(false);
            npc.setCollidable(false);
            npc.setGravity(false);
            npc.setRemoveWhenFarAway(false);
            npc.setPersistent(false);
            npc.setSilent(true);
            npc.setInvulnerable(true);
            npc.setRotation(spot.getYaw(), 0);
            npc.customName(Component.text(title, NamedTextColor.AQUA));
            npc.setCustomNameVisible(true);
        });
    }

    private static int gameSlot(int count, int index) {
        if (count <= 5) return 22 - (count - 1) + 2 * index;
        if (count <= 7) return 19 + index;
        // Keep the first seven familiar games together. The two rows below
        // hold the new party games and the restored legacy games respectively.
        if (count == 17) {
            if (index < 7) return 10 + index;
            if (index < 12) return 20 + index - 7;
            return 29 + index - 12;
        }
        return 9 + index;
    }

    private static String description(String id) {
        return switch (id) {
            case "bedwars" -> "守住自己的床，拆掉对方的床再淘汰对手";
            case "terrain" -> "拆掉对手脚下的地板，用收集的建材搭路";
            case "blastball" -> "把炸弹球打到对面，别让它在自己这边炸开";
            case "chain" -> "投出炸弹，也可以把快爆炸的那颗打回去";
            case "gravity" -> "抓住矿石当炮弹，把对手推下平台";
            case "disaster" -> "引开灾害，想办法撑到救援";
            case "ricochet" -> "借墙反弹，击中躲在拐角的对手";
            case "grapple" -> "荡过高台，钩住对手，失足时钩墙回场";
            case "devour" -> "吞掉地形变大，再消耗体积冲撞";
            case "vector" -> "切换重力方向，在立方体各面争夺目标";
            case "spiritsky" -> "选职业登上空舰，摧毁对方基地";
            case "cushion_a" -> "轮流铺垫、射箭，在缩小的棋盘上击退对手";
            case "cushion_b" -> "同时行动，花行动点铺垫突围";
            case "crossage" -> "在同一擂台体验两种近战规则";
            case "partyhub" -> "打开原地图的小游戏列表，单玩或组队";
            default -> "";
        };
    }

    private void categories(Player player) {
        halls.cancel(player);
        var page = new ArcadePage("草台杯游戏大厅");
        String current = menu.currentGame();
        var available = catalog.stream().filter(game -> current.equals(menu.games().get(game.backend()))).toList();
        var activity = menu.activity();
        page.categories(player, halls, category -> category(player, category), available, activity);
        var active = available.stream().filter(game -> game.quickplay() == 0 || activity.containsKey(game.key())).toList();
        if (ready() && active.size() == 1) {
            var game = active.getFirst();
            var enter = menu.arcadeSelection();
            page.button(22, Material.ENDER_PEARL, "直接进入" + game.name(), () -> {
                if (!current.equals(menu.currentGame()) || game.quickplay() != 0 && !menu.activity().containsKey(game.key())) {
                    categories(player);
                    return;
                }
                enter.accept(player, game);
            }, Component.text(game.goal(), NamedTextColor.WHITE));
        }
        if (activities != null) {
            page.challenge(45, Material.GOLD_BLOCK, activities.running(player) ? "重新开始计时跑酷" : "计时跑酷",
                    () -> activities.visit(player, LobbyActivities.Destination.RUN),
                    "落地开始计时，跟着金块跳过 17 座浮岛", activities.best(player, true));
            page.challenge(47, Material.TARGET, activities.shooting(player) ? "重新开始 30 秒打靶" : "30 秒打靶",
                    () -> activities.visit(player, LobbyActivities.Destination.RANGE),
                    "瞄准亮靶按左键，第一次出手开始计时", activities.best(player, false));
        }
        page.button(51, Material.WRITTEN_BOOK, "制作名单与许可", () -> player.openBook(credits));
        if (player.hasPermission("caotaicup.manage.kick")) {
            page.button(53, Material.COMMAND_BLOCK, "大厅管理", () -> manage(player));
        }
        if ((activities != null && activities.playing(player)) || player.getLocation().distanceSquared(spawn) > 8 * 8) {
            backButton(player, page);
        }
        player.openInventory(page.getInventory());
    }

    private void category(Player player, ArcadeCategory category) {
        halls.cancel(player);
        var page = new ArcadePage(category.title);
        if (halls.configured(category)) {
            page.button(4, Material.ENDER_PEARL, "前往" + category.title + "大厅", () -> halls.visit(player, category));
        }
        page.button(45, Material.COMPASS, "全部分类", () -> categories(player));
        backButton(player, page);
        page.games(player, category, catalog, menu, ready(), () -> category(player, category));
        player.openInventory(page.getInventory());
    }

    private void backButton(Player player, ArcadePage page) {
        boolean timed = activities != null && (activities.running(player) || activities.shooting(player));
        String label = timed ? "取消挑战并返回主大厅" : "返回主大厅";
        page.button(49, Material.OAK_DOOR, label, () -> returnHome(player));
    }

    private boolean ready() {
        return java.nio.file.Files.isRegularFile(java.nio.file.Path.of(
                System.getProperty("caotaicup.control", getDataFolder().getPath()), "game.ready"));
    }

    private void show(Player player) {
        if (!members.contains(player.getUniqueId())) return;
        if (halls != null) {
            categories(player);
            return;
        }
        boolean home = gamesSpawn != null && !inGamesHall(player);
        var games = new Games(menu, home);
        if (home) {
            games.inventory.setItem(22, icon(Material.COMPASS, "进入游戏大厅"));
            if (activities != null) {
                activity(games, 20, LobbyActivities.Destination.RUN, Material.GOLD_BLOCK,
                        "计时跑酷", "落地开始计时，跟着金块跳过 17 座浮岛", activities.best(player, true));
                activity(games, 24, LobbyActivities.Destination.RANGE, Material.TARGET,
                        "30 秒打靶", "瞄准亮靶按左键，第一次出手开始计时", activities.best(player, false));
                if (activities.playing(player)) games.inventory.setItem(49, icon(Material.OAK_DOOR, "取消挑战并返回出生点"));
            }
            if (player.hasPermission("caotaicup.manage.kick")) games.inventory.setItem(53, icon(Material.COMMAND_BLOCK, "大厅管理"));
            player.openInventory(games.inventory);
            return;
        }
        boolean ready = ready();
        var modes = menu.games();
        int count = modes.size();
        int index = 0;
        boolean manager = player.hasPermission("caotaicup.manage.match");
        for (var entry : modes.entrySet()) {
            int slot = gameSlot(count, index);
            index++;
            String id = entry.getKey();
            boolean active = games.label.equals(entry.getValue());
            Material material = switch (id) {
                case "bedwars" -> Material.RED_BED;
                case "gooseduck" -> Material.FEATHER;
                case "quiet" -> Material.SCULK_SENSOR;
                case "terrain" -> Material.GRASS_BLOCK;
                case "blastball" -> Material.FIRE_CHARGE;
                case "chain" -> Material.TNT;
                case "gravity" -> Material.LODESTONE;
                case "disaster" -> Material.LIGHTNING_ROD;
                case "ricochet" -> Material.CROSSBOW;
                case "grapple" -> Material.FISHING_ROD;
                case "devour" -> Material.SLIME_BLOCK;
                case "vector" -> Material.SHULKER_SHELL;
                case "crossage" -> Material.IRON_SWORD;
                case "partyhub" -> Material.FIREWORK_ROCKET;
                case "spiritsky" -> Material.ELYTRA;
                case "cushion_a" -> Material.RED_CUSHION;
                case "cushion_b" -> Material.BLUE_CUSHION;
                default -> Material.ENDER_PEARL;
            };
            var item = icon(material, entry.getValue() + (active && ready ? "（当前）" : ""));
            String hint = active ? (ready ? "点击进入" : "点击启动并进入")
                    : manager ? (ready ? "点击切换并自动进入" : "点击启动并自动进入") : "请管理员切换到此玩法";
            item.editMeta(meta -> {
                var lines = new java.util.ArrayList<Component>();
                String detail = description(id);
                if (!detail.isEmpty()) lines.add(Component.text(detail, NamedTextColor.AQUA));
                lines.add(Component.text(hint, active || manager ? NamedTextColor.GREEN : NamedTextColor.GRAY));
                if (!active && ready && manager) {
                    lines.add(Component.text("进行中的对局将中止，不计战绩", NamedTextColor.YELLOW));
                }
                if (id.equals("gooseduck")) {
                    lines.add(Component.text("4～20 人，找出隐藏的鸭子", NamedTextColor.AQUA));
                    lines.add(Component.text("支持文字和语音", NamedTextColor.GRAY));
                } else if (id.equals("quiet")) {
                    lines.add(Component.text("4～12 人，躲开监守者逃出古城", NamedTextColor.AQUA));
                    lines.add(Component.text("准备前请连接语音，能听即可", NamedTextColor.GRAY));
                }
                meta.lore(lines);
                if (active) meta.setEnchantmentGlintOverride(true);
            });
            games.modes.put(slot, id);
            games.inventory.setItem(slot, item);
        }
        if (player.hasPermission("caotaicup.manage.kick")) {
            games.inventory.setItem(53, icon(Material.COMMAND_BLOCK, "大厅管理"));
        }
        if (gamesSpawn != null || activities != null && activities.playing(player)) {
            games.inventory.setItem(49, icon(Material.OAK_DOOR, inGamesHall(player) ? "返回主大厅" : "取消挑战"));
        }
        if (gamesSpawn == null && activities != null) {
            activity(games, 45, LobbyActivities.Destination.RUN, Material.GOLD_BLOCK,
                    "计时跑酷", "落地开始计时，跟着金块跳过 17 座浮岛", activities.best(player, true));
            activity(games, 47, LobbyActivities.Destination.RANGE, Material.TARGET,
                    "30 秒打靶", "瞄准亮靶按左键，第一次出手开始计时", activities.best(player, false));
        }
        player.openInventory(games.inventory);
    }

    private static void activity(Games games, int slot, LobbyActivities.Destination destination,
                                 Material material, String title, String hint, String detail) {
        // A large custom catalogue keeps priority over the optional lobby shortcuts.
        if (games.inventory.getItem(slot) != null) return;
        var item = icon(material, title);
        item.editMeta(meta -> meta.lore(java.util.List.of(Component.text(hint, NamedTextColor.WHITE),
                Component.text(detail, NamedTextColor.GREEN))));
        games.activities.put(slot, destination);
        games.inventory.setItem(slot, item);
    }

    private void manage(Player actor) {
        manage(actor, 0);
    }

    private void manage(Player actor, int requested) {
        if (!actor.hasPermission("caotaicup.manage.kick")) return;
        var targets = Bukkit.getOnlinePlayers().stream()
                .filter(target -> actor != target && core.role(actor).mayRemove(core.role(target)))
                .sorted(Comparator.comparing(Player::getName, String.CASE_INSENSITIVE_ORDER)).toList();
        int pages = Math.max(1, Math.ceilDiv(targets.size(), 45));
        int index = Math.clamp(requested, 0, pages - 1);
        var page = new Moderation(index, pages);
        if (halls == null && (gamesSpawn == null || inGamesHall(actor))
                && menu.hasAlternatives() && actor.hasPermission("caotaicup.manage.match")) {
            page.inventory.setItem(51, icon(Material.NETHER_STAR, "切换玩法"));
        }
        if (index > 0) page.inventory.setItem(45, icon(Material.ARROW, "上一页"));
        if (index + 1 < pages) page.inventory.setItem(53, icon(Material.ARROW, "下一页"));
        page.inventory.setItem(49, icon(Material.ARROW, "返回玩法菜单"));
        int slot = 0;
        for (var target : targets.subList(index * 45, Math.min(targets.size(), (index + 1) * 45))) {
            page.targets.put(slot, target.getUniqueId());
            page.inventory.setItem(slot++, icon(Material.PLAYER_HEAD, target.getName() + "（断开连接）"));
        }
        if (slot == 0) page.inventory.setItem(22, icon(Material.PAPER, "暂无可管理玩家"));
        actor.openInventory(page.inventory);
    }

    private void moderate(Player actor, Moderation page, int slot) {
        if (!actor.hasPermission("caotaicup.manage.kick") || !actor.isOnline()
                || actor.getOpenInventory().getTopInventory() != page.inventory) return;
        if (page.confirmation == null && slot == 49) {
            show(actor);
            return;
        }
        if (page.confirmation != null && slot == 23) {
            manage(actor, page.page);
            return;
        }
        if (page.confirmation == null && slot == 51 && page.inventory.getItem(51) != null
                && (gamesSpawn == null || inGamesHall(actor)) && actor.hasPermission("caotaicup.manage.match")) {
            menu.switchMenu(actor);
            return;
        }
        if (page.confirmation == null && (slot == 45 || slot == 53)) {
            if (page.inventory.getItem(slot) != null) manage(actor, page.page + (slot == 45 ? -1 : 1));
            return;
        }
        if (page.confirmation != null && slot != 21) return;
        UUID id = page.confirmation == null ? page.targets.get(slot) : page.confirmation;
        if (id == null) return;
        var target = Bukkit.getPlayer(id);
        if (target == null || actor == target || !core.role(actor).mayRemove(core.role(target))) {
            actor.sendMessage(ChatIcon.CUP.line(NamedTextColor.GREEN, "玩家已离线或不再允许此操作"));
            manage(actor, page.page);
            return;
        }
        if (page.confirmation == null) {
            var confirm = new Moderation(page.page, page.pages);
            confirm.confirmation = id;
            confirm.inventory.setItem(21, icon(Material.REDSTONE_BLOCK, "确认断开 " + target.getName() + " 的连接"));
            confirm.inventory.setItem(23, icon(Material.ARROW, "取消并返回大厅管理"));
            actor.openInventory(confirm.inventory);
        } else {
            actor.closeInventory();
            if (!menu.connected(target)) {
                actor.sendMessage(ChatIcon.CUP.line(NamedTextColor.GREEN, "入口未就绪，未移出玩家"));
                return;
            }
            menu.eject(target);
            Bukkit.broadcast(ChatIcon.CUP.line(NamedTextColor.RED, "已发起断开连接请求，目标玩家：" + target.getName()));
        }
    }

    @EventHandler public void use(PlayerInteractEvent event) {
        event.setCancelled(true);
        if (event.getHand() != EquipmentSlot.HAND || !event.getAction().isRightClick()) return;
        useMenu(event.getPlayer(), event.getMaterial());
    }

    private void useMenu(Player player, Material type) {
        if (!members.contains(player.getUniqueId())) return;
        if (type == Material.COMPASS) show(player);
        else if (type == Material.EMERALD) {
            if (halls != null) halls.cancel(player);
            core.settings(player);
        }
    }

    @EventHandler public void click(InventoryClickEvent event) {
        event.setCancelled(true);
        if (!(event.getWhoClicked() instanceof Player player)) return;
        int slot = event.getRawSlot();
        var holder = event.getView().getTopInventory().getHolder();
        if (holder instanceof ArcadePage page) {
            if (event.getClick() != ClickType.LEFT && event.getClick() != ClickType.RIGHT) return;
            Runnable action = page.action(slot, event.isRightClick());
            if (action == null) return;
            Bukkit.getScheduler().runTask(this, () -> {
                if (player.isOnline() && !player.isDead() && members.contains(player.getUniqueId())
                        && player.getOpenInventory().getTopInventory() == page.getInventory()) {
                    player.closeInventory();
                    action.run();
                }
            });
            return;
        }
        if (!event.isLeftClick()) return;
        if (holder instanceof Moderation admin) {
            if (event.getClick() != ClickType.LEFT) return;
            Bukkit.getScheduler().runTask(this, () -> moderate(player, admin, slot));
            return;
        }
        if (!(holder instanceof Games page)) return;
        String target = page.modes.get(slot);
        var destination = page.activities.get(slot);
        if (slot < 0 || slot >= page.inventory.getSize() || page.inventory.getItem(slot) == null) return;
        Bukkit.getScheduler().runTask(this, () -> {
            if (player.isOnline() && members.contains(player.getUniqueId())
                    && player.getOpenInventory().getTopInventory() == page.inventory) {
                if (target != null && !page.label.equals(menu.currentGame())) {
                    player.sendMessage(ChatIcon.CUP.line(NamedTextColor.GREEN, "当前玩法已切换，请重新选择"));
                    show(player);
                    return;
                }
                // As in a category menu, a grey entry previews the game without dismissing the list.
                boolean current = target != null && page.label.equals(menu.games().get(target));
                if (target != null && !current && !player.hasPermission("caotaicup.manage.match")) return;
                player.closeInventory();
                if (destination != null) activities.visit(player, destination);
                else if (slot == 49) returnHome(player);
                else if (page.home && slot == 22) enterHall(player);
                else if (slot == 53) manage(player);
                else if (current) menu.travel(player, false);
                else if (target != null) page.switchGame.accept(player, target);
            }
        });
    }

    @EventHandler public void damage(EntityDamageEvent event) {
        event.setCancelled(true);
        if (event.getEntity() instanceof Player player && event.getCause() == EntityDamageEvent.DamageCause.VOID) {
            home(player);
        }
    }

    @EventHandler public void drag(InventoryDragEvent event) { event.setCancelled(true); }
    @EventHandler public void swap(PlayerSwapHandItemsEvent event) { event.setCancelled(true); }
    @EventHandler public void interact(PlayerInteractEntityEvent event) {
        event.setCancelled(true);
        if (event.getHand() != EquipmentSlot.HAND) return;
        Player player = event.getPlayer();
        if (event.getRightClicked() == sourceGuide) {
            player.openBook(sourceBook);
            return;
        }
        if (event.getRightClicked() == guide) {
            show(player);
            return;
        }
        if (!members.contains(player.getUniqueId())) return;
        var category = halls == null ? null : halls.categoryOf(event.getRightClicked());
        if (category != null) category(player, category);
        else useMenu(player, player.getInventory().getItemInMainHand().getType());
    }

    @EventHandler(priority = org.bukkit.event.EventPriority.MONITOR, ignoreCancelled = true)
    public void teleport(PlayerTeleportEvent event) {
        if (halls != null) halls.cancel(event.getPlayer());
    }
    @EventHandler public void loaded(ChunkLoadEvent event) {
        if (halls != null) halls.loaded(event.getChunk());
    }

    @EventHandler public void destroy(BlockBreakEvent event) { event.setCancelled(true); }
    @EventHandler public void build(BlockPlaceEvent event) { event.setCancelled(true); }
    @EventHandler public void drop(PlayerDropItemEvent event) { event.setCancelled(true); }
    @EventHandler public void hunger(FoodLevelChangeEvent event) { event.setCancelled(true); }
    @EventHandler public void explode(EntityExplodeEvent event) { event.setCancelled(true); }

    @EventHandler public void quit(PlayerQuitEvent event) {
        event.quitMessage(null);
        travelling.remove(event.getPlayer().getUniqueId());
        if (halls != null) halls.cancel(event.getPlayer());
        restore(event.getPlayer());
    }

    private void restore(Player player) {
        if (!members.remove(player.getUniqueId())) return;
        if (toys != null) toys.leave(player);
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
        if (toys != null) toys.close();
        if (halls != null) halls.close();
        if (sourceGuide != null && sourceGuide.isValid()) sourceGuide.remove();
        if (guide != null && guide.isValid()) guide.remove();
        Bukkit.getOnlinePlayers().forEach(this::restore);
        if (spawn != null) spawn.getWorld().removePluginChunkTickets(this);
    }
}
