package cn.caotaicup.venue;

import java.util.HashMap;
import java.util.Map;
import org.bukkit.Material;
import org.bukkit.World;

import static org.bukkit.Material.*;

/** Four outward-facing facades. Every solid is outside the playable and rescue volumes. */
public final class Skyline {
    public enum Style {
        WIND(SMOOTH_QUARTZ, WARPED_PLANKS, CYAN_CONCRETE, SEA_LANTERN),
        QUARRY(RED_SANDSTONE, DEEPSLATE_BRICKS, CUT_COPPER, SHROOMLIGHT),
        FROST(PACKED_ICE, BLUE_ICE, SNOW_BLOCK, SEA_LANTERN),
        METRO(POLISHED_ANDESITE, POLISHED_BLACKSTONE, PURPLE_CONCRETE, OCHRE_FROGLIGHT),
        TIDE(PRISMARINE_BRICKS, DARK_PRISMARINE, OXIDIZED_COPPER, SEA_LANTERN),
        FOUNDRY(POLISHED_BASALT, POLISHED_BLACKSTONE_BRICKS, ORANGE_CONCRETE, SHROOMLIGHT),
        TURBINE(CUT_COPPER, DEEPSLATE_TILES, YELLOW_CONCRETE, OCHRE_FROGLIGHT),
        HARBOR(BIRCH_PLANKS, DARK_OAK_PLANKS, LIGHT_BLUE_CONCRETE, SEA_LANTERN),
        SHRINE(RED_NETHER_BRICKS, POLISHED_BLACKSTONE, RED_CONCRETE, SHROOMLIGHT),
        ORBIT(IRON_BLOCK, DEEPSLATE_TILES, LIGHT_BLUE_CONCRETE, SEA_LANTERN),
        LOTUS(SMOOTH_QUARTZ, STRIPPED_DARK_OAK_LOG, PINK_CONCRETE, PEARLESCENT_FROGLIGHT),
        VORTEX(PURPUR_BLOCK, OBSIDIAN, AMETHYST_BLOCK, PEARLESCENT_FROGLIGHT);

        final Material stone, frame, accent, glow;
        Style(Material stone, Material frame, Material accent, Material glow) {
            this.stone = stone;
            this.frame = frame;
            this.accent = accent;
            this.glow = glow;
        }
    }

    record Point(int x, int y, int z) {}
    private final World world;
    private final int origin;
    private Map<Point, Material> placed = Map.of();
    private Style current;

    public Skyline(World world, int origin) {
        this.world = world;
        this.origin = origin;
    }

    private void set(Point p, Material tile) {
        var block = world.getBlockAt(p.x(), origin + p.y(), p.z());
        if (block.getType() != tile) block.setType(tile, false);
    }

    public void show(Style style) {
        if (style == current) return;
        Map<Point, Material> next = design(style);
        for (Point point : placed.keySet()) if (!next.containsKey(point)) set(point, AIR);
        next.forEach((point, tile) -> {
            if (placed.get(point) != tile) set(point, tile);
        });
        world.setTime(6000);
        placed = next;
        current = style;
    }

    /** Project a runway, lit approach and suspended trusses within the existing gallery footprint. */
    public void deck(Style style, int y, int minZ, int maxZ, int halfWidth) {
        for (int x = -halfWidth; x <= halfWidth; x++) {
            int offset = Math.abs(x);
            for (int z = minZ; z <= maxZ; z++) {
                boolean rail = offset == halfWidth || z == minZ || z == maxZ;
                Material tile = rail ? (offset % 3 == 0 ? style.glow : style.frame)
                        : offset < 2 ? style.accent : style.stone;
                set(new Point(x, y, z), tile);
                if (rail) set(new Point(x, y - 1, z), style.frame);
            }
            if (offset == halfWidth - 1) {
                int z = (minZ + maxZ) / 2;
                set(new Point(x, y - 2, z), style.glow);
                set(new Point(x, y - 1, z), style.accent);
            }
        }
    }

    public void clear() {
        placed.keySet().forEach(point -> set(point, AIR));
        placed = Map.of();
        current = null;
    }

    static Map<Point, Material> design(Style style) {
        Map<Point, Material> plan = new HashMap<>();
        for (int side = 0; side < 4; side++) new Facade(plan, side, style).build();
        return plan;
    }

