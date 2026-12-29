package cn.caotaicup.bedwars;

import java.util.List;
import java.util.Objects;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.World;
import org.bukkit.block.Block;
import org.bukkit.block.data.type.Bed;
import org.bukkit.configuration.ConfigurationSection;

/** Static map metadata only. Each round resolves coordinates against its own world. */
public record ArenaMap(String id, List<Base> bases, int buildMin, int buildMax, List<Point> diamonds,
                       List<Point> emeralds, List<Point> unusedBeds, boolean retro) {
    public record Point(double x, double y, double z) {
        static Point read(ConfigurationSection team, String path) {
            return new Point(team.getDouble(path + ".x", Double.NaN), team.getDouble(path + ".y", Double.NaN),
                    team.getDouble(path + ".z", Double.NaN));
        }

        public Point {
            if (!Double.isFinite(x) || !Double.isFinite(y) || !Double.isFinite(z)) {
                throw new IllegalArgumentException("资源炉或商店坐标无效");
            }
        }

        Location at(World world) { return new Location(world, x, y, z); }

        void validatePad(World world, Material pad) {
            Block feet = at(world).getBlock();
            Material floor = feet.getRelative(0, -1, 0).getType();
            if (!floor.isSolid() || (pad != null && floor != pad)
                    || !feet.isPassable() || !feet.getRelative(0, 1, 0).isPassable()) {
                throw new IllegalStateException("复古点位不安全：" + this);
            }
        }

        boolean covers(Block block) {
            return Math.floor(x) == block.getX() && Math.floor(z) == block.getZ()
                    && block.getY() >= Math.floor(y) && block.getY() <= Math.floor(y) + 1;
        }
    }

    public record Base(String team, double x, double y, double z, float yaw, int bedX, int bedY, int bedZ,
                       Point forge, Point shop, Point upgrade, Point chest, Point ender, Point min, Point max) {
        public Base {
            if (team == null || team.isBlank() || !Double.isFinite(x) || !Double.isFinite(y)
                    || !Double.isFinite(z) || !Float.isFinite(yaw)) {
                throw new IllegalArgumentException("出生点或队名无效");
            }
        }

        public Location spawn(World world) {
            return new Location(world, x, y, z, yaw, 0);
        }

        public Block bed(World world) {
            return world.getBlockAt(bedX, bedY, bedZ);
        }

        Material wool(World world) {
            return Material.valueOf(bed(world).getType().name().replace("_BED", "_WOOL"));
        }

        public boolean owns(Block block) {
            if (!(block.getBlockData() instanceof Bed data)) return false;
            Block other = otherHalf(block, data);
            return matches(block) || matches(other);
        }

        private boolean matches(Block block) {
            return block.getX() == bedX && block.getY() == bedY && block.getZ() == bedZ;
        }

        private static Block otherHalf(Block block, Bed data) {
            return block.getRelative(data.getPart() == Bed.Part.HEAD
                    ? data.getFacing().getOppositeFace() : data.getFacing());
        }

        boolean contains(Location point) {
            return min.x <= point.getX() && point.getX() <= max.x && min.y <= point.getY()
                    && point.getY() <= max.y && min.z <= point.getZ() && point.getZ() <= max.z;
        }

        private void validate(World world, boolean retro) {
            Location point = spawn(world);
            Block feet = point.getBlock();
            Block floor = feet.getRelative(0, -1, 0);
            if (!floor.getType().isSolid() || !feet.isPassable() || !feet.getRelative(0, 1, 0).isPassable()) {
                throw new IllegalStateException(team + " 出生点不安全");
            }
            if (!contains(point) || !contains(forge.at(world))) {
                throw new IllegalStateException(team + " 出生点或资源炉不在基地内");
            }
            Block block = bed(world);
            if (!(block.getBlockData() instanceof Bed data)
                    || !(otherHalf(block, data).getBlockData() instanceof Bed other)
                    || data.getPart() == other.getPart() || data.getFacing() != other.getFacing()) {
                throw new IllegalStateException(team + " 床不完整：" + block.getType());
            }
            // Legacy maps predate colored beds. Recolor only the per-round copy.
            String color = team.toUpperCase(java.util.Locale.ROOT);
            if (color.equals("AQUA")) color = "CYAN";
            Material material = Material.valueOf(color + "_BED");
            Block second = otherHalf(block, data);
            for (Block half : List.of(block, second)) {
                Bed previous = (Bed) half.getBlockData();
                Bed replacement = (Bed) material.createBlockData();
                replacement.setPart(previous.getPart());
                replacement.setFacing(previous.getFacing());
                half.setBlockData(replacement, false);
            }
            if (retro) {
                forge.validatePad(world, Material.COPPER_BLOCK);
                shop.validatePad(world, null);
                return;
            }
            placeChest(chest.at(world).getBlock(), Material.CHEST);
            placeChest(ender.at(world).getBlock(), Material.ENDER_CHEST);
        }

        private static void placeChest(Block block, Material target) {
            if (block.getType() == target) return;
            // A template can contain a trapped chest with pending block-entity data.
            // Resolve it before changing the type, preserving the lid's facing.
            if (block.getState() instanceof org.bukkit.block.Container
                    && block.getBlockData() instanceof org.bukkit.block.data.Directional old) {
                var data = (org.bukkit.block.data.Directional) target.createBlockData();
                data.setFacing(old.getFacing());
                block.setBlockData(data, false);
            } else {
                block.setType(target, false);
            }
        }
    }

    public ArenaMap {
        bases = List.copyOf(bases);
        diamonds = List.copyOf(diamonds);
        emeralds = List.copyOf(emeralds);
        unusedBeds = List.copyOf(unusedBeds);
        if (retro && (diamonds.isEmpty() || emeralds.isEmpty()
                || bases.stream().anyMatch(base -> base.bedY() - 40 != buildMin || base.bedY() + 50 != buildMax))) {
            throw new IllegalArgumentException("复古地图缺少银金点或高度不符");
        }
        if (buildMin >= buildMax) throw new IllegalArgumentException("建造上下限无效");
        if (id == null || id.isBlank() || !List.of(2, 4, 8).contains(bases.size())
                || bases.stream().map(Base::team).distinct().count() != bases.size()) {
            throw new IllegalArgumentException("地图名称或阵营配置无效");
        }
    }

    public static ArenaMap load(ConfigurationSection config) {
        ConfigurationSection teams = Objects.requireNonNull(config.getConfigurationSection("teams"), "teams");
        List<Base> bases = teams.getKeys(false).stream().map(name -> {
            ConfigurationSection team = Objects.requireNonNull(teams.getConfigurationSection(name), name);
            for (String key : List.of("bed.x", "bed.y", "bed.z")) {
                if (!team.isInt(key)) throw new IllegalArgumentException(name + ": " + key);
            }
            return new Base(name, team.getDouble("spawn.x", Double.NaN), team.getDouble("spawn.y", Double.NaN),
                    team.getDouble("spawn.z", Double.NaN), (float) team.getDouble("spawn.yaw", Double.NaN),
                    team.getInt("bed.x"), team.getInt("bed.y"), team.getInt("bed.z"),
                    Point.read(team, "forge"), Point.read(team, "shop"),
                    optional(team, "upgrade", 3, 2), optional(team, "chest", 2, 1),
                    optional(team, "ender", -2, 1), optionalBound(team, "min", -1), optionalBound(team, "max", 1));
        }).toList();
        String mode = config.getString("mode", "classic");
        if (!List.of("classic", "retro").contains(mode)) throw new IllegalArgumentException("未知起床模式");
        boolean retro = mode.equals("retro");
        return new ArenaMap(config.getString("id"), bases, config.getInt("build-min", -64),
                config.getInt("build-max", 319), points(config, retro ? "silver" : "diamonds"),
                points(config, retro ? "gold" : "emeralds"),
                points(config, "unused-beds"), retro);
    }

    private static List<Point> points(ConfigurationSection config, String key) {
        var section = config.getConfigurationSection(key);
        if (section == null) return List.of();
        return section.getKeys(false).stream().map(name -> Point.read(section, name)).toList();
    }

    private static Point optional(ConfigurationSection team, String key, int dx, int dz) {
        if (team.contains(key)) return Point.read(team, key);
        return new Point(team.getDouble("spawn.x") + dx, team.getDouble("spawn.y"), team.getDouble("spawn.z") + dz);
    }

    private static Point optionalBound(ConfigurationSection team, String key, int sign) {
        if (team.contains(key)) return Point.read(team, key);
        return new Point(team.getDouble("spawn.x") + sign * 16, team.getDouble("spawn.y") + sign * 16,
                team.getDouble("spawn.z") + sign * 16);
    }

    Base base(String team) {
        return bases.stream().filter(base -> base.team().equals(team)).findFirst().orElseThrow();
    }

    /** Called on the game thread before admitting anyone. Never validate against generated void. */
    public void validate(World world) {
        for (Base base : bases) {
            Location spawn = base.spawn(world);
            world.getChunkAt(spawn.getBlockX() >> 4, spawn.getBlockZ() >> 4);
            world.getChunkAt(base.bedX() >> 4, base.bedZ() >> 4);
            base.validate(world, retro);
        }
        if (retro) {
            diamonds.forEach(point -> point.validatePad(world, Material.IRON_BLOCK));
            emeralds.forEach(point -> point.validatePad(world, Material.GOLD_BLOCK));
        }
        for (Point unused : unusedBeds) {
            Block block = unused.at(world).getBlock();
            if (!(block.getBlockData() instanceof Bed bed) || bases.stream().anyMatch(base -> base.owns(block))) {
                throw new IllegalStateException("中立岛床位与模板不符");
            }
            Base.otherHalf(block, bed).setType(Material.AIR, false);
            block.setType(Material.AIR, false);
        }
        for (Base base : bases) {
            for (Base other : bases) {
                if (base != other && base.owns(other.bed(world))) {
                    throw new IllegalStateException("重复的床位：" + base.team() + " / " + other.team());
                }
            }
        }
    }
}
