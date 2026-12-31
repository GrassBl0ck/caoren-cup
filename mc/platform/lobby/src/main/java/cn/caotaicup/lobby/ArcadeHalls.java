package cn.caotaicup.lobby;

import cn.caotaicup.core.CaotaiCupCore;
import java.util.EnumMap;
import java.util.HashMap;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;
import org.bukkit.Bukkit;
import org.bukkit.Chunk;
import org.bukkit.Location;
import org.bukkit.World;
import org.bukkit.configuration.ConfigurationSection;
import org.bukkit.entity.Entity;
import org.bukkit.entity.Player;
import org.bukkit.entity.Villager;

/** Distant halls are visited on demand; neither their chunks nor NPCs are pinned. */
final class ArcadeHalls {
    private record Hall(Location landing, Location guide) {}

    private final CaotaiCupLobby plugin;
    private final World world;
    private final Map<ArcadeCategory, Hall> halls = new EnumMap<>(ArcadeCategory.class);
    private final Map<ArcadeCategory, Location> guideSpots = new EnumMap<>(ArcadeCategory.class);
    private final Map<ArcadeCategory, Villager> guides = new EnumMap<>(ArcadeCategory.class);
    private final Map<UUID, Object> pending = new HashMap<>();

    ArcadeHalls(CaotaiCupLobby plugin, World world) {
        this.plugin = plugin;
        this.world = world;
        for (var category : ArcadeCategory.values()) {
            var section = plugin.getConfig().getConfigurationSection("halls." + category.key);
            if (section == null || !coordinates(section, "")) {
                plugin.getLogger().warning("[草台杯] 缺少主题厅坐标：" + category.title);
                continue;
            }
            var landing = position(section, "");
            var guide = coordinates(section, "guide-") ? position(section, "guide-") : null;
            halls.put(category, new Hall(landing, guide));
        }
    }

    private static boolean coordinates(ConfigurationSection section, String prefix) {
        return section.isInt(prefix + "x") && section.isInt(prefix + "y") && section.isInt(prefix + "z");
    }

    private Location position(ConfigurationSection section, String prefix) {
        return new Location(world, section.getInt(prefix + "x") + .5, section.getInt(prefix + "y"),
                section.getInt(prefix + "z") + .5, section.getInt(prefix + "yaw"), 0);
    }

    ArcadeCategory categoryOf(Entity clicked) {
        for (var entry : guides.entrySet()) {
            if (entry.getValue().equals(clicked)) return entry.getKey();
        }
        return null;
    }

    void cancel(Player player) {
        pending.remove(player.getUniqueId());
    }

    boolean travelling(Player player) {
        return pending.containsKey(player.getUniqueId());
    }

    boolean configured(ArcadeCategory category) {
        return halls.containsKey(category);
    }

    private static void unavailable(Player player) {
        CaotaiCupCore.commonReply(player, "暂时无法到达主题厅，可以直接从菜单选游戏。");
    }

    void visit(Player player, ArcadeCategory category) {
        Hall hall = halls.get(category);
        if (hall == null) {
            unavailable(player);
            return;
        }
        UUID id = player.getUniqueId();
        Object request = new Object();
        if (pending.putIfAbsent(id, request) != null) return;
        Location origin = player.getLocation();
        var landing = world.getChunkAtAsync(hall.landing(), false);
        var guide = hall.guide() == null ? landing : world.getChunkAtAsync(hall.guide(), false);
        Bukkit.getScheduler().runTaskLater(plugin, () -> {
            if (pending.remove(id, request) && player.isOnline()) unavailable(player);
        }, 100L);
        CompletableFuture.allOf(landing, guide).whenCompleteAsync((ignored, error) -> {
            if (!pending.remove(id, request) || !player.isOnline() || player.isDead()
                    || player.getWorld() != world) return;
            if (player.getLocation().distanceSquared(origin) > 16) {
                CaotaiCupCore.commonReply(player, "你已走开，前往" + category.title + "大厅的传送已取消。");
                return;
            }
            if (error != null || landing.join() == null || guide.join() == null || !safe(hall.landing())) {
                unavailable(player);
                return;
            }
            Location spot = guideSpot(hall);
            if (spot == null || !player.teleport(hall.landing().clone())) {
                unavailable(player);
                return;
            }
            player.getInventory().setHeldItemSlot(0);
            player.setVelocity(new org.bukkit.util.Vector());
            player.setFallDistance(0);
            guideSpots.put(category, spot);
            ensureGuide(category, spot);
        }, Bukkit.getScheduler().getMainThreadExecutor(plugin));
    }

    // A visitor can walk away far enough to unload the guide, then return on foot.
    void loaded(Chunk chunk) {
        if (chunk.getWorld() != world) return;
        guideSpots.forEach((category, spot) -> {
            if (spot.getBlockX() >> 4 == chunk.getX() && spot.getBlockZ() >> 4 == chunk.getZ()) {
                Bukkit.getScheduler().runTask(plugin, () -> ensureGuide(category, spot));
            }
        });
    }

    private void ensureGuide(ArcadeCategory category, Location spot) {
        var npc = guides.get(category);
        if (npc != null && npc.isValid()) return;
        if (safe(spot)) guides.put(category, CaotaiCupLobby.createGuide(spot, category.title + "向导（右键选游戏）"));
    }

    private Location guideSpot(Hall hall) {
        Location spawn = hall.landing();
        Location spot = hall.guide();
        if (spot == null || (spot.getX() == spawn.getX() && spot.getZ() == spawn.getZ()) || !safe(spot)) {
            // If no guide tile was supplied, look ahead and to the sides, never on the visitor.
            for (int angle : new int[]{0, -45, 45, -90, 90, 180}) {
                var direction = spawn.clone();
                direction.setYaw(spawn.getYaw() + angle);
                var offset = direction.getDirection().multiply(2.5);
                spot = spawn.clone().add(Math.round(offset.getX()), 0, Math.round(offset.getZ()));
                if (safe(spot)) break;
                spot = null;
            }
        }
        if (spot == null) return null;
        return spot.clone().setDirection(spawn.toVector().subtract(spot.toVector()).setY(0));
    }

    static boolean safe(Location spot) {
        World world = spot.getWorld();
        if (spot.getBlockY() <= world.getMinHeight() || spot.getBlockY() + 1 >= world.getMaxHeight()
                || !world.getWorldBorder().isInside(spot)
                || !world.isChunkLoaded(spot.getBlockX() >> 4, spot.getBlockZ() >> 4)) return false;
        var feet = spot.getBlock();
        var head = feet.getRelative(0, 1, 0);
        var floor = feet.getRelative(0, -1, 0);
        if (!clear(feet) || !clear(head)
                || !floor.getType().isSolid() || floor.getBoundingBox().getMaxY() != spot.getY()) return false;
        return switch (floor.getType()) {
            case CACTUS, MAGMA_BLOCK, CAMPFIRE, SOUL_CAMPFIRE -> false;
            default -> true;
        };
    }

    private static boolean clear(org.bukkit.block.Block block) {
        if (!block.isPassable() || block.isLiquid()) return false;
        return switch (block.getType()) {
            case FIRE, SOUL_FIRE, POWDER_SNOW, SWEET_BERRY_BUSH, NETHER_PORTAL, END_PORTAL, END_GATEWAY -> false;
            default -> true;
        };
    }

    void close() {
        pending.clear();
        guides.values().stream().filter(Entity::isValid).forEach(Entity::remove);
        guides.clear();
        guideSpots.clear();
    }
}