    private static final class Facade {
        final Map<Point, Material> plan;
        final int side;
        final Style style;
        final Material frame, stone, light, accent;

        Facade(Map<Point, Material> plan, int side, Style style) {
            this.plan = plan;
            this.side = side;
            this.style = style;
            frame = style.frame;
            stone = style.stone;
            light = style.glow;
            accent = style.accent;
        }

        void at(int u, int h, int depth, Material tile) {
            Point point = switch (side) {
                case 0 -> new Point(u, h, -depth);
                case 1 -> new Point(depth, h, u);
                case 2 -> new Point(-u, h, depth);
                default -> new Point(-depth, h, -u);
            };
            plan.put(point, tile);
        }

        void box(int x1, int x2, int y1, int y2, int near, int far, Material tile) {
            for (int x = x1; x <= x2; x++)
                for (int y = y1; y <= y2; y++)
                    for (int z = near; z <= far; z++) at(x, y, z, tile);
        }

        void build() {
            for (int sign : new int[]{-1, 1}) {
                int x = sign * 15;
                // Hanging stone foundations, luminous lintel and a flag at each end.
                for (int h = -9; h <= -3; h++) {
                    int w = (h + 10) / 2;
                    box(x - w, x + w, h, h, 27, 29, h == -4 ? accent : frame);
                }
                box(x - 4, x + 4, -2, -2, 26, 30, stone);
                box(x - 1, x + 1, -1, 5, 28, 29, frame);
                box(x, x, -1, 4, 27, 27, accent);
                box(x - 2, x + 2, 5, 5, 27, 30, stone);
                box(x - 1, x + 1, 6, 7, 28, 29, light);
                box(x - 2, x + 2, 8, 8, 27, 30, frame);
                box(x, x, 9, 13, 28, 28, stone);
                box(x + 1, x + 3, 11, 13, 28, 28, accent);
                at(x + 4, 12, 28, accent);
                for (int i = 1; i <= 13; i++) {
                    int y = 5 - (int) Math.round(Math.sin(Math.PI * i / 14) * 4);
                    at(sign * (15 + i), y, 28, frame);
                    if (i % 4 == 0) at(sign * (15 + i), y - 1, 28, light);
                }
            }
            switch (style) {
                case WIND -> { rotor(0, 7, 7); cloud(-9, 14); cloud(10, 2); }
                case QUARRY -> crane();
                case FROST -> mountains();
                case METRO -> city();
                case TIDE -> aqueduct();
                case FOUNDRY -> furnace();
                case TURBINE -> { rotor(-6, 4, 5); rotor(6, 4, 5); pipe(11); }
                case HARBOR -> ship();
                case SHRINE -> shrine();
                case ORBIT -> orbit();
                case LOTUS -> lotus();
                case VORTEX -> vortex();
            }
        }

        void cloud(int x, int y) {
            box(x - 5, x + 4, y, y, 29, 30, WHITE_WOOL);
            box(x - 3, x + 1, y + 1, y + 2, 29, 31, SNOW_BLOCK);
            box(x - 2, x + 6, y - 1, y - 1, 28, 29, WHITE_STAINED_GLASS);
        }

        void rotor(int x, int y, int radius) {
            box(x - 1, x + 1, -6, y, 29, 30, stone);
            for (int r = 1; r <= radius; r++) {
                for (int sign : new int[]{-1, 1}) {
                    int width = r <= 2 ? 0 : 2;
                    for (int w = 0; w <= width; w++) {
                        Material color = w == 0 ? frame : r == radius ? accent : WHITE_CONCRETE;
                        at(x + sign * r, y + sign * w, 27, color);
                        at(x - sign * w, y + sign * r, 27, color);
                    }
                }
            }
            box(x - 1, x + 1, y - 1, y + 1, 26, 28, accent);
            at(x, y, 25, light);
        }

        void crane() {
            for (int x : new int[]{-10, 8}) {
                box(x - 2, x - 2, -8, 13, 29, 30, frame);
                box(x + 2, x + 2, -8, 13, 29, 30, frame);
                for (int i = -8; i <= 13; i++) at(x + Math.abs((i + 8) % 8 - 4) - 2, i, 29, stone);
            }
            box(-15, 15, 11, 12, 27, 30, accent);
            for (int i = -15; i <= 15; i++) at(i, 11, 26, i % 3 == 0 ? YELLOW_CONCRETE : frame);
            for (int x : new int[]{-3, 1}) box(x, x, 6, 10, 27, 27, frame);
            box(-4, 2, 2, 5, 26, 29, SPRUCE_PLANKS);
            for (int i = 0; i < 4; i++) at(-3 + i, 2 + i, 25, light);
            box(-14, 14, -4, -4, 28, 29, frame);
            for (int i = -14; i < 15; i += 2) at(i, -3, 28, accent);
        }

        void mountains() {
            for (int x = -26; x <= 26; x++) {
                int h = 4 + (int) Math.max(11 - Math.abs(x - 6) * 1.5, 9 - Math.abs(x + 7));
                h = Math.max(h, 2 + Math.abs(x * x % 7));
                int depth = 29 + Math.floorMod(x, 3);
                box(x, x, -7, h - 2, depth, depth, x % 3 == 0 ? frame : stone);
                box(x, x, h - 1, h, depth, depth, accent);
                if (Math.abs(x) <= 11 && x % 4 == 0) {
                    box(x, x, -3, h - 3, 27, 27, CYAN_STAINED_GLASS);
                    at(x, h - 2, 27, light);
                }
            }
            for (int x = -22; x <= 22; x++) {
                int y = 19 + (int) (Math.sin(x * .23) * 2);
                box(x, x, y, y + 2, 28, 28, x % 5 == 0 ? LIME_STAINED_GLASS : CYAN_STAINED_GLASS);
            }
        }

        void city() {
            for (int x = -24; x <= 24; x += 6) {
                int h = 7 + Math.floorMod(x * x / 6 + side * 5 + x, 13);
                box(x - 2, x + 2, -3, h, 30, 30, frame);
                box(x - 2, x + 2, h, h, 29, 30, x < 0 ? MAGENTA_CONCRETE : CYAN_CONCRETE);
                for (int y = 2; y < h; y += 3) {
                    for (int col = -1; col <= 1; col++) at(x + col, y, 29, (col + y + x) % 3 == 0 ? light : accent);
                }
            }
            for (int tier = 0; tier < 4; tier++) {
                box(-13, 13, tier - 2, tier - 2, 25 + tier, 26 + tier, stone);
                for (int x = -13; x <= 13; x++) if (x % 5 != 0)
                    at(x, tier - 1, 25 + tier, x < 0 ? RED_CONCRETE : LIGHT_BLUE_CONCRETE);
            }
        }

        void aqueduct() {
            for (int x = -12; x <= 12; x += 8) {
                box(x - 1, x + 1, -6, 10, 28, 29, stone);
                box(x - 2, x + 2, 8, 9, 27, 30, frame);
                for (int y = -3; y < 8; y += 4) at(x, y, 27, light);
                if (x == 12) break;
                for (int i = 1; i <= 7; i++)
                    at(x + i, 9 - Math.max(0, Math.abs(i - 4) - 1), 27, accent);
                box(x + 3, x + 5, -9, 10, 29, 29, LIGHT_BLUE_STAINED_GLASS);
                box(x + 4, x + 4, -10, 10, 30, 30, CYAN_CONCRETE);
            }
            box(-14, 14, 10, 11, 27, 30, frame);
            for (int x = -12; x <= 12; x += 4) at(x, 11, 26, light);
        }

        void pipe(int y) {
            box(-15, 15, y, y + 1, 27, 28, stone);
            for (int x = -12; x <= 12; x += 4) box(x, x, y - 1, y + 2, 26, 29, frame);
            for (int x = -10; x <= 10; x += 4) at(x, y, 26, light);
        }

        void furnace() {
            for (int x : new int[]{-9, 0, 9}) {
                box(x - 3, x + 3, -7, 8, 28, 30, frame);
                box(x - 2, x + 2, 9, 11, 28, 30, stone);
                box(x - 1, x + 1, 12, x == 0 ? 17 : 14, 28, 30, frame);
                for (int i = -2; i <= 2; i++) {
                    int h = 5 - Math.abs(i);
                    box(x + i, x + i, -8, h, 27, 27, i % 2 == 0 ? light : accent);
                    box(x + i, x + i, -7, h - 1, 26, 26, ORANGE_STAINED_GLASS);
                }
            }
            pipe(8);
        }

        void ship() {
            for (int i = 0; i < 5; i++)
                box(-7 - i, 7 + i, -5 + i, -5 + i, 27, 30, i == 3 ? light : frame);
            for (int x : new int[]{-5, 4}) {
                int top = x == 4 ? 14 : 11;
                box(x, x, 0, top, 28, 28, SPRUCE_LOG);
                box(x - 4, x + 4, top - 2, top - 2, 28, 28, frame);
                for (int h = 2; h < top - 2; h++) {
                    int width = 4 - h * 3 / top;
                    int d = h <= 4 || h > top - 5 ? 27 : 26;
                    box(x - width, x + width, h, h, d, d, h % 5 == 0 ? accent : WHITE_WOOL);
                }
                box(x + 1, x + 3, top, top, 28, 28, RED_WOOL);
            }
        }

        void shrine() {
            for (int x : new int[]{-7, 7}) {
                box(x - 1, x + 1, -7, 10, 27, 29, accent);
                box(x - 2, x + 2, -3, -1, 26, 30, frame);
                box(x - 2, x + 2, 10, 10, 26, 30, stone);
            }
            box(-10, 10, 6, 6, 27, 29, accent);
            box(-12, 12, 11, 11, 26, 30, accent);
            box(-13, 13, 12, 12, 26, 30, frame);
            for (int x : new int[]{-12, -9, 9, 12}) {
                int bottom = Math.abs(x) == 12 ? 4 : 1;
                box(x, x, bottom + 2, 10, 26, 26, frame);
                box(x - 1, x + 1, bottom, bottom + 2, 25, 27, RED_STAINED_GLASS);
                box(x, x, bottom, bottom + 2, 26, 26, light);
            }
        }

        void orbit() {
            for (int r : new int[]{5, 10, 11}) {
                for (int degree = 0; degree < 360; degree += 3) {
                    double angle = Math.toRadians(degree);
                    int x = (int) Math.round(Math.cos(angle) * r);
                    int y = 6 + (int) Math.round(Math.sin(angle) * r * (r == 5 ? 1 : .55) + x * .45);
                    at(x, y, 27, degree % 30 == 0 ? light : r == 10 ? stone : accent);
                }
            }
            for (int x = -3; x <= 3; x++) for (int y = -3; y <= 3; y++)
                if (x*x + y*y <= 10) at(x, y + 6, 28, x + y < 0 ? frame : stone);
        }

        void lotus() {
            for (int x = -12; x <= 12; x++) {
                int h = 9 - Math.abs(x) / 2;
                box(x, x, h, h, 27, 28, frame);
                if (x % 6 == 0) box(x, x, -4, h, 28, 29, frame);
                if (x % 4 == 0) box(x, x, h - 3, h - 1, 27, 27, light);
            }
            for (int x : new int[]{-9, 0, 9}) {
                for (int dx = -5; dx <= 5; dx++) {
                    int h = 11 + (x == 0 ? 3 : 0);
                    int width = 4 - Math.abs(dx) * 2 / 3;
                    box(x + dx, x + dx, h - width, h + width, 29, 30, dx % 3 == 0 ? WHITE_CONCRETE : accent);
                    if (dx % 2 == 0) at(x + dx, h - width - 1, 29, PINK_STAINED_GLASS);
                }
            }
        }

        void vortex() {
            for (int i = -3; i <= 3; i++) {
                int x = i * 4;
                int y = 5 + (int) (5 * Math.sin(i * 1.65));
                int r = 6 - Math.abs(i);
                for (int j = -r; j <= r; j++) {
                    int w = (r - Math.abs(j)) / 2;
                    box(x - w, x + w, y + j, y + j, 28, 29, j == 0 ? light : accent);
                }
                box(x, x, y + r + 1, y + r + 3, 28, 28, MAGENTA_STAINED_GLASS);
                at(x, y - r - 2, 28, light);
            }
        }
    }
}
